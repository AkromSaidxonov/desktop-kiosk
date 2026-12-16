using System.Text.Json;
using Kiosk.Core;

namespace Kiosk.Agent;

/// <summary>
/// Agentning umumiy holati va xizmatlar o'rtasidagi hodisalar. Xizmatlar bir-birini bevosita chaqirmaydi:
/// hammasi shu obyekt orqali gaplashadi.
/// </summary>
public sealed class AgentState
{
    private readonly object _lock = new();
    private Policy _policy = new();
    private Policy _effective = new();
    private readonly List<ChatMessage> _chat = new();
    private List<InstalledApp> _installed = new();
    private string _logoHash = "";
    private int _policyVersion;
    private string _deviceName = Environment.MachineName;
    private bool _connected;
    private bool _enrolled;
    private bool _updating;
    private string _noticeKind = "";
    private DateTime? _noticeAtUtc;
    private DateTime? _maintenanceUntilUtc;
    private string _sessionState = "no-session";
    private string _currentApp = "";

    /// <summary>Holat o'zgardi (kiosk oynasi va heartbeat yangilanadi).</summary>
    public event Action? Changed;
    /// <summary>Kiosk ekranida ko'rsatiladigan xabar.</summary>
    public event Action<string>? MessageForShell;
    /// <summary>Foydalanuvchi yordam so'radi.</summary>
    public event Action? HelpRequested;
    /// <summary>Yangilanishni tekshirish kerak (true: avtomatik yangilanish o'chiq bo'lsa ham).</summary>
    public event Action<bool>? UpdateRequested;

    /// <summary>Shu kompyuterga moslangan siyosat: dastur yo'llari to'liq, topilmagan dasturlar chiqarilgan.</summary>
    public Policy Policy { get { lock (_lock) return _effective; } }
    /// <summary>Siyosatni shu kompyuterga moslaydi (AppCatalog o'rnatadi). Berilmasa, siyosat o'z holicha ishlatiladi.</summary>
    public Func<Policy, Policy>? PolicyAdapter { get; set; }

    /// <summary>Suhbat xabarlari keldi (true: tarix to'liq almashtirildi).</summary>
    public event Action<List<ChatMessage>, bool>? ChatReceived;
    /// <summary>Xodim adminga xabar yozdi.</summary>
    public event Action<string>? ChatOutgoing;
    /// <summary>O'rnatilgan dasturlar ro'yxati o'zgardi.</summary>
    public event Action? InstalledAppsChanged;

    public List<ChatMessage> ChatHistory { get { lock (_lock) return _chat.ToList(); } }
    public List<InstalledApp> InstalledApps { get { lock (_lock) return _installed; } }

    public void SendChat(string text) => ChatOutgoing?.Invoke(text);

    public void AddChat(List<ChatMessage> messages, bool replace)
    {
        lock (_lock)
        {
            if (replace) _chat.Clear();
            foreach (var message in messages)
            {
                if (_chat.All(m => m.Id != message.Id)) _chat.Add(message);
            }
            if (_chat.Count > 100) _chat.RemoveRange(0, _chat.Count - 100);
        }
        ChatReceived?.Invoke(messages, replace);
    }

    public void SetInstalledApps(List<InstalledApp> apps)
    {
        lock (_lock)
        {
            if (_installed.Count == apps.Count && _installed.Zip(apps).All(p => p.First.Path == p.Second.Path && p.First.Name == p.Second.Name)) return;
            _installed = apps;
        }
        InstalledAppsChanged?.Invoke();
    }

    /// <summary>Siyosatdagi dasturlarni qayta qidiradi (dastur keyinroq o'rnatilgan bo'lishi mumkin).</summary>
    public void RefreshApps()
    {
        Policy raw;
        lock (_lock) raw = _policy;
        var adapted = Adapt(raw);
        bool changed;
        lock (_lock)
        {
            if (!ReferenceEquals(raw, _policy)) return; // Shu orada yangi siyosat keldi.
            changed = !_effective.AllowedApps.Select(a => a.Path).SequenceEqual(adapted.AllowedApps.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
            _effective = adapted;
        }
        if (changed) Changed?.Invoke();
    }

    private Policy Adapt(Policy policy)
    {
        try
        {
            return PolicyAdapter?.Invoke(policy) ?? policy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        {
            return policy;
        }
    }

    private static string HashOf(string? logo) =>
        string.IsNullOrEmpty(logo) ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(logo)))[..16];
    public int PolicyVersion { get { lock (_lock) return _policyVersion; } }
    public bool Connected { get { lock (_lock) return _connected; } }
    public DateTime? MaintenanceUntilUtc { get { lock (_lock) return _maintenanceUntilUtc; } }
    public bool InMaintenance => MaintenanceUntilUtc is { } until && until > DateTime.UtcNow;

    /// <summary>Korzinka tarkibi o'zgardi: serverga yangi hisobot yuboriladi.</summary>
    public event Action? RecycleChanged;
    /// <summary>Masofaviy ekran sessiyasini to'xtatish (sessiya identifikatori bilan).</summary>
    public event Action<string>? RemoteStopRequested;

