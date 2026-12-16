using Kiosk.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Kiosk.Agent;

/// <summary>
/// Kompyuterdagi dasturlar: siyosatdagi nomlarni (excel.exe) haqiqiy yo'lga aylantiradi va
/// o'rnatilgan dasturlar ro'yxatini tuzadi (administrator shu ro'yxatdan ruxsat beradi).
/// </summary>
public sealed class AppCatalog : BackgroundService
{
    private static readonly string[] WellKnown = { "excel.exe", "winword.exe", "powerpnt.exe", "chrome.exe", "msedge.exe", "firefox.exe", "telegram.exe" };
    private const string AppPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";

    private readonly AgentOptions _options;
    private readonly AgentState _state;
    private readonly ILogger<AppCatalog> _log;

    public AppCatalog(AgentOptions options, AgentState state, ILogger<AppCatalog> log)
    {
        _options = options;
        _state = state;
        _log = log;
    }

    /// <summary>Shu kompyuter uchun yo'l qidiruvchi. Har chaqiruvda yangidan tuziladi: kiosk profili keyinroq paydo bo'lishi mumkin.</summary>
    public static AppResolver CreateResolver(AgentOptions options)
    {
        var sid = Hardening.ResolveSid(options.KioskUser, "");
        return new AppResolver(
            File.Exists,
            name => LookupAppPath(name, sid),
            new[]
            {
                Environment.GetEnvironmentVariable("ProgramW6432") ?? "",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            },
            ProfileDir(sid));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var round = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Dastur keyinroq o'rnatilgan bo'lishi mumkin: siyosatdagi nomlar qayta qidiriladi.
                _state.RefreshApps();
                if (round % 5 == 0) _state.SetInstalledApps(Scan());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _log.LogWarning("Dasturlar ro'yxatini tuzib bo'lmadi: {Message}", ex.Message);
            }
            round++;
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>"Pusk" menyusi va ish stolidagi yorliqlar bo'yicha o'rnatilgan dasturlar.</summary>
    private List<InstalledApp> Scan()
    {
        var sid = Hardening.ResolveSid(_options.KioskUser, "");
        var profile = ProfileDir(sid);
        var folders = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        };
        if (profile.Length > 0)
        {
            folders.Add(Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"));
            folders.Add(Path.Combine(profile, "Desktop"));
        }

        var found = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in folders.Where(Directory.Exists))
        {
            foreach (var link in Directory.EnumerateFiles(folder, "*.lnk", options))
            {
                try
                {
                    var info = new FileInfo(link);
                    if (info.Length is 0 or > 1024 * 1024) continue;
                    var target = LnkReader.ReadTarget(File.ReadAllBytes(link));
                    if (target is null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = Path.GetFileNameWithoutExtension(link);
                    if (IsNoise(name, target) || found.ContainsKey(target) || !File.Exists(target)) continue;
                    found[target] = new InstalledApp { Name = Clip(name, 120), Path = target };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Bitta o'qilmagan yorliq ro'yxatni to'xtatmaydi.
                }
            }
        }

        // Yorlig'i yo'q, lekin ma'lum dasturlar (masalan, faqat kiosk profilida turgan Telegram).
        var resolver = CreateResolver(_options);
        foreach (var exe in WellKnown)
        {
            var path = resolver.Resolve(exe);
            if (path is not null && !found.ContainsKey(path)) found[path] = new InstalledApp { Name = Path.GetFileNameWithoutExtension(path), Path = path };
        }
        return found.Values.Where(a => a.Path.Length <= 400).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(400).ToList();
    }

    private static bool IsNoise(string name, string target)
    {
        var exe = Path.GetFileName(target);
        return name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
               || name.Contains("удал", StringComparison.OrdinalIgnoreCase)
               || exe.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
               || exe.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
               || target.StartsWith(AgentOptions.InstallDir, StringComparison.OrdinalIgnoreCase);
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static string? LookupAppPath(string exeName, string? sid)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            var value = ReadDefault(RegistryHive.LocalMachine, view, AppPathsKey + exeName);
            if (value is not null) return value;
        }
        // Foydalanuvchi uchun o'rnatilgan dasturlar (profil yuklangan, ya'ni foydalanuvchi kirgan bo'lsa ko'rinadi).
        return sid is null ? null : ReadDefault(RegistryHive.Users, RegistryView.Default, sid + @"\" + AppPathsKey + exeName);
    }

    private static string? ReadDefault(RegistryHive hive, RegistryView view, string subKey)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(subKey);
            var value = key?.GetValue(null) as string;
            return string.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Kiosk foydalanuvchisining profil papkasi. U hali bir marta ham kirmagan bo'lsa, bo'sh satr.</summary>
    public static string KioskProfileDir(AgentOptions options) => ProfileDir(Hardening.ResolveSid(options.KioskUser, ""));

    private static string ProfileDir(string? sid)
    {
        if (sid is null) return "";
        var value = ReadValue(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid, "ProfileImagePath");
        return value is not null && Directory.Exists(value) ? value : "";
    }

    private static string? ReadValue(string subKey, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(subKey);
            var value = key?.GetValue(name) as string;
            return string.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
