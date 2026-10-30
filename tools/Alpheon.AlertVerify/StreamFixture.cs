using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Alpheon.Application;

internal static partial class AlertRunner
{
    private static void MapStreamFixture(WebApplication app, MarketFixture fixture)
    {
        app.Map("/market/ws/{stream}", async context =>
        {
            var stream = context.Request.RouteValues["stream"]?.ToString() ?? "";
            var symbol = stream.Replace("@aggTrade", "", StringComparison.Ordinal).ToUpperInvariant();
            if (!context.WebSockets.IsWebSocketRequest || !MarketFlowSymbols.IsSupported(symbol) || stream != symbol.ToLowerInvariant() + "@aggTrade")
            { context.Response.StatusCode = 400; return; }
            await fixture.AcceptAsync(context, symbol);
        });
        app.MapPost("/stream/auto", (StreamAuto input) => { fixture.AutoPublish = input.Enabled; return Results.Ok(); });
        app.MapPost("/stream/burst", async (StreamBurst input) => Results.Json(await fixture.BurstAsync(input.Symbol, input.Prices)));
        app.MapPost("/stream/frame", async (StreamFrame input) => Results.Json(await fixture.FrameAsync(input)));
        app.MapPost("/stream/disconnect", (StreamDisconnect input) => { fixture.Disconnect(input.Symbol); return Results.Ok(); });
        app.MapGet("/stream/state", () => Results.Json(fixture.StreamState()));
    }

    private sealed record StreamAuto(bool Enabled);
    private sealed record StreamBurst(string Symbol, decimal[] Prices);
    private sealed record StreamFrame(string Symbol, string Mode, decimal Price = 150m, int OffsetMs = 0);
    private sealed record StreamDisconnect(string Symbol);

    private sealed partial class MarketFixture
    {
        private readonly SemaphoreSlim publishing = new(1, 1);
        private readonly ConcurrentDictionary<long, StreamPeer> peers = new();
        private readonly ConcurrentQueue<object> streamLog = new();
        private readonly Dictionary<string, long> streamIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonElement> previousFrames = new(StringComparer.Ordinal);
        private long peerId;
        private Task? feed;
        private CancellationTokenSource? feedStop;
        public volatile bool AutoPublish = true;

