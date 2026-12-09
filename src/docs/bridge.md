# The JS bridge (`window.HomeDeck`, contract `hd/1`)

Every page the shell loads gets the same bridge, injected before page
script runs. This is the complete page-side manual: how to call, what
each permission means, and the exact methods.

## Calling convention

```js
if (window.HomeDeck) {
  const d = await window.HomeDeck.getDevice(); // {ok:true, data:{...}}
} else {
  window.addEventListener("homedeck:ready", init, { once: true });
}
```

- **Envelope.** Every call resolves `{ok:true, data?…}` or
  `{ok:false, error:"…"}`. Nothing ever throws and nothing ever hangs
  silently: unanswered calls resolve `{ok:false, error:"timeout"}`
  after ~30 s.
- **Iframe pages** get the same surface automatically (the top frame
  relays; the grant identity is the *frame's* origin, never the top
  page's).
- **`file://` homepages act as one site called `"local"`.**
- **`not-implemented: <name>`** means the surface exists but the
  capability lands later (e.g. `getCpu` on Android). Feature-detect on
  `ok`, never on platform.

## Identity, prompts, and managing grants

- **Site identity** is native-observed, never page-supplied. `https`
  pages are keyed by host; `file://` pages by
  `file|<page path>` **plus a SHA-256 hash of the page bytes** —
  editing the file invalidates grants and handles, so a replaced
  homepage re-prompts.
- **First use prompts.** The native sheet reads
  `"<Site> wants to <op><scope>."` with **Deny / Always allow /
  Just once**. Site names are friendly (`ogname · profile`, never raw
  slot ids); file scopes say *in your HomeDeck folder*.
- **Fail closed.** Deny, error, or a dead gate = `{ok:false}`,
  never an exception, never a partial write.
- **Manage in Advanced.** Each site lists its permission groups with
  a toggle and a revoke:
  - **Toggle off = hard deny.** Calls answer `denied` with no prompt.
    Toggle back on restores the standing grant.
  - **Revoke = forget.** The grant row is deleted; next use prompts
    again. Revoking a Files grant also **drops the site's file
    handles** (ids stop resolving); revoking app picks clears the set.
- **Rate control.** Two tiers, counted per site:
  - **Strict** — 8 calls/60 s *and* min 3 s between: spawns, scans,
    writes, data fetch, print, app pick/launch. Over-limit answers
    `rate-limited` **with no prompt** (this also kills prompt-spam).
  - **Normal** — 30 calls/10 s: reads, media chunks.
- **Common errors.** `denied` · `rate-limited` · `not-found`
  (unknown id/name) · `bad-name` · `too-big` · `exists` ·
  `url-too-long` · `bad-length` · `bad-headers` · `bad-range` ·
  `outside-root` · `no-sheet` (native sheet unavailable) ·
  `cancelled` (user dismissed a sheet) · `bad-token` · `timeout`.

## Device group (`read device info`, `use vibration`, brightness)

| Call | Answers |
|---|---|
| `getBattery()` | `{level (0–100), state, source}` |
| `getNetwork()` | `{access, profiles[]}` |
| `getDevice()` | `{model, manufacturer, name, platform, version, idiom, bridge:"hd/1"}` |
| `getStorage()` | `{root, total, free, appData}` (bytes; app drive) |
| `getMemory()` | `{total, avail, loadPct}` (bytes; Win + Android; `not-implemented` elsewhere) |
| `getCpu()` | `{loadPct}` (Windows only, ~400 ms sample; `not-implemented` elsewhere) |
| `vibrate(ms)` | `{ok:true}` (1–5000 ms; no-op hardware keeps it honest) |
| `getBrightness()` | `{level}` (0–1; Windows reads monitor WMI, fail-soft) |
| `setBrightness(level)` | `{ok:true}` (0–1; Windows sets monitor brightness via WMI, `not-implemented` with no controllable monitor; Android is the in-app window) |

First use prompts once per group; reads share the normal tier.

## Fetch group — data lane vs media lane

Both lanes share the **Fetch** permission (one toggle) but are counted
separately, because one limit shape cannot serve both uses.

| | `fetchUrl(url)` — data lane | `fetchChunk(url, offset, length[, headers])` — media lane |
|---|---|---|
| Tier | strict (8/60 s + 3 s gap) | normal (30/10 s) |
| Caps | 10 MB answer, **4 KB URL cap** | 10 MB answer, **4 KB URL cap** |
| Answers | `{status, contentType, bytes, base64, truncated}` | `{status, contentType, bytes, base64, ranged, truncated}` |
| Use for | APIs, JSON, covers, subtitles, small files | HLS segments + playlists (or any ranged read) |

- `truncated:true` = the server sent more than the cap; the answer
  holds the first bytes only.
- `ranged:false` = the server ignored `Range` (HTTP 200); the bytes
  are the first `length` bytes from 0, **not** `[offset, offset+length)`.
  MSE loaders must treat `offset>0 && !ranged` as unusable for that range.
- `headers` is an object (or JSON string) with an **allowlist only**:
  `Authorization`, `Referer`, `Origin`, `Accept`, `Accept-Language`,
  `User-Agent`. Everything else (`Host`, cookies, `Range`, …) is
  dropped; `Range` stays lane-managed. Defaults: app UA, caller host
  as referrer.
- The 4 KB URL cap is the exfiltration bound: a GET-only lane's
  "upload" is the URL itself.

## Files groups (read vs edit) — the id model

The page **never sees paths** — only opaque ids plus `name` (+
`size` where known). Everything lives under the scoped HomeDeck root;
the pick sheet cannot navigate above it, and every resolve re-checks
the root. Handles are per-site, hash-bound for `file://` callers, and
die on grant revoke.

| Call | Group | Answers / notes |
|---|---|---|
| `browseFiles(opts?)` | read (via sheet) | Native multi-select sheet; returns `[{id, name, isDir}]`. `opts: {dark, accent}` only themes the sheet. |
| `listDir(id?)` | read | `""` = the root entry (`{id, name:"HomeDeck", size:-1, isDir:true}`). A dir id lists children `[{id, name, size, isDir}]` (≤2000, folders+files). **Unknown id = `ok:true` + empty list** (fail-closed, same on both bridges). Each listing mints child handles as a side effect. |
| `fileInfo(id)` | read | `{name, isDir, size}` (`size:-1` for dirs). Unknown id = `not-found`. |
| `readFile(id)` | read | `{name, size, base64}`. 8 MB cap (`too-big`). Unknown id / dir id = `not-found`. |
| `writeFile(id, base64)` | edit | `{size}`. Overwrites whole files (no append); 8 MB cap; `bad-base64` on garbage. |
| `createFile(parentId, name)` | edit | `{id, name}`. Empty `parentId` = root. `exists` on collision; names sanitized (`bad-name`). |
| `mkdir(parentId, name)` | edit | `{id, name}`. Same rules as create. |
| `deleteFile(id)` | edit | `{ok:true}`. Files + **empty** dirs only (non-empty dir fails). |

Discovery is top-down: `listDir("")` → root id → `listDir(rootId)` →
children, each carrying ids you can list/read/write. Keep the ids you
need in page state; the native side persists the map.

## Secrets group (`read secrets` / `write secrets`)

Per-site encrypted values (Windows: DPAPI file; Android:
SecureStorage). Names: 1–64 chars of letters/digits/`_-.`
(`bad-name` otherwise). Values ≤ 64 KB (`too-big`).

| Call | Answers |
|---|---|
| `secureSet(name, value)` | `{ok:true}` |
| `secureGet(name)` | `{value}` (`not-found` when unset) |
| `secureDelete(name)` | `{ok:true}` (missing = still ok) |

## Processes group

| Call | Answers |
|---|---|
| `listProcesses()` | `[{pid, name, ram}]` top 25 by RAM, names only (**Windows**; `not-implemented` on Android). Strict tier. |

## App launching (no separate permission — the pick *is* the consent)

| Call | Answers / notes |
|---|---|
| `pickApps()` | Native multi-select sheet over installed apps. Returns `{ok:true, limited, data:[{id, name, running, enabled}]}`; `cancelled` on dismiss. Strict tier. The site learns only picked ids+names. |
| `openApp(id)` | `{ok:true}`. Unpicked id = `denied`. No launch prompt (the pick was the consent). Strict tier. |
| `pickedApps()` | Same shape as `pickApps()` return, refreshed live: `running` flags on Windows, `limited:true` + flags false on Android. Unbound callers get `[]`. |

Per-app toggles in Advanced block-but-keep (`enabled:false`); unpicked
or toggled-off ids stay `denied` in `openApp`.

## Notifications group

| Call | Answers / notes |
|---|---|
| `notificationAccess()` | `{enabled}`. Sync check, **no site prompt** (reads OS state only). |
| `openNotificationSettings()` | `{ok:true}`. Opens the OS settings page. No site prompt. |
| `getNotifications()` | `[{app, title, text, time}]`, ≤100, title ≤200 chars, text ≤500. Site prompt **plus** the OS listener grant (Windows: UNL, MSIX-only). |
| `notify(title, body)` | `{ok:true}`. Site prompt; Android 13+ also needs the OS runtime prompt. Strict tier. |

## Clipboard group

| Call | Answers |
|---|---|
| `clipboardWrite(text)` | `{ok:true}` (site prompt) |
| `clipboardRead()` | `{text}` (site prompt) |

## Media group (camera / mic)

There is **no bridge method** — pages use standard
`navigator.mediaDevices.getUserMedia()`. The shell intercepts the OS
request per site (Windows `PermissionRequested`, Android
`WebChromeClient`) and prompts under the Media group. Android builds
declare `CAMERA` + `RECORD_AUDIO`.

## Nearby group

| Call | Answers / notes |
|---|---|
| `bleScan(seconds)` | `[{address, name, rssi}]`. 1–30 s live scan (Win: MSIX-only watcher; Android: runtime perm). Strict tier. |
| `wifiScan()` / `bluetoothDevices(inquiry)` | Honest stubs: `{ok:false, error:"not-implemented: …"}`. No prompt is ever shown for a stub. |

## No-prompt utilities (OS UI is the consent)

| Call | Notes |
|---|---|
| `printPage()` | Runs `window.print()` in the page; the OS print dialog is the consent. Strict tier. |
| `exitFullscreen()` | Exits native fullscreen (Windows caption button). Grant-free, token-gated; `{ok:true}` or `{ok:false, error:"not-fullscreen"}`. |
| `shareText(text, title)` | OS share sheet. Strict tier, no site prompt. |
| `openWifiSettings()` / `openBluetoothSettings()` | Open the OS settings pages (the app cannot flip radios itself). No site prompt. |

## Navigation & popups (not permissions, but adjacent)

Profiles are pinned slots: same-site/same-file travel is silent,
cross-site `http(s)` and other-file travel asks (Cancel / same tab /
new window). `javascript:`/`data:`/`intent:`/custom schemes never load.
Popups (`window.open`, `_blank`) go through the same prompt; approved
new windows open as transient pages (never stored, Back closes them).
