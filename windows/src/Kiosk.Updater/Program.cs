// TIM Kiosk yangilovchisi. Agent uni yangi paketni tekshirib bo'lgach ishga tushiradi:
//   Kiosk.Updater.exe --install-dir <papka> --staging <papka> --service <nom> --data-dir <papka> --version <1.2.3>
// Ish tartibi: xizmatni to'xtatadi -> joriy fayllarni zaxiralaydi -> yangisini ko'chiradi -> xizmatni ishga tushiradi.
// Xizmat ishga tushmasa yoki 20 soniya ichida to'xtab qolsa, zaxiradan tiklaydi.
using System.Diagnostics;
using System.Text.RegularExpressions;

string Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : "";
}

var installDir = Arg("--install-dir");
var staging = Arg("--staging");
var service = Arg("--service");
var dataDir = Arg("--data-dir");
var version = Arg("--version");
if (installDir.Length == 0 || staging.Length == 0 || service.Length == 0 || dataDir.Length == 0)
{
    Console.Error.WriteLine("Parametrlar yetishmayapti.");
    return 2;
}

var components = new[] { "Agent", "Shell", "Updater" };
var updatesDir = Path.Combine(dataDir, "updates");
var backup = Path.Combine(updatesDir, "backup");
var logFile = Path.Combine(dataDir, "logs", "updater.log");

void Log(string message)
{
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
    }
}

string Run(string exe, string arguments)
{
    using var process = Process.Start(new ProcessStartInfo
    {
        FileName = Path.Combine(Environment.SystemDirectory, exe),
        Arguments = arguments,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
    })!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit(30_000);
    return output;
}

// "sc query" chiqishidagi holat nomlari (RUNNING, STOPPED...) Windows tilidan qat'i nazar inglizcha.
string ServiceState()
{
    var match = Regex.Match(Run("sc.exe", $"query \"{service}\""), @":\s*[1-7]\s+(STOPPED|START_PENDING|STOP_PENDING|RUNNING|CONTINUE_PENDING|PAUSE_PENDING|PAUSED)");
    return match.Success ? match.Groups[1].Value : "UNKNOWN";
}

bool WaitForState(string wanted, int seconds)
{
    for (var i = 0; i < seconds; i++)
    {
        if (ServiceState() == wanted) return true;
        Thread.Sleep(1000);
    }
    return ServiceState() == wanted;
}

void KillByName(string name)
{
    foreach (var process in Process.GetProcessesByName(name))
    {
        try
        {
            process.Kill();
            process.WaitForExit(10_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}

void Retry(Action action)
{
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            action();
            return;
        }
        catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
        {
            Thread.Sleep(1000); // Fayl hali band bo'lishi mumkin.
        }
    }
}

void CopyDirectory(string source, string target)
{
    Directory.CreateDirectory(target);
    foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
    {
        Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
    }
    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
    {
        File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
    }
}

void Replace(string from, string component)
{
    var source = Path.Combine(from, component);
    var target = Path.Combine(installDir, component);
    if (!Directory.Exists(source)) return;
    Retry(() =>
    {
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
    });
    Retry(() => CopyDirectory(source, target));
}

void StopEverything()
{
    Run("sc.exe", $"stop \"{service}\"");
    if (!WaitForState("STOPPED", 60)) Log("Xizmat 60 soniyada to'xtamadi, jarayon majburan yopiladi");
    KillByName("Kiosk.Agent");
    KillByName("Kiosk.Shell");
}

bool StartAndVerify()
{
    Run("sc.exe", $"start \"{service}\"");
    if (!WaitForState("RUNNING", 60)) return false;
    Thread.Sleep(20_000); // Ishga tushib, darhol yiqilmaganiga ishonch hosil qilamiz.
    return ServiceState() == "RUNNING";
}

Log($"Yangilash boshlandi: {version}");
try
{
    StopEverything();

    Retry(() =>
    {
        if (Directory.Exists(backup)) Directory.Delete(backup, recursive: true);
    });
    foreach (var component in components)
    {
        var current = Path.Combine(installDir, component);
        if (Directory.Exists(current)) CopyDirectory(current, Path.Combine(backup, component));
    }

    try
    {
        foreach (var component in components) Replace(staging, component);
        var versionFile = Path.Combine(staging, "version.txt");
        if (File.Exists(versionFile)) File.Copy(versionFile, Path.Combine(installDir, "version.txt"), overwrite: true);
        if (StartAndVerify())
        {
            Log($"Yangilash muvaffaqiyatli: {version}");
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            return 0;
        }
        Log("Yangi versiya ishga tushmadi");
    }
    catch (Exception ex)
    {
        Log($"Fayllarni almashtirishda xatolik: {ex.Message}");
    }

    // Orqaga qaytarish.
    StopEverything();
    foreach (var component in components) Replace(backup, component);
    File.WriteAllText(Path.Combine(updatesDir, $"failed-{version}.txt"), $"{DateTime.Now:O} yangilash orqaga qaytarildi");
    Run("sc.exe", $"start \"{service}\"");
    Log(WaitForState("RUNNING", 60) ? "Eski versiya tiklandi va ishga tushdi" : "Eski versiya tiklandi, lekin xizmat ishga tushmadi");
    return 1;
}
catch (Exception ex)
{
    Log($"Kutilmagan xatolik: {ex}");
    Run("sc.exe", $"start \"{service}\"");
    return 1;
}
