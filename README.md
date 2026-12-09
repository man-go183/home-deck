# Home Deck — MAUI shell (v0.1.0)

Thin native shell around Perchance pages. One profile = one page in a WebView.
Nothing else. Any Perchance page is compatible by definition.

Targets: **Android** (system WebView) + **Windows** (WebView2). No Electron, no Blazor.
iOS has no sideload story — out of scope for v1.

## Repo layout

- `src/HomeDeck/` — the MAUI project (`net10.0-android`, `net10.0-windows10.0.19041.0`).
  - `Models/` — `Profile` (`id, name, url, colorHex, adBlock`) + `PickerRule`/lists.
  - `Services/` — `ProfileStore` (Preferences-backed), `AdBlockService` (filter lists + matcher, Rust engine when built), `DeviceBridge` (JSON answers for the JS bridge), `HdFileGuard` (per-site grants + rate control), `AppInventory` (native app list + picked running flags), `AutoStart` (launch-at-login).
  - `Controls/` — `ShellWebView` (profile-bound WebView).
  - `Handlers/` — shared partial; real behavior in `Platforms/Android|Windows/`.
  - `Views/` — `LauncherPage` (profile grid, ask-every-time, help), `BrowserPage` (shell bar, pill + switcher dropdown, per-profile blocker toggle, splash, Advanced panel), `AppPickPage` (native multi-select sheet).
  - `Web/shell.js` — the `window.HomeDeck` contract (`hd/1`), injected into every page.
  - `Web/offline.html` — bundled offline fallback page.
  - `profiles.default.json` — first-run seed (this homepage).
- `.github/workflows/` — `android.yml`, `windows.yml`. **Manual only** (`workflow_dispatch`): nothing builds on push.

## Mockup → code map

The approved mockup (profile cards, flip-to-edit, avatars, header pill + dropdown,
help + Advanced device list, per-profile shield) is implemented natively here,
not pixel-identical but behavior-identical: card grid + Edit sheet (rename / link /
ad-toggle / delete), ask-every-time checkbox, header pill with avatar + name +
gold shield badge (bottom-right of avatar, filled + dark outline) while the open
profile blocks, dropdown (other profiles → Manage → separator → blocker toggle),
launch splash, help dialog.

Deviations from the mockup (v1 scope): the launcher "?" is a text dialog; no snapshot-boot
(WebView HTTP cache + instant last-profile reopen instead).

## The JS bridge (hd/1)

Pages feature-detect: `if (window.HomeDeck) …`. Every call resolves
`{ok:true, data?…}` or `{ok:false, error}`. `not-implemented: x` = surface
exists, capability lands later.

