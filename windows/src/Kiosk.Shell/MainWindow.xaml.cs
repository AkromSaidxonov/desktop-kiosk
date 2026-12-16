using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kiosk.Core;
using Microsoft.Win32;

namespace Kiosk.Shell;

/// <summary>Dastur plitkasi uchun ko'rinish modeli.</summary>
public sealed class AppTile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public Geometry Icon { get; init; } = Geometry.Empty;
    public Visibility DescriptionVisibility => Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// Kiosk oynasi: Explorer o'rnida ochiladi. O'zi hech narsani ishga tushirmaydi va cheklamaydi:
/// agentdan holatni oladi, foydalanuvchi tanlovini agentga yuboradi.
/// </summary>
public partial class MainWindow : Window
{
    public static readonly DependencyProperty TileWidthProperty =
        DependencyProperty.Register(nameof(TileWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(320d));

    // 24x24 katakdagi chiziqli belgilar (o'zimiz chizgan). Kalitlar server/src/protocol.ts dagi APP_ICONS bilan bir xil.
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["app"] = "M6,4 H18 A2,2 0 0 1 20,6 V18 A2,2 0 0 1 18,20 H6 A2,2 0 0 1 4,18 V6 A2,2 0 0 1 6,4 Z M9,9 H15 V15 H9 Z",
        ["cash"] = "M5,6 H19 A2,2 0 0 1 21,8 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 V8 A2,2 0 0 1 5,6 Z M3,10 H21 M7,15 H11",
        ["chart"] = "M4,20 V4 M4,20 H20 M8,16 V12 M12,16 V8 M16,16 V10",
        ["document"] = "M6,3 H15 L19,7 V21 H6 Z M9,12 H16 M9,16 H16 M9,8 H12",
        ["globe"] = "M3,12 A9,9 0 1 0 21,12 A9,9 0 1 0 3,12 Z M3,12 H21 M12,3 C15,6 15,18 12,21 M12,3 C9,6 9,18 12,21",
        ["calculator"] = "M7,3 H17 A2,2 0 0 1 19,5 V19 A2,2 0 0 1 17,21 H7 A2,2 0 0 1 5,19 V5 A2,2 0 0 1 7,3 Z M8,7 H16 M8,12 H8.1 M12,12 H12.1 M16,12 H16.1 M8,16 H8.1 M12,16 H12.1 M16,16 H16.1",
        ["printer"] = "M7,9 V3 H17 V9 M7,17 H5 A2,2 0 0 1 3,15 V11 A2,2 0 0 1 5,9 H19 A2,2 0 0 1 21,11 V15 A2,2 0 0 1 19,17 H17 M7,14 H17 V21 H7 Z",
        ["folder"] = "M3,7 A2,2 0 0 1 5,5 H10 L12,7 H19 A2,2 0 0 1 21,9 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 Z",
        ["mail"] = "M5,5 H19 A2,2 0 0 1 21,7 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 V7 A2,2 0 0 1 5,5 Z M3,7 L12,13 L21,7",
    };

    private static readonly string[] Weekdays = { "Yakshanba", "Dushanba", "Seshanba", "Chorshanba", "Payshanba", "Juma", "Shanba" };
    private static readonly string[] Months = { "yanvar", "fevral", "mart", "aprel", "may", "iyun", "iyul", "avgust", "sentabr", "oktabr", "noyabr", "dekabr" };

    private readonly PipeClient _pipe = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private ShellState _state = new();
    private bool _agentConnected;
    private bool _sessionEnding;
    private string _appsKey = "";
    private CancellationTokenSource? _remoteCts;
    private RemoteIndicator? _remoteIndicator;

