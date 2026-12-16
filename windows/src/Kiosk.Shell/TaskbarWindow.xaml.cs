using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Kiosk.Shell;

/// <summary>
/// Ekran pastidagi panel (Windows vazifalar paneli o'rnida): ochiq dasturlar orasida almashish,
/// dasturlar ro'yxatiga qaytish, suhbat, yordam va soat. Doim ko'rinadi; faqat biror dastur
/// butun ekranni egallaganda (taqdimot, video) yashirinadi.
/// </summary>
public partial class TaskbarWindow : Window
{
    public const double BarHeight = 52;

    private readonly MainWindow _main;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private string _itemsKey = "";
    private bool _closing;

    public TaskbarWindow(MainWindow main)
    {
        InitializeComponent();
        _main = main;
        SourceInitialized += (_, _) =>
        {
            ShellNative.MakeNoActivate(this);
            Place();
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            ShellNative.ReserveBottom((int)Math.Round(BarHeight * scale));
            ShellNative.HideMinimizedWindows();
        };
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Refresh();
            _timer.Start();
        };
    }

    public void AllowClose()
    {
        _closing = true;
        _timer.Stop();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing) e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>Aloqa holati va o'qilmagan xabarlar sonini yangilaydi (MainWindow chaqiradi).</summary>
    public void SetStatus(bool online, string text, int unread, bool agentConnected)
    {
        ConnText.Text = text;
        var tone = online ? "GreenBrush" : "Label2Brush";
        ConnText.SetResourceReference(TextBlock.ForegroundProperty, tone);
        ConnDot.SetResourceReference(Shape.StrokeProperty, tone);
        if (online) ConnDot.SetResourceReference(Shape.FillProperty, tone);
        else ConnDot.Fill = Brushes.Transparent;
        ChatBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChatBadgeText.Text = unread > 9 ? "9+" : unread.ToString();
        HelpButton.IsEnabled = agentConnected;
    }

    public void SetClock(string time, string date)
    {
        TimeText.Text = time;
        DateText.Text = date;
    }

    private void Place()
    {
        Left = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Top = SystemParameters.PrimaryScreenHeight - BarHeight;
        Height = BarHeight;
    }

    private void Refresh()
    {
        var mainHandle = new WindowInteropHelper(_main).Handle;
        var hide = ShellNative.ForegroundIsFullScreen(mainHandle);
        if (hide && IsVisible) Hide();
        else if (!hide && !IsVisible)
        {
            Show();
            Place();
        }
        if (hide) return;

        var items = ShellNative.AppWindows();
        var key = string.Join("|", items.Select(i => $"{i.Handle}:{i.Title}:{i.IsActive}"));
        if (key == _itemsKey) return;
        _itemsKey = key;
        WindowsList.ItemsSource = items;
    }

    private void OnWindowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: IntPtr handle }) return;
        // Oldinda turgan oynaning tugmasi bosilsa, u kichrayadi; aks holda oldinga chiqadi.
        if (ShellNative.IsForeground(handle)) ShellNative.Minimize(handle);
        else ShellNative.Activate(handle);
        _itemsKey = "";
        Refresh();
    }

    private void OnHomeClick(object sender, RoutedEventArgs e) => _main.ShowDesktop();

    private void OnChatClick(object sender, RoutedEventArgs e) => _main.OpenChat();

    private void OnHelpClick(object sender, RoutedEventArgs e) => _main.RequestHelp();
}