| call | status |
|---|---|
| `getBattery()` | ✅ level / state / source |
| `getNetwork()` | ✅ access + connection profiles |
| `getDevice()` | ✅ model / OS / bridge version |
| `vibrate(ms)` | ✅ (Android; no hardware on Windows) |
| `shareText(text, title)` | ✅ system sheet |
| `clipboardWrite/read()` | ✅ |
| `notify(title, body)` | ✅ local, permission-gated (Android 13+ prompt) |
| `getBrightness()` / `setBrightness(level)` | ✅ Android in-app window; Win WMI per-machine (fail-soft) |
| `wifiScan()` | ✅ nearby networks (Win classic WLAN on exe, WinRT on MSIX) |
| `bluetoothDevices(inquiry)` | ✅ classic devices, no identity needed (both Win builds) |
| `fetchUrl(url)` | ✅ CORS-free fetch via the app (10 MB cap, 4 KB URL cap, Fetch group) |
| `fetchChunk(url, offset, length[, headers])` | ✅ ranged GET lane for HLS segments/playlists (normal tier, 10 MB/answer, allowlisted headers only, shared Fetch group) |
| `getStorage()` | ✅ app-drive space (Device group) |
| `getMemory()` | ✅ RAM totals (Win; Android ActivityManager; Device group) |
| `getCpu()` | ✅ overall CPU load (Win only; Device group) |
| `listProcesses()` | ✅ top processes by RAM, names only (Win only; Processes group) |
| `secureGet/secureSet/secureDelete(name[, value])` | ✅ per-site secrets (Win DPAPI file; Android SecureStorage; Secrets group) |
| `printPage()` | ✅ OS print sheet, nothing persisted |
| `exitFullscreen()` | ✅ exits native fullscreen (Windows caption button; grant-free, token-gated) |
| camera/mic | ✅ gated pass-through (Win PermissionRequested; Android WebChromeClient; Media group) |
| `bleScan(seconds)` | ✅ LE name/RSSI scan-only (Android runtime perm; Win MSIX-only watcher) |
| `getNotifications()` | ✅ read access (Android listener opt-in; Win UNL grant, MSIX-only) |
| `notificationAccess()` / `openNotificationSettings()` | ✅ enabled-check + OS settings deep-link |
| `openWifiSettings()` / `openBluetoothSettings()` | ✅ OS settings deep-link (the app cannot flip radios itself) |
| `browseFiles(opts?)` / `listDir(id?)` | ✅ native pick sheet (user-chosen entries only) + id traversal; page sees ids, never paths (cutover: path ops removed) |
| `fileInfo(id)` / `readFile(id)` | ✅ id-resolved, 8 MB cap |
| `writeFile(id, base64)` / `createFile(parentId, name)` / `mkdir(parentId, name)` / `deleteFile(id)` | ✅ id-resolved; names sanitized; delete is files + empty dirs only; revoking a file grant drops the site's handles |
| `pickApps()` / `openApp(id)` / `pickedApps()` | ✅ native multi-select sheet; site learns picked IDs only; launch unpicked = denied; running flags on Windows |
| popups / cross-site nav | ✅ ask every time (cancel / same tab / new window); `javascript:`/`data:`/custom schemes blocked; transient pages, Back pops |
| trust | ✅ top-frame-only bridge + per-navigation token + subframe relay (browser-stamped origin is the grant identity); file slots keyed `file|path` + SHA-256 page-hash binding |
| rate control | ✅ strict tier (spawns, scans, writes, data fetch: 8/60s + 3s gap) + normal tier (reads + media chunks: 30/10s); over-limit = `rate-limited`, no prompt |
| app settings | ✅ launch-at-login toggle + remappable picker-exit key (Advanced → SYSTEM, Windows); fullscreen caption button (Windows); movable storage folder (Advanced → STORAGE, Windows); offline fallback page when network is off at open |

Location was dropped (2026-11-24): no GPS on any build.

`homedeck:ready` fires on `window` after injection.

Full page-side manual — calling convention, identity/prompts/grant
management, every permission group with exact methods, params, and
response shapes: [`src/docs/bridge.md`](src/docs/bridge.md).

## Ad blocking (Brave-style)

Same lists Brave uses — EasyList, EasyPrivacy, Brave Unbreak — downloaded on
first run, cached in app storage, refreshed when older than 7 days.
Enforcement is per-profile (`profile.adBlock`), at the request layer:
Android `ShouldInterceptRequest`, Windows WebView2 `WebResourceRequested`.
Matches return an empty 403; matcher errors fail open (page never breaks).

The matcher is C# covering the ABP subset those lists rely on
(`||domain^`, `|prefix`, `*`, `@@` exceptions, `$third-party`,
`$domain=`, resource types). Cosmetic rules are accepted and ignored.
Brave's `adblock-rust` ships when CI builds it (`hdblock` next to the exe
/ in the APK lib dirs) and `RustFilterEngine` takes over; without the
native file the build still works with the C# matcher.

## Build

Local (needs .NET 10 SDK + MAUI workloads):
`dotnet build src/HomeDeck -f net10.0-android` /
`dotnet publish src/HomeDeck -f net10.0-windows10.0.19041.0 -c Release -p:WindowsPackageType=None`

CI: Actions tab → run `android-apk` (Debug = installable, signed with debug key;
use Release + your own keystore for anything public) or `windows-exe`
(unpackaged folder, zipped). Artifacts download from the run.

No secrets, no API keys, no backend. Release signing (Android keystore) is
deliberately not in CI yet — add it when the app goes public.

## v1 explicitly out

Snapshot-boot images, tray icon, avatar photo upload,
icon/splash art (placeholder PNGs generated in-repo;
replace `Platforms/Windows/Assets/` + add `MauiIcon`/`MauiSplashScreen` items).
