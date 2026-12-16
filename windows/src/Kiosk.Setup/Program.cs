using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Kiosk.Setup;

/// <summary>
/// Bitta fayldan iborat o'rnatuvchi. Ichida o'rnatish paketi (dastur fayllari, install.ps1, uninstall.ps1) bor:
/// savollarni so'raydi, paketni vaqtinchalik papkaga ochadi va install.ps1 ni ishga tushiradi.
/// Barcha o'rnatish mantiqi install.ps1 da qoladi, bu dastur faqat qulay qobiq.
///
/// Parametrlar (ixtiyoriy, berilmasa so'raladi):
///   /server=https://kiosk.example.uz  /key=KALIT  /pubkey=release-public.pem  /user=kiosk  /allowunsigned
///   /uninstall [/keepdata]
/// </summary>
internal static class Program
{
    private const string PayloadName = "payload.zip";

    private static int Main(string[] args)
    {
        int code;
        try
        {
            code = Run(new Options(args));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("[XATO] " + ex.Message);
            code = 1;
        }
        Console.WriteLine();
        Console.Write("Yopish uchun Enter ni bosing...");
        Console.ReadLine();
        return code;
    }

    private static int Run(Options options)
    {
        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        Console.WriteLine($"TIM Kiosk o'rnatuvchisi {version}");
        Console.WriteLine(new string('-', 40));

        using var payload = typeof(Program).Assembly.GetManifestResourceStream(PayloadName);
        if (payload is null)
        {
            Console.Error.WriteLine("[XATO] Bu faylda o'rnatish paketi yo'q. O'rnatuvchini build.cmd (yoki scripts\\publish.ps1) orqali yig'ing.");
            return 1;
        }

        var psArgs = options.Has("uninstall") ? AskUninstall(options) : AskInstall(options);
        if (psArgs is null)
        {
            Console.WriteLine("Bekor qilindi.");
            return 1;
        }

        var workDir = Path.Combine(Path.GetTempPath(), "TimKioskSetup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Console.WriteLine();
            Console.WriteLine("Fayllar ochilmoqda...");
            Directory.CreateDirectory(workDir);
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                zip.ExtractToDirectory(workDir);
            }

            var script = Path.Combine(workDir, psArgs[0]);
            if (!File.Exists(script)) throw new InvalidDataException($"Paketda {psArgs[0]} topilmadi.");

            var start = new ProcessStartInfo(PowerShellPath()) { UseShellExecute = false, WorkingDirectory = workDir };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }) start.ArgumentList.Add(arg);
            foreach (var arg in psArgs.Skip(1)) start.ArgumentList.Add(arg);

            Console.WriteLine();
            using var process = Process.Start(start) ?? throw new IOException("PowerShell ishga tushmadi.");
            process.WaitForExit();

            Console.WriteLine();
            if (process.ExitCode == 0) Console.WriteLine("[TAYYOR]");
            else Console.Error.WriteLine($"[XATO] Skript xato bilan tugadi (kod {process.ExitCode}). Yuqoridagi xabarni o'qing.");
            return process.ExitCode == 0 ? 0 : 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Vaqtinchalik papka o'chirilmadi: {workDir}");
            }
        }
    }

    /// <summary>install.ps1 uchun parametrlar ro'yxati (birinchi element skript nomi); bekor qilinsa null.</summary>
    private static List<string>? AskInstall(Options options)
    {
        var server = options.Get("server");
        if (server is not null && !IsServerUrl(server)) throw new ArgumentException("/server manzili http:// yoki https:// bilan boshlanishi kerak.");
        while (server is null)
        {
            Console.Write("Server manzili (masalan https://kiosk.example.uz): ");
            var typed = (Console.ReadLine() ?? "").Trim();
            if (IsServerUrl(typed)) server = typed;
            else Console.WriteLine("  Manzil http:// yoki https:// bilan boshlanishi va bo'sh joysiz bo'lishi kerak.");
        }

        var key = options.Get("key");
        if (key is null)
        {
            Console.WriteLine("Ro'yxatga olish kaliti: admin panel -> Kompyuterlar -> \"Kompyuter Qo'shish\".");
            Console.Write("Kalit (qayta o'rnatishda bo'sh qoldirsa bo'ladi): ");
            key = (Console.ReadLine() ?? "").Trim();
        }
        if (Regex.IsMatch(key, "[\\s\"'`]")) throw new ArgumentException("Kalitda bo'sh joy yoki qo'shtirnoq bo'lmasligi kerak.");

        var publicKey = options.Get("pubkey");
        var allowUnsigned = options.Has("allowunsigned");
        if (publicKey is null && !allowUnsigned)
        {
            var besideExe = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "release-public.pem");
            if (File.Exists(besideExe)) publicKey = besideExe;
            else
            {
                Console.WriteLine("Yangilanish imzo kaliti (release-public.pem) o'rnatuvchi yonida topilmadi.");
                Console.Write("Fayl yo'li (bo'sh qoldirilsa, avtomatik yangilanish ishlamaydi): ");
                var typed = (Console.ReadLine() ?? "").Trim().Trim('"');
                if (typed.Length > 0) publicKey = typed;
            }
        }
        if (publicKey is not null)
        {
            publicKey = Path.GetFullPath(publicKey);
            if (!File.Exists(publicKey)) throw new ArgumentException($"Imzo kaliti fayli topilmadi: {publicKey}");
        }

        var user = options.Get("user");
        if (user is not null && !Regex.IsMatch(user, "^[A-Za-z0-9._-]{1,20}$")) throw new ArgumentException("/user: faqat lotin harflari, raqam, nuqta, chiziqcha (20 belgigacha).");

        Console.WriteLine();
        Console.WriteLine("O'rnatiladi:");
        Console.WriteLine($"  Server:        {server}");
        Console.WriteLine($"  Kalit:         {(key.Length > 0 ? "berildi" : "berilmadi")}");
        Console.WriteLine($"  Imzo kaliti:   {publicKey ?? (allowUnsigned ? "imzosiz yangilanishga ruxsat" : "yo'q (avtomatik yangilanish ishlamaydi)")}");
        Console.WriteLine($"  Kiosk hisobi:  {user ?? "kiosk"}");
        Console.WriteLine("Cheklovlar faqat kiosk hisobiga qo'llanadi; administrator hisobi o'zgarmaydi.");
        if (!Confirm("Davom etilsinmi?")) return null;

        var result = new List<string> { "install.ps1", "-ServerUrl", server };
        if (key.Length > 0) result.AddRange(new[] { "-EnrollmentKey", key });
        if (publicKey is not null) result.AddRange(new[] { "-UpdatePublicKeyFile", publicKey });
        if (user is not null) result.AddRange(new[] { "-KioskUser", user });
        if (allowUnsigned) result.Add("-AllowUnsignedUpdates");
        return result;
    }

    private static List<string>? AskUninstall(Options options)
    {
        Console.WriteLine("TIM Kiosk bu kompyuterdan olib tashlanadi, kiosk hisobidagi cheklovlar qaytariladi.");
        if (!Confirm("Davom etilsinmi?")) return null;
        var result = new List<string> { "uninstall.ps1" };
        if (options.Has("keepdata")) result.Add("-KeepData");
        return result;
    }

    private static bool Confirm(string question)
    {
        Console.Write($"{question} [H/y] (H = ha, y = yo'q): ");
        var answer = (Console.ReadLine() ?? "").Trim();
        return answer.Length == 0 || answer.StartsWith("h", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsServerUrl(string value) => Regex.IsMatch(value, "^https?://[^\\s\"'`]+$");

    private static string PowerShellPath() => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>"/nom" va "/nom=qiymat" ko'rinishidagi parametrlar ("--nom" ham bo'ladi).</summary>
    private sealed class Options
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

        public string? Get(string name) => _values.TryGetValue(name, out var value) && value.Length > 0 ? value : null;
    }
}
