using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;
using Alpheon.UiPreview;

var output = Path.GetFullPath(args.FirstOrDefault(a => a != "--public") ?? throw new ArgumentException("Kanıt dizini gerekli."));
Directory.CreateDirectory(output);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
if (args.Contains("--public"))
{
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    var requests = new List<object>();
    foreach (var request in new[] { ("exchange-info", MarketFlowService.MetadataSource), ("sol-depth", "https://fapi.binance.com/fapi/v1/depth?symbol=SOLUSDT&limit=50"), ("btc-depth", "https://fapi.binance.com/fapi/v1/depth?symbol=BTCUSDT&limit=50"), ("eth-depth", "https://fapi.binance.com/fapi/v1/depth?symbol=ETHUSDT&limit=50") })
    {
        using var response = await client.GetAsync(request.Item2); response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsByteArrayAsync(); var path = Path.Combine(output, request.Item1 + ".json"); await File.WriteAllBytesAsync(path, body);
        requests.Add(new { url = request.Item2, at = DateTimeOffset.UtcNow, status = (int)response.StatusCode, bytes = body.Length, path, sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body)) });
    }
    await File.WriteAllTextAsync(Path.Combine(output, "provider-read.json"), JsonSerializer.Serialize(requests, json));
    Console.WriteLine(JsonSerializer.Serialize(new { publicResponses = requests.Count, certificateValidation = "default" })); return;
}
var checks = new List<object>(); string? failure = null;
void Check(string name, bool passed, object? detail = null) { checks.Add(new { name, passed, detail }); if (!passed) throw new InvalidOperationException(name); }
async Task Until(Func<bool> condition, int seconds = 12)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
    while (!condition()) await Task.Delay(25, timeout.Token);
}
string Depth(MarketFlowService service) => JsonSerializer.Serialize(service.Snapshot.Depth!.Frames);
var context = new DepthContext();
MarketFlowService Service(DepthSourceFixtureHandler handler, string folder, bool include = true) => new(new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) }, context, Path.Combine(output, folder), captureDepth: include);
try
{
    foreach (var symbol in MarketFlowSymbols.Supported)
    {
        var handler = new DepthSourceFixtureHandler(); await using var service = Service(handler, symbol);
        await service.StartAsync(symbol); await Until(() => service.Snapshot.Depth?.Frames.Count >= 2);
        var snapshot = service.Snapshot; var book = snapshot.Depth!.Frames[^1];
        Check(symbol + "-actual-service-http-records-book", snapshot.State == "live" && book.Bids.Count == 50 && book.Asks.Count == 50 && book.Bids[0].Price < book.Asks[0].Price);
        Check(symbol + "-metadata-tick-and-trade-isolation", snapshot.TickSize == (symbol == "BTCUSDT" ? .10m : .01m) && snapshot.Gaps == 0 && snapshot.Events >= 1000);
        Check(symbol + "-all-requests-public-get-and-bounded-depth", handler.Requests.All(r => r.Method == "GET") && handler.Requests.Any(r => r.Path == $"/fapi/v1/depth?symbol={symbol}&limit=50"));
        await service.StopAsync(); var recorded = Depth(service); var id = service.Snapshot.RecordingId!;
        var path = Directory.GetFiles(Path.Combine(output, symbol), "*.jsonl", SearchOption.AllDirectories).Single();
        var lines = await File.ReadAllLinesAsync(path); var start = JsonNode.Parse(lines[0])!; var end = JsonNode.Parse(lines[^1])!;
        Check(symbol + "-version-three-provenance-and-footer", (int)start["version"]! == 3 && (int)start["depthLevels"]! == 50 && (string)start["depthSource"]! == "https://fapi.binance.com/fapi/v1/depth" && (int)end["depthFrames"]! == snapshot.Depth.Frames.Count);
        await service.LoadAsync(id);
        Check(symbol + "-disk-reopen-byte-equivalent-depth", service.Snapshot.Depth!.State == "recorded" && Depth(service) == recorded && service.Snapshot.Events == snapshot.Events);
        var oracle = book.Bids.Select(p => p.Price * p.Quantity).Sum();
        Check(symbol + "-independent-decimal-bid-total-positive", oracle > 0 && book.Asks.Select(p => p.Price * p.Quantity).Sum() > 0, new { bidNotional = oracle, askNotional = book.Asks.Sum(p => p.Price * p.Quantity), spread = book.Asks[0].Price - book.Bids[0].Price });
    }
    var faults = new DepthSourceFixtureHandler(); await using (var service = Service(faults, "faults"))
    {
        await service.StartAsync("SOLUSDT"); await Until(() => service.Snapshot.Depth?.Frames.Count >= 1);
        foreach (var mode in new[] { "negative", "zero", "crossed", "wrong-symbol", "stale", "future", "regression", "conflict", "duplicate-price", "offtick", "reordered", "malformed", "oversize", "gap" })
        {
            var before = service.Snapshot; faults.SetMode(mode);
            await Until(() => service.Snapshot.Depth!.Gaps > before.Depth!.Gaps);
            var invalid = service.Snapshot;
            Check(mode + "-invalid-book-rejected-without-fake-levels", invalid.Depth!.Frames.Count == before.Depth!.Frames.Count && invalid.Depth.State == "reconnecting");
            Check(mode + "-executed-trade-evidence-preserved", invalid.Events >= before.Events && invalid.Gaps == 0 && invalid.RecordingHealthy);
            faults.SetMode("normal"); await Until(() => service.Snapshot.Depth!.Frames.Count > before.Depth!.Frames.Count);
            Check(mode + "-recovered-book-starts-discontinuous-segment", service.Snapshot.Depth!.Frames[^1].Discontinuous);
        }
        var sameBefore = service.Snapshot.Depth!.Frames.Count; faults.SetMode("same");
        await Until(() => service.Snapshot.Depth!.Frames.Count >= sameBefore + 2);
        var repeated = service.Snapshot.Depth!.Frames.TakeLast(2).ToArray();
        Check("same-update-id-same-content-is-an-observation-not-a-change", repeated[0].UpdateId == repeated[1].UpdateId && repeated[0].Bids.SequenceEqual(repeated[1].Bids) && repeated[0].ObservedAt < repeated[1].ObservedAt);
        faults.SetMode("normal"); await Until(() => service.Snapshot.Depth!.Frames[^1].UpdateId > repeated[^1].UpdateId);
        var rateGaps = service.Snapshot.Depth!.Gaps; faults.SetMode("rate"); await Until(() => service.Snapshot.Depth!.Gaps > rateGaps); faults.SetMode("normal");
        var limitedAt = faults.Requests.Last(r => r.Path.StartsWith("/fapi/v1/depth"));
        await Until(() => service.Snapshot.Depth!.State == "live");
        var nextRequest = faults.Requests.First(r => r.At > limitedAt.At);
        Check("provider-retry-after-delays-all-further-network-requests", nextRequest.At - limitedAt.At >= TimeSpan.FromSeconds(3.9), new { limitedAt.At, next = nextRequest.At });
        await service.StopAsync(); var saved = Depth(service); await service.LoadAsync(service.Snapshot.RecordingId!);
        Check("fault-gap-markers-and-frames-roundtrip-through-real-jsonl", Depth(service) == saved && service.Snapshot.Depth!.Gaps > 0);
        var path = Directory.GetFiles(Path.Combine(output, "faults"), "*.jsonl", SearchOption.AllDirectories).Single();
        var lines = await File.ReadAllLinesAsync(path); var badId = Guid.NewGuid().ToString("N"); var badPath = Path.Combine(Path.GetDirectoryName(path)!, badId + ".jsonl");
        var footer = JsonNode.Parse(lines[^1])!.AsObject(); footer["depthFrames"] = 99999;
        await File.WriteAllLinesAsync(badPath, lines[..^1].Append(footer.ToJsonString()));
        var rejected = false; try { await service.LoadAsync(badId); } catch (InvalidDataException) { rejected = true; }
        Check("tampered-depth-footer-rejected", rejected);
        badId = Guid.NewGuid().ToString("N"); badPath = Path.Combine(Path.GetDirectoryName(path)!, badId + ".jsonl");
        await File.WriteAllLinesAsync(badPath, lines[..^1]); rejected = false;
        try { await service.LoadAsync(badId); } catch (InvalidDataException) { rejected = true; }
        Check("unfinished-depth-recording-rejected", rejected);
        var ownerContext = context.Value; context.Value = ownerContext with { UserId = "other-depth-owner" };
        rejected = false; try { await service.LoadAsync(Path.GetFileNameWithoutExtension(path)); } catch (InvalidOperationException) { rejected = true; }
        Check("other-owner-cannot-read-recording", rejected && service.Snapshot.Depth is null); context.Value = ownerContext;
        context.Value = ownerContext with { WorkspaceId = Guid.Parse("99999999-9999-9999-9999-999999999999") };
        rejected = false; try { await service.LoadAsync(Path.GetFileNameWithoutExtension(path)); } catch (InvalidOperationException) { rejected = true; }
        Check("other-workspace-cannot-read-recording", rejected && service.Snapshot.Depth is null); context.Value = ownerContext;
        await service.LoadAsync(Path.GetFileNameWithoutExtension(path)); Check("original-owner-workspace-restores-same-depth", Depth(service) == saved);
        rejected = false; try { await service.LoadAsync("../outside"); } catch (InvalidOperationException) { rejected = true; }
        Check("recording-path-traversal-rejected", rejected);
        var largeId = Guid.NewGuid().ToString("N"); var largePath = Path.Combine(Path.GetDirectoryName(path)!, largeId + ".jsonl");
        using (var large = File.Create(largePath)) large.SetLength(64L * 1024 * 1024 + 512001);
        rejected = false; try { await service.LoadAsync(largeId); } catch (InvalidOperationException) { rejected = true; }
        Check("oversized-recording-rejected-before-read", rejected); File.Delete(largePath);
    }
    var legacyHandler = new DepthSourceFixtureHandler(); await using (var legacy = Service(legacyHandler, "legacy-v2", false))
    {
        await legacy.StartAsync(); await Until(() => legacy.Snapshot.Events > 0); await legacy.StopAsync(); await legacy.LoadAsync(legacy.Snapshot.RecordingId!);
        Check("legacy-v2-recording-opens-without-invented-depth", legacy.Snapshot.State == "recorded" && legacy.Snapshot.Depth is null && !legacyHandler.Requests.Any(r => r.Path.StartsWith("/fapi/v1/depth")));
    }
}
catch (Exception ex) { failure = ex.ToString(); Environment.ExitCode = 1; }
var result = new { passed = failure is null, checks, failure, boundary = "Actual production service, bounded synthetic public HTTP transport, real private filesystem journals, reopen and isolation. No unit-test harness, SQL, exchange account or orders." };
await File.WriteAllTextAsync(Path.Combine(output, "service-results.json"), JsonSerializer.Serialize(result, json));
Console.WriteLine(JsonSerializer.Serialize(new { result.passed, checks = checks.Count, failure }));

sealed class DepthContext : IWorkspaceExecutionContextAccessor
{
    public WorkspaceExecutionContext Value { get; set; } = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Depth E2E", "fixture", WorkspaceRole.Owner);
    public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
}
