using System.Diagnostics;
using System.Text.Json;
using Kiosk.Core;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Serverdan kelgan buyruqlarni bajaradi. Ro'yxat yopiq: bu yerda yo'q buyruq rad etiladi,
/// ixtiyoriy dastur yoki skript ishga tushirish imkoni ataylab qo'shilmagan.
/// </summary>
public sealed class CommandRunner
{
    private readonly AgentState _state;
    private readonly RecycleService _recycle;
    private readonly ILogger<CommandRunner> _log;

    public CommandRunner(AgentState state, RecycleService recycle, ILogger<CommandRunner> log)
    {
        _state = state;
        _recycle = recycle;
        _log = log;
    }

    public (bool Ok, string Message) Run(string command, JsonElement payload)
    {
        _log.LogInformation("Buyruq: {Command} {Payload}", command, payload.ValueKind == JsonValueKind.Object ? payload.GetRawText() : "");
        try
        {
            switch (command)
            {
                case "reboot":
                case "shutdown":
                    return Power(command, Clamp(GetInt(payload, "delaySec", 60), 0, 3600));
                case "cancelShutdown":
                {
                    var code = RunSystemTool("shutdown.exe", "/a");
                    _state.SetNotice("", null);
                    return code == 0 ? (true, "") : (false, "Rejalashtirilgan o'chirish yoki qayta yuklash yo'q.");
                }
                case "lock":
                    return WithSession(s => Sessions.Disconnect(s.Id), "Ekranni bloklab bo'lmadi.");
                case "logoff":
                    return WithSession(s => Sessions.Logoff(s.Id), "Foydalanuvchini chiqarib bo'lmadi.");
                case "restartShell":
                    return WithSession(s =>
                    {
                        foreach (var p in Sessions.ProcessesInSession(s.Id))
                        {
                            if (p.Path.Equals(AgentOptions.ShellExe, StringComparison.OrdinalIgnoreCase)) Sessions.Kill(p.Pid);
                        }
                        return true; // Enforcer bir necha soniyada qayta ishga tushiradi.
                    }, "");
                case "message":
                {
                    var text = GetString(payload, "text");
                    if (text.Length == 0) return (false, "Xabar matni bo'sh.");
                    _state.RaiseMessage(text);
                    return (true, "");
                }
                case "killApp":
                    return KillApp(GetString(payload, "appId"));
                case "updateNow":
                    _state.RaiseUpdate(true);
                    return (true, "Yangilanish tekshirilmoqda.");
                case "recycleRestore":
                {
                    var (ok, message) = _recycle.Restore(GetString(payload, "entryId"));
                    return ok ? (true, $"Tiklandi: {message}") : (false, message);
                }
                case "recyclePurge":
                    return _recycle.Purge(GetString(payload, "entryId")) ? (true, "") : (false, "Fayl korzinkada topilmadi.");
                case "recycleEmpty":
                    return (true, $"{_recycle.Empty()} ta fayl butunlay o'chirildi.");
                default:
                    return (false, $"Noma'lum buyruq: {command}");
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Buyruq bajarilmadi: {Command}", command);
            return (false, ex.Message);
        }
    }

    private (bool, string) Power(string command, int delaySec)
    {
        var reboot = command == "reboot";
        var comment = reboot ? "Administrator kompyuterni qayta yuklamoqda." : "Administrator kompyuterni o'chirmoqda.";
        var code = RunSystemTool("shutdown.exe", $"/{(reboot ? "r" : "s")} /f /t {delaySec} /c \"{comment}\"");
        if (code != 0)
        {
            // 1190: o'chirish allaqachon rejalashtirilgan.
            return (false, code == 1190 ? "O'chirish yoki qayta yuklash allaqachon rejalashtirilgan." : $"shutdown.exe xato kodi: {code}");
        }
        _state.SetNotice(command, DateTime.UtcNow.AddSeconds(delaySec));
        return (true, "");
    }

    private (bool, string) KillApp(string appId)
    {
        var session = Sessions.GetActive();
        if (session is null) return (false, "Faol sessiya yo'q.");
        var rules = new ProcessRules(_state.Policy, AgentOptions.InstallDir, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var killed = 0;
        foreach (var p in Sessions.ProcessesInSession(session.Id))
        {
            if (p.Path.Length > 0 && rules.FindApp(p.Path)?.Id == appId && Sessions.Kill(p.Pid)) killed++;
        }
        return killed > 0 ? (true, $"{killed} ta jarayon yopildi.") : (false, "Dastur ishlamayapti.");
    }

    private static (bool, string) WithSession(Func<SessionInfo, bool> action, string failure)
    {
        var session = Sessions.GetActive();
        if (session is null || session.UserName.Length == 0) return (false, "Tizimga hech kim kirmagan.");
        return action(session) ? (true, "") : (false, failure);
    }

    private static int RunSystemTool(string exe, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, exe),
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException($"{exe} ishga tushmadi");
        if (!process.WaitForExit(15_000)) return -1;
        return process.ExitCode;
    }

    private static int GetInt(JsonElement payload, string name, int fallback) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : fallback;

    private static string GetString(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));
}
