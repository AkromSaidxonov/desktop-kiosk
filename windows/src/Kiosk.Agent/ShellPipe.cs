using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Kiosk.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>
/// Kiosk oynasi bilan aloqa (nomli kanal). Oyna foydalanuvchi huquqida ishlaydi va unga ishonilmaydi:
/// u faqat dastur identifikatorini yuboradi, yo'lni agent siyosatdan oladi; PIN ham shu yerda tekshiriladi.
/// </summary>
public sealed class ShellPipe : BackgroundService
{
    private readonly AgentOptions _options;
    private readonly AgentState _state;
    private readonly ILogger<ShellPipe> _log;
    private readonly List<Client> _clients = new();
    private int _pinFailures;
    private DateTime _pinLockedUntilUtc = DateTime.MinValue;

    public ShellPipe(AgentOptions options, AgentState state, ILogger<ShellPipe> log)
    {
        _options = options;
        _state = state;
        _log = log;
        _state.Changed += BroadcastState;
        _state.ChatReceived += (messages, replace) => Broadcast(new IpcEnvelope { Type = "chat", Chat = replace ? _state.ChatHistory : messages, Replace = replace });
        _state.MessageForShell += text => Broadcast(new IpcEnvelope { Type = "message", Text = text });
        // Ekranni faqat foydalanuvchi sessiyasidagi oyna tasvirga ola oladi (agent 0-sessiyada ishlaydi).
        _state.RemoteStartHandler = envelope =>
        {
            lock (_clients)
            {
                if (_clients.Count == 0) return false;
            }
            Broadcast(envelope);
            return true;
        };
        _state.RemoteStopRequested += sessionId => Broadcast(new IpcEnvelope { Type = "remoteStop", SessionId = sessionId });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(Ipc.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 16 * 1024, 16 * 1024, security);
                await server.WaitForConnectionAsync(stoppingToken);
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Kanal ochilmadi");
                try
                {
                    await Task.Delay(3000, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                server?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var client = new Client(pipe);
        try
        {
            // Faqat o'zimizning kiosk oynamiz ulanishi mumkin.
            if (!Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)
                || !Sessions.GetProcessPath((int)pid).Equals(AgentOptions.ShellExe, StringComparison.OrdinalIgnoreCase))
            {
                _log.LogWarning("Begona jarayon kanalga ulanmoqchi bo'ldi (pid {Pid})", pid);
                return;
            }
            lock (_clients) _clients.Add(client);
            await client.SendStateAsync(_state.ToShellState(), ct);
            await client.SendAsync(new IpcEnvelope { Type = "chat", Chat = _state.ChatHistory, Replace = true }, ct);

            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                if (line.Length == 0 || line.Length > 4096) continue;
                IpcEnvelope? request;
                try
                {
                    request = Json.Deserialize<IpcEnvelope>(line);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }
                if (request is not null) await HandleRequestAsync(client, request, ct);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Oyna yopildi.
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Kiosk oynasi so'rovida xatolik");
        }
        finally
        {
            lock (_clients) _clients.Remove(client);
            client.Dispose();
        }
    }

    private async Task HandleRequestAsync(Client client, IpcEnvelope request, CancellationToken ct)
    {
        switch (request.Type)
        {
            case "launch":
                await LaunchAsync(client, request.AppId ?? "", ct);
                break;
            case "help":
                _state.RaiseHelp();
                await client.SendAsync(new IpcEnvelope
                {
                    Type = "message",
                    Text = _state.Connected
                        ? "Yordam so'rovi administratorga yuborildi."
                        : "Server bilan aloqa yo'q. So'rov yuborilmadi, administratorga boshqa yo'l bilan murojaat qiling.",
                }, ct);
                break;
            case "adminExit":
                await client.SendAsync(CheckPin(request.Pin ?? ""), ct);
                break;
            case "endMaintenance":
                _state.SetMaintenanceUntil(null);
                break;
            case "chat":
            {
                var text = (request.Text ?? "").Trim();
                if (text.Length == 0) break;
                if (text.Length > 1000) text = text[..1000];
                if (_state.Connected) _state.SendChat(text);
                else await client.SendAsync(new IpcEnvelope { Type = "message", Text = "Server bilan aloqa yo'q. Xabar yuborilmadi." }, ct);
                break;
            }
        }
    }

    private async Task LaunchAsync(Client client, string appId, CancellationToken ct)
    {
        var session = Sessions.GetActive();
        if (session is null || !Sessions.SameUser(session.UserName, _options.KioskUser)) return;
        var policy = _state.Policy;
        var app = policy.AllowedApps.FirstOrDefault(a => a.Id == appId);
        if (app is null) return;

        // Dastur allaqachon ishlab turgan bo'lsa, ikkinchi nusxa ochilmaydi: oyna uni oldinga chiqaradi.
        var rules = new ProcessRules(policy, AgentOptions.InstallDir, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var running = Sessions.ProcessesInSession(session.Id)
            .Where(p => p.Path.Length > 0 && rules.FindApp(p.Path)?.Id == app.Id)
            .Select(p => p.Pid)
            .ToList();
        if (running.Count > 0)
        {
            await client.SendAsync(new IpcEnvelope { Type = "activate", Pids = running }, ct);
            return;
        }

        var path = ProcessRules.Normalize(app.Path);
        if (!File.Exists(path))
        {
            _log.LogWarning("Dastur fayli topilmadi: {Path}", path);
            await client.SendAsync(new IpcEnvelope { Type = "message", Text = $"«{app.Name}» bu kompyuterda topilmadi. Administratorga xabar bering." }, ct);
            return;
        }
        try
        {
            Sessions.StartInSession(session.Id, path, app.Args);
            _log.LogInformation("Dastur ochildi: {Name}", app.Name);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _log.LogWarning("Dastur ochilmadi: {Path}: {Message}", path, ex.Message);
            await client.SendAsync(new IpcEnvelope { Type = "message", Text = $"«{app.Name}» ochilmadi. Administratorga xabar bering." }, ct);
        }
    }

    /// <summary>5 ta noto'g'ri urinishdan keyin 60 soniya kutish.</summary>
    private IpcEnvelope CheckPin(string pin)
    {
        lock (_clients)
        {
            var now = DateTime.UtcNow;
            if (_pinLockedUntilUtc > now)
            {
                return new IpcEnvelope { Type = "pinResult", Ok = false, RetryAfterSec = (int)Math.Ceiling((_pinLockedUntilUtc - now).TotalSeconds) };
            }
            if (PinCrypto.Verify(pin, _state.Policy.ExitPinHash))
            {
                _pinFailures = 0;
                _state.SetMaintenanceUntil(now.AddMinutes(Math.Clamp(_options.MaintenanceMinutes, 1, 480)));
                _log.LogInformation("Xizmat rejimi PIN bilan ochildi");
                return new IpcEnvelope { Type = "pinResult", Ok = true };
            }
            _pinFailures++;
            _log.LogWarning("Noto'g'ri PIN ({Count}-urinish)", _pinFailures);
            if (_pinFailures >= 5)
            {
                _pinFailures = 0;
                _pinLockedUntilUtc = now.AddSeconds(60);
                return new IpcEnvelope { Type = "pinResult", Ok = false, RetryAfterSec = 60 };
            }
            return new IpcEnvelope { Type = "pinResult", Ok = false, RetryAfterSec = 0 };
        }
    }

    private void BroadcastState()
    {
        Client[] targets;
        lock (_clients) targets = _clients.ToArray();
        foreach (var client in targets)
        {
            _ = client.SendStateAsync(_state.ToShellState(), CancellationToken.None);
        }
    }

    private void Broadcast(IpcEnvelope envelope)
    {
        Client[] targets;
        lock (_clients) targets = _clients.ToArray();
        foreach (var client in targets)
        {
            _ = client.SendAsync(envelope, CancellationToken.None);
        }
    }

    private sealed class Client : IDisposable
    {
        private readonly NamedPipeServerStream _pipe;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        private string? _sentLogoHash;

        public Client(NamedPipeServerStream pipe) => _pipe = pipe;

        /// <summary>Logo (katta rasm) faqat shu oynaga hali yuborilmagan yoki o'zgargan bo'lsa qo'shiladi.</summary>
        public Task SendStateAsync(ShellState state, CancellationToken ct)
        {
            if (_sentLogoHash == state.LogoHash) state.Logo = null;
            else _sentLogoHash = state.LogoHash;
            return SendAsync(new IpcEnvelope { Type = "state", State = state }, ct);
        }

        public async Task SendAsync(IpcEnvelope envelope, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Serialize(envelope) + "\n");
            try
            {
                await _writeLock.WaitAsync(ct);
                try
                {
                    await _pipe.WriteAsync(bytes, ct);
                    await _pipe.FlushAsync(ct);
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // Oyna uzilgan: o'qish sikli uni ro'yxatdan chiqaradi.
            }
        }

        public void Dispose() => _pipe.Dispose();
    }
}
