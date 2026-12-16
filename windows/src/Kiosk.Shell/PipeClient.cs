using System.IO;
using System.IO.Pipes;
using System.Text;
using Kiosk.Core;

namespace Kiosk.Shell;

/// <summary>Agent bilan nomli kanal orqali aloqa. Uzilsa, o'zi qayta ulanadi.</summary>
internal sealed class PipeClient
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeClientStream? _pipe;

    /// <summary>Fon oqimida chaqiriladi: qabul qiluvchi Dispatcher orqali UI ga o'tishi kerak.</summary>
    public event Action<IpcEnvelope>? Received;
    public event Action<bool>? ConnectionChanged;

    public void Start() => _ = Task.Run(RunAsync);

    public void Stop() => _stop.Cancel();

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", Ipc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(3000, ct);
                _pipe = pipe;
                ConnectionChanged?.Invoke(true);
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line is null) break;
                    if (line.Length == 0) continue;
                    try
                    {
                        var envelope = Json.Deserialize<IpcEnvelope>(line);
                        if (envelope is not null) Received?.Invoke(envelope);
                    }
                    catch (System.Text.Json.JsonException)
                    {
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Agent hali ishga tushmagan yoki qayta ishga tushmoqda.
            }
            _pipe = null;
            ConnectionChanged?.Invoke(false);
            try
            {
                await Task.Delay(2000, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async Task<bool> SendAsync(IpcEnvelope envelope)
    {
        var pipe = _pipe;
        if (pipe is null || !pipe.IsConnected) return false;
        var bytes = Encoding.UTF8.GetBytes(Json.Serialize(envelope) + "\n");
        await _writeLock.WaitAsync();
        try
        {
            await pipe.WriteAsync(bytes);
            await pipe.FlushAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
