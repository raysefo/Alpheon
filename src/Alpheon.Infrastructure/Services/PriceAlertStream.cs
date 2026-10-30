using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Alpheon.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed class PriceAlertStreamOptions
{
    public const string SectionName = "PriceAlerts";
    public string StreamBaseUrl { get; set; } = "wss://fstream.binance.com/market/ws";
    public int InactivityTimeoutSeconds { get; set; } = 15;
    public int ReconnectDelayMilliseconds { get; set; } = 1000;

    internal bool IsValid() => Uri.TryCreate(StreamBaseUrl, UriKind.Absolute, out var uri) &&
        (uri.Scheme == "wss" || uri.Scheme == "ws" && uri.IsLoopback) &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        InactivityTimeoutSeconds is >= 1 and <= 15 && ReconnectDelayMilliseconds is >= 100 and <= 30_000;
}

// A single ordered receive queue per active symbol. A full queue interrupts continuity; it never drops silently.
public sealed class PriceAlertStream(IOptions<PriceAlertStreamOptions> options, TimeProvider clock, ILogger<PriceAlertStream> logger)
{
    internal async Task RunAsync(string symbol, PriceAlertMonitor monitor, CancellationToken token)
    {
        if (!MarketFlowSymbols.IsSupported(symbol)) throw new ArgumentException("Desteklenmeyen coin çifti.", nameof(symbol));
        var settings = options.Value;
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await monitor.InterruptAsync(symbol, token);
                    using var socket = new ClientWebSocket();
                    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                    socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(10));
                        await socket.ConnectAsync(new Uri(settings.StreamBaseUrl.TrimEnd('/') + '/' + symbol.ToLowerInvariant() + "@aggTrade"), timeout.Token);
                    }
                    using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var channel = Channel.CreateBounded<PriceObservation>(new BoundedChannelOptions(128) { SingleReader = true, SingleWriter = true });
                    var receive = ReceiveAsync(socket, symbol, channel.Writer, TimeSpan.FromSeconds(settings.InactivityTimeoutSeconds), connection.Token);
                    var connectedAt = clock.GetUtcNow();
                    try
                    {
                        await foreach (var observation in channel.Reader.ReadAllAsync(token))
                        {
                            await monitor.ObserveAsync(symbol, observation, token);
                            if (clock.GetUtcNow() - connectedAt >= TimeSpan.FromSeconds(15)) failures = 0;
                        }
                        throw new WebSocketException("Fiyat akışı kapandı.");
                    }
                    finally
                    {
                        await connection.CancelAsync(); socket.Abort();
                        try { await receive; } catch (Exception) when (!token.IsCancellationRequested) { }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    await monitor.InterruptAsync(symbol, token);
                    var delay = TimeSpan.FromMilliseconds(Math.Min(30_000, settings.ReconnectDelayMilliseconds * Math.Pow(2, Math.Min(failures++, 6))));
                    logger.LogWarning("Anlık alarm akışı yeniden bağlanacak. Symbol: {Symbol}, Failure: {Failure}, DelayMs: {Delay}", symbol, error.GetType().Name, delay.TotalMilliseconds);
                    await Task.Delay(delay, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await monitor.InterruptAsync(symbol, cleanup.Token); } catch (OperationCanceledException) { }
        }
    }

    private async Task ReceiveAsync(ClientWebSocket socket, string symbol, ChannelWriter<PriceObservation> writer, TimeSpan idle, CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            var bytes = new byte[4096];
            while (!token.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(idle);
                using var message = new MemoryStream(); WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(new ArraySegment<byte>(bytes), timeout.Token);
                    if (frame.MessageType != WebSocketMessageType.Text) throw new InvalidDataException("Fiyat metin mesajı bekleniyor.");
                    if (message.Length + frame.Count > 16_384) throw new InvalidDataException("Fiyat mesajı çok büyük.");
                    await message.WriteAsync(bytes.AsMemory(0, frame.Count), token);
                } while (!frame.EndOfMessage);
                using var json = JsonDocument.Parse(message.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
                var row = json.RootElement;
                if (row.ValueKind != JsonValueKind.Object || row.GetProperty("e").GetString() != "aggTrade" || row.GetProperty("s").GetString() != symbol ||
                    row.TryGetProperty("st", out var type) && type.GetInt32() != 1) throw new InvalidDataException("Fiyat kaynağı doğrulanamadı.");
                var id = row.GetProperty("a").GetInt64();
                var at = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("T").GetInt64());
                var sent = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("E").GetInt64());
                var first = row.GetProperty("f").GetInt64(); var last = row.GetProperty("l").GetInt64();
                if (id < 0 || first < 0 || last < first || row.GetProperty("m").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    !decimal.TryParse(row.GetProperty("p").GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) ||
                    price is <= 0 or > 1_000_000_000_000m || price != decimal.Round(price, 8) ||
                    !decimal.TryParse(row.GetProperty("q").GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity) || quantity <= 0)
                    throw new InvalidDataException("Fiyat mesajı doğrulanamadı.");
                var now = clock.GetUtcNow();
                if (now - at > TimeSpan.FromSeconds(15) || at - now > TimeSpan.FromSeconds(5) ||
                    now - sent > TimeSpan.FromSeconds(15) || sent - now > TimeSpan.FromSeconds(5)) throw new InvalidDataException("Fiyat verisi güncel değil.");
                if (!writer.TryWrite(new(id, price, at, now))) throw new InvalidDataException("Fiyat akışı tamponu doldu.");
            }
        }
        catch (Exception error) { failure = error; }
        finally { writer.TryComplete(failure); }
    }
}
