using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kiosk.Shell;

/// <summary>
/// Asosiy ekranni tasvirga olib, JPEG ga siqadi. Faqat masofaviy sessiya davomida, agent buyrug'i bilan ishlaydi.
/// Bloklangan ekran va UAC oynasi (xavfsiz ish stoli) tasvirga tushmaydi: Windows bunga ruxsat bermaydi.
/// </summary>
internal sealed class ScreenCapture : IScreenSource
{
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const int CursorShowing = 1;
    private const int DiNormal = 3;

    private byte[] _pixels = Array.Empty<byte>();

    public CapturedFrame? Capture(int maxWidth, int quality, ulong lastHash)
    {
        var width = GetSystemMetrics(SmCxScreen);
        var height = GetSystemMetrics(SmCyScreen);
        if (width <= 0 || height <= 0) return null;

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        var memoryDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc == IntPtr.Zero || bitmap == IntPtr.Zero) return null;
            var previous = SelectObject(memoryDc, bitmap);
            var copied = BitBlt(memoryDc, 0, 0, width, height, screenDc, 0, 0, SrcCopy | CaptureBlt);
            if (copied) DrawCursor(memoryDc);
            SelectObject(memoryDc, previous);
            if (!copied) return null;

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (source.Format != PixelFormats.Bgr32 && source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
            {
                source = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
            }

            // O'zgarish bor-yo'qligini bilish uchun piksellardan namuna olib, xesh hisoblaymiz.
            var stride = source.PixelWidth * 4;
            var needed = stride * source.PixelHeight;
            if (_pixels.Length != needed) _pixels = new byte[needed]; // Har kadrda 8 MB ajratmaslik uchun qayta ishlatiladi.
            source.CopyPixels(_pixels, stride, 0);
            var hash = SampleHash(_pixels);
            if (hash == lastHash) return new CapturedFrame(null, width, height, hash);

            if (width > maxWidth)
            {
                var scale = (double)maxWidth / width;
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            }
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return new CapturedFrame(stream.ToArray(), width, height, hash);
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>FNV-1a: har 61-baytdan namuna (tez, o'zgarishni aniqlash uchun yetarli).</summary>
    private static ulong SampleHash(byte[] pixels)
    {
        var hash = 14695981039346656037UL;
        for (var i = 0; i < pixels.Length; i += 61)
        {
            hash ^= pixels[i];
            hash *= 1099511628211UL;
        }
        return hash == 0 ? 1 : hash;
    }

    /// <summary>BitBlt kursorni olmaydi: administrator qayerda turganini ko'rishi uchun uni ustidan chizamiz.</summary>
    private static void DrawCursor(IntPtr dc)
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || info.flags != CursorShowing || info.hCursor == IntPtr.Zero) return;
        DrawIconEx(dc, info.ptScreenPos.X, info.ptScreenPos.Y, info.hCursor, 0, 0, 0, IntPtr.Zero, DiNormal);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr dc, int left, int top, IntPtr icon, int width, int height, uint step, IntPtr brush, int flags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);
}