        public void StartFeed(CancellationToken token)
        {
            feedStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            feed = FeedAsync(feedStop.Token);
        }
        public async Task StopFeedAsync()
        {
            if (feedStop is not null) await feedStop.CancelAsync();
            foreach (var peer in peers.Values) peer.Socket.Abort();
            if (feed is not null) await feed;
            feedStop?.Dispose();
        }
        private async Task FeedAsync(CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try { while (await timer.WaitForNextTickAsync(token)) if (AutoPublish) foreach (var symbol in peers.Values.Select(x => x.Symbol).Distinct()) await PublishCurrentAsync(symbol); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
        public async Task AcceptAsync(HttpContext context, string symbol)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var peer = new StreamPeer(Interlocked.Increment(ref peerId), symbol, socket);
            peers[peer.Id] = peer; Log(new { kind = "connect", peer.Id, symbol, at = DateTimeOffset.UtcNow });
            try
            {
                var buffer = new byte[128];
                while (socket.State == WebSocketState.Open)
                { var frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), context.RequestAborted); if (frame.MessageType == WebSocketMessageType.Close) break; }
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException or IOException) { }
            finally { peers.TryRemove(peer.Id, out _); socket.Abort(); Log(new { kind = "disconnect", peer.Id, symbol, at = DateTimeOffset.UtcNow }); }
        }
        public object StreamState() => new
        {
            autoPublish = AutoPublish,
            peers = peers.Values.Where(x => x.Socket.State == WebSocketState.Open).Select(x => new { x.Id, x.Symbol }).ToArray(),
            history = streamLog.ToArray()
        };
        private void Log(object item) { streamLog.Enqueue(item); while (streamLog.Count > 2000) streamLog.TryDequeue(out _); }
        public void Disconnect(string symbol) { foreach (var peer in peers.Values.Where(x => x.Symbol == symbol)) peer.Socket.Abort(); }
        public async Task PublishCurrentAsync(string symbol)
        {
            decimal price; string mode; lock (sync) { (price, mode) = data[symbol]; }
            await FrameAsync(new(symbol, mode == "ok" ? "valid" : mode, price));
        }
        public async Task<JsonElement[]> BurstAsync(string symbol, decimal[] prices)
        {
            if (prices.Length > 2000) throw new ArgumentException("Fixture burst too large");
            await publishing.WaitAsync();
            try
            {
                var rows = new List<JsonElement>();
                foreach (var price in prices) { var row = MakeFrame(symbol, price, 0); rows.Add(row); await SendAsync(symbol, row.GetRawText()); }
                return rows.ToArray();
            }
            finally { publishing.Release(); }
        }
        public async Task<JsonElement> FrameAsync(StreamFrame input)
        {
            await publishing.WaitAsync();
            try
            {
                var mode = input.Mode;
                if (mode is "500" or "429" or "empty") { Disconnect(input.Symbol); return JsonSerializer.SerializeToElement<object?>(null); }
                if (mode == "gap") streamIds[input.Symbol] = streamIds.GetValueOrDefault(input.Symbol, 1000) + 2;
                var row = mode is "duplicate" or "changed-duplicate" && previousFrames.TryGetValue(input.Symbol, out var previous)
                    ? previous : MakeFrame(input.Symbol, input.Price, input.OffsetMs);
                if (mode is "regressed" or "regressed-time" or "wrong-symbol" or "wrong-event" or "cm" or "bad-price" or "old" or "future" or "changed-duplicate")
                {
                    var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(row.GetRawText())!;
                    void Set(string key, object value) => values[key] = JsonSerializer.SerializeToElement(value);
                    if (mode == "regressed") Set("a", 0L);
                    if (mode == "regressed-time") Set("T", DateTimeOffset.UtcNow.AddSeconds(-2).ToUnixTimeMilliseconds());
                    if (mode == "wrong-symbol") Set("s", "WRONG");
                    if (mode == "wrong-event") Set("e", "depthUpdate");
                    if (mode == "cm") Set("st", 2);
                    if (mode == "bad-price") Set("p", "-1");
                    if (mode == "changed-duplicate") Set("p", input.Price.ToString(CultureInfo.InvariantCulture));
                    if (mode == "old") Set("T", DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
                    if (mode == "future") Set("T", DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds());
                    row = JsonSerializer.SerializeToElement(values);
                }
                var raw = mode == "invalid" ? "{" : mode == "huge" ? new string('x', 20_000) : row.GetRawText();
                await SendAsync(input.Symbol, raw, mode == "binary", mode == "fragmented");
                return row;
            }
            finally { publishing.Release(); }
        }
        private JsonElement MakeFrame(string symbol, decimal price, int offset)
        {
            var id = streamIds.GetValueOrDefault(symbol, 1000) + 1; streamIds[symbol] = id;
            var time = DateTimeOffset.UtcNow.AddMilliseconds(offset).ToUnixTimeMilliseconds();
            var row = JsonSerializer.SerializeToElement(new { e = "aggTrade", E = time, s = symbol, a = id, p = price.ToString(CultureInfo.InvariantCulture), q = "1", f = id * 10, l = id * 10, T = time, m = false, st = 1 });
            previousFrames[symbol] = row; return row;
        }
        private async Task SendAsync(string symbol, string raw, bool binary = false, bool split = false)
        {
            var bytes = Encoding.UTF8.GetBytes(raw); var type = binary ? WebSocketMessageType.Binary : WebSocketMessageType.Text;
            foreach (var peer in peers.Values.Where(x => x.Symbol == symbol && x.Socket.State == WebSocketState.Open))
            {
                try
                {
                    if (split) { var half = bytes.Length / 2; await peer.Socket.SendAsync(bytes.AsMemory(0, half), type, false, CancellationToken.None); await peer.Socket.SendAsync(bytes.AsMemory(half), type, true, CancellationToken.None); }
                    else await peer.Socket.SendAsync(bytes.AsMemory(), type, true, CancellationToken.None);
                }
                catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException) { peer.Socket.Abort(); }
            }
            Log(new { kind = "frame", symbol, bytes = bytes.Length, binary, split, at = DateTimeOffset.UtcNow });
        }
        private sealed record StreamPeer(long Id, string Symbol, WebSocket Socket);
    }
}
