using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Kiosk.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Avtomatik yangilanish: serverdan guruh kanalidagi eng yangi versiyani so'raydi, paketni yuklaydi,
/// SHA-256 va imzoni tekshiradi, so'ng alohida Kiosk.Updater jarayoniga topshiradi
/// (u xizmatni to'xtatib, fayllarni almashtiradi va muvaffaqiyatsiz bo'lsa eski versiyaga qaytaradi).
/// </summary>
public sealed class UpdateService : BackgroundService
{
    private static readonly string[] RequiredFiles = { @"Agent\Kiosk.Agent.exe", @"Shell\Kiosk.Shell.exe", @"Updater\Kiosk.Updater.exe" };

    private readonly AgentOptions _options;
    private readonly AgentState _state;
    private readonly ILogger<UpdateService> _log;
    private readonly SemaphoreSlim _signal = new(0, 1);
    private volatile bool _force;

    public UpdateService(AgentOptions options, AgentState state, ILogger<UpdateService> log)
    {
        _options = options;
        _state = state;
        _log = log;
        _state.UpdateRequested += force =>
        {
            if (force) _force = true;
            try
            {
                if (_signal.CurrentCount == 0) _signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); // Yuklanishdan keyin tarmoq tayyor bo'lishini kutamiz.
            Task? signal = null;
            while (!stoppingToken.IsCancellationRequested)
            {
                var force = _force;
                _force = false;
                try
                {
                    await CheckAsync(force, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _state.SetUpdating(false);
                    _log.LogWarning("Yangilanishni tekshirib bo'lmadi: {Message}", ex.Message);
                }
                signal ??= _signal.WaitAsync(stoppingToken);
                if (await Task.WhenAny(Task.Delay(TimeSpan.FromMinutes(30), stoppingToken), signal) == signal) signal = null;
                stoppingToken.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CheckAsync(bool force, CancellationToken ct)
    {
        if (!force && !_state.Policy.AutoUpdate) return;
        var token = AgentHttp.ReadToken();
        if (token is null || string.IsNullOrWhiteSpace(_options.ServerUrl)) return;

        using var http = AgentHttp.CreateClient(_options, token);
        using var response = await http.GetAsync("api/agent/releases/latest", ct);
        if (response.StatusCode == HttpStatusCode.NoContent) return;
        response.EnsureSuccessStatusCode();
        var latest = await response.Content.ReadFromJsonAsync<LatestRelease>(Json.Options, ct);
        if (latest is null || UpdateVerifier.CompareVersions(latest.Version, AgentOptions.Version) <= 0) return;

        Directory.CreateDirectory(AgentOptions.UpdatesDir);
        var failedMarker = Path.Combine(AgentOptions.UpdatesDir, $"failed-{latest.Version}.txt");
        if (File.Exists(failedMarker) && !force)
        {
            return; // Bu versiya avval o'rnatilmagan va orqaga qaytarilgan: administrator "Hozir Yangilash" bosmaguncha qayta urinmaymiz.
        }

        _log.LogInformation("Yangi versiya topildi: {Version} (joriy {Current})", latest.Version, AgentOptions.Version);
        var package = Path.Combine(AgentOptions.UpdatesDir, $"kiosk-{latest.Version}.zip");
        var partial = package + ".part";
        using (var download = await http.GetAsync(latest.Url.TrimStart('/'), HttpCompletionOption.ResponseHeadersRead, ct))
        {
            download.EnsureSuccessStatusCode();
            await using var file = File.Create(partial);
            await download.Content.CopyToAsync(file, ct);
        }
        File.Move(partial, package, overwrite: true);

        if (!UpdateVerifier.Sha256Hex(package).Equals(latest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(package);
            throw new InvalidDataException("Paketning SHA-256 xeshi mos kelmadi");
        }
        if (string.IsNullOrWhiteSpace(_options.UpdatePublicKeyPem))
        {
            if (!_options.AllowUnsignedUpdates)
            {
                File.Delete(package);
                throw new InvalidDataException("agent.json da UpdatePublicKeyPem yo'q: imzoni tekshirib bo'lmaydi, paket o'rnatilmadi");
            }
            _log.LogWarning("Imzo tekshirilmadi (AllowUnsignedUpdates yoqilgan)");
        }
        else if (!UpdateVerifier.VerifySignature(package, latest.Signature, _options.UpdatePublicKeyPem))
        {
            File.Delete(package);
            throw new InvalidDataException("Paket imzosi noto'g'ri: o'rnatilmadi");
        }

        var staging = Path.Combine(AgentOptions.UpdatesDir, "staging");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        ZipFile.ExtractToDirectory(package, staging);
        foreach (var required in RequiredFiles)
        {
            if (!File.Exists(Path.Combine(staging, required))) throw new InvalidDataException($"Paketda {required} yo'q");
        }

        // Updater o'zini ham almashtiradi, shuning uchun uning nusxasi alohida papkadan ishga tushiriladi.
        var runner = Path.Combine(AgentOptions.UpdatesDir, "runner");
        if (Directory.Exists(runner)) Directory.Delete(runner, recursive: true);
        CopyDirectory(Path.Combine(staging, "Updater"), runner);

        _state.SetUpdating(true);
        await Task.Delay(1500, ct); // "Yangilanmoqda" holati serverga va ekranga yetib borsin.
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(runner, "Kiosk.Updater.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = runner,
        };
        foreach (var arg in new[]
                 {
                     "--install-dir", AgentOptions.InstallDir, "--staging", staging, "--service", _options.ServiceName,
                     "--data-dir", AgentOptions.DataDir, "--version", latest.Version,
                 })
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start);
        _log.LogInformation("Yangilash jarayoni ishga tushdi: {Version}", latest.Version);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
        }
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
        }
    }
}
