using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Kiosk.Shell;

/// <summary>
/// Yorug' va qorong'i ranglar. Ilova ichida alohida tugma yo'q: Windows sozlamasiga ergashadi.
/// Qiymatlar admin panel (admin/src/styles.css) bilan bir xil; matn juftliklari 4.5:1 dan yuqori.
/// </summary>
internal static class Theme
{
    private static readonly (string Key, string Light, string Dark)[] Colors =
    {
        ("BgBrush", "#F2F2F7", "#000000"),
        ("CellBrush", "#FFFFFF", "#1C1C1E"),
        ("LabelBrush", "#000000", "#FFFFFF"),
        ("Label2Brush", "#5F5F64", "#A8A8AF"),
        ("SepBrush", "#333C3C43", "#66787880"),
        ("FillBrush", "#1F787880", "#3D787880"),
        ("TintBrush", "#1F0071EC", "#3D0A84FF"),
        ("AccentTextBrush", "#0062CE", "#5AABFF"),
        ("AccentFillBrush", "#0071EC", "#0974DF"),
        ("GreenBrush", "#1B6E2E", "#30D158"),
        ("OrangeBrush", "#8F4A00", "#FF9F0A"),
        ("RedBrush", "#C4271D", "#FF6961"),
        ("NoticeBrush", "#FFF4E0", "#2B2110"),
    };

    public static void Apply()
    {
        var dark = IsDark();
        foreach (var (key, light, darkColor) in Colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : light));
            brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
    }

    private static bool IsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }
}
