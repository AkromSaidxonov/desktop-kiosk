using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Kiosk.Agent;

public sealed record SessionInfo(uint Id, string UserName, string Domain, bool Locked);

public sealed record SessionProcess(int Pid, string Path);

/// <summary>Faol (konsol) foydalanuvchi sessiyasi bilan ishlash. Agent SYSTEM nomidan 0-sessiyada ishlaydi.</summary>
internal static class Sessions
{
    /// <summary>Hozir ekran oldidagi sessiya. Hech kim kirmagan bo'lsa, UserName bo'sh.</summary>
    public static SessionInfo? GetActive()
    {
        var id = Native.WTSGetActiveConsoleSessionId();
        if (id == Native.NoSession) return null;
        var user = QueryString(id, Native.WtsUserName);
        var domain = QueryString(id, Native.WtsDomainName);
        return new SessionInfo(id, user, domain, IsLocked(id));
    }

    private static string QueryString(uint sessionId, int infoClass)
    {
        if (!Native.WTSQuerySessionInformationW(IntPtr.Zero, sessionId, infoClass, out var buffer, out _)) return "";
        try
        {
            return Marshal.PtrToStringUni(buffer) ?? "";
        }
        finally
        {
            Native.WTSFreeMemory(buffer);
        }
    }

    private static bool IsLocked(uint sessionId)
    {
        if (!Native.WTSQuerySessionInformationW(IntPtr.Zero, sessionId, Native.WtsSessionInfoEx, out var buffer, out var bytes)) return false;
        try
        {
            // WTSINFOEXW: Level (4 bayt) + 4 bayt tekislash (ichida 8 baytli maydonlar bor), keyin
            // WTSINFOEX_LEVEL1_W { SessionId (8), SessionState (12), SessionFlags (16), ... }.
            // 12-o'rindagi SessionState emas, 16-o'rindagi SessionFlags kerak: 0 = bloklangan, 1 = ochiq.
            if (bytes < 20) return false;
            return Marshal.ReadInt32(buffer, 16) == Native.WtsSessionStateLock;
        }
        finally
        {
            Native.WTSFreeMemory(buffer);
        }
    }

    /// <summary>Ekranni bloklaydi (sessiya uzilib, kirish ekrani chiqadi; dasturlar ishlab turadi).</summary>
    public static bool Disconnect(uint sessionId) => Native.WTSDisconnectSession(IntPtr.Zero, sessionId, false);

    public static bool Logoff(uint sessionId) => Native.WTSLogoffSession(IntPtr.Zero, sessionId, false);

    /// <summary>Dasturni foydalanuvchi sessiyasida, o'sha foydalanuvchi huquqi bilan ishga tushiradi.</summary>
    public static int StartInSession(uint sessionId, string exePath, string args)
    {
        if (!Native.WTSQueryUserToken(sessionId, out var userToken)) throw new Win32Exception(Marshal.GetLastWin32Error(), "WTSQueryUserToken");
        var primary = IntPtr.Zero;
        var environment = IntPtr.Zero;
        try
        {
            if (!Native.DuplicateTokenEx(userToken, Native.MaximumAllowed, IntPtr.Zero, Native.SecurityIdentification, Native.TokenPrimary, out primary))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateTokenEx");
            }
            if (!Native.CreateEnvironmentBlock(out environment, primary, false)) environment = IntPtr.Zero;

            var startup = new Native.STARTUPINFO { lpDesktop = @"winsta0\default" };
            startup.cb = Marshal.SizeOf<Native.STARTUPINFO>();
            var commandLine = new StringBuilder($"\"{exePath}\"");
            if (!string.IsNullOrWhiteSpace(args)) commandLine.Append(' ').Append(args);
            commandLine.EnsureCapacity(commandLine.Length + 2);

            var flags = Native.CreateNewConsole | (environment != IntPtr.Zero ? Native.CreateUnicodeEnvironment : 0);
            if (!Native.CreateProcessAsUserW(primary, exePath, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags,
                    environment, Path.GetDirectoryName(exePath), ref startup, out var info))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUser");
            }
            Native.CloseHandle(info.hThread);
            Native.CloseHandle(info.hProcess);
            return info.dwProcessId;
        }
        finally
        {
            if (environment != IntPtr.Zero) Native.DestroyEnvironmentBlock(environment);
            if (primary != IntPtr.Zero) Native.CloseHandle(primary);
            Native.CloseHandle(userToken);
        }
    }

    public static string GetProcessPath(int pid)
    {
        var handle = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return Native.QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : "";
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    /// <summary>Berilgan sessiyadagi jarayonlar va ularning .exe yo'llari (yo'li o'qilmaganlar bo'sh satr bilan).</summary>
    public static List<SessionProcess> ProcessesInSession(uint sessionId)
    {
        var result = new List<SessionProcess>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if ((uint)process.SessionId == sessionId) result.Add(new SessionProcess(process.Id, GetProcessPath(process.Id)));
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Jarayon shu orada tugagan.
            }
            finally
            {
                process.Dispose();
            }
        }
        return result;
    }

    public static bool Kill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>"DOMEN\foydalanuvchi" yoki "foydalanuvchi" ni nomning o'zi bo'yicha solishtiradi.</summary>
    public static bool SameUser(string sessionUser, string configured)
    {
        static string Bare(string name) => name.Contains('\\') ? name[(name.LastIndexOf('\\') + 1)..] : name;
        return sessionUser.Length > 0 && string.Equals(Bare(sessionUser), Bare(configured), StringComparison.OrdinalIgnoreCase);
    }
}
