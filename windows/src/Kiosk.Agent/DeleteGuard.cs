using System.Diagnostics;
using Kiosk.Core;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Himoyalangan papkalarda kiosk foydalanuvchisiga "o'chirish" va "ichidagini o'chirish" huquqlarini
/// NTFS darajasida taqiqlaydi (icacls /deny). Nomini o'zgartirish va ko'chirish ham shu huquqqa bog'liq,
/// shuning uchun ular ham yopiladi. Fayl ichini o'zgartirib saqlash taqiqlanmaydi.
/// </summary>
public sealed class DeleteGuard
{
    private readonly ILogger<DeleteGuard> _log;
    private readonly string _stateFile = Path.Combine(AgentOptions.DataDir, "delete-guard.json");
    private string _appliedKey = "";

    public DeleteGuard(ILogger<DeleteGuard> log) => _log = log;

    /// <summary>Siyosatga mos holatga keltiradi: yangi papkalarga taqiq qo'yadi, ro'yxatdan chiqqanlaridan olib tashlaydi.</summary>
    public void Sync(Policy policy, string kioskUser)
    {
        // "recycle" rejimida taqiq qo'yilmaydi: foydalanuvchi o'chira oladi, fayl korzinkada qoladi (RecycleService).
        var wanted = policy.DeleteMode == "block"
            ? policy.ProtectedPaths.Select(ProcessRules.Normalize).Where(IsSafeTarget).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        var key = kioskUser + "|" + string.Join("|", wanted);
        if (key == _appliedKey) return;

        var applied = LoadApplied();
        foreach (var path in applied.Paths.Where(p => !wanted.Contains(p, StringComparer.OrdinalIgnoreCase) || !string.Equals(applied.User, kioskUser, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (!Directory.Exists(path) || Icacls($"\"{path}\" /remove:d \"{applied.User}\"")) applied.Paths.Remove(path);
        }
        applied.User = kioskUser;
        foreach (var path in wanted)
        {
            if (applied.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            if (!Directory.Exists(path))
            {
                _log.LogWarning("Himoyalanadigan papka topilmadi: {Path}", path);
                continue;
            }
            // (OI)(CI): ichidagi fayl va papkalarga meros bo'ladi. DE = o'chirish, DC = ichidagini o'chirish.
            if (Icacls($"\"{path}\" /deny \"{kioskUser}:(OI)(CI)(DE,DC)\""))
            {
                applied.Paths.Add(path);
                _log.LogInformation("O'chirish taqiqi qo'yildi: {Path}", path);
            }
        }
        SaveApplied(applied);
        // Topilmagan papka keyinroq paydo bo'lishi mumkin: hammasi qo'llangandagina "bajarildi" deb belgilaymiz.
        _appliedKey = wanted.All(w => applied.Paths.Contains(w, StringComparer.OrdinalIgnoreCase)) ? key : "";
    }

    /// <summary>Tizim papkalari va disk ildiziga taqiq qo'yilmaydi: Windows ishlamay qolishi mumkin.</summary>
    internal static bool IsSafeTarget(string path)
    {
        if (path.Length <= 3 || !Path.IsPathFullyQualified(path)) return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var forbidden in new[] { windows, AgentOptions.InstallDir, AgentOptions.DataDir })
        {
            if (forbidden.Length == 0) continue;
            if (path.Equals(forbidden, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(forbidden + "\\", StringComparison.OrdinalIgnoreCase)
                || forbidden.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private bool Icacls(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "icacls.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null) return false;
            process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(120_000))
            {
                process.Kill();
                return false;
            }
            if (process.ExitCode != 0) _log.LogWarning("icacls {Args} xato bilan tugadi ({Code}): {Error}", arguments, process.ExitCode, error.Trim());
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _log.LogWarning(ex, "icacls ishga tushmadi");
            return false;
        }
    }

    private Applied LoadApplied()
    {
        try
        {
            if (File.Exists(_stateFile)) return Json.Deserialize<Applied>(File.ReadAllText(_stateFile)) ?? new Applied();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
        }
        return new Applied();
    }

    private void SaveApplied(Applied applied)
    {
        try
        {
            File.WriteAllText(_stateFile, Json.Serialize(applied));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "delete-guard.json yozilmadi");
        }
    }

    private sealed class Applied
    {
        public string User { get; set; } = "";
        public List<string> Paths { get; set; } = new();
    }
}
