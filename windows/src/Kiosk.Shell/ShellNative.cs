using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kiosk.Shell;

/// <summary>Vazifalar panelida ko'rsatiladigan bitta dastur oynasi.</summary>
public sealed class DockItem
{
    public IntPtr Handle { get; init; }
    public string Title { get; init; } = "";
    public ImageSource? Icon { get; init; }
    public bool IsActive { get; init; }
    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>
/// Explorer o'rnini bosuvchi qobiq uchun Windows chaqiruvlari: ochiq oynalar ro'yxati, oynani oldinga chiqarish,
/// dastur belgisi (ikonka), ish maydoni (panel uchun joy) va kichraytirilgan oynalarni yashirish.
/// </summary>
internal static class ShellNative
{
    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly uint OwnProcessId = (uint)Environment.ProcessId;

    // ---------- Oynalar ----------

    /// <summary>Foydalanuvchi ochgan dastur oynalari (o'zimizning oynalar, yordamchi va ko'rinmas oynalar kirmaydi).</summary>
    public static List<DockItem> AppWindows()
    {
        var foreground = GetForegroundWindow();
        var result = new List<DockItem>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return true;
            if ((GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExToolWindow) != 0) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == OwnProcessId) return true;
            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var length = GetWindowTextLength(hwnd);
            if (length <= 0) return true;
            var title = new StringBuilder(length + 1);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.Length == 0) return true;
            result.Add(new DockItem { Handle = hwnd, Title = title.ToString(), Icon = IconOf(ProcessPath(pid), 32), IsActive = hwnd == foreground });
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>Oldingi oyna butun ekranni egallaganmi (masalan, taqdimot yoki video): shunda panel yashiriladi.</summary>
    public static bool ForegroundIsFullScreen(IntPtr ignore)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == ignore) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == OwnProcessId) return false;
        if (!GetWindowRect(hwnd, out var rect)) return false;
        return rect.Left <= 0 && rect.Top <= 0 && rect.Right >= GetSystemMetrics(SmCxScreen) && rect.Bottom >= GetSystemMetrics(SmCyScreen);
    }

    public static void Activate(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        SetForegroundWindow(hwnd);
    }

    public static void Minimize(IntPtr hwnd) => ShowWindow(hwnd, SwMinimize);

    public static bool IsForeground(IntPtr hwnd) => GetForegroundWindow() == hwnd;

    public static void ActivateProcessWindow(List<int> pids)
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
        if (target != IntPtr.Zero) Activate(target);
    }

    /// <summary>Oyna bosilganda fokusni olmaydi va Alt+Tab ro'yxatida ko'rinmaydi (panel uchun).</summary>
    public static void MakeNoActivate(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style | WsExNoActivate | WsExToolWindow));
    }

    // ---------- Ish maydoni ----------

    /// <summary>Ekran pastidan panel uchun joy ajratadi: kattalashtirilgan dasturlar panelni yopmaydi.</summary>
    public static void ReserveBottom(int pixels)
    {
        var area = new Rect32 { Left = 0, Top = 0, Right = GetSystemMetrics(SmCxScreen), Bottom = GetSystemMetrics(SmCyScreen) - pixels };
        SystemParametersInfo(SpiSetWorkArea, 0, ref area, SpifSendChange);
    }

    /// <summary>Explorer bo'lmaganda kichraytirilgan oynalar ekran burchagida qolib ketadi: ularni yashiramiz.</summary>
    public static void HideMinimizedWindows()
    {
        var metrics = new MinimizedMetrics { Size = (uint)Marshal.SizeOf<MinimizedMetrics>() };
        if (!SystemParametersInfo(SpiGetMinimizedMetrics, metrics.Size, ref metrics, 0)) return;
        metrics.Arrange |= ArwHide;
        SystemParametersInfo(SpiSetMinimizedMetrics, metrics.Size, ref metrics, 0);
    }

    // ---------- Belgilar ----------

    /// <summary>.exe faylining belgisi. Topilmasa null (chaqiruvchi o'rniga chizilgan belgi ko'rsatadi).</summary>
    public static ImageSource? IconOf(string exePath, int size)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        var key = exePath + "|" + size;
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        ImageSource? image = null;
        var handles = new IntPtr[1];
        try
        {
            if (PrivateExtractIcons(exePath, 0, size, size, handles, null, 1, 0) > 0 && handles[0] != IntPtr.Zero)
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                image = source;
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or ExternalException)
        {
            image = null;
        }
        finally
        {
            if (handles[0] != IntPtr.Zero) DestroyIcon(handles[0]);
        }
        IconCache[key] = image;
        return image;
    }

    private static string ProcessPath(uint pid)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return "";
        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : "";
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // ---------- P/Invoke ----------

    private const uint GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const long WsExNoActivate = 0x08000000;
    private const int SwRestore = 9;
    private const int SwMinimize = 6;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const int DwmwaCloaked = 14;
    private const uint SpiSetWorkArea = 0x002F;
    private const uint SpiGetMinimizedMetrics = 0x002B;
    private const uint SpiSetMinimizedMetrics = 0x002C;
    private const uint SpifSendChange = 0x0002;
    private const int ArwHide = 0x0008;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinimizedMetrics
    {
        public uint Size;
        public int Width, HorizontalGap, VerticalGap, Arrange;
    }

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

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref Rect32 value, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref MinimizedMetrics value, uint flags);

    [DllImport("user32.dll", EntryPoint = "PrivateExtractIconsW", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
