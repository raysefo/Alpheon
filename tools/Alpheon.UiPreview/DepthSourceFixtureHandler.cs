using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Alpheon.UiPreview;

// Explicit local E2E transport. It is never registered by the production application.
public sealed class DepthSourceFixtureHandler : HttpMessageHandler
{
    private static readonly string[] Modes = ["normal", "gap", "negative", "zero", "crossed", "wrong-symbol", "stale", "future", "regression", "conflict", "same", "rate", "oversize", "duplicate-price", "offtick", "reordered", "malformed"];
    private string mode = "normal";
    private int depthCalls;
    private long lastGoodId;
    private string? lastGoodBody;
    public ConcurrentQueue<DepthFixtureRequest> Requests { get; } = new();
    public string Mode => Volatile.Read(ref mode);
    public void SetMode(string next)
    {
        if (!Modes.Contains(next)) throw new ArgumentException("Bilinmeyen sentetik kaynak durumu.");
        Volatile.Write(ref mode, next);
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Get) throw new InvalidOperationException("Fixture yalnız public GET destekler.");
        var uri = request.RequestUri!;
        Requests.Enqueue(new(request.Method.Method, uri.PathAndQuery, DateTimeOffset.UtcNow));
        while (Requests.Count > 2048) Requests.TryDequeue(out _);
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x.Length > 1 ? Uri.UnescapeDataString(x[1]) : "");
        var symbol = query.GetValueOrDefault("symbol", "SOLUSDT");
        var tick = symbol == "BTCUSDT" ? .10m : .01m;
        var basis = symbol == "BTCUSDT" ? 60000m : symbol == "ETHUSDT" ? 3000m : 100m;
        HttpResponseMessage Reply(string text, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        if (uri.AbsolutePath == "/fapi/v1/exchangeInfo")
            return Task.FromResult(Reply(JsonSerializer.Serialize(new { symbols = new[] { "BTCUSDT", "ETHUSDT", "SOLUSDT" }.Select(s => new { symbol = s, status = "TRADING", contractType = "PERPETUAL", quoteAsset = "USDT", filters = new[] { new { filterType = "PRICE_FILTER", tickSize = s == "BTCUSDT" ? "0.10" : "0.01" } } }) })));
        if (uri.AbsolutePath == "/fapi/v1/aggTrades")
        {
            var start = query.TryGetValue("fromId", out var cursor) ? long.Parse(cursor, CultureInfo.InvariantCulture) : 1;
            var count = start == 1 ? 1000 : 1;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var trades = Enumerable.Range(0, count).Select(i => new { a = start + i, T = now - (count - i) * 100, p = (basis + ((start + i) % 30 - 15) * tick).ToString("0.########", CultureInfo.InvariantCulture), q = "2.5", m = (start + i) % 2 == 0, s = symbol });
            return Task.FromResult(Reply(JsonSerializer.Serialize(trades)));
        }
        if (uri.AbsolutePath != "/fapi/v1/depth") return Task.FromResult(Reply("{}", HttpStatusCode.NotFound));
        var call = Interlocked.Increment(ref depthCalls); var currentMode = Mode;
        if (currentMode == "gap") return Task.FromResult(Reply("{}", HttpStatusCode.ServiceUnavailable));
        if (currentMode == "rate") { var response = Reply("{}", HttpStatusCode.TooManyRequests); response.Headers.RetryAfter = new(TimeSpan.FromSeconds(4)); return Task.FromResult(response); }
        if (currentMode == "oversize") return Task.FromResult(Reply(new string(' ', 65537)));
        if (currentMode == "malformed") return Task.FromResult(Reply("{invalid"));
        var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (currentMode == "same" && lastGoodBody is not null)
        {
            var same = JsonNode.Parse(lastGoodBody)!.AsObject(); same["E"] = time; same["T"] = time - 1;
            return Task.FromResult(Reply(same.ToJsonString()));
        }
        var midpoint = basis + (call % 7 - 3) * tick;
        string[][] Side(bool bid) => Enumerable.Range(1, 50).Select(i => new[] { (midpoint + (bid ? -i : i) * tick).ToString("0.########", CultureInfo.InvariantCulture), ((i + call % 11) * (bid ? 2m : 3m)).ToString(CultureInfo.InvariantCulture) }).ToArray();
        var bids = Side(true); var asks = Side(false);
        if (currentMode == "negative") bids[0][1] = "-1";
        if (currentMode == "zero") bids[0][1] = "0";
        if (currentMode == "crossed") asks[0][0] = bids[0][0];
        if (currentMode == "duplicate-price") bids[1][0] = bids[0][0];
        if (currentMode == "reordered") Array.Reverse(bids);
        if (currentMode == "offtick") bids[0][0] = (decimal.Parse(bids[0][0], CultureInfo.InvariantCulture) + tick / 2).ToString("0.########", CultureInfo.InvariantCulture);
        if (currentMode == "stale") time -= 60000;
        if (currentMode == "future") time += 60000;
        var id = currentMode == "regression" ? 1 : currentMode == "conflict" ? lastGoodId : 10000 + call;
        var body = JsonSerializer.Serialize(new { lastUpdateId = id, E = time, T = time - 1, bids, asks, symbol = currentMode == "wrong-symbol" ? "WRONG" : symbol });
        if (currentMode == "normal") { lastGoodId = id; lastGoodBody = body; }
        return Task.FromResult(Reply(body));
    }
}

public sealed record DepthFixtureRequest(string Method, string Path, DateTimeOffset At);
