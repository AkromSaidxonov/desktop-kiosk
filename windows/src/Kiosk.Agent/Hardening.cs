using System.Security.Principal;
using Microsoft.Win32;

namespace Kiosk.Agent;

/// <summary>
/// Kiosk foydalanuvchisining ro'yxatga olish kitobidagi (HKEY_USERS\SID) cheklovlar.
/// Bu kalitlar Windows ning barcha nashrlarida ishlaydi (Home ham). Faqat kiosk foydalanuvchisiga ta'sir qiladi.
/// </summary>
internal static class Hardening
{
    private const string PoliciesSystem = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string PoliciesExplorer = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string PoliciesCmd = @"Software\Policies\Microsoft\Windows\System";
    private const string Winlogon = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";

    private static readonly (string Key, string Name, int Value)[] Restrictions =
    {
        (PoliciesSystem, "DisableTaskMgr", 1),
        (PoliciesSystem, "DisableRegistryTools", 1),
        (PoliciesSystem, "DisableChangePassword", 1),
        (PoliciesExplorer, "NoRun", 1),
        (PoliciesExplorer, "NoWinKeys", 1),
        (PoliciesExplorer, "NoControlPanel", 1),
        (PoliciesExplorer, "NoViewContextMenu", 1),
        (PoliciesExplorer, "NoTrayContextMenu", 1),
        (PoliciesExplorer, "NoFolderOptions", 1),
        (PoliciesCmd, "DisableCMD", 1),
    };

    public static string? ResolveSid(string userName, string domain)
    {
        try
        {
            var account = string.IsNullOrEmpty(domain) ? new NTAccount(userName) : new NTAccount(domain, userName);
            return ((SecurityIdentifier)account.Translate(typeof(SecurityIdentifier))).Value;
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            return null;
        }
    }

    /// <summary>
    /// restrict=true: cheklovlarni yozadi; false: olib tashlaydi (xizmat rejimi yoki siyosatda o'chirilgan).
    /// Foydalanuvchi profili yuklanmagan bo'lsa (tizimga kirmagan), false qaytaradi.
    /// </summary>
    public static bool Apply(string sid, bool restrict)
    {
        using var root = Registry.Users.OpenSubKey(sid, writable: true);
        if (root is null) return false;
        foreach (var (key, name, value) in Restrictions)
        {
            if (restrict)
            {
                using var sub = root.CreateSubKey(key, writable: true);
                sub.SetValue(name, value, RegistryValueKind.DWord);
            }
            else
            {
                using var sub = root.OpenSubKey(key, writable: true);
                sub?.DeleteValue(name, throwOnMissingValue: false);
            }
        }
        return true;
    }

    /// <summary>
    /// Kiosk foydalanuvchisi kirganda Explorer o'rniga kiosk oynasi ochilsin. Keyingi kirishdan kuchga kiradi.
    /// shellExe=null: standart qobiqqa (Explorer) qaytaradi.
    /// </summary>
    public static bool SetShell(string sid, string? shellExe)
    {
        using var root = Registry.Users.OpenSubKey(sid, writable: true);
        if (root is null) return false;
        using var key = root.CreateSubKey(Winlogon, writable: true);
        if (shellExe is null) key.DeleteValue("Shell", throwOnMissingValue: false);
        else if (!string.Equals(key.GetValue("Shell") as string, shellExe, StringComparison.OrdinalIgnoreCase)) key.SetValue("Shell", shellExe, RegistryValueKind.String);
        return true;
    }
}
