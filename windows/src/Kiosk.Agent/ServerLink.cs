using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Kiosk.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Kiosk.Agent;

/// <summary>Server bilan HTTP aloqasi uchun umumiy yordamchilar.</summary>
internal static class AgentHttp
{
    /// <summary>ServerCertificateSha256 berilgan bo'lsa, faqat shu barmoq izli sertifikat qabul qilinadi.</summary>
    public static bool ValidateCertificate(AgentOptions options, X509Certificate? certificate, System.Net.Security.SslPolicyErrors errors)
    {
        var pin = options.ServerCertificateSha256.Replace(":", "").Replace(" ", "");
        if (pin.Length == 0) return errors == System.Net.Security.SslPolicyErrors.None;
        if (certificate is null) return false;
        var actual = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
        return actual.Equals(pin, StringComparison.OrdinalIgnoreCase);
    }

    public static HttpClient CreateClient(AgentOptions options, string? token)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) => ValidateCertificate(options, cert, errors),
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri(options.ServerUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(30) };
        if (token is not null) client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static string? ReadToken()
    {
        try
        {
            return File.Exists(AgentOptions.TokenFile) ? File.ReadAllText(AgentOptions.TokenFile).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Serverga doimiy WebSocket ulanishi: siyosat va buyruqlarni qabul qiladi, holatni yuboradi.
/// Ulanishni har doim agent ochadi, shuning uchun kompyuterda kiruvchi port ochish shart emas.
/// Aloqa uzilsa, oxirgi saqlangan siyosat bilan ishlashda davom etadi va qayta ulanadi.
/// </summary>
public sealed class ServerLink : BackgroundService
{
    private readonly AgentOptions _options;
    private readonly AgentState _state;
    private readonly CommandRunner _runner;
    private readonly FileService _files;
    private readonly ILogger<ServerLink> _log;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _heartbeatSignal = new(0, 1);
    private readonly string _os = DescribeOs();
    private ClientWebSocket? _socket;

    public ServerLink(AgentOptions options, AgentState state, CommandRunner runner, FileService files, ILogger<ServerLink> log)
    {
        _options = options;
        _state = state;
        _runner = runner;
        _files = files;
        _log = log;
        _state.ChatOutgoing += text => _ = SendAsync(new { type = "chat", text }, CancellationToken.None);
        _state.InstalledAppsChanged += () => _ = SendAppsAsync(CancellationToken.None);
        _state.HelpRequested += () => _ = SendAsync(new { type = "helpRequest" }, CancellationToken.None);
        _state.RecycleChanged += () => _ = SendRecycleReportAsync(CancellationToken.None);
        _state.Changed += () =>
        {
            // Holat o'zgarsa, navbatdagi heartbeat kutilmasdan yuboriladi.
            try
            {
                if (_heartbeatSignal.CurrentCount == 0) _heartbeatSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = TimeSpan.FromSeconds(2);
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = backoff;
            try
            {
                if (string.IsNullOrWhiteSpace(_options.ServerUrl))
                {
                    _log.LogError("agent.json da ServerUrl berilmagan");
                    wait = TimeSpan.FromMinutes(1);
                }
                else
                {
                    var token = await EnsureTokenAsync(stoppingToken);
                    if (token is null)
                    {
                        wait = TimeSpan.FromSeconds(30);
                    }
                    else
                    {
                        _state.SetEnrolled(true);
                        await RunConnectionAsync(token, stoppingToken);
                        backoff = TimeSpan.FromSeconds(2); // Ulanish bo'lgan edi: keyingi urinish tez.
                        wait = backoff;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (UnauthorizedAccessException ex)
            {
                _log.LogError("Server tokenni rad etdi: {Message}", ex.Message);
                wait = TimeSpan.FromMinutes(5);
                // Kompyuter serverdagi ro'yxatdan chiqarilgan. O'rnatuvchi yangi kalit qoldirgan bo'lsa,
                // eski token o'chiriladi va kompyuter shu kalit bilan qaytadan ro'yxatdan o'tadi.
                if (File.Exists(AgentOptions.EnrollKeyFile))
                {
                    try
                    {
                        File.Delete(AgentOptions.TokenFile);
                        _state.SetEnrolled(false);
                        _log.LogInformation("Eski token o'chirildi: yangi kalit bilan qayta ro'yxatdan o'tiladi");
                        wait = TimeSpan.FromSeconds(3);
                    }
                    catch (IOException io)
                    {
                        _log.LogWarning("Eski tokenni o'chirib bo'lmadi: {Message}", io.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("Server bilan aloqa uzildi: {Message}", ex.Message);
                backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
            _state.SetConnected(false);
            try
            {
                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Token bo'lmasa, install.ps1 qoldirgan bir martalik kalit bilan ro'yxatdan o'tadi.</summary>
    private async Task<string?> EnsureTokenAsync(CancellationToken ct)
    {
        var token = AgentHttp.ReadToken();
        if (!string.IsNullOrEmpty(token)) return token;
        if (!File.Exists(AgentOptions.EnrollKeyFile))
        {
            _log.LogError("Qurilma ro'yxatdan o'tmagan va enroll.key topilmadi. install.ps1 ni -EnrollmentKey bilan qayta ishga tushiring.");
            return null;
        }
        var key = (await File.ReadAllTextAsync(AgentOptions.EnrollKeyFile, ct)).Trim();
        using var http = AgentHttp.CreateClient(_options, null);
        using var response = await http.PostAsJsonAsync("api/agent/enroll",
            new { enrollmentKey = key, hostname = Environment.MachineName, os = _os }, Json.Options, ct);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            _log.LogError("Ro'yxatdan o'tkazish kaliti noto'g'ri yoki muddati o'tgan");
            return null;
        }
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json.Options, ct);
        token = body.GetProperty("token").GetString();
        if (string.IsNullOrEmpty(token)) return null;
        Directory.CreateDirectory(AgentOptions.DataDir);
        await File.WriteAllTextAsync(AgentOptions.TokenFile, token, ct);
        File.Delete(AgentOptions.EnrollKeyFile);
        _log.LogInformation("Qurilma ro'yxatdan o'tdi");
        return token;
    }

    private async Task RunConnectionAsync(string token, CancellationToken ct)
    {
        var baseUri = new Uri(_options.ServerUrl.TrimEnd('/') + "/");
        var uri = new UriBuilder(new Uri(baseUri, "api/agent/ws")) { Scheme = baseUri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" }.Uri;

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.RemoteCertificateValidationCallback = (_, cert, _, errors) => AgentHttp.ValidateCertificate(_options, cert, errors);
        try
        {
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            await socket.ConnectAsync(uri, connectTimeout.Token);
        }
        catch (WebSocketException) when (socket.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            throw new UnauthorizedAccessException("401. Kompyuter serverdagi ro'yxatdan chiqarilgan bo'lishi mumkin.");
        }

        _socket = socket;
        _state.SetConnected(true);
        _log.LogInformation("Serverga ulandi: {Uri}", uri);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task heartbeat = Task.CompletedTask;
        try
        {
            await SendAsync(new { type = "hello", agentVersion = AgentOptions.Version, hostname = Environment.MachineName, os = _os }, ct);
            await SendRecycleReportAsync(ct);
            await SendAppsAsync(ct);
            heartbeat = HeartbeatLoopAsync(linked.Token);
            await ReceiveLoopAsync(socket, ct);
        }
        finally
        {
            _socket = null;
            linked.Cancel();
            try
            {
                await heartbeat;
            }
            catch (Exception)
            {
            }
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        Task? signal = null;
        while (!ct.IsCancellationRequested)
        {
            var status = _state.ToStatus();
            status.UptimeSec = Environment.TickCount64 / 1000;
            status.DiskFreeGb = SystemDriveFreeGb();
            status.Ip = LocalIp();
            await SendAsync(new { type = "heartbeat", status }, ct);
            // Bitta kutuvchi qayta ishlatiladi: har aylanishda yangisi ochilsa, signallar yo'qoladi.
            signal ??= _heartbeatSignal.WaitAsync(ct);
            if (await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(20), ct), signal) == signal) signal = null;
            ct.ThrowIfCancellationRequested();
            await Task.Delay(300, ct); // Ketma-ket o'zgarishlarni bitta xabarga yig'ish.
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) break;
            message.Write(buffer, 0, result.Count);
            if (message.Length > 1024 * 1024) throw new InvalidDataException("Juda katta xabar");
            if (!result.EndOfMessage) continue;
            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);
            try
            {
                HandleMessage(text, ct);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                _log.LogWarning("Serverdan tushunarsiz xabar: {Message}", ex.Message);
            }
        }
    }

    private void HandleMessage(string text, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "policy":
            {
                var policy = Json.Deserialize<Policy>(root.GetProperty("policy").GetRawText()) ?? new Policy();
                _state.SetPolicy(root.GetProperty("version").GetInt32(), root.GetProperty("deviceName").GetString() ?? "", policy);
                _log.LogInformation("Siyosat qabul qilindi (versiya {Version}, {Count} ta dastur)", _state.PolicyVersion, policy.AllowedApps.Count);
                break;
            }
            case "command":
            {
                var id = root.GetProperty("id").GetString() ?? "";
                var command = root.GetProperty("command").GetString() ?? "";
                var payload = root.TryGetProperty("payload", out var p) ? p.Clone() : default;
                var expired = root.TryGetProperty("expiresAt", out var e) && e.TryGetDateTimeOffset(out var at) && at < DateTimeOffset.UtcNow;
                _ = Task.Run(async () =>
                {
                    var (ok, resultMessage) = expired ? (false, "Buyruq muddati o'tgan.") : _runner.Run(command, payload);
                    if (resultMessage.Length > 400) resultMessage = resultMessage[..400]; // Server 500 belgidan uzun natijani qabul qilmaydi.
                    await SendAsync(new { type = "commandResult", id, ok, message = resultMessage }, ct);
                }, ct);
                break;
            }
            case "updateAvailable":
                _state.RaiseUpdate(false);
                break;
            case "remoteStart":
            {
                var sessionId = root.GetProperty("sessionId").GetString() ?? "";
                var ticket = root.GetProperty("ticket").GetString() ?? "";
                var wantControl = root.TryGetProperty("control", out var c) && c.ValueKind == JsonValueKind.True;
                var failure = StartRemote(sessionId, ticket, wantControl);
                if (failure is not null)
                {
                    _log.LogInformation("Masofaviy ekran boshlanmadi: {Reason}", failure);
                    _ = SendAsync(new { type = "remoteResult", sessionId, ok = false, message = failure }, ct);
                }
                break;
            }
            case "remoteStop":
                _state.RaiseRemoteStop(root.GetProperty("sessionId").GetString() ?? "");
                break;
            case "chat":
            {
                var messages = Json.Deserialize<List<ChatMessage>>(root.GetProperty("messages").GetRawText()) ?? new List<ChatMessage>();
                var replace = root.TryGetProperty("replace", out var r) && r.ValueKind == JsonValueKind.True;
                _state.AddChat(messages, replace);
                break;
            }
            case "fsList":
            {
                var reqId = root.GetProperty("reqId").GetString() ?? "";
                var path = root.GetProperty("path").GetString() ?? "";
                _ = Task.Run(async () =>
                {
                    var result = _files.List(path);
                    await SendAsync(new { type = "fsResult", reqId, ok = result.Ok, message = result.Message, path = result.Path, truncated = result.Truncated, entries = result.Entries }, ct);
                }, ct);
                break;
            }
            case "fsSend":
            {
                var reqId = root.GetProperty("reqId").GetString() ?? "";
                var path = root.GetProperty("path").GetString() ?? "";
                _ = Task.Run(async () =>
                {
                    var failure = await _files.SendAsync(reqId, path, ct);
                    if (failure is not null) await SendAsync(new { type = "fsResult", reqId, ok = false, message = failure }, ct);
                }, ct);
                break;
            }
        }
    }

    /// <summary>
    /// Kiosk oynasiga ekranni uzatishni buyuradi. Faqat kiosk foydalanuvchisi sessiyasi ko'rsatiladi:
    /// administrator yoki boshqa hisob kirgan bo'lsa, ekran uzatilmaydi. Muvaffaqiyatsiz bo'lsa, sabab qaytadi.
    /// </summary>
    private string? StartRemote(string sessionId, string ticket, bool wantControl)
    {
        var access = _state.Policy.RemoteAccess;
        if (access is not ("view" or "control")) return "Bu guruh siyosatida masofadan kirish o'chirilgan.";
        var session = Sessions.GetActive();
        if (session is null || session.UserName.Length == 0) return "Kompyuterga hech kim kirmagan.";
        if (!Sessions.SameUser(session.UserName, _options.KioskUser)) return "Kompyuterda kiosk foydalanuvchisi emas, boshqa hisob ishlamoqda.";
        if (session.Locked) return "Ekran bloklangan.";

        var baseUri = new Uri(_options.ServerUrl.TrimEnd('/') + "/");
        var scheme = baseUri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        var url = new UriBuilder(new Uri(baseUri, "api/remote/ws"))
        {
            Scheme = scheme,
            Query = $"session={Uri.EscapeDataString(sessionId)}&role=device&ticket={Uri.EscapeDataString(ticket)}",
        }.Uri.ToString();
        var started = _state.RemoteStartHandler?.Invoke(new IpcEnvelope
        {
            Type = "remoteStart",
            SessionId = sessionId,
            Url = url,
            CertPin = _options.ServerCertificateSha256,
            Control = wantControl && access == "control",
        }) ?? false;
        if (started) _log.LogInformation("Masofaviy ekran sessiyasi boshlandi ({Mode})", wantControl && access == "control" ? "boshqaruv" : "faqat ko'rish");
        return started ? null : "Kiosk oynasi ishlamayapti.";
    }

    private async Task SendAppsAsync(CancellationToken ct)
    {
        var apps = _state.InstalledApps;
        if (apps.Count > 0) await SendAsync(new { type = "apps", apps }, ct);
    }

    private async Task SendRecycleReportAsync(CancellationToken ct)
    {
        var report = _state.RecycleReportProvider?.Invoke();
        if (report is not null) await SendAsync(new { type = "recycleReport", report }, ct);
    }

    private async Task SendAsync(object message, CancellationToken ct)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json.Options);
        try
        {
            await _sendLock.WaitAsync(ct);
            try
            {
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // Ulanish uzilgan: qabul qilish sikli qayta ulanadi.
        }
    }

    private static double SystemDriveFreeGb()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            return root is null ? 0 : Math.Round(new DriveInfo(root).AvailableFreeSpace / 1024d / 1024d / 1024d, 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static string LocalIp()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var props = nic.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (var address in props.UnicastAddresses)
                {
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork) return address.Address.ToString();
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        return "";
    }

    /// <summary>Masalan "Windows 11 Pro 24H2". Ro'yxatga olish kitobi Windows 11 ni ham "Windows 10" deb yozadi.</summary>
    private static string DescribeOs()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = key?.GetValue("ProductName") as string ?? "Windows";
            var display = key?.GetValue("DisplayVersion") as string ?? "";
            if (Environment.OSVersion.Version.Build >= 22000) product = product.Replace("Windows 10", "Windows 11");
            return $"{product} {display}".Trim();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return "Windows";
        }
    }
}
