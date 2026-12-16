using System.Text.Json;

namespace Kiosk.Core;

/// <summary>Server, agent va kiosk oynasi o'rtasidagi JSON: camelCase, noma'lum maydonlar e'tiborsiz.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>server/src/protocol.ts dagi AllowedApp bilan bir xil.</summary>
public sealed class AllowedApp
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Path { get; set; } = "";
    public string Args { get; set; } = "";
    public string Icon { get; set; } = "app";
}

/// <summary>server/src/protocol.ts dagi Policy bilan bir xil. Standart qiymatlar eng qattiq holat.</summary>
public sealed class Policy
{
    public string CompanyName { get; set; } = "Kiosk";
    /// <summary>Kompaniya logosi: data URL (data:image/png;base64,...) yoki null.</summary>
    public string? Logo { get; set; }
    /// <summary>Xodim kiosk oynasiga o'z fon rasmini qo'ya oladi.</summary>
    public bool AllowWallpaper { get; set; } = true;
    /// <summary>kiosk: Explorer o'rnida bizning oyna; desktop: odatdagi Windows ish stoli, ruxsat etilgan dasturlar yorliqlari bilan.</summary>
    public string ShellMode { get; set; } = "kiosk";
    public List<AllowedApp> AllowedApps { get; set; } = new();
    /// <summary>block: o'chirish taqiqlanadi; recycle: o'chirilgan fayl yashirin omborda qoladi; off: cheklov yo'q.</summary>
    public string DeleteMode { get; set; } = "block";
    public List<string> ProtectedPaths { get; set; } = new();
    public int RecycleDays { get; set; } = 30;
    public double RecycleMaxGb { get; set; } = 10;
    public bool EnforceProcessWhitelist { get; set; } = true;
    public List<string> ExtraAllowedPaths { get; set; } = new();
    public bool Hardening { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    /// <summary>off | view | control</summary>
    public string RemoteAccess { get; set; } = "control";
    public string? ExitPinHash { get; set; }
}

/// <summary>Serverga yuboriladigan korzinka hisobotidagi bitta fayl.</summary>
public sealed class RecycleReportEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Dir { get; set; } = "";
    public long Size { get; set; }
    public string DeletedAt { get; set; } = "";
    /// <summary>deleted | replaced</summary>
    public string Kind { get; set; } = "deleted";
}

public sealed class RecycleReport
{
    public int TotalCount { get; set; }
    public long TotalBytes { get; set; }
    public List<RecycleReportEntry> Entries { get; set; } = new();
}

/// <summary>Kiosk oynasiga beriladigan dastur. ExePath faqat belgisini (ikonkasini) ko'rsatish uchun: ishga tushirishni baribir agent bajaradi.</summary>
public sealed class ShellApp
{
    public string Id { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "app";
}

/// <summary>Agent kiosk oynasiga yuboradigan to'liq holat.</summary>
public sealed class ShellState
{
    public string DeviceName { get; set; } = "";
    public string CompanyName { get; set; } = "Kiosk";
    /// <summary>Logoning qisqa xeshi (bo'sh: logo yo'q). Logo katta, shuning uchun o'zi faqat o'zgarganda yuboriladi.</summary>
    public string LogoHash { get; set; } = "";
    /// <summary>Logo data URL; null bo'lsa, oyna avvalgi (LogoHash mos) rasmni saqlab qoladi.</summary>
    public string? Logo { get; set; }
    public bool AllowWallpaper { get; set; } = true;
    /// <summary>kiosk | desktop</summary>
    public string ShellMode { get; set; } = "kiosk";
    public string Version { get; set; } = "";
    public bool Connected { get; set; }
    public bool Enrolled { get; set; }
    public List<ShellApp> Apps { get; set; } = new();
    /// <summary>Himoyalangan papka bo'lsa: "block" yoki "recycle"; aks holda bo'sh.</summary>
    public string DeleteMode { get; set; } = "";
    public int RecycleDays { get; set; } = 30;
    public bool AutoUpdate { get; set; }
    public bool HasExitPin { get; set; }
    public bool Updating { get; set; }
    /// <summary>"" | "reboot" | "shutdown"</summary>
    public string NoticeKind { get; set; } = "";
    public DateTime? NoticeAtUtc { get; set; }
    public DateTime? MaintenanceUntilUtc { get; set; }
}

/// <summary>
/// Agent va kiosk oynasi o'rtasidagi nomli kanal xabari (har biri bitta JSON qator).
/// Agent -> oyna: state, message, pinResult, activate, remoteStart, remoteStop, chat.
/// Oyna -> agent: launch, help, adminExit, endMaintenance, chat (Text bilan).
/// </summary>
public sealed class IpcEnvelope
{
    public string Type { get; set; } = "";
    /// <summary>activate: allaqachon ishlab turgan dasturning jarayonlari (oyna ularni oldinga chiqaradi).</summary>
    public List<int>? Pids { get; set; }
    public ShellState? State { get; set; }
    public string? Text { get; set; }
    public bool? Ok { get; set; }
    public int? RetryAfterSec { get; set; }
    public string? AppId { get; set; }
    public string? Pin { get; set; }
    // remoteStart: oyna shu manzilga bir martalik chipta bilan ulanib, ekran kadrlarini yuboradi.
    public string? SessionId { get; set; }
    public string? Url { get; set; }
    public string? CertPin { get; set; }
    public bool? Control { get; set; }
    // chat: administrator bilan suhbat xabarlari. Replace=true bo'lsa, oyna tarixni shu ro'yxat bilan almashtiradi.
    public List<ChatMessage>? Chat { get; set; }
    public bool? Replace { get; set; }
}

/// <summary>Suhbatdagi bitta xabar (server/src/protocol.ts dagi ChatMessage bilan bir xil).</summary>
public sealed class ChatMessage
{
    public long Id { get; set; }
    /// <summary>admin | device</summary>
    public string From { get; set; } = "";
    public string Author { get; set; } = "";
    public string Text { get; set; } = "";
    public string At { get; set; } = "";
}

/// <summary>Kompyuterda o'rnatilgan dastur (serverga yuboriladi).</summary>
public sealed class InstalledApp
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>Fayl brauzeridagi bitta qator.</summary>
public sealed class FsEntry
{
    public string Name { get; set; } = "";
    public bool Dir { get; set; }
    public long Size { get; set; }
    public string Modified { get; set; } = "";
}

public static class Ipc
{
    public const string PipeName = "TimKiosk.Shell";
}

/// <summary>Agent serverga yuboradigan holat (heartbeat).</summary>
public sealed class AgentStatus
{
    /// <summary>ok | locked | updating | no-session | maintenance</summary>
    public string State { get; set; } = "ok";
    public string CurrentApp { get; set; } = "";
    public long UptimeSec { get; set; }
    public double DiskFreeGb { get; set; }
    public string Ip { get; set; } = "";
    public int PolicyVersion { get; set; }
}

public sealed class LatestRelease
{
    public string Id { get; set; } = "";
    public string Version { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Signature { get; set; } = "";
    public long Size { get; set; }
    public string Url { get; set; } = "";
}
