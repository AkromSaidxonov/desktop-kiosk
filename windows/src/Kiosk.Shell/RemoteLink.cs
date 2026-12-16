using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kiosk.Shell;

/// <summary>Bitta ekran kadri. Jpeg null bo'lsa, ekran oldingi kadrdan beri o'zgarmagan.</summary>
internal sealed record CapturedFrame(byte[]? Jpeg, int Width, int Height, ulong Hash);

internal interface IScreenSource
{
    /// <summary>Ekranni tasvirga oladi. Olib bo'lmasa (masalan, xavfsiz ish stoli ochiq), null.</summary>
    CapturedFrame? Capture(int maxWidth, int quality, ulong lastHash);
}

internal interface IInputSink
{
    void Move(double x, double y);
    void Button(int button, bool down, double x, double y);
    void Wheel(int delta, double x, double y);
    void Key(int virtualKey, bool down);
    /// <summary>Sessiya tugaganda bosilgan holda qolgan tugmalarni qo'yib yuboradi.</summary>
    void ReleaseAll();
}

/// <summary>
/// Masofaviy ekran sessiyasi: serverga WebSocket orqali ulanib, ekran kadrlarini (JPEG) yuboradi va
/// administratorning sichqoncha/klaviatura hodisalarini qabul qiladi. Sessiyani faqat agent boshlay oladi
/// (bir martalik chipta bilan); oyna o'zi hech qachon ulanmaydi.
/// </summary>
internal static class RemoteLink
{
    private const int MaxWidth = 1600;
    private const int JpegQuality = 55;

    public static async Task RunAsync(string url, string certPin, bool control, IScreenSource screen, IInputSink input, CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        var pin = (certPin ?? "").Replace(":", "").Replace(" ", "");
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (pin.Length == 0) return errors == System.Net.Security.SslPolicyErrors.None;
            return certificate is not null
                   && Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).Equals(pin, StringComparison.OrdinalIgnoreCase);
        };

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(15));
                await socket.ConnectAsync(new Uri(url), connect.Token);
            }
            var sender = SendFramesAsync(socket, screen, linked.Token);
            var receiver = ReceiveInputAsync(socket, control, input, linked.Token);
            await Task.WhenAny(sender, receiver);
            linked.Cancel();
            await Task.WhenAll(Swallow(sender), Swallow(receiver));
        }
        finally
        {
            input.ReleaseAll();
            if (socket.State == WebSocketState.Open)
            {
                try
                {
                    using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", closing.Token);
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }

    private static async Task Swallow(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private static async Task SendFramesAsync(ClientWebSocket socket, IScreenSource screen, CancellationToken ct)
    {
        ulong lastHash = 0;
        int width = 0, height = 0;
        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            var frame = screen.Capture(MaxWidth, JpegQuality, lastHash);
            if (frame is null)
            {
                await Task.Delay(500, ct);
                continue;
            }
            if (frame.Width != width || frame.Height != height)
            {
                width = frame.Width;
                height = frame.Height;
                var info = JsonSerializer.SerializeToUtf8Bytes(new { type = "info", width, height });
                await socket.SendAsync(info, WebSocketMessageType.Text, true, ct);
            }
            if (frame.Jpeg is not null)
            {
                // SendAsync tarmoq sekin bo'lsa kutadi: kadrlar navbatga yig'ilmaydi, tezlik o'zi moslashadi.
                await socket.SendAsync(frame.Jpeg, WebSocketMessageType.Binary, true, ct);
                lastHash = frame.Hash;
            }
            await Task.Delay(frame.Jpeg is not null ? 120 : 200, ct);
        }
    }

    private static async Task ReceiveInputAsync(ClientWebSocket socket, bool control, IInputSink input, CancellationToken ct)
    {
        var buffer = new byte[4096];
        while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return;
            // Hodisalar kichik: bitta bo'lakka sig'magan yoki matn bo'lmagan xabar tashlab yuboriladi.
            if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage)
            {
                while (!result.EndOfMessage) result = await socket.ReceiveAsync(buffer, ct);
                continue;
            }
            if (!control) continue;
            try
            {
                using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
                Apply(doc.RootElement, input);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
            }
        }
    }

    /// <summary>Faqat ma'lum turdagi hodisalar bajariladi; koordinatalar 0..1 oralig'iga qisiladi.</summary>
    private static void Apply(JsonElement e, IInputSink input)
    {
        static double Unit(JsonElement e, string name) => Math.Clamp(e.GetProperty(name).GetDouble(), 0, 1);
        switch (e.GetProperty("t").GetString())
        {
            case "move":
                input.Move(Unit(e, "x"), Unit(e, "y"));
                break;
            case "down":
            case "up":
                var button = e.GetProperty("b").GetInt32();
                if (button is >= 0 and <= 2) input.Button(button, e.GetProperty("t").GetString() == "down", Unit(e, "x"), Unit(e, "y"));
                break;
            case "wheel":
                input.Wheel(Math.Clamp(e.GetProperty("dy").GetInt32(), -1200, 1200), Unit(e, "x"), Unit(e, "y"));
                break;
            case "key":
                var vk = e.GetProperty("vk").GetInt32();
                if (vk is >= 1 and <= 254) input.Key(vk, e.GetProperty("down").GetBoolean());
                break;
        }
    }
}
