using System.Text.Json;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;

namespace HomeDeck.Services;

/// <summary>
/// Platform-agnostic device answers, serialized for the JS bridge.
/// Every method is fail-safe: on any error it returns a JSON error object,
/// never throws across the native boundary.
/// </summary>
public static class DeviceBridge
{
    static string Ok(object? data = null)
        => JsonSerializer.Serialize(new { ok = true, data });
    static string Fail(string reason)
        => JsonSerializer.Serialize(new { ok = false, error = reason });

    public static string GetBattery()
    {
        try
        {
            var b = Battery.Default;
            return Ok(new
            {
                level = b.ChargeLevel,
                state = b.State.ToString(),
                source = b.PowerSource.ToString()
            });
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static string GetNetwork()
    {
        try
        {
            var c = Connectivity.Current;
            return Ok(new
            {
                access = c.NetworkAccess.ToString(),
                profiles = c.ConnectionProfiles.Select(p => p.ToString()).ToArray()
            });
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static string GetDevice()
    {
        try
        {
            var d = DeviceInfo.Current;
            return Ok(new
            {
                model = d.Model,
                manufacturer = d.Manufacturer,
                name = d.Name,
                platform = d.Platform.ToString(),
                version = d.VersionString,
                idiom = d.Idiom.ToString(),
                bridge = "hd/1"
            });
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static string Vibrate(int millis)
    {
        try
        {
            Vibration.Default.Vibrate(TimeSpan.FromMilliseconds(Math.Clamp(millis, 1, 5000)));
            return Ok();
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static async Task<string> ShareTextAsync(string? text, string? title)
    {
        try
        {
            await Share.Default.RequestAsync(new ShareTextRequest
            {
                Text = text ?? "",
                Title = title ?? "Share"
            });
            return Ok();
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static async Task<string> ClipboardWriteAsync(string? text)
    {
        try
        {
            await Clipboard.Default.SetTextAsync(text ?? "");
            return Ok();
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static async Task<string> ClipboardReadAsync()
    {
        try { return Ok(new { text = await Clipboard.Default.GetTextAsync() ?? "" }); }
        catch (Exception e) { return Fail(e.Message); }
    }

    // v1 stubs: part of the hd/1 surface, implemented in a later version.
    // Pages must feature-detect via the ok:false + "not-implemented" shape.
    public static string NotImplemented(string what) => Fail("not-implemented: " + what);

    // ---------------- CORS-free web fetch (batch 1+2) ----------------
    // The app fetches with HttpClient, so pages can read CORS-locked URLs
    // (and any URL) without the page itself ever touching the network.
    // Same 10 MB list cap as the ad-block lists. Never throws.

    static readonly HttpClient _fetchHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    const int FetchCap = 10 * 1024 * 1024;
    // GET-lane request cap (both fetch lanes): the "upload" of a GET-only
    // lane is the URL itself, so this bounds per-call exfiltration.
    const int MaxUrlLen = 4096;

    public static async Task<string> FetchUrlAsync(string? url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return Fail("bad-url");
            var us = url!.Trim();
            if (us.Length > MaxUrlLen) return Fail("url-too-long");
            if (!Uri.TryCreate(us, UriKind.Absolute, out var u)
                || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                return Fail("bad-url");
            using var resp = await _fetchHttp.GetAsync(u, HttpCompletionOption.ResponseHeadersRead);
            using var s = await resp.Content.ReadAsStreamAsync();
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            long total = 0;
            bool truncated = false;
            while ((n = await s.ReadAsync(buf)) > 0)
            {
                long room = FetchCap - total;
                if (room <= 0) { truncated = true; break; }
                ms.Write(buf, 0, (int)Math.Min(n, room));
                total += n;
                if (total > FetchCap) truncated = true;
            }
            var bytes = ms.ToArray();
            return Ok(new
            {
                status = (int)resp.StatusCode,
                contentType = resp.Content.Headers.ContentType?.ToString() ?? "",
                bytes = bytes.Length,
                truncated,
                base64 = Convert.ToBase64String(bytes),
            });
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    // Media chunk lane (HLS fix): ranged GET for segment/playlist bytes.
    // Same Fetch grant as fetchUrl but counted on the NORMAL call tier
    // (player cadence: a segment every few seconds + playlist refreshes),
    // with a small per-answer cap and an allowlisted header set. The page
    // declares the lane by calling fetchChunk; content is never sniffed.
    // Response: {status, contentType, bytes, base64, ranged, truncated}.
    // ranged = server honored Range (206). A 200 to a ranged request is
    // truncated to length bytes from 0 and flagged ranged:false — callers
    // needing [offset, offset+length) must treat that as unusable.
    static readonly string[] ChunkHeaders =
        { "Authorization", "Referer", "Origin", "Accept", "Accept-Language", "User-Agent" };

    public static async Task<string> FetchChunkAsync(string? url, string? offsetStr, string? lengthStr, string? headersJson)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return Fail("bad-url");
            var us = url!.Trim();
            if (us.Length > MaxUrlLen) return Fail("url-too-long");
            if (!Uri.TryCreate(us, UriKind.Absolute, out var u)
                || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                return Fail("bad-url");
            if (!long.TryParse((offsetStr ?? "0").Trim(), out var offset) || offset < 0) offset = 0;
            if (!long.TryParse((lengthStr ?? "").Trim(), out var length) || length <= 0) return Fail("bad-length");
            if (length > FetchCap) return Fail("too-big");
            if (headersJson != null && headersJson.Length > MaxUrlLen) return Fail("bad-headers");
            using var req = new HttpRequestMessage(HttpMethod.Get, u);
            try { req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1); }
            catch { return Fail("bad-range"); }
            try { req.Headers.UserAgent.ParseAdd("HomeDeck/1"); } catch { }
            ApplyChunkHeaders(req, headersJson);
            using var resp = await _fetchHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            bool ranged = (int)resp.StatusCode == 206;
            using var s = await resp.Content.ReadAsStreamAsync();
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            long total = 0;
            bool truncated = false;
            while ((n = await s.ReadAsync(buf)) > 0)
            {
                long room = length - total;
                if (room <= 0) { truncated = true; break; }
                ms.Write(buf, 0, (int)Math.Min(n, room));
                total += n;
            }
            var bytes = ms.ToArray();
            return Ok(new
            {
                status = (int)resp.StatusCode,
                contentType = resp.Content.Headers.ContentType?.ToString() ?? "",
                bytes = bytes.Length,
                base64 = Convert.ToBase64String(bytes),
                ranged,
                truncated,
            });
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    /// <summary>Allowlisted request headers for the chunk lane. Everything
    /// else (Host, Content-Length, Connection, cookies, …) is dropped, and
    /// Range stays lane-managed — the page passes offset/length, never a
    /// raw Range header. Never throws.</summary>
    static void ApplyChunkHeaders(HttpRequestMessage req, string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                try
                {
                    var name = (p.Name ?? "").Trim();
                    bool ok = false;
                    foreach (var a in ChunkHeaders)
                        if (a.Equals(name, StringComparison.OrdinalIgnoreCase)) { ok = true; break; }
                    if (!ok) continue;
                    if (p.Value.ValueKind != JsonValueKind.String) continue;
                    var val = (p.Value.GetString() ?? "").Trim();
                    if (val.Length == 0 || val.Length > 2048) continue;
                    if (name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    {
                        try { req.Headers.UserAgent.Clear(); req.Headers.UserAgent.ParseAdd(val); } catch { }
                    }
                    else if (name.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                    {
                        try { req.Headers.Referrer = new Uri(val, UriKind.Absolute); } catch { }
                    }
                    else req.Headers.TryAddWithoutValidation(name, val);
                }
                catch { }
            }
        }
        catch { }
    }

    // ---------------- Storage / memory / CPU (batch 1+2) ----------------
    // App-drive space (.NET only, every platform). RAM/CPU/processes are
    // Win32 on Windows (unpackaged-exe safe); Android exposes memory via
    // ActivityManager and leaves CPU/processes not-implemented. Never throws.

    public static string GetStorage()
    {
        try
        {
            var appDir = FileSystem.AppDataDirectory;
            string root = "";
            long total = -1, free = -1;
            try
            {
                root = Path.GetPathRoot(appDir) ?? "";
                if (!string.IsNullOrEmpty(root))
                {
                    var d = new DriveInfo(root);
                    total = d.TotalSize;
                    free = d.AvailableFreeSpace;
                }
            }
            catch { }
#if ANDROID
            try
            {
                var f = new Java.IO.File(appDir);
                total = f.TotalSpace;
                free = f.FreeSpace;
                root = appDir;
            }
            catch { }
#endif
            return Ok(new { root, total, free, appData = appDir });
        }
        catch (Exception e) { return Fail(e.Message); }
    }

#if WINDOWS
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileTimeNative { public uint dwLowDateTime; public uint dwHighDateTime; }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx b);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FileTimeNative idle, out FileTimeNative kernel, out FileTimeNative user);

    static ulong ToUlong(FileTimeNative f) => ((ulong)f.dwHighDateTime << 32) | f.dwLowDateTime;
#endif

    public static string GetMemory()
    {
        try
        {
#if WINDOWS
            try
            {
                var st = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (GlobalMemoryStatusEx(ref st))
                    return Ok(new
                    {
                        total = (long)st.ullTotalPhys,
                        avail = (long)st.ullAvailPhys,
                        loadPct = (int)st.dwMemoryLoad,
                    });
            }
            catch { }
#elif ANDROID
            try
            {
                var ctx = Android.App.Application.Context;
                var am = ctx?.GetSystemService(Android.Content.Context.ActivityService) as Android.App.ActivityManager;
                if (am != null)
                {
                    var mi = new Android.App.ActivityManager.MemoryInfo();
                    am.GetMemoryInfo(mi);
                    return Ok(new
                    {
                        total = mi.TotalMem,
                        avail = mi.AvailMem,
                        loadPct = mi.TotalMem > 0 ? (int)((mi.TotalMem - mi.AvailMem) * 100 / (long)mi.TotalMem) : -1,
                    });
                }
            }
            catch { }
#endif
            return Fail("not-implemented: memory");
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static async Task<string> GetCpuAsync()
    {
        try
        {
#if WINDOWS
            try
            {
                GetSystemTimes(out var i0, out var k0, out var u0);
                await Task.Delay(400);
                GetSystemTimes(out var i1, out var k1, out var u1);
                ulong idle = ToUlong(i1) - ToUlong(i0);
                ulong kern = ToUlong(k1) - ToUlong(k0);
                ulong user = ToUlong(u1) - ToUlong(u0);
                ulong busy = (kern + user) > idle ? (kern + user - idle) : 0;
                ulong all = kern + user;
                int pct = all == 0 ? 0 : (int)Math.Min(100, busy * 100 / all);
                return Ok(new { loadPct = pct });
            }
            catch (Exception e) { return Fail(e.Message); }
#else
            await Task.CompletedTask;
            return Fail("not-implemented: cpu");
#endif
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static string ListProcesses(int limit = 25)
    {
        try
        {
#if WINDOWS
            try
            {
                var rows = new List<(int pid, string name, long ram)>();
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        rows.Add((p.Id, p.ProcessName, p.WorkingSet64));
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
                var top = rows.OrderByDescending(r => r.ram).Take(Math.Clamp(limit, 1, 50))
                    .Select(r => new { pid = r.pid, name = r.name, ram = r.ram }).ToArray();
                return Ok(top);
            }
            catch (Exception e) { return Fail(e.Message); }
#else
            return Fail("not-implemented: processes");
#endif
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    // ---------------- Per-site secrets (batch 1+2) ----------------
    // Opaque per-site vault: the site knows names only. Windows encrypts
    // with DPAPI (CurrentUser, unpackaged-exe safe) into the app-data
    // secrets dir; other platforms use SecureStorage namespaced per site.
    // Values capped at 64 KB. Never throws.

    const int SecretCap = 64 * 1024;

    static string SecretsDir(string siteKey)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var h = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(siteKey ?? "")));
        return Path.Combine(FileSystem.AppDataDirectory, "secrets", h);
    }

    static string? CleanSecretName(string? name)
    {
        try
        {
            var n = (name ?? "").Trim();
            if (n.Length == 0 || n.Length > 64) return null;
            foreach (var c in n)
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) return null;
            return n;
        }
        catch { return null; }
    }

#if WINDOWS
    [StructLayout(LayoutKind.Sequential)]
    struct DataBlob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDesc, ref DataBlob pEntropy,
        IntPtr pReserved, IntPtr pPrompt, uint dwFlags, out DataBlob pDataOut);
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref DataBlob pDataIn, StringBuilder? ppszDesc, ref DataBlob pEntropy,
        IntPtr pReserved, IntPtr pPrompt, uint dwFlags, out DataBlob pDataOut);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

    static byte[] ProtectBytes(byte[] plain)
    {
        var pin = new DataBlob { cbData = plain.Length, pbData = Marshal.AllocHGlobal(plain.Length) };
        Marshal.Copy(plain, 0, pin.pbData, plain.Length);
        var ent = new DataBlob();
        try
        {
            if (!CryptProtectData(ref pin, null, ref ent, IntPtr.Zero, IntPtr.Zero, 0, out var pout) || pout.pbData == IntPtr.Zero || pout.cbData <= 0)
                throw new InvalidOperationException("protect failed");
            var enc = new byte[pout.cbData];
            Marshal.Copy(pout.pbData, enc, 0, pout.cbData);
            try { LocalFree(pout.pbData); } catch { }
            return enc;
        }
        finally { try { Marshal.FreeHGlobal(pin.pbData); } catch { } }
    }

    static byte[]? UnprotectBytes(byte[] enc)
    {
        var pin = new DataBlob { cbData = enc.Length, pbData = Marshal.AllocHGlobal(enc.Length) };
        Marshal.Copy(enc, 0, pin.pbData, enc.Length);
        var ent = new DataBlob();
        try
        {
            if (!CryptUnprotectData(ref pin, null, ref ent, IntPtr.Zero, IntPtr.Zero, 0, out var pout) || pout.pbData == IntPtr.Zero || pout.cbData <= 0)
                return null;
            var plain = new byte[pout.cbData];
            Marshal.Copy(pout.pbData, plain, 0, pout.cbData);
            try { LocalFree(pout.pbData); } catch { }
            return plain;
        }
        catch { return null; }
        finally { try { Marshal.FreeHGlobal(pin.pbData); } catch { } }
    }
#endif

    public static async Task<string> SecureSetAsync(string siteKey, string? name, string? value)
    {
        try
        {
            var n = CleanSecretName(name);
            if (string.IsNullOrEmpty(siteKey) || n == null) return Fail("bad-name");
            var bytes = Encoding.UTF8.GetBytes(value ?? "");
            if (bytes.Length > SecretCap) return Fail("too-big");
#if WINDOWS
            var dir = SecretsDir(siteKey);
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, n + ".bin"), ProtectBytes(bytes));
            return Ok();
#else
            await SecureStorage.Default.SetAsync("hdsec." + n, Convert.ToBase64String(bytes) + "\n" + siteKey);
            return Ok();
#endif
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static async Task<string> SecureGetAsync(string siteKey, string? name)
    {
        try
        {
            var n = CleanSecretName(name);
            if (string.IsNullOrEmpty(siteKey) || n == null) return Fail("bad-name");
#if WINDOWS
            var f = Path.Combine(SecretsDir(siteKey), n + ".bin");
            if (!File.Exists(f)) return Fail("not-found");
            var plain = UnprotectBytes(await File.ReadAllBytesAsync(f));
            if (plain == null) return Fail("denied");
            return Ok(new { value = Encoding.UTF8.GetString(plain) });
#else
            var raw = await SecureStorage.Default.GetAsync("hdsec." + n);
            if (raw == null) return Fail("not-found");
            var cut = raw.IndexOf('\n');
            if (cut < 0 || !raw.Substring(cut + 1).Equals(siteKey, StringComparison.Ordinal)) return Fail("denied");
            var bytes = Convert.FromBase64String(raw.Substring(0, cut));
            return Ok(new { value = Encoding.UTF8.GetString(bytes) });
#endif
        }
        catch (Exception e) { return Fail(e.Message); }
    }

    public static async Task<string> SecureDeleteAsync(string siteKey, string? name)
    {
        try
        {
            var n = CleanSecretName(name);
            if (string.IsNullOrEmpty(siteKey) || n == null) return Fail("bad-name");
#if WINDOWS
            var f = Path.Combine(SecretsDir(siteKey), n + ".bin");
            if (File.Exists(f)) File.Delete(f);
            return Ok();
#else
            SecureStorage.Default.Remove("hdsec." + n);
            await Task.CompletedTask;
            return Ok();
#endif
        }
        catch (Exception e) { return Fail(e.Message); }
    }
}