    /// <summary>Joriy korzinka hisoboti (RecycleService o'rnatadi).</summary>
    public Func<RecycleReport>? RecycleReportProvider { get; set; }
    /// <summary>Kiosk oynasiga "ekranni uzatishni boshla" xabarini yuboradi; oyna ulanmagan bo'lsa false (ShellPipe o'rnatadi).</summary>
    public Func<IpcEnvelope, bool>? RemoteStartHandler { get; set; }

    public void RaiseRecycleChanged() => RecycleChanged?.Invoke();
    public void RaiseRemoteStop(string sessionId) => RemoteStopRequested?.Invoke(sessionId);
    public void RaiseMessage(string text) => MessageForShell?.Invoke(text);
    public void RaiseHelp() => HelpRequested?.Invoke();
    public void RaiseUpdate(bool force) => UpdateRequested?.Invoke(force);

    private void Set<T>(ref T field, T value)
    {
        bool changed;
        lock (_lock)
        {
            changed = !EqualityComparer<T>.Default.Equals(field, value);
            field = value;
        }
        if (changed) Changed?.Invoke();
    }

    public void SetConnected(bool value) => Set(ref _connected, value);
    public void SetEnrolled(bool value) => Set(ref _enrolled, value);
    public void SetUpdating(bool value) => Set(ref _updating, value);
    public void SetSessionState(string value) => Set(ref _sessionState, value);
    public void SetCurrentApp(string value) => Set(ref _currentApp, value);
    public void SetMaintenanceUntil(DateTime? value) => Set(ref _maintenanceUntilUtc, value);

    public void SetNotice(string kind, DateTime? atUtc)
    {
        lock (_lock)
        {
            _noticeKind = kind;
            _noticeAtUtc = atUtc;
        }
        Changed?.Invoke();
    }

    /// <summary>Serverdan kelgan siyosatni qabul qiladi va diskka saqlaydi (oflayn ishlash uchun).</summary>
    public void SetPolicy(int version, string deviceName, Policy policy)
    {
        var adapted = Adapt(policy);
        lock (_lock)
        {
            _policyVersion = version;
            _deviceName = string.IsNullOrWhiteSpace(deviceName) ? Environment.MachineName : deviceName;
            _policy = policy;
            _effective = adapted;
            _logoHash = HashOf(policy.Logo);
        }
        try
        {
            Directory.CreateDirectory(AgentOptions.DataDir);
            var tmp = AgentOptions.PolicyFile + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(new StoredPolicy { Version = version, DeviceName = deviceName, Policy = policy }));
            File.Move(tmp, AgentOptions.PolicyFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diskka yozilmasa ham siyosat xotirada amal qiladi.
        }
        Changed?.Invoke();
    }

    /// <summary>Oxirgi saqlangan siyosatni yuklaydi. Fayl bo'lmasa, standart (eng qattiq) siyosat qoladi.</summary>
    public void LoadPolicy()
    {
        try
        {
            if (!File.Exists(AgentOptions.PolicyFile)) return;
            var stored = Json.Deserialize<StoredPolicy>(File.ReadAllText(AgentOptions.PolicyFile));
            if (stored?.Policy is null) return;
            var adapted = Adapt(stored.Policy);
            lock (_lock)
            {
                _policyVersion = stored.Version;
                _deviceName = string.IsNullOrWhiteSpace(stored.DeviceName) ? Environment.MachineName : stored.DeviceName;
                _policy = stored.Policy;
                _effective = adapted;
                _logoHash = HashOf(stored.Policy.Logo);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    public ShellState ToShellState()
    {
        lock (_lock)
        {
            return new ShellState
            {
                DeviceName = _deviceName,
                CompanyName = _policy.CompanyName,
                LogoHash = _logoHash,
                Logo = _policy.Logo,
                AllowWallpaper = _policy.AllowWallpaper,
                ShellMode = _policy.ShellMode == "desktop" ? "desktop" : "kiosk",
                Version = AgentOptions.Version,
                Connected = _connected,
                Enrolled = _enrolled,
                Apps = _effective.AllowedApps
                    .Select(a => new ShellApp { Id = a.Id, ExePath = a.Path, Name = a.Name, Description = a.Description, Icon = a.Icon })
                    .ToList(),
                DeleteMode = _policy.DeleteMode is "block" or "recycle" && _policy.ProtectedPaths.Count > 0 ? _policy.DeleteMode : "",
                RecycleDays = _policy.RecycleDays,
                AutoUpdate = _policy.AutoUpdate,
                HasExitPin = !string.IsNullOrEmpty(_policy.ExitPinHash),
                Updating = _updating,
                NoticeKind = _noticeKind,
                NoticeAtUtc = _noticeAtUtc,
                MaintenanceUntilUtc = _maintenanceUntilUtc is { } until && until > DateTime.UtcNow ? until : null,
            };
        }
    }

    public AgentStatus ToStatus()
    {
        lock (_lock)
        {
            var maintenance = _maintenanceUntilUtc is { } until && until > DateTime.UtcNow;
            return new AgentStatus
            {
                State = _updating ? "updating" : maintenance ? "maintenance" : _sessionState,
                CurrentApp = _currentApp,
                PolicyVersion = _policyVersion,
            };
        }
    }

    private sealed class StoredPolicy
    {
        public int Version { get; set; }
        public string DeviceName { get; set; } = "";
        public Policy? Policy { get; set; }
    }
}
