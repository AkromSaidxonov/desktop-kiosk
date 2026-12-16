using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kiosk.Shell;

/// <summary>
/// Masofaviy sessiya davomida ekranning yuqorisida doim ko'rinib turadigan belgi:
/// foydalanuvchi ekrani ko'rilayotganini yoki boshqarilayotganini bilishi kerak.
/// </summary>
internal sealed class RemoteIndicator : Window
{
    public RemoteIndicator(bool control)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E)),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 8, 16, 8),
            Child = new TextBlock
            {
                Text = control ? "Administrator bu kompyuterni masofadan boshqarmoqda" : "Administrator bu kompyuter ekranini ko‘rmoqda",
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
            },
        };
        Loaded += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            Top = SystemParameters.WorkArea.Top + 8;
        };
    }
}
