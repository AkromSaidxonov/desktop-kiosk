using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kiosk.Core;
using Microsoft.Win32;

namespace Kiosk.Shell;

/// <summary>Dastur plitkasi: dasturning o'z belgisi (bo'lsa) yoki chizilgan belgi.</summary>
public sealed class AppTile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public ImageSource? Image { get; init; }
    public Geometry Glyph { get; init; } = Geometry.Empty;
    public Visibility ImageVisibility => Image is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GlyphVisibility => Image is null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Suhbatdagi bitta xabar ko'rinishi.</summary>
public sealed class ChatBubble
{
    public string Text { get; init; } = "";
    public string Meta { get; init; } = "";
    public HorizontalAlignment Alignment { get; init; }
    public Brush Fill { get; init; } = Brushes.Transparent;
    public Brush Ink { get; init; } = Brushes.Black;
}

/// <summary>
/// Kiosk oynasi. Ruxsat etilgan dasturlar, kompaniya logosi, xabarlar va
/// administrator bilan suhbat shu yerda; ochiq dasturlar orasida almashish pastdagi panel (TaskbarWindow) orqali.
/// O'zi hech narsani ishga tushirmaydi va cheklamaydi: agentdan holatni oladi, tanlovni agentga yuboradi.
/// </summary>
public partial class MainWindow : Window
{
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
        ["table"] = "M4,5 H20 V19 H4 Z M4,10 H20 M4,14.5 H20 M9.5,5 V19",
        ["slides"] = "M4,5 H20 V16 H4 Z M12,16 V20 M8,20 H16 M10,8.5 L14.5,10.5 L10,12.5 Z",
        ["chat"] = "M4,5 H20 V16 H9 L4,20 Z",
    };

    private static readonly string[] Weekdays = { "Yakshanba", "Dushanba", "Seshanba", "Chorshanba", "Payshanba", "Juma", "Shanba" };
    private static readonly string[] Months = { "yanvar", "fevral", "mart", "aprel", "may", "iyun", "iyul", "avgust", "sentabr", "oktabr", "noyabr", "dekabr" };

    private static readonly string SettingsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimKiosk");
    private static readonly string ModeFile = Path.Combine(SettingsDir, "mode.txt");

    private readonly PipeClient _pipe = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<ChatMessage> _chat = new();
    private ShellState _state = new();
    private TaskbarWindow? _dock;
    private bool _agentConnected;
    private bool _sessionEnding;
    private string _appsKey = "";
    private string _logoHash = "";
    private int _unread;
    private bool _haveState;
    /// <summary>"kiosk": to'liq ekran va pastki panel; "desktop": Windows ish stoli yonida oddiy oyna.</summary>
    private string _mode = "";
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
        Application.Current.SessionEnding += (_, _) =>
        {
            _sessionEnding = true;
            _dock?.AllowClose();
        };
        _clock.Tick += (_, _) => RenderClockAndNotice();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        // Oxirgi ma'lum rejim: agent javob berguncha oyna noto'g'ri ko'rinishda ochilib qolmasligi uchun.
        ApplyMode(ReadSavedMode());
        Loaded += (_, _) =>
        {
            Render();
            _clock.Start();
            _pipe.Start();
        };
    }

    // Kiosk oynasini Alt+F4 bilan yopib bo'lmaydi. Agent uni kerak bo'lganda o'zi to'xtatadi;
    // Windows dan chiqish yoki o'chirish paytida esa yopilishga ruxsat beriladi.
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_sessionEnding)
        {
            e.Cancel = true;
            if (_mode == "desktop") WindowState = WindowState.Minimized; // Ish stoli rejimida "yopish" oynani yig'adi.
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        StopRemote();
        _pipe.Stop();
        _dock?.AllowClose();
        base.OnClosed(e);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Dispatcher.InvokeAsync(() =>
        {
            Theme.Apply();
            RenderChat();
        });
    }

    // ---------- Panel (TaskbarWindow) chaqiradigan amallar ----------

    /// <summary>Dasturlar ro'yxatini (ish stolini) oldinga chiqaradi.</summary>
    public void ShowDesktop()
    {
        if (WindowState == WindowState.Minimized) WindowState = _mode == "desktop" ? WindowState.Normal : WindowState.Maximized;
        Activate();
        ShellNative.Activate(new WindowInteropHelper(this).Handle);
    }

    public void OpenChat()
    {
        ShowDesktop();
        ChatPanel.Visibility = Visibility.Visible;
        _unread = 0;
        Render();
        ChatScroll.ScrollToEnd();
        ChatInput.Focus();
    }

    public async void RequestHelp()
    {
        if (!await _pipe.SendAsync(new IpcEnvelope { Type = "help" }))
        {
            ShowMessage("So‘rov yuborilmadi", "Kiosk xizmati javob bermayapti. Administratorga boshqa yo‘l bilan murojaat qiling.");
        }
    }

    // ---------- Ish rejimi ----------
    private static string ReadSavedMode()
    {
        try
        {
            return File.Exists(ModeFile) && File.ReadAllText(ModeFile).Trim() == "desktop" ? "desktop" : "kiosk";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "kiosk";
        }
    }

    /// <summary>
    /// kiosk: oyna butun ekranni egallaydi va pastda o'z paneli turadi.
    /// desktop: Windows ish stoli va vazifalar paneli ishlaydi; bu oyna oddiy, yig'ib qo'yiladigan oyna bo'lib qoladi.
    /// </summary>
    private void ApplyMode(string mode)
    {
        mode = mode == "desktop" ? "desktop" : "kiosk";
        if (mode == _mode) return;
        _mode = mode;
        try
        {
            Directory.CreateDirectory(SettingsDir);
            File.WriteAllText(ModeFile, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Saqlanmasa, keyingi ochilishda agent javobidan olinadi.
        }

        var desktop = mode == "desktop";
        if (desktop)
        {
            if (_dock is not null)
            {
                _dock.AllowClose();
                _dock = null;
                ShellNative.ReserveBottom(0); // Panel uchun ajratilgan joy qaytariladi.
            }
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanMinimize;
            ShowInTaskbar = true;
            Title = "TIM Kiosk";
            Width = Math.Min(1000, SystemParameters.WorkArea.Width);
            Height = Math.Min(720, SystemParameters.WorkArea.Height);
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
            Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2;
            RootPanel.Margin = new Thickness(0);
            WindowState = WindowState.Minimized;
        }
        else
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            RootPanel.Margin = new Thickness(0, 0, 0, TaskbarWindow.BarHeight);
            WindowState = WindowState.Maximized;
            _dock = new TaskbarWindow(this);
            _dock.Show();
        }
        ChatOpenButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
        HelpOpenButton.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnChatOpenClick(object sender, RoutedEventArgs e) => OpenChat();

    private void OnHelpOpenClick(object sender, RoutedEventArgs e) => RequestHelp();

    // ---------- Agentdan kelgan xabarlar ----------
    private void OnEnvelope(IpcEnvelope envelope)
    {
        switch (envelope.Type)
        {
            case "state" when envelope.State is not null:
                _state = envelope.State;
                _haveState = true;
                Render();
                break;
            case "message" when !string.IsNullOrWhiteSpace(envelope.Text):
                ShowMessage("Xabar", envelope.Text!);
                break;
            case "pinResult":
                OnPinResult(envelope.Ok == true, envelope.RetryAfterSec ?? 0);
                break;
            case "activate" when envelope.Pids is { Count: > 0 }:
                ShellNative.ActivateProcessWindow(envelope.Pids);
                break;
            case "remoteStart" when !string.IsNullOrEmpty(envelope.Url):
                StartRemote(envelope.Url!, envelope.CertPin ?? "", envelope.Control == true);
                break;
            case "remoteStop":
                StopRemote();
                break;
            case "chat" when envelope.Chat is not null:
                OnChat(envelope.Chat, envelope.Replace == true);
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

    // ---------- Ko'rinish ----------
    private void Render()
    {
        if (_haveState) ApplyMode(_state.ShellMode);
        CompanyText.Text = _state.CompanyName.Length > 0 ? _state.CompanyName : "Kiosk";
        DeviceNameText.Text = _state.DeviceName.Length > 0 ? _state.DeviceName : Environment.MachineName;
        RenderLogo();

        var online = _agentConnected && _state.Connected;
        var connection = !_agentConnected ? "Kiosk xizmati javob bermayapti"
            : !_state.Enrolled ? "Ro‘yxatdan o‘tmagan"
            : online ? "Serverga ulangan" : "Server bilan aloqa yo‘q";
        _dock?.SetStatus(online, connection, _unread, _agentConnected);

        var key = string.Join("|", _state.Apps.Select(a => $"{a.Id}:{a.Name}:{a.Description}:{a.Icon}:{a.ExePath}"));
        if (key != _appsKey)
        {
            _appsKey = key;
            AppsList.ItemsSource = _state.Apps.Select(a => new AppTile
            {
                Id = a.Id,
                Name = a.Name,
                Description = a.Description,
                Image = ShellNative.IconOf(a.ExePath, 64),
                Glyph = ParseIcon(a.Icon),
            }).ToList();
        }
        SubtitleText.Text = _state.Apps.Count == 0
            ? "Bu kompyuterda ruxsat etilgan dastur topilmadi. Administrator ruxsat bergach yoki dastur o‘rnatilgach, shu yerda ko‘rinadi."
            : _mode == "desktop" ? "Ruxsat etilgan dasturlar. Ularning yorliqlari ish stolida ham turadi."
            : "Dasturni ochish uchun ustiga bosing. Ochiq dasturlar pastdagi panelda turadi.";

        DeleteNote.Visibility = _state.DeleteMode.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteNoteText.Text = _state.DeleteMode == "recycle"
            ? $"Bu kompyuterda o‘chirilgan fayllar {_state.RecycleDays} kun saqlanadi. Adashib o‘chirsangiz, administratorga ayting: tiklab beradi."
            : "Bu kompyuterda himoyalangan papkalardagi fayllarni o‘chirib bo‘lmaydi. Kerak bo‘lsa, administratorga murojaat qiling.";
        AdminButton.Visibility = _state.HasExitPin ? Visibility.Visible : Visibility.Collapsed;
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

    /// <summary>Logo katta bo'lgani uchun agent uni faqat o'zgarganda yuboradi; LogoHash mos bo'lsa, avvalgi rasm qoladi.</summary>
    private void RenderLogo()
    {
        if (_state.LogoHash.Length == 0)
        {
            _logoHash = "";
            LogoImage.Source = null;
            LogoImage.Visibility = Visibility.Collapsed;
            return;
        }
        if (_state.LogoHash == _logoHash || string.IsNullOrEmpty(_state.Logo)) return;
        try
        {
            var comma = _state.Logo.IndexOf(',');
            var bytes = Convert.FromBase64String(_state.Logo[(comma + 1)..]);
            LogoImage.Source = LoadImage(bytes, decodeHeight: 144);
            LogoImage.Visibility = Visibility.Visible;
            _logoHash = _state.LogoHash;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException or ArgumentException)
        {
            LogoImage.Visibility = Visibility.Collapsed;
        }
    }

    private static BitmapImage LoadImage(byte[] bytes, int decodeHeight = 0)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(bytes);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeHeight > 0) image.DecodePixelHeight = decodeHeight;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void RenderClockAndNotice()
    {
        var now = DateTime.Now;
        var time = now.ToString("HH:mm");
        var date = $"{Weekdays[(int)now.DayOfWeek]}, {now.Day}-{Months[now.Month - 1]}";
        TimeText.Text = time;
        DateText.Text = date;
        _dock?.SetClock(time, date);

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

    // ---------- Suhbat ----------
    private void OnChat(List<ChatMessage> messages, bool replace)
    {
        if (replace) _chat.Clear();
        foreach (var message in messages)
        {
            if (_chat.Any(m => m.Id == message.Id)) continue;
            _chat.Add(message);
            if (!replace && message.From == "admin" && ChatPanel.Visibility != Visibility.Visible) _unread++;
        }
        if (_chat.Count > 100) _chat.RemoveRange(0, _chat.Count - 100);
        RenderChat();
        Render();
        // Ish stoli rejimida panel va belgi yo'q: yangi xabar kelganda suhbat oynasi o'zi ochiladi.
        if (_mode == "desktop" && _unread > 0) OpenChat();
    }

    private void RenderChat()
    {
        var mineFill = (Brush)FindResource("AccentFillBrush");
        var theirFill = (Brush)FindResource("FillBrush");
        var label = (Brush)FindResource("LabelBrush");
        ChatList.ItemsSource = _chat.Select(m =>
        {
            var mine = m.From != "admin";
            var at = DateTime.TryParse(m.At, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed.ToLocalTime().ToString("dd.MM HH:mm") : "";
            return new ChatBubble
            {
                Text = m.Text,
                Meta = (mine ? "Siz" : "Administrator") + (at.Length > 0 ? " · " + at : ""),
                Alignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Fill = mine ? mineFill : theirFill,
                Ink = mine ? Brushes.White : label,
            };
        }).ToList();
        ChatEmpty.Visibility = _chat.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChatScroll.ScrollToEnd();
    }

    private void OnChatCloseClick(object sender, RoutedEventArgs e) => ChatPanel.Visibility = Visibility.Collapsed;

    private void OnChatKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnChatSendClick(sender, e);
        else if (e.Key == Key.Escape) ChatPanel.Visibility = Visibility.Collapsed;
    }

    private async void OnChatSendClick(object sender, RoutedEventArgs e)
    {
        var text = ChatInput.Text.Trim();
        if (text.Length == 0) return;
        ChatSendButton.IsEnabled = false;
        try
        {
            if (await _pipe.SendAsync(new IpcEnvelope { Type = "chat", Text = text })) ChatInput.Clear();
            else ShowMessage("Xabar yuborilmadi", "Kiosk xizmati javob bermayapti. Birozdan so‘ng qayta urinib ko‘ring.");
        }
        finally
        {
            ChatSendButton.IsEnabled = true;
            ChatInput.Focus();
        }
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

    private async void OnEndMaintenanceClick(object sender, RoutedEventArgs e) =>
        await _pipe.SendAsync(new IpcEnvelope { Type = "endMaintenance" });

    /// <summary>Xabar boshqa dastur ochiq turganda ham ko'rinishi kerak: ish stoli oldinga chiqadi.</summary>
    private void ShowMessage(string title, string text)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        MessageOverlay.Visibility = Visibility.Visible;
        if (IsLoaded) ShowDesktop();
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
}
