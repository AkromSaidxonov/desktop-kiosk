using System.Net.Http.Headers;
using Kiosk.Core;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Administrator uchun fayl brauzeri: papka ro'yxatini beradi va so'ralgan faylni serverga oqim qilib yuboradi.
/// Agent LocalSystem nomidan ishlaydi, shuning uchun kompyuterdagi barcha lokal fayllarni ko'ra oladi.
/// Faqat o'qiydi: bu yerdan fayl yozilmaydi va o'chirilmaydi. Har bir yuborish logga yoziladi.
/// </summary>
public sealed class FileService
{
    private const int MaxEntries = 2000;

    private readonly AgentOptions _options;
    private readonly ILogger<FileService> _log;

    public FileService(AgentOptions options, ILogger<FileService> log)
    {
        _options = options;
        _log = log;
    }

    public sealed record Listing(bool Ok, string Message, string Path, bool Truncated, List<FsEntry> Entries);

    /// <summary>Bo'sh yo'l: disklar ro'yxati. Aks holda papka tarkibi (avval papkalar, keyin fayllar).</summary>
    public Listing List(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                var drives = DriveInfo.GetDrives()
                    .Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
                    .Select(d => new FsEntry { Name = d.Name, Dir = true })
                    .ToList();
                return new Listing(true, "", "", false, drives);
            }
            var dir = LocalPath(path);
            if (dir is null) return Fail("Faqat lokal disklardagi papkalar ko'rsatiladi.");
            if (!Directory.Exists(dir)) return Fail("Papka topilmadi.");

            var entries = new List<FsEntry>();
            var truncated = false;
            var info = new DirectoryInfo(dir);
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            foreach (var item in info.EnumerateFileSystemInfos("*", options))
            {
                if (entries.Count >= MaxEntries)
                {
                    truncated = true;
                    break;
                }
                if (item.Name.Length > 260) continue;
                var isDir = (item.Attributes & FileAttributes.Directory) != 0;
                entries.Add(new FsEntry
                {
                    Name = item.Name,
                    Dir = isDir,
                    Size = isDir ? 0 : SafeLength(item),
                    Modified = SafeTime(item),
                });
            }
            entries = entries.OrderByDescending(e => e.Dir).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return new Listing(true, "", dir, truncated, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return Fail(Clip(ex.Message));
        }
    }

    /// <summary>Faylni serverga yuboradi. Muvaffaqiyatli bo'lsa null, aks holda foydalanuvchiga ko'rsatiladigan sabab.</summary>
    public async Task<string?> SendAsync(string requestId, string path, CancellationToken ct)
    {
        var file = LocalPath(path);
        if (file is null) return "Faqat lokal disklardagi fayllar yuboriladi.";
        var token = AgentHttp.ReadToken();
        if (token is null) return "Qurilma ro'yxatdan o'tmagan.";
        try
        {
            if (!File.Exists(file)) return "Fayl topilmadi.";
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
            using var http = AgentHttp.CreateClient(_options, token);
            using var content = new StreamContent(stream, 81920);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/agent/files/" + Uri.EscapeDataString(requestId)) { Content = content };
            request.Headers.Add("X-File-Size", stream.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _log.LogInformation("Administrator so'rovi bilan fayl yuborilmoqda: {Path} ({Size} bayt)", file, stream.Length);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            // 404: administrator yuklab olishni bekor qilgan yoki so'rov eskirgan; bu xato emas.
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            _log.LogWarning("Fayl yuborilmadi: {Path}: {Message}", file, ex.Message);
            return Clip(ex.Message);
        }
    }

    /// <summary>"C:\..." ko'rinishidagi to'liq lokal yo'l; tarmoq (\\server) va nisbiy yo'llar rad etiladi.</summary>
    private static string? LocalPath(string path)
    {
        var p = path.Trim().Replace('/', '\\');
        if (p.Length < 3 || p[1] != ':' || p[2] != '\\' || !char.IsAsciiLetter(p[0])) return null;
        if (p.IndexOfAny(new[] { '"', '<', '>', '|', '?', '*' }) >= 0) return null;
        try
        {
            var full = Path.GetFullPath(p);
            return full.Length >= 3 && full[1] == ':' ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static long SafeLength(FileSystemInfo item)
    {
        try
        {
            return item is FileInfo file ? file.Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static string SafeTime(FileSystemInfo item)
    {
        try
        {
            return item.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or ArgumentOutOfRangeException)
        {
            return "";
        }
    }

    private static Listing Fail(string message) => new(false, message, "", false, new List<FsEntry>());

    private static string Clip(string value) => value.Length <= 280 ? value : value[..280];
}
