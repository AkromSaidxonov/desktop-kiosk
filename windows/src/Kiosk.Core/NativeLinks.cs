using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kiosk.Core;

/// <summary>
/// RecycleVault uchun fayl tizimi amallari: hard link yaratish va faylning yagona identifikatori.
/// Windows da kernel32, boshqa tizimlarda (faqat sinov uchun) libc ishlatiladi.
/// </summary>
public static class NativeLinks
{
    /// <summary>Mavjud faylga yangi nom yaratadi. Ikkala yo'l bitta diskda bo'lishi shart.</summary>
    public static bool CreateHardLink(string newLinkPath, string existingFile)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? CreateHardLinkW(newLinkPath, existingFile, IntPtr.Zero)
                : link(existingFile, newLinkPath) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// "disk:fayl-raqami" ko'rinishidagi identifikator: bitta faylning barcha nomlari uchun bir xil.
    /// Faylni ochib bo'lmasa (band, yo'q) yoki tizim qo'llamasa, null.
    /// </summary>
    public static string? FileIdentity(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info)
                ? $"{info.VolumeSerialNumber:x8}:{info.FileIndexHigh:x8}{info.FileIndexLow:x8}"
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateHardLinkW(string fileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("libc", SetLastError = true)]
    private static extern int link(string oldPath, string newPath);
}
