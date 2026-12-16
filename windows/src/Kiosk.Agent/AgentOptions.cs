using System.Reflection;
using System.Text.Json;
using Kiosk.Core;

namespace Kiosk.Agent;

/// <summary>%ProgramData%\TimKiosk\agent.json dan o'qiladigan sozlamalar (install.ps1 yozadi).</summary>
public sealed class AgentOptions
{
    /// <summary>Masalan https://kiosk.example.uz</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>Cheklovlar faqat shu Windows foydalanuvchisi sessiyasiga qo'llanadi. Boshqa hisoblar (administrator) erkin.</summary>
    public string KioskUser { get; set; } = "kiosk";

    /// <summary>Yangilanish paketlari imzosini tekshirish uchun ochiq kalit (PEM).</summary>
    public string UpdatePublicKeyPem { get; set; } = "";

    /// <summary>Faqat sinov uchun: imzosiz paketlarni ham o'rnatish. Ishlab chiqarishda false.</summary>
    public bool AllowUnsignedUpdates { get; set; }

    /// <summary>Ixtiyoriy: server sertifikatining SHA-256 barmoq izi (o'zi imzolangan sertifikat uchun).</summary>
    public string ServerCertificateSha256 { get; set; } = "";

    /// <summary>PIN bilan ochilgan xizmat rejimi shuncha daqiqadan keyin o'zi yopiladi.</summary>
    public int MaintenanceMinutes { get; set; } = 30;

    public string ServiceName { get; set; } = "TimKioskAgent";

    // ---- Hisoblanadigan yo'llar ----
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TimKiosk");

    /// <summary>Agent &lt;InstallDir&gt;\Agent\ ichida turadi.</summary>
    public static string InstallDir { get; } =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..")).TrimEnd('\\');

    public static string ShellExe => Path.Combine(InstallDir, "Shell", "Kiosk.Shell.exe");
    public static string ConfigFile => Path.Combine(DataDir, "agent.json");
    public static string TokenFile => Path.Combine(DataDir, "device.token");
    public static string EnrollKeyFile => Path.Combine(DataDir, "enroll.key");
    public static string PolicyFile => Path.Combine(DataDir, "policy.json");
    public static string UpdatesDir => Path.Combine(DataDir, "updates");
    public static string LogsDir => Path.Combine(DataDir, "logs");

    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? "0.0.0").Split('+')[0];

    public static AgentOptions Load()
    {
        try
        {
            if (File.Exists(ConfigFile))
            {
                return JsonSerializer.Deserialize<AgentOptions>(File.ReadAllText(ConfigFile), Json.Options) ?? new AgentOptions();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"agent.json o'qilmadi: {ex.Message}");
        }
        return new AgentOptions();
    }
}
