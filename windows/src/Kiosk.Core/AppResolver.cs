using System.Text;

namespace Kiosk.Core;

/// <summary>
/// Siyosatdagi dastur yo'lini shu kompyuterdagi haqiqiy .exe ga aylantiradi.
/// To'liq yo'l o'z holicha qoladi; faqat fayl nomi berilgan bo'lsa (excel.exe), dastur kompyuterdan qidiriladi:
/// avval Windows ning "App Paths" ro'yxati, keyin ma'lum o'rnatish papkalari.
/// Fayl tizimi va registr tashqaridan beriladi, shuning uchun istalgan OT da sinaladi.
/// </summary>
public sealed class AppResolver
{
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _appPaths;
    private readonly string[] _programDirs;
    private readonly string _userProfile;

    /// <param name="appPathsLookup">Fayl nomi bo'yicha "App Paths" registridagi yo'l (bo'lmasa null).</param>
    /// <param name="programDirs">Program Files papkalari (64 va 32 bitli).</param>
    /// <param name="userProfile">Kiosk foydalanuvchisining profil papkasi (bo'lmasa bo'sh).</param>
    public AppResolver(Func<string, bool> fileExists, Func<string, string?> appPathsLookup, IEnumerable<string> programDirs, string userProfile)
    {
        _fileExists = fileExists;
        _appPaths = appPathsLookup;
        _programDirs = programDirs.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _userProfile = userProfile;
    }

    public static bool IsBareName(string path) => path.Length > 0 && path.IndexOfAny(new[] { '\\', '/', ':' }) < 0;

    /// <summary>Haqiqiy yo'l; dastur bu kompyuterda topilmasa null.</summary>
    public string? Resolve(string policyPath)
    {
        var path = ProcessRules.Normalize(policyPath);
        if (path.Length == 0) return null;
        if (!IsBareName(path)) return path;

        var registered = ProcessRules.Normalize(_appPaths(path));
        if (registered.Length > 0 && !IsBareName(registered) && _fileExists(registered)) return registered;
        foreach (var candidate in Candidates(path))
        {
            if (_fileExists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Siyosatning shu kompyuterga moslangan nusxasi: yo'llar to'liq, topilmagan dasturlar chiqarib tashlangan.</summary>
    public Policy Apply(Policy policy)
    {
        var apps = new List<AllowedApp>();
        foreach (var app in policy.AllowedApps)
        {
            var resolved = Resolve(app.Path);
            if (resolved is null) continue;
            apps.Add(new AllowedApp { Id = app.Id, Name = app.Name, Description = app.Description, Path = resolved, Args = app.Args, Icon = app.Icon });
        }
        var copy = Json.Deserialize<Policy>(Json.Serialize(policy)) ?? new Policy();
        copy.AllowedApps = apps;
        return copy;
    }

    private IEnumerable<string> Candidates(string exeName)
    {
        var name = exeName.ToLowerInvariant();
        var relative = new List<string>();
        switch (name)
        {
            case "excel.exe":
            case "winword.exe":
            case "powerpnt.exe":
            case "outlook.exe":
            case "msaccess.exe":
                foreach (var version in new[] { "Office16", "Office15", "Office14" })
                {
                    relative.Add($@"Microsoft Office\root\{version}\{exeName}");
                    relative.Add($@"Microsoft Office\{version}\{exeName}");
                }
                break;
            case "chrome.exe":
                relative.Add($@"Google\Chrome\Application\{exeName}");
                break;
            case "msedge.exe":
                relative.Add($@"Microsoft\Edge\Application\{exeName}");
                break;
            case "firefox.exe":
                relative.Add($@"Mozilla Firefox\{exeName}");
                break;
            case "telegram.exe":
                relative.Add($@"Telegram Desktop\{exeName}");
                break;
        }
        foreach (var dir in _programDirs)
        {
            foreach (var rel in relative) yield return Combine(dir, rel);
        }
        if (_userProfile.Length == 0) yield break;
        if (name == "telegram.exe") yield return Combine(_userProfile, $@"AppData\Roaming\Telegram Desktop\{exeName}");
        if (name == "chrome.exe") yield return Combine(_userProfile, $@"AppData\Local\Google\Chrome\Application\{exeName}");
    }

    private static string Combine(string dir, string relative) => dir.TrimEnd('\\') + "\\" + relative;
}

/// <summary>
/// Windows yorlig'i (.lnk) qaysi faylga olib borishini o'qiydi (MS-SHLLINK formatining LinkInfo qismi).
/// "Pusk" menyusidagi yorliqlardan o'rnatilgan dasturlar ro'yxatini tuzish uchun. COM ishlatilmaydi.
/// </summary>
public static class LnkReader
{
    private const int HeaderSize = 0x4C;

    /// <summary>Yorliq ko'rsatgan lokal fayl yo'li; aniqlab bo'lmasa (reklama yorlig'i, tarmoq yo'li, buzilgan fayl) null.</summary>
    public static string? ReadTarget(byte[] data)
    {
        try
        {
            if (data.Length < HeaderSize || BitConverter.ToInt32(data, 0) != HeaderSize) return null;
            var flags = BitConverter.ToUInt32(data, 0x14);
            var offset = HeaderSize;
            if ((flags & 0x1) != 0) // HasLinkTargetIDList
            {
                if (offset + 2 > data.Length) return null;
                offset += 2 + BitConverter.ToUInt16(data, offset);
            }
            if ((flags & 0x2) == 0) return null; // HasLinkInfo yo'q
            if (offset + 28 > data.Length) return null;

            var size = BitConverter.ToInt32(data, offset);
            var headerSize = BitConverter.ToInt32(data, offset + 4);
            var infoFlags = BitConverter.ToUInt32(data, offset + 8);
            if (size < 28 || offset + size > data.Length) return null;
            if ((infoFlags & 0x1) == 0) return null; // VolumeIDAndLocalBasePath yo'q: lokal fayl emas

            string basePath, suffix;
            if (headerSize >= 0x24)
            {
                basePath = ReadUnicode(data, offset, size, BitConverter.ToInt32(data, offset + 28));
                suffix = ReadUnicode(data, offset, size, BitConverter.ToInt32(data, offset + 32));
            }
            else
            {
                basePath = ReadAnsi(data, offset, size, BitConverter.ToInt32(data, offset + 16));
                suffix = ReadAnsi(data, offset, size, BitConverter.ToInt32(data, offset + 24));
            }
            var path = basePath + suffix;
            return path.Length >= 3 ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static string ReadAnsi(byte[] data, int start, int size, int relative)
    {
        if (relative <= 0 || relative >= size) return "";
        var from = start + relative;
        var end = from;
        while (end < start + size && data[end] != 0) end++;
        return Encoding.Latin1.GetString(data, from, end - from);
    }

    private static string ReadUnicode(byte[] data, int start, int size, int relative)
    {
        if (relative <= 0 || relative >= size) return "";
        var from = start + relative;
        var end = from;
        while (end + 1 < start + size && (data[end] != 0 || data[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(data, from, end - from);
    }
}
