using System.Runtime.InteropServices;
using System.Text.Json;
using Kiosk.Core;

namespace Kiosk.Agent;

/// <summary>
/// "Windows ish stoli" rejimi: kiosk foydalanuvchisining ish stolida ruxsat etilgan dasturlar yorliqlarini saqlaydi.
/// Faqat o'zi yaratgan yorliqlarni o'zgartiradi va o'chiradi (ro'yxati desktop-links.json da); foydalanuvchining
/// o'z fayllari va boshqa yorliqlarga tegmaydi.
/// </summary>
internal static class DesktopLinks
{
    private static readonly object Gate = new();
    private static string StateFile => Path.Combine(AgentOptions.DataDir, "desktop-links.json");

    /// <summary>Yorliqlarni ro'yxatga moslaydi. apps bo'sh bo'lsa, o'zi yaratgan barcha yorliqlarni olib tashlaydi.</summary>
    public static void Sync(string desktopDir, IReadOnlyList<AllowedApp> apps, Action<string> log)
    {
        // Yorliq yaratish COM (WScript.Shell) orqali; u alohida STA oqimida ishlashi kerak.
        var thread = new Thread(() =>
        {
            lock (Gate)
            {
                try
                {
                    SyncCore(desktopDir, apps);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or JsonException or InvalidOperationException)
                {
                    log("Ish stoli yorliqlari yangilanmadi: " + ex.Message);
                }
            }
        }) { IsBackground = true, Name = "DesktopLinks" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void SyncCore(string desktopDir, IReadOnlyList<AllowedApp> apps)
    {
        var owned = Load();
        var wanted = new Dictionary<string, AllowedApp>(StringComparer.OrdinalIgnoreCase);
        if (desktopDir.Length > 0 && Directory.Exists(desktopDir))
        {
            foreach (var app in apps)
            {
                if (!File.Exists(app.Path)) continue;
                wanted[Path.Combine(desktopDir, SafeName(app.Name) + ".lnk")] = app;
            }
        }

        foreach (var old in owned.Where(path => !wanted.ContainsKey(path)).ToList())
        {
            if (File.Exists(old)) File.Delete(old);
            owned.Remove(old);
        }

        if (wanted.Count > 0)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell topilmadi");
            dynamic shell = Activator.CreateInstance(type) ?? throw new InvalidOperationException("WScript.Shell ochilmadi");
            try
            {
                foreach (var (linkPath, app) in wanted)
                {
                    // Shu nomdagi fayl bor-u, uni biz yaratmagan bo'lsak, tegmaymiz.
                    if (File.Exists(linkPath) && !owned.Contains(linkPath)) continue;
                    dynamic link = shell.CreateShortcut(linkPath);
                    link.TargetPath = app.Path;
                    link.Arguments = app.Args ?? "";
                    link.WorkingDirectory = Path.GetDirectoryName(app.Path) ?? "";
                    link.Description = app.Description ?? "";
                    link.Save();
                    Marshal.FinalReleaseComObject(link);
                    owned.Add(linkPath);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
        Save(owned);
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? "Dastur" : clean.Length > 80 ? clean[..80] : clean;
    }

    private static HashSet<string> Load()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(StateFile)) return set;
        foreach (var path in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StateFile)) ?? new List<string>()) set.Add(path);
        return set;
    }

    private static void Save(HashSet<string> owned)
    {
        Directory.CreateDirectory(AgentOptions.DataDir);
        File.WriteAllText(StateFile, JsonSerializer.Serialize(owned.ToList()));
    }
}
