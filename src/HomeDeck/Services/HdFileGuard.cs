using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace HomeDeck.Services;

/// <summary>
/// Scoped file access: pages only ever see ONE folder (the HomeDeck root)
/// and every new site gets a native allow/deny popup first. The grant lives
/// in Preferences; file bytes never do. Fail-safe: any error = no access.
/// </summary>
public static class HdFileGuard
{
    // v2: app-private home (LocalAppData). The v1 key ("hd.root",
    // usually Documents\HomeDeck) is deliberately abandoned so old
    // installs re-derive instead of clinging to Documents.
    const string RootKey = "hd.root2";
    const string GrantsKey = "hd.grants";

    static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = false };

    static string DefaultRoot()
    {
        // App-private home: invisible, no OneDrive sync, clean uninstall.
        // No Documents fallback — the folder is managed, not browsed.
        try { return Path.Combine(FileSystem.AppDataDirectory, "HomeDeck"); }
        catch { return "HomeDeck"; }
    }

    /// <summary>Current scoped root (created lazily). Never throws.</summary>
    public static string Root
    {
        get
        {
            try
            {
                var r = Preferences.Get(RootKey, null);
                if (!string.IsNullOrWhiteSpace(r)) return r;
                r = DefaultRoot();
                try { Directory.CreateDirectory(r); } catch { }
                Preferences.Set(RootKey, r);
                return r;
            }
            catch { return DefaultRoot(); }
        }
    }

    /// <summary>Change the scoped root (must already exist — the OS folder
    /// picker is the consent, the user chose it with their own hands).
    /// Every read/write still needs that site's own grant.</summary>
    public static bool SetRoot(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return false;
            Preferences.Set(RootKey, Path.GetFullPath(path));
            return true;
        }
        catch { return false; }
    }

    /// <summary>True when the stored root no longer exists (unplugged
    /// drive, deleted folder). File ops already fail closed; the UI
    /// banners this with a re-choose action. Never throws.</summary>
    public static bool RootMissing
    {
        get { try { return !Directory.Exists(Root); } catch { return true; } }
    }

    /// <summary>Forget the custom root; the next Root read re-derives the
    /// app-private default. Never throws.</summary>
    public static string ResetRoot()
    {
        try { Preferences.Remove(RootKey); } catch { }
        return Root;
    }

    /// <summary>Move the scoped root to a user-chosen folder (Windows
    /// setting). Accepts an empty folder, a new folder, or a previous
    /// HomeDeck root (merge). Refuses system locations, drive roots and
    /// non-empty foreign folders. Contents move with it; path-keyed
    /// file grants are purged (slot page paths change, so file pages
    /// re-prompt once — https grants are untouched). Never throws.</summary>
    public static bool TryRelocateRoot(string? dest, out string error)
    {
        error = "";
        try
        {
            if (string.IsNullOrWhiteSpace(dest)) { error = "pick a folder first"; return false; }
            var cur = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var want = Path.GetFullPath(dest.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (want.Equals(cur, StringComparison.OrdinalIgnoreCase)) { error = "that's already the storage folder"; return false; }
            if (!Directory.Exists(want)) { error = "folder doesn't exist"; return false; }
            if (want.Length <= 3) { error = "pick a folder, not a drive"; return false; }
            foreach (var s in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var p = "";
                try { p = Environment.GetFolderPath(s); } catch { }
                if (p.Length > 0 && want.Equals(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) { error = "that system folder is off limits"; return false; }
            }
            bool empty = true;
            try { empty = !Directory.EnumerateFileSystemEntries(want).Any(); }
            catch (Exception e) { error = "can't read that folder (" + e.GetType().Name + ")"; return false; }
            bool ours = false;
            try { ours = Directory.Exists(Path.Combine(want, "homepages")); } catch { }
            if (!empty && !ours) { error = "folder isn't empty — pick an empty one"; return false; }
            try { CopyTree(cur, want); }
            catch (Exception e) { error = "copy failed (" + e.Message + ")"; return false; }
            try
            {
                foreach (var e in Directory.EnumerateFileSystemEntries(cur))
                {
                    var name = Path.GetFileName(e);
                    if (string.IsNullOrEmpty(name)
                        || (!File.Exists(Path.Combine(want, name)) && !Directory.Exists(Path.Combine(want, name))))
                    { error = "verify failed"; return false; }
                }
            }
            catch { error = "verify failed"; return false; }
            PurgeFileGrants();
            Preferences.Set(RootKey, want);
            try { if (Directory.Exists(cur)) Directory.Delete(cur, true); } catch { }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
            CopyTree(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    /// <summary>Drop path-keyed file grants (slot page paths change on a
    /// root move, so the stale keys could never match again). https
    /// grants are untouched. Never throws.</summary>
    static void PurgeFileGrants()
    {
        try
        {
            var g = LoadGrants();
            var dead = g.Keys.Where(k => k.StartsWith("file|", StringComparison.Ordinal)).ToList();
            if (dead.Count == 0) return;
            foreach (var k in dead) g.Remove(k);
            Preferences.Set(GrantsKey, System.Text.Json.JsonSerializer.Serialize(g, Json));
        }
        catch { }
    }

    /// <summary>True when path resolves inside Root (canonical, no escape).
    /// Never throws.</summary>
    public static bool IsUnderRoot(string? path, out string full)
    {
        full = "";
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            full = Path.GetFullPath(path);
            return full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Persisted file-access grant. For file:// callers the
    /// grant is bound to the calling page's content hash (H): replace
    /// the homepage file and the stored hash stops matching, so the
    /// shell re-prompts instead of the new bytes inheriting trust.
    /// https callers keep plain host keys (web content changes by
    /// nature; the user granted the origin).</summary>
    sealed class FileGrant
    {
        public bool Always { get; set; }
        public string? H { get; set; }
        /// Toggle state from Advanced settings: true = blocked-but-kept
        /// (grant survives; calls deny silently without re-prompting).
        public bool Off { get; set; }
    }

    static Dictionary<string, FileGrant> LoadGrants()
    {
        try
        {
            var raw = Preferences.Get(GrantsKey, null);
            if (!string.IsNullOrEmpty(raw))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, FileGrant>>(raw, Json) ?? new();
        }
        catch { }
        // Any parse failure (including the pre-hash string format)
        // resets to no grants: fail closed, re-prompt.
        return new();
    }

    /// <summary>Resolve a native-observed caller URL to a grant key.
    /// file:// callers are keyed by their own page path ("file|...") plus
    /// the page file's SHA-256; anything else returns false and the
    /// caller falls back to the legacy host key. Page-supplied hosts
    /// must never reach here as identity - the URL has to come from
    /// the native view. Never throws.</summary>
    static bool TryFileCaller(string? callerUrl, out string key, out string? hash, out string name)
    {
        key = ""; hash = null; name = "This page";
        try
        {
            if (string.IsNullOrWhiteSpace(callerUrl)) return false;
            var u = new Uri(callerUrl);
            if (!u.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase)) return false;
            var full = Path.GetFullPath(u.LocalPath);
            if (!File.Exists(full)) return false;
            key = "file|" + full;
            try
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                using var s = File.OpenRead(full);
                hash = Convert.ToHexString(sha.ComputeHash(s));
            }
            catch { hash = null; }
            name = FriendlyFileName(full);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Native-observed http(s) host (audit H1/option 4): when the
    /// native view URL parses as http(s), it wins over any page-supplied
    /// host string. Null when not an http(s) URL. Never throws.</summary>
    public static string? NativeHttpHost(string? callerUrl)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(callerUrl)) return null;
            var u = new Uri(callerUrl);
            if (!u.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                && !u.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return null;
            var h = u.Host?.Trim().ToLowerInvariant();
            return string.IsNullOrEmpty(h) ? null : h;
        }
        catch { return null; }
    }

    /// <summary>Audit M1(a): name the top host in prompts for blank-origin
    /// callers instead of a bare "This page". "" only reaches here as a
    /// top-level blank page now (subframes have no bridge): derive an
    /// honest label from the native-observed URL. Persistence stays off
    /// for these callers (see EnsureAccessAsync). Never throws.</summary>
    static string BlankDisplay(string? callerUrl)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(callerUrl)) return "This page";
            var u = new Uri(callerUrl);
            return u.Scheme.ToLowerInvariant() switch
            {
                "data" => "This embedded (data:) page",
                "about" => "This blank page",
                _ => "This page",
            };
        }
        catch { return "This page"; }
    }

    /// <summary>Native allow/deny for a site. Runs on the UI thread, outside
    /// page content so a site can't fake it. The grant lives in
    /// Preferences; file bytes never do. Fail-safe: any error = no access.
    /// callerUrl is the native-observed page URL (never page-supplied):
    /// file:// pages get a per-file, content-hash-bound grant so a
    /// replaced homepage file re-prompts; https pages keep host keys.</summary>
    public static Task<bool> EnsureAccessAsync(string? host, string op, string? callerUrl = null)
    {
        host = (host ?? "").Trim().ToLowerInvariant();
        try
        {
            bool isFile = TryFileCaller(callerUrl, out var fkey, out var fhash, out var fname);
            if (!isFile)
            {
                // Native-observed https identity wins (audit H1): never
                // key or name a prompt by a page-supplied string when the
                // view URL is known.
                var nh = NativeHttpHost(callerUrl);
                if (nh != null) host = nh;
            }
            if (!isFile && host.Length == 0) return PromptAsync(BlankDisplay(callerUrl), op, null, false, false, Perms.Scope(Perms.ForOp(op)));
            string siteKey = isFile ? fkey : host;
            string? siteHash = isFile ? fhash : null;
            string display = isFile ? fname : host;
            // Audit L3x: rate gate first — over-limit calls are denied with
            // no prompt. This also kills prompt-spam from ungranted pages
            // looping a gated call.
            if (!RateOk(siteKey, op, StrictOp(op))) return Task.FromResult(false);
            var perm = Perms.ForOp(op);
            if (perm == null)
            {
                // Unknown op: legacy bundle behavior (grant keyed by site).
                var g0 = LoadGrants();
                if (g0.TryGetValue(siteKey, out var b0) && b0 != null && b0.Always && HashOk(siteKey, siteHash, b0))
                    return Task.FromResult(true);
                bool persist0 = !(isFile && siteHash == null);
                return PromptAsync(display, op, persist0 ? g2 => { g2[siteKey] = new FileGrant { Always = true, H = siteHash }; } : null, persist0, !persist0, Perms.Scope(null));
            }
            var g = LoadGrants();
            var key = Perms.Key(siteKey, perm);
            if (g.TryGetValue(key, out var ex) && ex != null && ex.Always && HashOk(siteKey, siteHash, ex))
                return Task.FromResult(!ex.Off);
            // Legacy file-bundle migration: one grant covered both groups.
            if (Perms.IsFileGroup(perm) && g.TryGetValue(siteKey, out var b) && b != null && b.Always && HashOk(siteKey, siteHash, b))
            {
                g[key] = new FileGrant { Always = true, H = b.H };
                var sib = Perms.Key(siteKey, Perms.SiblingFile(perm));
                if (g.TryGetValue(sib, out var so) && so != null && so.Always) g.Remove(siteKey);
                SaveGrants(g);
                return Task.FromResult(true);
            }
            bool persist = !(isFile && siteHash == null);
            if (!persist) return PromptAsync(display, op, null, false, true, Perms.Scope(perm));
            return PromptAsync(display, op, g2 => { g2[key] = new FileGrant { Always = true, H = siteHash }; }, true, false, Perms.Scope(perm));
        }
        catch { return Task.FromResult(false); }
    }

    static bool HashOk(string siteKey, string? siteHash, FileGrant e)
    {
        try
        {
            if (!siteKey.StartsWith("file|", StringComparison.Ordinal)) return true;
            return siteHash != null && e.H != null && e.H.Equals(siteHash, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static void SaveGrants(Dictionary<string, FileGrant> g)
    {
        try { Preferences.Set(GrantsKey, System.Text.Json.JsonSerializer.Serialize(g, Json)); } catch { }
    }

    /// <summary>Audit L3x: bridge call-rate control. Two tiers per
    /// (site, bucket): strict (user-visible spawns + slow/expensive ops:
    /// max 8 calls per 60s AND min 3s between) and normal (reads and
    /// the rest: max 30 calls per 10s). Machine-speed loops die with a
    /// denied answer; human-driven use (taps, polling every few seconds)
    /// never notices. Site identity is native-bound (never page-supplied),
    /// so an attacker owns exactly one bucket set and cannot flood the
    /// table to reset it. Fail OPEN on internal error: the grant is the
    /// security boundary, this is mitigation — never break the app over
    /// a clock glitch. Never throws.</summary>
    sealed class RateEntry { public DateTime Last; public readonly List<DateTime> Hits = new(); }
    static readonly Dictionary<string, RateEntry> _rate = new(StringComparer.Ordinal);
    static readonly object _rateLock = new();

    public static bool RateOk(string siteKey, string bucket, bool strict)
    {
        try
        {
            var now = DateTime.UtcNow;
            var key = (siteKey ?? "") + "|" + (bucket ?? "");
            int windowSecs = strict ? 60 : 10;
            int max = strict ? 8 : 30;
            lock (_rateLock)
            {
                if (_rate.Count > 5000)
                {
                    var cut = now.AddSeconds(-60);
                    foreach (var k in _rate.Where(kv => kv.Value.Hits.All(h => h < cut)).Select(kv => kv.Key).Take(1000).ToList())
                        _rate.Remove(k);
                    if (_rate.Count > 5000) _rate.Clear();
                }
                if (!_rate.TryGetValue(key, out var e)) { e = new RateEntry { Last = DateTime.MinValue }; _rate[key] = e; }
                e.Hits.RemoveAll(h => (now - h).TotalSeconds > windowSecs);
                if (strict && (now - e.Last).TotalSeconds < 3) return false;
                if (e.Hits.Count >= max) return false;
                e.Hits.Add(now);
                e.Last = now;
                return true;
            }
        }
        catch { return true; }
    }

    /// <summary>Ops in the strict rate tier: user-visible spawns (toast/
    /// settings/sheet floods) and slow or expensive ops (radio held on,
    /// megabytes per call). Everything else rides the normal tier.</summary>
    static bool StrictOp(string op) => op is "send notifications"
        or "scan nearby devices" or "write files" or "create folders" or "delete files"
        or "fetch the web" or "read processes";

    static async Task<bool> PromptAsync(string who, string op, Action<Dictionary<string, FileGrant>>? remember, bool canPersist, bool degradeAlwaysToOnce, string? scope)
    {
        try
        {
            var page = Application.Current?.Windows.FirstOrDefault()?.Page;
            if (page == null) return false;
            if (string.IsNullOrEmpty(who)) who = "This page";
            if (string.IsNullOrEmpty(scope)) scope = "";
            var choice = await MainThread.InvokeOnMainThreadAsync(
                () => page.DisplayActionSheetAsync($"{who} wants to {op}{scope}.",
                    "Deny", null, "Always allow", "Just once"));
            if (choice == "Always allow" && canPersist && remember != null)
            {
                try
                {
                    var g = LoadGrants();
                    remember(g);
                    Preferences.Set(GrantsKey, System.Text.Json.JsonSerializer.Serialize(g, Json));
                }
                catch { }
                return true;
            }
            if (choice == "Always allow" && degradeAlwaysToOnce) return true;
            return choice == "Just once";
        }
        catch { return false; }
    }

    /// <summary>One picked launch target: opaque ID (exe path or
    /// "aumid:…" on Windows, package name on Android) + display name.
    /// Picked IDs (+names) are the only app facts a site ever learns.</summary>
    public sealed class AppRef
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
    }

    /// <summary>A site's picked launch set + the page-content hash it was
    /// picked from (file callers only). Replacing the page file
    /// invalidates the set, same rule as file grants.</summary>
    sealed class AppPickSet
    {
        public List<AppRef> Apps { get; set; } = new();
        public string? H { get; set; }
        /// Disabled app ids (settings toggles). Blocked-but-kept, like Off.
        public List<string> Off { get; set; } = new();
    }

    const string AppPicksKey = "hd.apppicks";
    const string HandlesKey = "hd.handles";
    const int MaxHandlesPerSite = 2000;

    /// <summary>Opaque file handle: the page knows id + name only.
    /// Rel is root-relative ('/' separators), never leaves the app.</summary>
    public sealed class FileHandle
    {
        public string Id { get; set; } = "";
        public string Rel { get; set; } = "";
        public string Name { get; set; } = "";
        public bool IsDir { get; set; }
    }

    /// <summary>A site's handle set, bound to page bytes for file callers
    /// (replaced homepage file invalidates handles, same rule as grants).</summary>
    sealed class HandleSet
    {
        public string? H { get; set; }
        public Dictionary<string, FileHandle> Items { get; set; } = new();
    }

    static Dictionary<string, HandleSet> LoadHandles()
    {
        try
        {
            var raw = Preferences.Get(HandlesKey, null);
            if (!string.IsNullOrEmpty(raw))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, HandleSet>>(raw, Json) ?? new();
        }
        catch { }
        return new();
    }

    static void SaveHandles(Dictionary<string, HandleSet> sets)
    {
        try { Preferences.Set(HandlesKey, System.Text.Json.JsonSerializer.Serialize(sets, Json)); } catch { }
    }

    /// <summary>Entry names the picker may mint (no separators, no
    /// dot-dot, bounded length). Never throws.</summary>
    public static string? CleanEntryName(string? name)
    {
        try
        {
            var n = (name ?? "").Trim().Trim('/', '\\');
            if (n.Length == 0 || n.Length > 128) return null;
            if (n == "." || n == "..") return null;
            foreach (var c in n)
                if (c == '/' || c == '\\' || c == ':' || c == '\0') return null;
            if (n.Contains("..")) return null;
            return n;
        }
        catch { return null; }
    }

    static string? CleanRel(string? rel)
    {
        try
        {
            var parts = (rel ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var clean = new System.Collections.Generic.List<string>();
            foreach (var p in parts)
            {
                var c = CleanEntryName(p);
                if (c == null) return null;
                clean.Add(c);
            }
            if (clean.Count > 32) return null;
            return string.Join("/", clean);
        }
        catch { return null; }
    }

    /// <summary>Mint opaque ids for root-relative entries (picker output).
    /// Merges into the site's set (bounded); file callers rebind the set
    /// to current page bytes. Never throws.</summary>
    public static List<FileHandle> MintHandles(string siteKey, string? siteHash, IEnumerable<(string rel, string name, bool isDir)> entries)
    {
        var out_ = new List<FileHandle>();
        try
        {
            if (string.IsNullOrEmpty(siteKey)) return out_;
            var sets = LoadHandles();
            if (!sets.TryGetValue(siteKey, out var set) || set == null) { set = new HandleSet(); sets[siteKey] = set; }
            if (siteKey.StartsWith("file|", StringComparison.Ordinal)) set.H = siteHash;
            string root;
            try { root = Path.GetFullPath(Root); } catch { return out_; }
            foreach (var e in entries)
            {
                try
                {
                    if (out_.Count + set.Items.Count >= MaxHandlesPerSite) break;
                    var rel = CleanRel(e.rel);
                    if (rel == null) continue;
                    string full;
                    try { full = Path.GetFullPath(Path.Combine(root, rel)); } catch { continue; }
                    if (!full.Equals(root, StringComparison.OrdinalIgnoreCase)
                        && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        && !full.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool isDir;
                    try { isDir = Directory.Exists(full); } catch { continue; }
                    if (!isDir) { try { if (!File.Exists(full)) continue; } catch { continue; } }
                    var h = new FileHandle
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Rel = rel,
                        Name = (e.name ?? "").Length > 0 ? (e.name ?? "") : (Path.GetFileName(full) ?? rel),
                        IsDir = isDir,
                    };
                    set.Items[h.Id] = h;
                    out_.Add(h);
                }
                catch { }
            }
            SaveHandles(sets);
        }
        catch { }
        return out_;
    }

    static bool HandlesOk(string siteKey, string? siteHash, HandleSet set)
    {
        try
        {
            if (!siteKey.StartsWith("file|", StringComparison.Ordinal)) return true;
            return siteHash != null && set.H != null && set.H.Equals(siteHash, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Resolve an id to an absolute path under Root. Fails when
    /// the id is unknown, the page bytes changed (file callers), or the
    /// resolved path escapes the root. Never throws.</summary>
    public static bool ResolveHandle(string siteKey, string? siteHash, string? id, out string full)
    {
        full = "";
        try
        {
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(id)) return false;
            var sets = LoadHandles();
            if (!sets.TryGetValue(siteKey, out var set) || set == null) return false;
            if (!HandlesOk(siteKey, siteHash, set)) return false;
            if (!set.Items.TryGetValue(id, out var h) || h == null) return false;
            string root;
            try { root = Path.GetFullPath(Root); } catch { return false; }
            try { full = Path.GetFullPath(Path.Combine(root, h.Rel.Replace('/', Path.DirectorySeparatorChar))); }
            catch { return false; }
            if (!full.Equals(root, StringComparison.OrdinalIgnoreCase)
                && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !full.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            { full = ""; return false; }
            return true;
        }
        catch { full = ""; return false; }
    }

    /// <summary>Drop a site's whole handle set (grant revoke hygiene).
    /// Never throws.</summary>
    public static void DropHandles(string siteKey)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey)) return;
            var sets = LoadHandles();
            if (sets.Remove(siteKey)) SaveHandles(sets);
        }
        catch { }
    }

    /// <summary>List a dir handle's children, minting ids as needed
    /// (empty id = the root itself, returned as a single entry like the
    /// old listDir("")). Never throws.</summary>
    public static List<object> ListHandleDir(string siteKey, string? siteHash, string? id)
    {
        var list = new List<object>();
        try
        {
            string root;
            try { root = Path.GetFullPath(Root); } catch { return list; }
            if (string.IsNullOrEmpty(id))
            {
                var minted = MintHandles(siteKey, siteHash, new[] { ("", "HomeDeck", true) });
                foreach (var h in minted) list.Add(new { id = h.Id, name = h.Name, size = -1L, isDir = true });
                return list;
            }
            if (!ResolveHandle(siteKey, siteHash, id, out var full) || !Directory.Exists(full)) return list;
            var fresh = new System.Collections.Generic.List<(string rel, string name, bool isDir)>();
            int n = 0;
            foreach (var e in Directory.EnumerateFileSystemEntries(full))
            {
                if (n++ >= 2000) break;
                try
                {
                    var rel = Path.GetRelativePath(root, e).Replace('\\', '/');
                    bool isDir = Directory.Exists(e);
                    long size = -1;
                    if (!isDir) { try { size = new FileInfo(e).Length; } catch { continue; } }
                    fresh.Add((rel, Path.GetFileName(e) ?? e, isDir));
                }
                catch { }
            }
            foreach (var h in MintHandles(siteKey, siteHash, fresh))
            {
                long size = -1;
                try
                {
                    if (!h.IsDir && ResolveHandle(siteKey, siteHash, h.Id, out var f)) size = new FileInfo(f).Length;
                }
                catch { }
                list.Add(new { id = h.Id, name = h.Name, size, isDir = h.IsDir });
            }
        }
        catch { }
        return list;
    }

    /// <summary>Stable site identity shared by every capability store:
    /// file:// callers key by their own page path ("file|…"), https by
    /// host ("" when unknown). contentHash binds file callers to exact
    /// page bytes (null when none). Never throws.</summary>
    public static string SiteKey(string? host, string? callerUrl, out string? contentHash, out string display)
    {
        try
        {
            if (TryFileCaller(callerUrl, out var key, out var hash, out var name))
            { contentHash = hash; display = name; return key; }
            var nh = NativeHttpHost(callerUrl);
            if (nh != null) { contentHash = null; display = nh; return nh; }
        }
        catch { }
        contentHash = null;
        host = (host ?? "").Trim().ToLowerInvariant();
        display = string.IsNullOrEmpty(host) ? BlankDisplay(callerUrl) : host;
        return host;
    }

    static Dictionary<string, AppPickSet> LoadAppPicks()
    {
        try
        {
            var raw = Preferences.Get(AppPicksKey, null);
            if (!string.IsNullOrEmpty(raw))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, AppPickSet>>(raw, Json) ?? new();
        }
        catch { }
        return new();
    }

    static void SaveAppPicks(Dictionary<string, AppPickSet> sets)
    {
        try { Preferences.Set(AppPicksKey, System.Text.Json.JsonSerializer.Serialize(sets, Json)); } catch { }
    }

    /// <summary>True when appId is in the site's picked set AND the set
    /// still binds (file callers: stored hash equals current page hash).
    /// Never throws; any doubt = false.</summary>
    public static bool IsAppPicked(string siteKey, string? siteHash, string appId)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(appId) || appId.Length > 500) return false;
            var sets = LoadAppPicks();
            if (!sets.TryGetValue(siteKey, out var s) || s == null) return false;
            if (siteKey.StartsWith("file|", StringComparison.Ordinal))
            {
                if (siteHash == null || s.H == null || !s.H.Equals(siteHash, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return s.Apps.Any(a => a != null && a.Id == appId) && (s.Off == null || !s.Off.Contains(appId));
        }
        catch { return false; }
    }

    /// <summary>Replace the site's picked set (confirm = user ticked;
    /// empty = user cleared it). Binds file callers to current bytes.
    /// Never throws.</summary>
    public static void SetAppPicks(string siteKey, List<AppRef> apps, string? siteHash)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey)) return;
            var sets = LoadAppPicks();
            var clean = new List<AppRef>();
            foreach (var a in apps.Take(100))
            {
                try
                {
                    var id = (a?.Id ?? "").Trim();
                    var nm = (a?.Name ?? "").Trim();
                    if (id.Length == 0 || id.Length > 500) continue;
                    if (clean.Any(x => x.Id == id)) continue;
                    if (nm.Length > 120) nm = nm.Substring(0, 120);
                    clean.Add(new AppRef { Id = id, Name = nm });
                }
                catch { }
            }
            List<string> keep = new();
            try
            {
                if (sets.TryGetValue(siteKey, out var prev) && prev?.Off != null)
                    keep = prev.Off.Where(o => !string.IsNullOrEmpty(o) && clean.Any(x => x.Id == o)).Distinct().ToList();
            }
            catch { }
            sets[siteKey] = new AppPickSet { Apps = clean, H = siteHash, Off = keep };
            SaveAppPicks(sets);
        }
        catch { }
    }

    /// <summary>Picked refs the site may currently use (for the sheet
    /// pre-tick and the picked-apps answer). Empty when unbound: blank
    /// callers, transient pages, replaced files. Never throws.</summary>
    public static List<AppRef> PickedAppRefs(string siteKey, string? siteHash)
    {
        try
        {
            var sets = LoadAppPicks();
            if (!sets.TryGetValue(siteKey, out var s) || s == null) return new();
            if (siteKey.StartsWith("file|", StringComparison.Ordinal))
            {
                if (siteHash == null || s.H == null || !s.H.Equals(siteHash, StringComparison.OrdinalIgnoreCase)) return new();
            }
            return s.Apps.Where(a => a != null && !string.IsNullOrEmpty(a.Id)).DistinctBy(a => a.Id).ToList();
        }
        catch { return new(); }
    }

    /// <summary>IDs the site may currently use (for pre-ticking the
    /// sheet). Empty when unbound. Never throws.</summary>
    public static List<string> PickedAppIds(string siteKey, string? siteHash)
    {
        try { return PickedAppRefs(siteKey, siteHash).Select(a => a.Id).ToList(); }
        catch { return new(); }
    }

    /// Permission ids (stable, stored after "||" in grant keys).
    public static class Perms
    {
        public const string FilesRead = "files-read";
        public const string FilesEdit = "files-edit";
        public const string Clipboard = "clipboard";
        public const string Notifications = "notifications";
        public const string Nearby = "nearby";
        public const string Device = "device";
        public const string Fetch = "fetch";
        public const string Secrets = "secrets";
        public const string Processes = "processes";
        public const string Media = "media";
        public static string? ForOp(string op) => op switch
        {
            "list files" or "read file info" or "read files" => FilesRead,
            "write files" or "create folders" or "delete files" => FilesEdit,
            "read the clipboard" or "write the clipboard" => Clipboard,
            "read notifications" or "send notifications" => Notifications,
            "scan nearby devices" => Nearby,
            "read device info" or "use vibration" or "read brightness" or "set brightness" => Device,
            "fetch the web" or "fetch media chunks" => Fetch,
            "read secrets" or "write secrets" => Secrets,
            "read processes" => Processes,
            "use camera" or "use microphone" => Media,
            _ => null,
        };
        public static string Key(string siteKey, string perm) => siteKey + "||" + perm;
        public static bool IsFileGroup(string perm) => perm == FilesRead || perm == FilesEdit;
        public static string SiblingFile(string perm) => perm == FilesRead ? FilesEdit : FilesRead;
        public static string Scope(string? perm) => perm switch
        {
            FilesRead or FilesEdit => " in your HomeDeck folder",
            Fetch => " via the app's network",
            _ => "",
        };
        public static readonly (string Id, string Title, string Sub)[] All = new[]
        {
            (FilesRead, "Read files & folders", "List, view info, read contents"),
            (FilesEdit, "Modify files & folders", "Write, create folders, delete"),
            (Clipboard, "Clipboard", "Read and write the clipboard"),
            (Notifications, "Notifications", "Read notifications, send notifications"),
            (Nearby, "Nearby devices", "Bluetooth and Wi-Fi scans"),
            (Device, "Device info", "Battery, network, device model"),
            (Fetch, "Web fetch", "CORS-free fetch via the app"),
            (Secrets, "Site secrets", "Per-site encrypted values"),
            (Processes, "Processes & resources", "Running processes, RAM, CPU"),
            (Media, "Camera & microphone", "Pass page media requests to the OS"),
        };
    }

    /// One site's standing for one permission (settings UI).
    public sealed class SitePerm
    {
        public string SiteKey = "";
        public string Display = "";
        public bool Allowed;
    }

    /// <summary>Optional homepage-slot title resolver (set by the UI layer,
    /// which owns profiles): sanitized profile id → "ogname · profile".</summary>
    public static Func<string, string?>? HomepageTitleFor;

    static string DisplayFor(string siteKey)
    {
        try
        {
            if (siteKey.StartsWith("file|", StringComparison.Ordinal))
                return FriendlyFileName(siteKey.Substring(5));
        }
        catch { }
        return string.IsNullOrEmpty(siteKey) ? "This page" : siteKey;
    }

    /// <summary>Friendly name for a local page file (audit Q1): homepage
    /// slots are named by profile id (a Guid), so resolve through
    /// HomepageTitleFor ("ogname · profile") instead of showing the raw
    /// slot id. Non-slot files fall back to the file name. Never throws.</summary>
    static string FriendlyFileName(string full)
    {
        try
        {
            if (string.Equals(Path.GetFileName(Path.GetDirectoryName(full)), "homepages", StringComparison.OrdinalIgnoreCase))
            {
                var t = HomepageTitleFor?.Invoke(Path.GetFileNameWithoutExtension(full));
                if (!string.IsNullOrEmpty(t)) return t;
            }
        }
        catch { }
        try
        {
            var n = Path.GetFileName(full);
            if (!string.IsNullOrEmpty(n)) return n;
        }
        catch { }
        return "This page";
    }

    /// All sites holding permId (exact entries + legacy file bundles).
    /// Never throws.
    public static List<SitePerm> PermSites(string permId)
    {
        var list = new List<SitePerm>();
        try
        {
            var g = LoadGrants();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string suf = "||" + permId;
            foreach (var kv in g)
            {
                try
                {
                    if (kv.Key.EndsWith(suf, StringComparison.Ordinal))
                    {
                        var skey = kv.Key.Substring(0, kv.Key.Length - suf.Length);
                        if (seen.Add(skey))
                            list.Add(new SitePerm { SiteKey = skey, Display = DisplayFor(skey), Allowed = kv.Value != null && kv.Value.Always && !kv.Value.Off });
                    }
                    else if (!kv.Key.Contains("||") && Perms.IsFileGroup(permId) && kv.Value != null && kv.Value.Always && seen.Add(kv.Key))
                    {
                        list.Add(new SitePerm { SiteKey = kv.Key, Display = DisplayFor(kv.Key), Allowed = true });
                    }
                }
                catch { }
            }
            list.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        return list;
    }

    public static int PermAllowedCount(string permId)
    {
        try { int n = 0; foreach (var x in PermSites(permId)) if (x.Allowed) n++; return n; }
        catch { return 0; }
    }

    /// Toggle off (blocked-but-kept). Migrates file bundles first so the
    /// sibling group keeps working. Never throws.
    public static void SetPermOff(string siteKey, string permId, bool off)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(permId)) return;
            var g = LoadGrants();
            var key = Perms.Key(siteKey, permId);
            if (!g.TryGetValue(key, out var en) || en == null)
            {
                en = new FileGrant { Always = true };
                if (Perms.IsFileGroup(permId) && g.TryGetValue(siteKey, out var b) && b != null && b.Always)
                {
                    en.H = b.H;
                    var sib = Perms.Key(siteKey, Perms.SiblingFile(permId));
                    if (!g.ContainsKey(sib)) g[sib] = new FileGrant { Always = true, H = b.H };
                    g.Remove(siteKey);
                }
                else if (!Perms.IsFileGroup(permId)) return;
                g[key] = en;
            }
            en.Off = off;
            SaveGrants(g);
        }
        catch { }
    }

    /// Revoke: delete the entry (next use re-prompts). For file groups a
    /// legacy bundle is pinned to the sibling so only this group drops.
    /// File groups also drop the site's opaque handles (cutover: handles
    /// are capabilities, useless and gone once the grant is). Never throws.
    public static void DeletePermEntry(string siteKey, string permId)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(permId)) return;
            var g = LoadGrants();
            g.Remove(Perms.Key(siteKey, permId));
            if (Perms.IsFileGroup(permId) && g.TryGetValue(siteKey, out var b) && b != null)
            {
                g[Perms.Key(siteKey, Perms.SiblingFile(permId))] = new FileGrant { Always = b.Always, H = b.H };
                g.Remove(siteKey);
            }
            SaveGrants(g);
            if (Perms.IsFileGroup(permId))
            {
                var sib = Perms.Key(siteKey, Perms.SiblingFile(permId));
                if (!g.TryGetValue(sib, out var se) || se == null || !se.Always || se.Off)
                    DropHandles(siteKey);
            }
        }
        catch { }
    }

    /// Disabled app ids for a site (settings toggles). Never throws.
    public static List<string> AppOffIds(string siteKey, string? siteHash)
    {
        try
        {
            var sets = LoadAppPicks();
            if (!sets.TryGetValue(siteKey, out var s) || s == null || s.Off == null) return new();
            if (siteKey.StartsWith("file|", StringComparison.Ordinal))
            {
                if (siteHash == null || s.H == null || !s.H.Equals(siteHash, StringComparison.OrdinalIgnoreCase)) return new();
            }
            return s.Off.Where(o => !string.IsNullOrEmpty(o)).Distinct().ToList();
        }
        catch { return new(); }
    }

    /// Toggle one picked app off/on (blocked-but-kept). No-op when the
    /// set is unbound. Never throws.
    public static void SetAppOff(string siteKey, string? siteHash, string appId, bool off, bool trusted = false)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(appId)) return;
            var sets = LoadAppPicks();
            if (!sets.TryGetValue(siteKey, out var s) || s == null) return;
            if (!trusted && siteKey.StartsWith("file|", StringComparison.Ordinal))
            {
                if (siteHash == null || s.H == null || !s.H.Equals(siteHash, StringComparison.OrdinalIgnoreCase)) return;
            }
            s.Off ??= new List<string>();
            if (off) { if (!s.Off.Contains(appId)) s.Off.Add(appId); }
            else s.Off.Remove(appId);
            SaveAppPicks(sets);
        }
        catch { }
    }

    /// One picked app across sites (settings Apps section).
    public sealed class AppSite
    {
        public string SiteKey = "";
        public string Display = "";
        public bool Enabled;
    }

    /// All distinct picked app ids with a display name (first seen).
    /// Never throws.
    public static List<AppRef> AllPickedApps()
    {
        var list = new List<AppRef>();
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in LoadAppPicks())
            {
                if (kv.Value?.Apps == null) continue;
                foreach (var a in kv.Value.Apps)
                {
                    if (a == null || string.IsNullOrEmpty(a.Id) || !seen.Add(a.Id)) continue;
                    list.Add(new AppRef { Id = a.Id, Name = string.IsNullOrEmpty(a.Name) ? a.Id : a.Name });
                }
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        return list;
    }

    /// Sites holding appId, with per-site enabled state. Never throws.
    public static List<AppSite> AppSites(string appId)
    {
        var list = new List<AppSite>();
        try
        {
            if (string.IsNullOrEmpty(appId)) return list;
            foreach (var kv in LoadAppPicks())
            {
                try
                {
                    if (kv.Value?.Apps == null || !kv.Value.Apps.Any(a => a != null && a.Id == appId)) continue;
                    bool en = kv.Value.Off == null || !kv.Value.Off.Contains(appId);
                    list.Add(new AppSite { SiteKey = kv.Key, Display = DisplayFor(kv.Key), Enabled = en });
                }
                catch { }
            }
            list.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        return list;
    }

    /// Remove one app from one site's set (settings unpick). Drops the
    /// site entry when the set empties. Never throws.
    public static void RemoveAppPick(string siteKey, string appId)
    {
        try
        {
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(appId)) return;
            var sets = LoadAppPicks();
            if (!sets.TryGetValue(siteKey, out var s) || s == null) return;
            s.Apps.RemoveAll(a => a == null || a.Id == appId);
            s.Off?.Remove(appId);
            if (s.Apps.Count == 0) sets.Remove(siteKey);
            SaveAppPicks(sets);
        }
        catch { }
    }

    /// <summary>App-owned homepage slot for a profile: one fixed file, so
    /// renames can't break it and orphans are impossible (import
    /// overwrites). Lives in the scoped root so pages can reach it through
    /// the bridge too (self-editing homepage).</summary>
    public static string HomepagePath(string? profileId)
    {
        try
        {
            var safe = new string(((profileId ?? "home").Where(char.IsLetterOrDigit)).ToArray());
            if (safe.Length == 0) safe = "home";
            return Path.Combine(Root, "homepages", safe + ".html");
        }
        catch { return Path.Combine(DefaultRoot(), "homepages", "home.html"); }
    }

}
