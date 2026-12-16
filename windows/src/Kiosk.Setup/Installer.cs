using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Kiosk.Setup;

/// <summary>O'rnatish parametrlari (oynadan yoki buyruq satridan).</summary>
public sealed class InstallRequest
{
    public string ServerUrl { get; set; } = "";
    public string EnrollmentKey { get; set; } = "";
    public string KioskUser { get; set; } = "kiosk";
    public string Password { get; set; } = "";
    public string PublicKeyFile { get; set; } = "";
    public bool AutoLogon { get; set; } = true;

    /// <summary>Xato matni; hammasi to'g'ri bo'lsa null.</summary>
    public string? Validate()
    {
        if (!Regex.IsMatch(ServerUrl, "^https?://[^\\s\"'`]+$")) return "Server manzili http:// yoki https:// bilan boshlanishi va bo'sh joysiz bo'lishi kerak. Masalan: http://192.168.10.138:5050";
        if (Regex.IsMatch(EnrollmentKey, "[\\s\"'`]")) return "Kalitda bo'sh joy yoki qo'shtirnoq bo'lmasligi kerak.";
        if (!Regex.IsMatch(KioskUser, "^[A-Za-z0-9._-]{1,20}$")) return "Kiosk hisobi nomi: faqat lotin harflari, raqam, nuqta, chiziqcha (20 belgigacha).";
        if (Password.Length < 4) return "Kiosk hisobi uchun kamida 4 belgili parol kiriting.";
        if (PublicKeyFile.Length > 0 && !File.Exists(PublicKeyFile)) return "Imzo kaliti fayli topilmadi: " + PublicKeyFile;
        return null;
    }
}

/// <summary>
/// Ichiga joylangan o'rnatish paketini vaqtinchalik papkaga ochadi va install.ps1 / uninstall.ps1 ni ishga tushiradi.
/// Barcha o'rnatish mantiqi skriptlarda qoladi; bu sinf faqat ularni chaqiradi va chiqishini qaytaradi.
/// </summary>
public static class Installer
{
    private const string PayloadName = "payload.zip";

    public static bool HasPayload => typeof(Installer).Assembly.GetManifestResourceNames().Contains(PayloadName);

    public static Task<int> InstallAsync(InstallRequest request, Action<string> log)
    {
        var args = new List<string> { "-ServerUrl", request.ServerUrl.TrimEnd('/'), "-KioskUser", request.KioskUser, "-PasswordFromEnv" };
        if (request.EnrollmentKey.Length > 0) args.AddRange(new[] { "-EnrollmentKey", request.EnrollmentKey });
        if (request.PublicKeyFile.Length > 0) args.AddRange(new[] { "-UpdatePublicKeyFile", request.PublicKeyFile });
        if (request.AutoLogon) args.Add("-AutoLogon");
        return RunScriptAsync("install.ps1", args, request.Password, log);
    }

    public static Task<int> UninstallAsync(bool keepData, Action<string> log) =>
        RunScriptAsync("uninstall.ps1", keepData ? new List<string> { "-KeepData" } : new List<string>(), null, log);

    private static async Task<int> RunScriptAsync(string scriptName, List<string> scriptArgs, string? password, Action<string> log)
    {
        using var payload = typeof(Installer).Assembly.GetManifestResourceStream(PayloadName)
            ?? throw new InvalidDataException("Bu faylda o'rnatish paketi yo'q. O'rnatuvchini build.cmd orqali yig'ing.");
        var workDir = Path.Combine(Path.GetTempPath(), "TimKioskSetup-" + Guid.NewGuid().ToString("N"));
        try
        {
            log("Fayllar ochilmoqda...");
            Directory.CreateDirectory(workDir);
            await Task.Run(() =>
            {
                using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
                zip.ExtractToDirectory(workDir);
            });
            var script = Path.Combine(workDir, scriptName);
            if (!File.Exists(script)) throw new InvalidDataException($"Paketda {scriptName} topilmadi.");

            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workDir,
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script }) start.ArgumentList.Add(arg);
            foreach (var arg in scriptArgs) start.ArgumentList.Add(arg);
            start.Environment["TIMKIOSK_GUI"] = "1";
            // Parol buyruq satrida emas, faqat shu jarayonning muhitida beriladi.
            if (password is not null) start.Environment["TIMKIOSK_KIOSK_PASSWORD"] = password;

            using var process = Process.Start(start) ?? throw new IOException("PowerShell ishga tushmadi.");
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) log(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log("Vaqtinchalik papka o'chirilmadi: " + workDir);
            }
        }
    }

    /// <summary>"/nom" va "/nom=qiymat" ko'rinishidagi parametrlar ("--nom" ham bo'ladi).</summary>
    public sealed class Options
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public Options(string[] args)
        {
            foreach (var arg in args)
            {
                var text = arg.TrimStart('/', '-');
                var split = text.IndexOf('=');
                if (split < 0) _values[text] = "";
                else _values[text[..split]] = text[(split + 1)..].Trim();
            }
        }

        public bool Has(string name) => _values.ContainsKey(name);

        public string Get(string name) => _values.TryGetValue(name, out var value) ? value : "";
    }
}
