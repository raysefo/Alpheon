using System.Collections.Concurrent;
using System.Text.Json;
using Alpheon.Application;

// Acceptance-only HTTP faults. No production endpoint, token or market override is added.
internal sealed class FlowStartFixture(string root)
{
    private string mode = "ok";
    private int calls, generation;
    private bool blockedStorage;
    private readonly ConcurrentQueue<Call> requests = new();
    public string RecordingRoot => Path.Combine(root, blockedStorage ? "blocked-flow-root" : "recordings");
    public object State => new { mode, calls, requests = requests.ToArray(), files = Directory.Exists(Path.Combine(root, "recordings"))
        ? Directory.GetFiles(Path.Combine(root, "recordings"), "*.jsonl", SearchOption.AllDirectories).Select(x => new { id = Path.GetFileNameWithoutExtension(x), bytes = new FileInfo(x).Length }).ToArray() : [] };

    public bool Configure(string value, bool storage)
    {
        if (value is not ("ok" or "once-503" or "always-503" or "once-timeout" or "always-timeout" or "slow" or "malformed" or "wrong-symbol" or "forbidden" or "rate-limit" or "redirect" or "oversize")) return false;
        Interlocked.Increment(ref generation); Interlocked.Exchange(ref calls, 0); requests.Clear(); mode = value; blockedStorage = storage;
        if (storage) File.WriteAllText(Path.Combine(root, "blocked-flow-root"), "Acceptance-only file-path collision");
        return true;
    }

    public async Task<IResult> MetadataAsync(HttpContext context)
    {
        var current = mode; var call = new Call { Attempt = Interlocked.Increment(ref calls), Generation = generation, Mode = current, At = DateTimeOffset.UtcNow };
        requests.Enqueue(call);
        try
        {
            if (current == "slow") await Task.Delay(3000, context.RequestAborted);
            if (current == "always-timeout" || current == "once-timeout" && call.Attempt == 1) await Task.Delay(15000, context.RequestAborted);
            call.Status = current switch
            {
                "always-503" => 503, "once-503" when call.Attempt == 1 => 503, "forbidden" => 403,
                "rate-limit" => 429, "redirect" => 302, _ => 200
            };
            if (current == "rate-limit") context.Response.Headers.RetryAfter = "45";
            if (current == "redirect") { context.Response.Headers.Location = "/untrusted-provider"; return Results.StatusCode(302); }
            if (call.Status != 200) return Results.Text("PRIVATE_PROVIDER_DETAIL_must_not_appear_in_UI_or_logs", statusCode: call.Status);
            if (current == "malformed") return Results.Text("{PRIVATE_PROVIDER_DETAIL", "application/json");
            if (current == "oversize") return Results.Text(new string('x', 4_000_001), "application/json");
            return Results.Json(new { symbols = MarketFlowSymbols.Supported.Select(s => new
            {
                symbol = current == "wrong-symbol" && s == "SOLUSDT" ? "OTHERUSDT" : s,
                status = "TRADING", contractType = "PERPETUAL", quoteAsset = "USDT", pricePrecision = 8,
                filters = new[] { new { filterType = "PRICE_FILTER", tickSize = s == "BTCUSDT" ? "0.10" : "0.01" } }
            }) });
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { call.Cancelled = true; throw; }
        finally { call.CompletedAt = DateTimeOffset.UtcNow; }
    }
    private sealed class Call
    {
        public int Attempt { get; init; }
        public int Generation { get; init; }
        public string Mode { get; init; } = "";
        public DateTimeOffset At { get; init; }
        public DateTimeOffset? CompletedAt { get; set; }
        public int Status { get; set; }
        public bool Cancelled { get; set; }
    }
}
