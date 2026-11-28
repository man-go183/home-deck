namespace HomeDeck.Services;

/// <summary>
/// Launch-at-login switch. Windows unpackaged exe: HKCU Run value (no
/// package identity needed). Other platforms: no-op false for now.
/// Never throws.
/// </summary>
public static class AutoStart
{
    const string ValueName = "HomeDeck";

    public static bool Get()
    {
        try
        {
#if WINDOWS
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", false);
            var v = k?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(v)) return false;
            try
            {
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
                return v.IndexOf(Path.GetFileName(exe) ?? "HomeDeck", StringComparison.OrdinalIgnoreCase) >= 0
                    || v.IndexOf("HomeDeck", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return true; }
#else
            return false;
#endif
        }
        catch { return false; }
    }

    public static bool Set(bool on)
    {
        try
        {
#if WINDOWS
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true)
                ?? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run");
            if (k == null) return false;
            if (on)
            {
                string exe;
                try { exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? ""; }
                catch { return false; }
                if (string.IsNullOrWhiteSpace(exe)) return false;
                k.SetValue(ValueName, "\"" + exe + "\"");
            }
            else
            {
                try { k.DeleteValue(ValueName, false); } catch { }
            }
            return Get();
#else
            return false;
#endif
        }
        catch { return false; }
    }
}
