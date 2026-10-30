using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var evidence = args.FirstOrDefault() is { } target ? Path.GetFullPath(target) : Path.Combine(root, ".playwright-mcp/market-flow-evidence");
var cvdEvidence = args.Length > 0 ? Path.Combine(evidence, "cvd") : Path.Combine(root, ".playwright-mcp/cvd-evidence");
Directory.CreateDirectory(cvdEvidence);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var checks = new List<object>();
void Check(string name, bool passed, object? detail = null)
{ checks.Add(new { name, passed, detail }); if (!passed) throw new Exception(name); }
async Task Until(Func<bool> condition)
{ using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)); while (!condition()) await Task.Delay(30, timeout.Token); }
var raw = await File.ReadAllTextAsync(Path.Combine(evidence, "source-aggtrades.json"));
var source = JsonNode.Parse(raw)!.AsArray();
var last = source.Last()!.DeepClone().AsObject();
var sourceLastId = (long)last["a"]!;
var context = new VerifyContext();
var output = Path.Combine(evidence, "service-" + Guid.NewGuid().ToString("N"));
MarketFlowService Service(VerifyHandler handler, string? path = null) => new(new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) }, context, path ?? output);
string Trade(long idOffset = 1, bool invalidSymbol = false)
{
    var trade = last.DeepClone().AsObject(); trade["a"] = sourceLastId + idOffset; trade["T"] = (long)last["T"]! + 5000;
    if (invalidSymbol) trade["s"] = "BTCUSDT";
    return new JsonArray(trade).ToJsonString();
}
try
{
    var handler = new VerifyHandler((n, _) => n == 1 ? raw : "[]");
    await using var service = Service(handler);
    await service.StartAsync(); await Until(() => service.Snapshot.Events == 1000 && handler.Calls >= 2); await service.StopAsync();
    var captured = service.Snapshot;
    Check("public-GET-and-ID-cursor", handler.Urls[0].Contains("symbol=SOLUSDT") && handler.Urls[1].Contains("fromId=" + (sourceLastId + 1)), handler.Urls);
    using var expected = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(evidence, "expected.json")));
    var mismatches = 0;
    foreach (var row in expected.RootElement.EnumerateArray())
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(row.GetProperty("time").GetInt64());
        var flow = captured.Flow.Single(f => f.Timestamp == at); var candle = captured.Candles.Single(c => c.Timestamp == at);
        decimal Value(string key) => decimal.Parse(row.GetProperty(key).GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        if (flow.BuyQuote != Value("buy") || flow.SellQuote != Value("sell") || flow.Delta != Value("delta") || candle.Volume != Value("volume") || candle.Open != Value("open") || candle.High != Value("high") || candle.Low != Value("low") || candle.Close != Value("close")) mismatches++;
    }
    Check("1000-real-source-events-exact-decimal-OHLCV-buy-sell-delta", captured.Events == 1000 && mismatches == 0, new { bars = captured.Flow.Count, mismatches });
    var levelMismatches = 0; var levelCount = 0;
    foreach (var row in expected.RootElement.EnumerateArray())
    {
        var flow = captured.Flow.Single(f => f.Timestamp.ToUnixTimeSeconds() == row.GetProperty("time").GetInt64());
        var reference = row.GetProperty("levels").EnumerateArray().ToArray();
        if (flow.Levels is null || flow.Levels.Count != reference.Length) { levelMismatches++; continue; }
        foreach (var level in flow.Levels)
        {
            var match = reference.Single(x => decimal.Parse(x.GetProperty("price").GetString()!, System.Globalization.CultureInfo.InvariantCulture) == level.Price);
            decimal Value(string key) => decimal.Parse(match.GetProperty(key).GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            if (level.BuyQuote != Value("buy") || level.SellQuote != Value("sell") || level.Delta != Value("delta")) levelMismatches++;
            levelCount++;
        }
    }
    Check("footprint-exact-price-levels-match-independent-Decimal", levelMismatches == 0 && levelCount > 0, new { levelCount, levelMismatches });
    Check("footprint-level-totals-match-flow", captured.Flow.All(f => f.Levels is { } levels && levels.Sum(l => l.BuyQuote) == f.BuyQuote && levels.Sum(l => l.SellQuote) == f.SellQuote && levels.Sum(l => l.Delta) == f.Delta));
    Check("first-last-buckets-partial", captured.Flow.First().Partial && captured.Flow.Last().Partial);
    Check("CVD-partial-endpoints-are-not-discontinuities", captured.Flow.All(f => !f.Discontinuous));
    var recordings = await service.ListAsync();
    Check("durable-recording-discovered", recordings.Count == 1 && recordings[0].Bytes > 0);
    await service.LoadAsync(recordings[0].Id);
    Check("recording-roundtrip-identical", JsonSerializer.Serialize(captured.Flow, json) == JsonSerializer.Serialize(service.Snapshot.Flow, json) && JsonSerializer.Serialize(captured.Candles, json) == JsonSerializer.Serialize(service.Snapshot.Candles, json) && service.Snapshot.State == "recorded");
    await File.WriteAllTextAsync(Path.Combine(evidence, "recorded-snapshot.json"), JsonSerializer.Serialize(service.Snapshot, json));
    var oldContext = context.Value;
    context.Value = context.Value with { WorkspaceId = Guid.NewGuid() };
    Check("other-workspace-recordings-hidden", (await service.ListAsync()).Count == 0 && service.Snapshot.Events == 0);
    var denied = false; try { await service.LoadAsync(recordings[0].Id); } catch (InvalidOperationException) { denied = true; }
    Check("other-workspace-load-denied", denied);
    context.Value = oldContext with { UserId = "other-user" };
    Check("other-user-recordings-hidden", (await service.ListAsync()).Count == 0);
    context.Value = oldContext;
    denied = false; try { await service.LoadAsync("../escape"); } catch (InvalidOperationException) { denied = true; }
    Check("recording-path-traversal-denied", denied);

    var duplicateHandler = new VerifyHandler((n, _) => n == 1 ? raw : new JsonArray(last.DeepClone()).ToJsonString());
    await using (var duplicate = Service(duplicateHandler))
    { await duplicate.StartAsync(); await Until(() => duplicateHandler.Calls >= 2); await duplicate.StopAsync(); Check("duplicates-not-double-counted", duplicate.Snapshot.Events == 1000 && JsonSerializer.Serialize(captured.Flow,json) == JsonSerializer.Serialize(duplicate.Snapshot.Flow,json)); }

    var gapHandler = new VerifyHandler((n, _) => n == 1 ? raw : n == 2 ? Trade(3) : "[]");
    await using (var gap = Service(gapHandler))
    {
        await gap.StartAsync(); await Until(() => gap.Snapshot.Events == 1001); await gap.StopAsync(); Check("ID-gap-detected-and-partial", gap.Snapshot.Gaps == 1 && gap.Snapshot.Flow.Last().Partial);
        var before = JsonSerializer.Serialize(gap.Snapshot.Flow, json);
        await gap.LoadAsync(gap.Snapshot.RecordingId!);
        Check("CVD-ID-gap-neighbors-persist-on-reopen", gap.Snapshot.Flow.TakeLast(2).All(f => f.Discontinuous) && gap.Snapshot.Flow.Count(f => f.Discontinuous) == 2 && JsonSerializer.Serialize(gap.Snapshot.Flow,json) == before);
        await File.WriteAllTextAsync(Path.Combine(cvdEvidence, "gap-snapshot.json"), JsonSerializer.Serialize(gap.Snapshot,json));
    }
    var sameBucket = last.DeepClone().AsObject(); sameBucket["a"] = sourceLastId + 3;
    await using (var intra = Service(new VerifyHandler((n, _) => n == 1 ? raw : n == 2 ? new JsonArray(sameBucket.DeepClone()).ToJsonString() : "[]")))
    {
        await intra.StartAsync(); await Until(() => intra.Snapshot.Events == 1001); await intra.StopAsync();
        var before = JsonSerializer.Serialize(intra.Snapshot.Flow,json); await intra.LoadAsync(intra.Snapshot.RecordingId!);
        Check("CVD-same-bucket-ID-gap-persists", intra.Snapshot.Gaps == 1 && intra.Snapshot.Flow.Last().Discontinuous && intra.Snapshot.Flow.Count(f => f.Discontinuous) == 1 && JsonSerializer.Serialize(intra.Snapshot.Flow,json) == before);
    }

    var retryHandler = new VerifyHandler((n, _) => n == 1 ? raw : n == 2 ? throw new HttpRequestException("simulated outage") : n == 3 ? Trade() : "[]");
    await using (var retry = Service(retryHandler))
    {
        await retry.StartAsync(); await Until(() => retry.Snapshot.State == "reconnecting");
        Check("disconnect-state-visible", retry.Snapshot.Gaps == 1);
        await Until(() => retry.Snapshot.Events == 1001); await retry.StopAsync();
        Check("reconnect-continues-same-ID-cursor", retryHandler.Urls[1] == retryHandler.Urls[2], retryHandler.Urls);
        var r = (await retry.ListAsync()).First(); await retry.LoadAsync(r.Id);
        Check("interruption-persists-on-reopen", retry.Snapshot.Gaps == 1 && retry.Snapshot.Events == 1001);
        Check("CVD-interruption-neighbor-buckets-marked", retry.Snapshot.Flow.TakeLast(2).All(f => f.Discontinuous) && retry.Snapshot.Flow.Count(f => f.Discontinuous) == 2);
        await File.WriteAllTextAsync(Path.Combine(cvdEvidence, "retry-snapshot.json"), JsonSerializer.Serialize(retry.Snapshot,json));
    }
    foreach (var (name, body) in new[] { ("wrong-symbol", Trade(1, true)), ("missing-field", "[{\"m\":true}]"), ("negative-quantity", "[{\"a\":1,\"T\":1700000000000,\"p\":\"10\",\"q\":\"-1\",\"m\":false}]") })
    {
        await using var invalid = Service(new VerifyHandler((_, _) => body));
        await invalid.StartAsync(); await Until(() => invalid.Snapshot.State == "error"); await invalid.StopAsync();
        Check(name + "-stops-safely", invalid.Snapshot.Events == 0 && !invalid.Snapshot.RecordingHealthy);
    }
    var outOfOrder = new JsonArray(source[1]!.DeepClone(), source[0]!.DeepClone()).ToJsonString();
    await using (var invalid = Service(new VerifyHandler((_, _) => outOfOrder)))
    { await invalid.StartAsync(); await Until(() => invalid.Snapshot.State == "error"); await invalid.StopAsync(); Check("out-of-order-stops-safely", !invalid.Snapshot.RecordingHealthy); }

    var ownerFolder = Path.GetDirectoryName(Directory.GetFiles(output, recordings[0].Id + ".jsonl", SearchOption.AllDirectories).Single())!;
    var corruptId = Guid.NewGuid().ToString("N");
    await File.WriteAllTextAsync(Path.Combine(ownerFolder, corruptId + ".jsonl"), "{\"kind\":\"trade\"}\n");
    denied = false; try { await service.LoadAsync(corruptId); } catch (InvalidDataException) { denied = true; }
    Check("corrupt-recording-rejected", denied);
    var blockedPath = Path.Combine(evidence, "not-a-directory"); await File.WriteAllTextAsync(blockedPath, "disk-failure-fixture");
    await using (var disk = Service(new VerifyHandler((_, _) => raw), blockedPath))
    { denied = false; try { await disk.StartAsync(); } catch (IOException) { denied = true; } Check("disk-failure-never-reports-live", denied && disk.Snapshot.State == "idle"); }

    await File.WriteAllTextAsync(Path.Combine(evidence, "service-results.json"), JsonSerializer.Serialize(new { passed = true, checks, boundary = "Real saved public response + simulated HTTP failures; full service, local files and reload, no real trading" }, json));
    Console.WriteLine(JsonSerializer.Serialize(new { passed = true, checks = checks.Count, output }));
}
catch (Exception ex)
{
    await File.WriteAllTextAsync(Path.Combine(evidence, "service-results.json"), JsonSerializer.Serialize(new { passed = false, checks, failure = ex.Message }, json));
    Console.Error.WriteLine(ex); Environment.ExitCode = 1;
}

sealed class VerifyContext : IWorkspaceExecutionContextAccessor
{
    public WorkspaceExecutionContext Value { get; set; } = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Flow E2E", "fixture", WorkspaceRole.Owner);
    public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
}
sealed class VerifyHandler(Func<int, string, string> respond) : HttpMessageHandler
{
    public int Calls;
    public List<string> Urls { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri!.Host != "fapi.binance.com") throw new Exception("Unexpected request");
        if (request.RequestUri.AbsolutePath == "/fapi/v1/exchangeInfo")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"symbols\":[{\"symbol\":\"SOLUSDT\",\"status\":\"TRADING\",\"contractType\":\"PERPETUAL\",\"quoteAsset\":\"USDT\",\"filters\":[{\"filterType\":\"PRICE_FILTER\",\"tickSize\":\"0.01\"}]}]}", Encoding.UTF8, "application/json") });
        var url = request.RequestUri.ToString(); Urls.Add(url);
        var body = respond(Interlocked.Increment(ref Calls), url);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
