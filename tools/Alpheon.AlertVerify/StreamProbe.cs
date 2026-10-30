using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Infrastructure.Services;

internal static class StreamProbe
{
    public static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var results = await Task.WhenAll(MarketFlowSymbols.Supported.Select(ReadAsync));
        await File.WriteAllTextAsync(Path.Combine(root, "public-stream.json"), JsonSerializer.Serialize(new
        {
            passed = results.All(x => x.Passed), at = DateTimeOffset.UtcNow, streams = results,
            boundary = "Read-only public Binance WebSocket with normal TLS. No SQL, account, order or Telegram connection."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(new { passed = results.All(x => x.Passed), streams = results.Select(x => new { x.Symbol, x.Passed, x.Frames, x.SequenceGaps, x.Failure }) }));
    }
    private static async Task<Result> ReadAsync(string symbol)
    {
        var url = new PriceAlertStreamOptions().StreamBaseUrl + '/' + symbol.ToLowerInvariant() + "@aggTrade";
        var samples = new List<JsonElement>();
        var timer = Stopwatch.StartNew(); long? previous = null; var gaps = 0; var count = 0; double maximumLag = 0;
        try
        {
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var socket = new ClientWebSocket(); await socket.ConnectAsync(new Uri(url), lifetime.Token);
            while (count < 40 && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                using var message = new MemoryStream(); var bytes = new byte[4096]; WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(new ArraySegment<byte>(bytes), lifetime.Token);
                    if (frame.MessageType != WebSocketMessageType.Text || message.Length + frame.Count > 16384) throw new InvalidDataException("Unexpected public frame");
                    message.Write(bytes, 0, frame.Count);
                } while (!frame.EndOfMessage);
                using var json = JsonDocument.Parse(message.ToArray()); var row = json.RootElement;
                var id = row.GetProperty("a").GetInt64(); var at = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("T").GetInt64());
                var received = DateTimeOffset.UtcNow; var lag = (received - at).TotalMilliseconds;
                if (row.GetProperty("e").GetString() != "aggTrade" || row.GetProperty("s").GetString() != symbol ||
                    !decimal.TryParse(row.GetProperty("p").GetString(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) || price <= 0 ||
                    lag > 15_000 || lag < -5000 || previous is not null && id <= previous) throw new InvalidDataException("Public source validation failed");
                if (previous is not null && id - previous != 1) gaps++;
                previous = id; count++; maximumLag = Math.Max(maximumLag, lag);
                if (samples.Count < 3) samples.Add(row.Clone());
            }
            socket.Abort();
            return new(symbol, url, count >= 5, count, gaps, maximumLag, timer.ElapsedMilliseconds, samples, null);
        }
        catch (Exception error) { return new(symbol, url, false, count, gaps, maximumLag, timer.ElapsedMilliseconds, samples, error.GetType().Name + ": " + error.Message); }
    }
    private sealed record Result(string Symbol, string Url, bool Passed, int Frames, int SequenceGaps, double MaximumSourceLagMs, long ElapsedMs, IReadOnlyList<JsonElement> Samples, string? Failure);
}