    public MainWindow()
    {
        InitializeComponent();
        _pipe.Received += envelope => Dispatcher.InvokeAsync(() => OnEnvelope(envelope));
        _pipe.ConnectionChanged += connected => Dispatcher.InvokeAsync(() =>
        {
            _agentConnected = connected;
            if (!connected) StopRemote(); // Agent yo'q bo'lsa, ekran uzatilmaydi.
            Render();
        });
        Application.Current.SessionEnding += (_, _) => _sessionEnding = true;
        _clock.Tick += (_, _) => RenderClockAndNotice();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SizeChanged += (_, _) => UpdateTileWidth();
        Loaded += (_, _) =>
        {
            UpdateTileWidth();
            Render();
            _clock.Start();
            _pipe.Start();
        };
    }

    public double TileWidth
    {
        get => (double)GetValue(TileWidthProperty);
        set => SetValue(TileWidthProperty, value);
    }

    // Kiosk oynasini Alt+F4 bilan yopib bo'lmaydi. Agent uni kerak bo'lganda o'zi to'xtatadi;
    // Windows dan chiqish yoki o'chirish paytida esa yopilishga ruxsat beriladi.
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_sessionEnding) e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        StopRemote();
        _pipe.Stop();
        base.OnClosed(e);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Dispatcher.InvokeAsync(() => Theme.Apply());
    }

    private void UpdateTileWidth()
    {
        var available = Math.Min(ActualWidth - 64, 1040) + 16; // ItemsControl ning manfiy chetlari bilan.
        if (available <= 0) return;
        var columns = available >= 960 ? 3 : available >= 620 ? 2 : 1;
        TileWidth = Math.Max(200, Math.Floor(available / columns) - 16);
    }

    // ---------- Agentdan kelgan xabarlar ----------
    private void OnEnvelope(IpcEnvelope envelope)
    {
        switch (envelope.Type)
        {
            case "state" when envelope.State is not null:
                _state = envelope.State;
                Render();
                break;
            case "message" when !string.IsNullOrWhiteSpace(envelope.Text):
                ShowMessage("Xabar", envelope.Text!);
                break;
            case "pinResult":
                OnPinResult(envelope.Ok == true, envelope.RetryAfterSec ?? 0);
                break;
            case "activate" when envelope.Pids is { Count: > 0 }:
                ActivateWindowOf(envelope.Pids);
                break;
            case "remoteStart" when !string.IsNullOrEmpty(envelope.Url):
                StartRemote(envelope.Url!, envelope.CertPin ?? "", envelope.Control == true);
                break;
            case "remoteStop":
                StopRemote();
                break;
        }
    }

    // ---------- Masofaviy ekran ----------
    // Sessiyani faqat agent boshlaydi (administrator so'rovi va siyosat ruxsati bilan). Sessiya davomida
    // ekran yuqorisida belgi turadi: foydalanuvchi ko'rilayotganini biladi.
    private void StartRemote(string url, string certPin, bool control)
    {
        StopRemote();
        var cts = new CancellationTokenSource();
        _remoteCts = cts;
        _remoteIndicator = new RemoteIndicator(control);
        _remoteIndicator.Show();
        _ = Task.Run(async () =>
        {
            try
            {
                await RemoteLink.RunAsync(url, certPin, control, new ScreenCapture(), new InputInjector(), cts.Token);
            }
            catch (Exception)
            {
                // Aloqa uzildi yoki sessiya bekor qilindi: quyida belgi yopiladi.
            }
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_remoteCts, cts)) StopRemote();
            });
        });
    }

    private void StopRemote()
    {
        _remoteCts?.Cancel();
        _remoteCts = null;
        _remoteIndicator?.Close();
        _remoteIndicator = null;
    }

    private void Render()
    {
        DeviceNameText.Text = _state.DeviceName.Length > 0 ? _state.DeviceName : Environment.MachineName;

        // Holat rang bilan birga shakl (to'la yoki bo'sh doira) va matn orqali ham beriladi.
        var online = _agentConnected && _state.Connected;
        ConnText.Text = !_agentConnected ? "Kiosk xizmati javob bermayapti"
            : !_state.Enrolled ? "Ro‘yxatdan o‘tmagan"
            : online ? "Serverga ulangan" : "Server bilan aloqa yo‘q";
        var tone = online ? "GreenBrush" : "Label2Brush";
        ConnText.SetResourceReference(TextBlock.ForegroundProperty, tone);
        ConnDot.SetResourceReference(Shape.StrokeProperty, tone);
        if (online) ConnDot.SetResourceReference(Shape.FillProperty, tone);
        else ConnDot.Fill = Brushes.Transparent;

        var key = string.Join("|", _state.Apps.Select(a => $"{a.Id}:{a.Name}:{a.Description}:{a.Icon}"));
        if (key != _appsKey)
        {
            _appsKey = key;
            AppsList.ItemsSource = _state.Apps.Select(a => new AppTile
            {
                Id = a.Id,
                Name = a.Name,
                Description = a.Description,
                Icon = ParseIcon(a.Icon),
            }).ToList();
        }
        SubtitleText.Text = _state.Apps.Count == 0
            ? "Hali dastur qo‘shilmagan. Administrator ruxsat bergach, dasturlar shu yerda ko‘rinadi."
            : $"Bu kompyuterda {_state.Apps.Count} ta dasturdan foydalanish mumkin.";

        DeleteNote.Visibility = _state.DeleteMode.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteNoteText.Text = _state.DeleteMode == "recycle"
            ? $"Bu kompyuterda o‘chirilgan fayllar {_state.RecycleDays} kun saqlanadi. Adashib o‘chirsangiz, administratorga ayting: tiklab beradi."
            : "Bu kompyuterda himoyalangan papkalardagi fayllarni o‘chirib bo‘lmaydi. Kerak bo‘lsa, administratorga murojaat qiling.";
        AdminButton.Visibility = _state.HasExitPin ? Visibility.Visible : Visibility.Collapsed;
        HelpButton.IsEnabled = _agentConnected;
        FooterText.Text = _state.Version.Length == 0 ? "Kiosk"
            : $"Kiosk {_state.Version}." + (_state.AutoUpdate ? " Yangilanishlar avtomatik o‘rnatiladi." : "");
        RenderClockAndNotice();
    }

    private static Geometry ParseIcon(string name)
    {
        var geometry = Geometry.Parse(Icons.TryGetValue(name, out var data) ? data : Icons["app"]);
        geometry.Freeze();
        return geometry;
    }

    private void RenderClockAndNotice()
    {
        var now = DateTime.Now;
        TimeText.Text = now.ToString("HH:mm");
        DateText.Text = $"{Weekdays[(int)now.DayOfWeek]}, {now.Day}-{Months[now.Month - 1]}";

        string? title = null;
        var body = "";
        var showEnd = false;
        var utc = DateTime.UtcNow;
        if (_state.MaintenanceUntilUtc is { } until && until > utc)
        {
            title = "Xizmat rejimi yoqilgan";
            body = $"Cheklovlar vaqtincha olib tashlangan. {Math.Max(1, (int)Math.Ceiling((until - utc).TotalMinutes))} daqiqadan so‘ng o‘zi yopiladi.";
            showEnd = true;
        }
        else if (_state.NoticeKind is "reboot" or "shutdown" && _state.NoticeAtUtc is { } at && at > utc.AddSeconds(-5))
        {
            var seconds = Math.Max(0, (int)Math.Ceiling((at - utc).TotalSeconds));
            var action = _state.NoticeKind == "reboot" ? "qayta yuklanadi" : "o‘chadi";
            title = seconds >= 90 ? $"Kompyuter {(int)Math.Ceiling(seconds / 60d)} daqiqadan so‘ng {action}" : $"Kompyuter {seconds} soniyadan so‘ng {action}";
            body = "Buyruqni administrator yubordi. Ishingizni hozir saqlang.";
        }
        else if (_state.Updating)
        {
            title = "Kiosk yangilanmoqda";
            body = "Bir necha daqiqa davom etadi. Bu oyna o‘zi qayta ochiladi.";
        }

        NoticeBanner.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        NoticeTitle.Text = title ?? "";
        NoticeBody.Text = body;
        NoticeButton.Visibility = showEnd ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Foydalanuvchi amallari ----------
    private async void OnAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        if (!await _pipe.SendAsync(new IpcEnvelope { Type = "launch", AppId = id }))
        {
            ShowMessage("Dastur ochilmadi", "Kiosk xizmati javob bermayapti. Birozdan so‘ng qayta urinib ko‘ring yoki administratorga xabar bering.");
        }
    }

    private async void OnHelpClick(object sender, RoutedEventArgs e)
    {
        if (!await _pipe.SendAsync(new IpcEnvelope { Type = "help" }))
        {
            ShowMessage("So‘rov yuborilmadi", "Kiosk xizmati javob bermayapti. Administratorga boshqa yo‘l bilan murojaat qiling.");
        }
    }

    private async void OnEndMaintenanceClick(object sender, RoutedEventArgs e) =>
        await _pipe.SendAsync(new IpcEnvelope { Type = "endMaintenance" });

    private void ShowMessage(string title, string text)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        MessageOverlay.Visibility = Visibility.Visible;
        MessageCloseButton.Focus();
    }

    private void OnMessageCloseClick(object sender, RoutedEventArgs e) => MessageOverlay.Visibility = Visibility.Collapsed;

    // ---------- PIN ----------
    private void OnAdminClick(object sender, RoutedEventArgs e)
    {
        PinBox.Clear();
        PinError.Visibility = Visibility.Collapsed;
        PinSubmitButton.IsEnabled = true;
        PinOverlay.Visibility = Visibility.Visible;
        PinBox.Focus();
    }

    private void OnPinCancelClick(object sender, RoutedEventArgs e)
    {
        PinBox.Clear();
        PinOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnKeypadClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string digit } && PinBox.Password.Length < PinBox.MaxLength) PinBox.Password += digit;
    }

    private void OnKeypadBackClick(object sender, RoutedEventArgs e)
    {
        if (PinBox.Password.Length > 0) PinBox.Password = PinBox.Password[..^1];
    }

    private void OnKeypadClearClick(object sender, RoutedEventArgs e) => PinBox.Clear();

    private void OnPinKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnPinSubmitClick(sender, e);
        else if (e.Key == Key.Escape) OnPinCancelClick(sender, e);
    }

    private async void OnPinSubmitClick(object sender, RoutedEventArgs e)
    {
        var pin = PinBox.Password;
        if (pin.Length < 4)
        {
            ShowPinError("PIN kamida 4 ta raqamdan iborat.");
            return;
        }
        PinSubmitButton.IsEnabled = false;
        if (!await _pipe.SendAsync(new IpcEnvelope { Type = "adminExit", Pin = pin }))
        {
            ShowPinError("Kiosk xizmati javob bermayapti.");
            PinSubmitButton.IsEnabled = true;
        }
    }

    private void OnPinResult(bool ok, int retryAfterSec)
    {
        PinSubmitButton.IsEnabled = true;
        PinBox.Clear();
        if (ok)
        {
            PinOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        ShowPinError(retryAfterSec > 0
            ? $"Juda ko‘p noto‘g‘ri urinish. {retryAfterSec} soniyadan so‘ng qayta urinib ko‘ring."
            : "PIN noto‘g‘ri. Qayta kiriting.");
    }

    private void ShowPinError(string text)
    {
        PinError.Text = text;
        PinError.Visibility = Visibility.Visible;
    }

    // ---------- Ishlab turgan dasturni oldinga chiqarish ----------
    private static void ActivateWindowOf(List<int> pids)
    {
        var target = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains((int)pid)) return true;
            target = hwnd;
            return false;
        }, IntPtr.Zero);
        if (target == IntPtr.Zero) return;
        if (IsIconic(target)) ShowWindow(target, SwRestore);
        SetForegroundWindow(target);
    }

    private const uint GwOwner = 4;
    private const int SwRestore = 9;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
