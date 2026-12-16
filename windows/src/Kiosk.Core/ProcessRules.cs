namespace Kiosk.Core;

/// <summary>
/// Kiosk sessiyasida qaysi .exe ishlashiga ruxsat borligini hal qiladi.
/// Faqat satrlar bilan ishlaydi (fayl tizimiga murojaat yo'q), shuning uchun istalgan OT da sinaladi.
/// </summary>
public sealed class ProcessRules
{
    /// <summary>Foydalanuvchi sessiyasi ishlashi uchun kerak bo'lgan Windows jarayonlari (faqat Windows papkasi ichida).</summary>
    private static readonly HashSet<string> SystemAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "csrss.exe", "winlogon.exe", "dwm.exe", "fontdrvhost.exe", "LogonUI.exe", "userinit.exe",
        "sihost.exe", "taskhostw.exe", "ctfmon.exe", "RuntimeBroker.exe", "dllhost.exe", "conhost.exe",
        "svchost.exe", "smartscreen.exe", "SecurityHealthSystray.exe", "audiodg.exe", "WUDFHost.exe",
        "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",
        "SearchApp.exe", "LockApp.exe", "ApplicationFrameHost.exe", "backgroundTaskHost.exe",
        "SystemSettingsBroker.exe", "UserOOBEBroker.exe", "CredentialUIBroker.exe", "consent.exe",
        "WerFault.exe", "WmiPrvSE.exe", "wlrmdr.exe", "splwow64.exe", "osk.exe", "TabTip.exe", "AtBroker.exe",
        "shutdown.exe",
    };

    /// <summary>"Windows ish stoli" rejimida qo'shimcha kerak bo'ladigan qobiq jarayonlari (faqat Windows papkasi ichida).</summary>
    private static readonly HashSet<string> DesktopAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ShellHost.exe", "PickerHost.exe", "OpenWith.exe", "DataExchangeHost.exe", "prevhost.exe",
        "SearchProtocolHost.exe", "SearchFilterHost.exe", "MiniSearchHost.exe", "CompPkgSrv.exe",
    };

    private readonly bool _desktop;
    private readonly string _installDir;
    private readonly string _windowsDir;
    private readonly List<(AllowedApp App, string Path, string? Subtree)> _apps = new();
    private readonly List<string> _extra = new();

    public ProcessRules(Policy policy, string installDir, string windowsDir)
    {
        _installDir = Normalize(installDir);
        _windowsDir = Normalize(windowsDir);
        _desktop = policy.ShellMode == "desktop";
        foreach (var app in policy.AllowedApps)
        {
            var path = Normalize(app.Path);
            if (path.Length == 0) continue;
            var dir = DirectoryOf(path);
            _apps.Add((app, path, IsSafeSubtree(dir) ? dir : null));
        }
        foreach (var extra in policy.ExtraAllowedPaths)
        {
            var path = Normalize(extra);
            if (path.Length > 3) _extra.Add(path);
        }
    }

    public bool IsAllowed(string exePath)
    {
        var path = Normalize(exePath);
        if (path.Length == 0) return true; // Yo'lini o'qib bo'lmagan (himoyalangan) jarayonga tegmaymiz.
        if (IsUnder(path, _installDir)) return true;
        if (FindApp(path) is not null) return true;
        foreach (var extra in _extra)
        {
            if (path.Equals(extra, StringComparison.OrdinalIgnoreCase) || IsUnder(path, extra)) return true;
        }
        var name = FileNameOf(path);
        if (IsUnder(path, _windowsDir) && (SystemAllowed.Contains(name) || (_desktop && DesktopAllowed.Contains(name)))) return true;
        // Ko'p dasturlar ichki brauzer sifatida WebView2 ishlatadi.
        if (name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)
            && path.Contains(@"\Microsoft\EdgeWebView\Application\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Shu .exe qaysi ruxsat etilgan dasturga tegishli (o'zi yoki uning papkasidagi yordamchi jarayon).</summary>
    public AllowedApp? FindApp(string exePath)
    {
        var path = Normalize(exePath);
        foreach (var (app, appPath, _) in _apps)
        {
            if (path.Equals(appPath, StringComparison.OrdinalIgnoreCase)) return app;
        }
        foreach (var (app, _, subtree) in _apps)
        {
            if (subtree is not null && IsUnder(path, subtree)) return app;
        }
        return null;
    }

    /// <summary>
    /// Dastur papkasidagi yordamchi .exe larga ham ruxsat beriladi, lekin faqat papka "tor" bo'lsa:
    /// Windows papkasi, disk ildizi, Program Files ildizi yoki foydalanuvchi profili butunlay ochilib ketmasligi kerak.
    /// </summary>
    private bool IsSafeSubtree(string dir)
    {
        if (dir.Length == 0) return false;
        if (dir.Equals(_windowsDir, StringComparison.OrdinalIgnoreCase) || IsUnder(dir, _windowsDir)) return false;
        var segments = dir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        // segments[0] = "C:"; kamida C:\A\B bo'lishi kerak.
        if (segments.Length < 3) return false;
        if (segments[1].Equals("Users", StringComparison.OrdinalIgnoreCase) && segments.Length < 6) return false;
        return true;
    }

    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var p = path.Trim().Trim('"').Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\')) p = p[..^1];
        return p;
    }

    private static bool IsUnder(string path, string dir) =>
        dir.Length > 0 && path.Length > dir.Length
        && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
        && (dir.EndsWith('\\') || path[dir.Length] == '\\');

    private static string DirectoryOf(string path)
    {
        var i = path.LastIndexOf('\\');
        return i <= 0 ? "" : path[..i];
    }

    private static string FileNameOf(string path)
    {
        var i = path.LastIndexOf('\\');
        return i < 0 ? path : path[(i + 1)..];
    }
}
