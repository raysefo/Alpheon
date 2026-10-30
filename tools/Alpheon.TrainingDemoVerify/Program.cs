using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Infrastructure.Services;

// End-to-end service -> HTTP fixture containing captured real market data -> actual Python shared engine.
// Failure scenarios are defined in docs/product/REAL-DATA-DEMO-SCENARIOS.md before implementation.
var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var output = Path.Combine(repo, ".playwright-mcp/alpheon-real-data");
var payload = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(output, "market-input.json")))!;
var request = new TrainingMarketRequest("ETHUSDT", new(2026, 9, 1), 30, 1m);
var checks = new List<object>();
async Task Reject(string name, TrainingMarketRequest input, JsonNode data, HttpStatusCode status = HttpStatusCode.OK, string executable = "python")
{
    using var service = new TrainingMarketDemoService(new CapturedHttp(data, status), executable, Path.Combine(repo, "training_demo_job.py"));
    try { await service.RunAsync(input); throw new Exception($"{name}: unexpectedly produced a result"); }
    catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
    { checks.Add(new { name, passed = true, reason = ex.Message }); }
}
await Reject("foreign-symbol-rejected", request with { Symbol = "UNKNOWNUSDT" }, payload);
await Reject("future-range-rejected", request with { StartDate = new(2099, 1, 1) }, payload);
await Reject("maximum-date-controlled-rejection", request with { StartDate = DateOnly.MaxValue }, payload);
await Reject("oversized-period-rejected", request with { Days = 31 }, payload);
await Reject("locale-scaled-risk-rejected", request with { RiskPercent = 5 }, payload);
await Reject("provider-outage-no-fallback", request, payload, HttpStatusCode.ServiceUnavailable);
var missing = payload.DeepClone(); missing["klines"]!["ETHUSDT"]!.AsArray().RemoveAt(0);
await Reject("missing-candle-no-result", request, missing);
var duplicate = payload.DeepClone(); duplicate["klines"]!["ETHUSDT"]![1] = duplicate["klines"]!["ETHUSDT"]![0]!.DeepClone();
await Reject("duplicate-candle-no-result", request, duplicate);
var gap = payload.DeepClone(); gap["klines"]!["ETHUSDT"]![1]![0] = gap["klines"]!["ETHUSDT"]![1]![0]!.GetValue<long>() + 1;
await Reject("gap-no-result", request, gap);
var invalid = payload.DeepClone(); invalid["klines"]!["ETHUSDT"]![1]![2] = "0";
await Reject("invalid-OHLC-no-result", request, invalid);
await Reject("python-unavailable-no-fallback", request, payload, executable: "alpheon-python-does-not-exist");
using (var service = new TrainingMarketDemoService(new CapturedHttp(payload, HttpStatusCode.OK), "python", Path.Combine(repo, "training_demo_job.py")))
using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
{
    try { await service.RunAsync(request, cancellation.Token); throw new Exception("Canceled engine unexpectedly returned evidence"); }
    catch (OperationCanceledException) { checks.Add(new { name = "running-engine-cancellation", passed = true }); }
}
using (var service = new TrainingMarketDemoService(new CapturedHttp(payload, HttpStatusCode.OK), "python", Path.Combine(repo, "training_demo_job.py")))
{
    var first = await service.RunAsync(request);
    var cached = await service.RunAsync(request);
    if (first.Backtest.Trades.Count != 2 || first.Candles.Count != 180 || first.DataHash != cached.DataHash || first.FetchedAt != cached.FetchedAt)
        throw new Exception("Valid captured-market replay or cache failed");
    checks.Add(new { name = "captured-real-data-engine-and-cache", passed = true });
}
await File.WriteAllTextAsync(Path.Combine(output, "service-e2e-results.json"), JsonSerializer.Serialize(new { passed = true, checks }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{checks.Count} service/HTTP/shared-engine E2E checks passed.");

sealed class CapturedHttp(JsonNode payload, HttpStatusCode status) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new Handler(payload, status));
    sealed class Handler(JsonNode payload, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var symbol = request.RequestUri!.Query.Contains("symbol=ETHUSDT") ? "ETHUSDT" : "BTCUSDT";
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(payload["klines"]![symbol]!.ToJsonString()) });
        }
    }
}
