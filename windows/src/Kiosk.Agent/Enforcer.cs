using Kiosk.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Har 2 soniyada kiosk foydalanuvchisi sessiyasini tekshiradi:
/// kiosk oynasi ishlab turishini ta'minlaydi, ruxsatsiz dasturlarni to'xtatadi,
/// ro'yxatga olish kitobi cheklovlari va o'chirish taqiqini siyosatga moslaydi.
/// Boshqa foydalanuvchi (masalan, administrator) kirgan bo'lsa, hech narsaga tegmaydi.
/// </summary>
public sealed class Enforcer : BackgroundService
{
    private readonly AgentOptions _options;
    private readonly AgentState _state;
    private readonly DeleteGuard _deleteGuard;
    private readonly ILogger<Enforcer> _log;
    private readonly string _windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private readonly Dictionary<string, DateTime> _killLog = new(StringComparer.OrdinalIgnoreCase);

    private Policy? _rulesPolicy;
    private ProcessRules _rules;
    private string _hardeningKey = "";
    private DateTime _lastShellStart = DateTime.MinValue;
    private DateTime _lastExplorerStart = DateTime.MinValue;
    private string _linksKey = "";
    private bool _explorerStarted;
    private bool _shellMissingLogged;

    public Enforcer(AgentOptions options, AgentState state, DeleteGuard deleteGuard, ILogger<Enforcer> log)
    {
        _options = options;
        _state = state;
        _deleteGuard = deleteGuard;
        _log = log;
        _rules = new ProcessRules(state.Policy, AgentOptions.InstallDir, _windowsDir);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Tick();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Nazorat siklida xatolik");
            }
            try
            {
                await Task.Delay(2000, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void Tick()
    {
        var policy = _state.Policy;
        if (!ReferenceEquals(policy, _rulesPolicy))
        {
            _rules = new ProcessRules(policy, AgentOptions.InstallDir, _windowsDir);
            _rulesPolicy = policy;
        }
        _deleteGuard.Sync(policy, _options.KioskUser);

        var maintenance = _state.InMaintenance;
        if (!maintenance && _state.MaintenanceUntilUtc is not null) _state.SetMaintenanceUntil(null); // Muddati tugadi.

        var session = Sessions.GetActive();
        if (session is null || session.UserName.Length == 0)
        {
            _state.SetSessionState("no-session");
            _state.SetCurrentApp("");
            _hardeningKey = "";
            return;
        }
        _state.SetSessionState(session.Locked ? "locked" : "ok");

        if (!Sessions.SameUser(session.UserName, _options.KioskUser))
        {
            // Administrator yoki boshqa hisob: cheklov qo'llanmaydi.
            _state.SetCurrentApp("");
            _hardeningKey = "";
            return;
        }

        // "Windows ish stoli" rejimi: qobiq Explorer bo'lib qoladi, bizning oyna yonida kichik yordamchi sifatida ishlaydi.
        var desktop = policy.ShellMode == "desktop";
        SyncHardening(session, policy.Hardening && !maintenance, desktop);
        SyncDesktopLinks(policy, desktop);
        var processes = Sessions.ProcessesInSession(session.Id);
        if (desktop) EnsureExplorer(session, processes);

        if (maintenance)
        {
            // Xizmat rejimi: texnik xodim uchun Explorer ochiladi, nazorat vaqtincha to'xtaydi.
            if (!_explorerStarted && !desktop)
            {
                TryStart(session, Path.Combine(_windowsDir, "explorer.exe"), "");
                _explorerStarted = true;
            }
            EnsureShell(session, processes);
            return;
        }
        if (_explorerStarted)
        {
            // Xizmat rejimi tugadi: unda ochilgan Explorer (va nazorat yoqilgan bo'lsa, boshqa ruxsatsiz dasturlar) yopiladi.
            _explorerStarted = false;
            var explorer = Path.Combine(_windowsDir, "explorer.exe");
            foreach (var p in processes)
            {
                var isExplorer = !desktop && p.Path.Equals(explorer, StringComparison.OrdinalIgnoreCase);
                if (isExplorer || (policy.EnforceProcessWhitelist && !_rules.IsAllowed(p.Path))) Sessions.Kill(p.Pid);
            }
        }

        EnsureShell(session, processes);

        if (policy.EnforceProcessWhitelist)
        {
            foreach (var p in processes)
            {
                if (p.Path.Length == 0 || _rules.IsAllowed(p.Path)) continue;
                var killed = Sessions.Kill(p.Pid);
                if (!_killLog.TryGetValue(p.Path, out var last) || DateTime.UtcNow - last > TimeSpan.FromMinutes(1))
                {
                    _killLog[p.Path] = DateTime.UtcNow;
                    _log.LogInformation("Ruxsatsiz dastur {Result}: {Path}", killed ? "to'xtatildi" : "to'xtatilmadi", p.Path);
                }
            }
        }

        var current = policy.AllowedApps.FirstOrDefault(app => processes.Any(p => p.Path.Length > 0 && _rules.FindApp(p.Path)?.Id == app.Id));
        _state.SetCurrentApp(current?.Name ?? "");
    }

    /// <summary>Ish stoli rejimida ruxsat etilgan dasturlar yorliqlarini yangilaydi; kiosk rejimida o'zi yaratganlarini olib tashlaydi.</summary>
    private void SyncDesktopLinks(Policy policy, bool desktop)
    {
        var key = (desktop ? "desktop|" : "kiosk|") + string.Join("|", policy.AllowedApps.Select(a => $"{a.Name}>{a.Path}>{a.Args}"));
        if (key == _linksKey) return;
        var profile = AppCatalog.KioskProfileDir(_options);
        if (profile.Length == 0) return; // Profil hali yaratilmagan: keyingi aylanishda qayta uriniladi.
        _linksKey = key;
        var apps = desktop ? policy.AllowedApps.ToList() : new List<AllowedApp>();
        DesktopLinks.Sync(Path.Combine(profile, "Desktop"), apps, message => _log.LogWarning("{Message}", message));
    }

    private void EnsureExplorer(SessionInfo session, List<SessionProcess> processes)
    {
        var explorer = Path.Combine(_windowsDir, "explorer.exe");
        if (processes.Any(p => p.Path.Equals(explorer, StringComparison.OrdinalIgnoreCase))) return;
        if (DateTime.UtcNow - _lastExplorerStart < TimeSpan.FromSeconds(15)) return;
        _lastExplorerStart = DateTime.UtcNow;
        if (TryStart(session, explorer, "")) _log.LogInformation("Windows ish stoli (Explorer) ishga tushirildi");
    }

    private void SyncHardening(SessionInfo session, bool restrict, bool desktop)
    {
        var key = $"{session.Id}|{session.UserName}|{restrict}|{desktop}";
        if (key == _hardeningKey) return;
        var sid = Hardening.ResolveSid(session.UserName, session.Domain);
        if (sid is null)
        {
            _log.LogWarning("Foydalanuvchi SID topilmadi: {User}", session.UserName);
            return;
        }
        try
        {
            if (Hardening.Apply(sid, restrict) && Hardening.SetShell(sid, desktop ? null : AgentOptions.ShellExe))
            {
                _hardeningKey = key;
                _log.LogInformation("Cheklovlar {State}: {User}", restrict ? "yoqildi" : "olib tashlandi", session.UserName);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _log.LogWarning(ex, "Ro'yxatga olish kitobiga yozilmadi");
        }
    }

    private void EnsureShell(SessionInfo session, List<SessionProcess> processes)
    {
        if (processes.Any(p => p.Path.Equals(AgentOptions.ShellExe, StringComparison.OrdinalIgnoreCase))) return;
        if (DateTime.UtcNow - _lastShellStart < TimeSpan.FromSeconds(6)) return;
        if (!File.Exists(AgentOptions.ShellExe))
        {
            if (!_shellMissingLogged) _log.LogError("Kiosk oynasi topilmadi: {Path}", AgentOptions.ShellExe);
            _shellMissingLogged = true;
            return;
        }
        _lastShellStart = DateTime.UtcNow;
        if (TryStart(session, AgentOptions.ShellExe, "")) _log.LogInformation("Kiosk oynasi ishga tushirildi");
    }

    private bool TryStart(SessionInfo session, string exe, string args)
    {
        try
        {
            Sessions.StartInSession(session.Id, exe, args);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _log.LogWarning("{Exe} ishga tushmadi: {Message} ({Code})", exe, ex.Message, ex.NativeErrorCode);
            return false;
        }
    }
}
