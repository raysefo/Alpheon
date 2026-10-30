using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var evidence = args.FirstOrDefault() is { } target ? Path.GetFullPath(target) : Path.Combine(root, ".playwright-mcp/multi-symbol-evidence");
var output = Path.Combine(evidence, "service-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var compact = new JsonSerializerOptions(); // Provider payload T must retain its exact wire casing.
var checks = new List<object>();
var symbols = new[] { new SymbolFixture("BTCUSDT", "btc", 60000m, .10m), new SymbolFixture("ETHUSDT", "eth", 3000m, .01m), new SymbolFixture("SOLUSDT", "sol", 150m, .001m) };
var context = new VerifyContext();
var metadata = Metadata();
var source = symbols.ToDictionary(x => x.Symbol, Trades);
void Check(string name, bool passed, object? detail = null)
{
    checks.Add(new { name, passed, detail });
    if (!passed) throw new InvalidOperationException(name);
}
async Task Until(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (!condition()) await Task.Delay(25, timeout.Token);
}
string Snapshot(MarketFlowService service) => JsonSerializer.Serialize(service.Snapshot, compact);
MarketFlowService Service(FixtureHandler handler, string suffix) => new(new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) }, context, Path.Combine(output, suffix));
string[] Files(string folder) => Directory.GetFiles(folder, "*.jsonl", SearchOption.AllDirectories).Order().ToArray();
async Task<bool> Rejected(Func<Task> action)
{
    try { await action(); return false; }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or FormatException or JsonException or HttpRequestException or OverflowException or KeyNotFoundException) { return true; }
}
string Metadata()
{
    // Deliberately contradictory precision: only PRICE_FILTER.tickSize is authoritative.
    return JsonSerializer.Serialize(new { symbols = symbols.Select(x => new { symbol = x.Symbol, status = "TRADING", contractType = "PERPETUAL", quoteAsset = "USDT", pricePrecision = 8, filters = new[] { new { filterType = "PRICE_FILTER", tickSize = x.Tick.ToString(CultureInfo.InvariantCulture) } } }) }, compact);
}
string Trades(SymbolFixture fixture)
{
    var trades = new List<object>();
    for (var bar = 0; bar < 72; bar++)
    {
        var price = fixture.Price + fixture.Tick * ((bar % 12) - (bar / 12));
        var time = 1_700_000_000_000L + bar * 5000;
        for (var index = 0; index < 3; index++)
        {
            var value = price + (index == 1 ? fixture.Tick : index == 2 ? -fixture.Tick : 0);
            trades.Add(new { a = 1000 + bar * 3 + index, T = time + index * 1000, p = value.ToString(CultureInfo.InvariantCulture), q = (index + 1).ToString(CultureInfo.InvariantCulture), m = index == 1 });
        }
    }
    // REST aggTrades packets intentionally have no optional websocket `s` field.
    return JsonSerializer.Serialize(trades); // Keep Binance uppercase T on the wire.
}

try
{
    await File.WriteAllTextAsync(Path.Combine(evidence, "fixture-exchange-info.json"), metadata);
    foreach (var fixture in symbols) await File.WriteAllTextAsync(Path.Combine(evidence, fixture.Short + "-source-aggtrades.json"), source[fixture.Symbol]);
    var handler = new FixtureHandler(metadata, source);
    await using var service = Service(handler, "roundtrip");
    var recorded = new Dictionary<string, MarketFlowSnapshot>();
    foreach (var fixture in symbols)
    {
        var beforeRequests = handler.Requests.Count;
        await service.StartAsync(fixture.Symbol);
        await Until(() => service.Snapshot.Events == 216 && handler.Requests.Skip(beforeRequests).Count(x => x.Contains("/aggTrades")) >= 2);
        await service.StopAsync();
        var captured = service.Snapshot;
        var requests = handler.Requests.Skip(beforeRequests).ToArray();
        Check(fixture.Short + "-metadata-before-capture", requests.Length >= 3 && requests[0].EndsWith("/fapi/v1/exchangeInfo") && requests[1].Contains("/fapi/v1/aggTrades?symbol=" + fixture.Symbol), requests);
        Check(fixture.Short + "-selected-symbol-and-price-filter-tick", captured.Symbol == fixture.Symbol && captured.TickSize == fixture.Tick && captured.Candles.All(x => x.Symbol == fixture.Symbol), new { captured.Symbol, captured.TickSize });
        Check(fixture.Short + "-cursor-is-local-to-symbol", !requests[1].Contains("fromId=") && requests[2].Contains("fromId=1216") && requests.Skip(1).All(x => x.Contains("symbol=" + fixture.Symbol)), requests);
        Check(fixture.Short + "-same-ID-range-isolated", captured.Events == 216 && captured.Candles.Count == 72 && captured.Flow.Count == 72 && captured.Gaps == 0 && captured.RecordingHealthy);
        var candle = captured.Candles[0]; var flow = captured.Flow[0];
        Check(fixture.Short + "-independent-first-candle-OHLCV", candle.Open == fixture.Price && candle.High == fixture.Price + fixture.Tick && candle.Low == fixture.Price - fixture.Tick && candle.Close == fixture.Price - fixture.Tick && candle.Volume == 6);
        var buy = fixture.Price + 3 * (fixture.Price - fixture.Tick); var sell = 2 * (fixture.Price + fixture.Tick);
        Check(fixture.Short + "-independent-first-flow-and-footprint", flow.BuyQuote == buy && flow.SellQuote == sell && flow.Delta == buy - sell && flow.Levels is { Count: 3 } levels && levels.Sum(x => x.BuyQuote) == buy && levels.Sum(x => x.SellQuote) == sell && levels.All(x => x.Price % fixture.Tick == 0));
        var recording = (await service.ListAsync()).Single(x => x.Id == captured.RecordingId);
        Check(fixture.Short + "-list-metadata", recording.Symbol == fixture.Symbol && recording.TickSize == fixture.Tick && recording.Bytes > 0);
        var path = Files(Path.Combine(output, "roundtrip")).Single(x => Path.GetFileNameWithoutExtension(x) == recording.Id);
        using (var header = JsonDocument.Parse((await File.ReadAllLinesAsync(path))[0]))
        {
            var h = header.RootElement;
            Check(fixture.Short + "-v2-durable-header", h.GetProperty("version").GetInt32() == 2 && h.GetProperty("symbol").GetString() == fixture.Symbol && h.GetProperty("tickSize").GetDecimal() == fixture.Tick);
        }
        await service.LoadAsync(recording.Id);
        Check(fixture.Short + "-reopen-exactly-restores-candles-flow-metadata", service.Snapshot.State == "recorded" && service.Snapshot.Symbol == fixture.Symbol && service.Snapshot.TickSize == fixture.Tick && JsonSerializer.Serialize(captured.Candles, compact) == JsonSerializer.Serialize(service.Snapshot.Candles, compact) && JsonSerializer.Serialize(captured.Flow, compact) == JsonSerializer.Serialize(service.Snapshot.Flow, compact));
        recorded[fixture.Symbol] = service.Snapshot;
        await File.WriteAllTextAsync(Path.Combine(evidence, fixture.Short + "-recorded-snapshot.json"), JsonSerializer.Serialize(service.Snapshot, json));
    }
    Check("all-three-symbols-discovered-independently", (await service.ListAsync()).Select(x => x.Symbol).Order().SequenceEqual(symbols.Select(x => x.Symbol).Order()));

    // Failed preparation must preserve an existing loaded record and leave the disk untouched.
    foreach (var unsupported in new[] { "DOGEUSDT", "BTCUSDT&limit=1", "", "btcusdt" })
    {
        var before = Snapshot(service); var files = Files(output); var requests = handler.Requests.Count;
        Check("unsupported-selection-rejected-" + unsupported, await Rejected(() => service.StartAsync(unsupported)));
        Check("unsupported-selection-preserves-record-" + unsupported, before == Snapshot(service) && files.SequenceEqual(Files(output)) && requests == handler.Requests.Count);
    }
    var badMetadata = new List<(string Name, string Body, HttpStatusCode Status)>();
    foreach (var (name, tick) in new[] { ("text-tick", "oops"), ("zero-tick", "0"), ("negative-tick", "-0.01") })
    {
        var node = JsonNode.Parse(metadata)!; node["symbols"]![0]!["filters"]![0]!["tickSize"] = tick;
        badMetadata.Add((name, node.ToJsonString(), HttpStatusCode.OK));
    }
    foreach (var (name, field, value) in new[] { ("not-trading", "status", "BREAK"), ("not-perpetual", "contractType", "CURRENT_QUARTER"), ("wrong-quote", "quoteAsset", "BUSD"), ("missing-symbol", "symbol", "OTHERUSDT") })
    {
        var node = JsonNode.Parse(metadata)!; node["symbols"]![0]![field] = value;
        badMetadata.Add((name, node.ToJsonString(), HttpStatusCode.OK));
    }
    var missingFilter = JsonNode.Parse(metadata)!; missingFilter["symbols"]![0]!["filters"] = new JsonArray();
    badMetadata.Add(("missing-price-filter", missingFilter.ToJsonString(), HttpStatusCode.OK));
    badMetadata.Add(("malformed-json", "{broken", HttpStatusCode.OK));
    badMetadata.Add(("HTTP-503", "{}", HttpStatusCode.ServiceUnavailable));
    foreach (var (name, body, status) in badMetadata)
    {
        handler.MetadataBody = body; handler.MetadataStatus = status;
        var before = Snapshot(service); var files = Files(output); var tradeCalls = handler.TradeCalls;
        Check(name + "-rejected-before-capture", await Rejected(() => service.StartAsync("BTCUSDT")));
        Check(name + "-preserves-loaded-record-and-files", before == Snapshot(service) && files.SequenceEqual(Files(output)) && tradeCalls == handler.TradeCalls);
    }
    handler.MetadataBody = metadata; handler.MetadataStatus = HttpStatusCode.OK;

    foreach (var fixture in symbols)
    {
        var wrong = new FixtureHandler(metadata, source) { WrongSymbol = fixture.Symbol };
        await using var invalid = Service(wrong, "wrong-" + fixture.Short);
        await invalid.StartAsync(fixture.Symbol); await Until(() => invalid.Snapshot.State == "error"); await invalid.StopAsync();
        Check(fixture.Short + "-wrong-packet-symbol-stops-before-counting", invalid.Snapshot.Events == 0 && !invalid.Snapshot.RecordingHealthy && invalid.Snapshot.Symbol == fixture.Symbol);
    }

    // The legacy public method remains a complete SOL capture path.
    await using (var legacyStart = Service(new FixtureHandler(metadata, source), "legacy-start"))
    {
        await legacyStart.StartAsync(); await Until(() => legacyStart.Snapshot.Events == 216); await legacyStart.StopAsync();
        Check("parameterless-start-still-selects-SOLUSDT", legacyStart.Snapshot.Symbol == "SOLUSDT" && legacyStart.Snapshot.TickSize == symbols[2].Tick);
    }

    var ownerFolder = Path.GetDirectoryName(Files(Path.Combine(output, "roundtrip"))[0])!;
    var legacyId = Guid.NewGuid().ToString("N");
    var legacyRows = new[] {
        JsonSerializer.Serialize(new { kind = "start", version = 1, symbol = "SOLUSDT", source = MarketFlowService.Source, bucketSeconds = 5, at = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000L) }, compact),
        JsonSerializer.Serialize(new { kind = "trade", receivedAt = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000L), data = new { a = 1, T = 1_700_000_000_000L, p = "150.01", q = "2", m = false } }, compact),
        JsonSerializer.Serialize(new { kind = "end", at = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000L), events = 1, gaps = 0, healthy = true }, compact)
    };
    await File.WriteAllLinesAsync(Path.Combine(ownerFolder, legacyId + ".jsonl"), legacyRows);
    await service.LoadAsync(legacyId);
    Check("v1-SOL-record-reopens-with-legacy-tick", service.Snapshot.Symbol == "SOLUSDT" && service.Snapshot.TickSize == .01m && service.Snapshot.Events == 1 && service.Snapshot.Candles.Single().Symbol == "SOLUSDT" && service.Snapshot.Candles.Single().Volume == 2);
    var legacyListing = (await service.ListAsync()).Single(x => x.Id == legacyId);
    Check("v1-list-defaults-to-SOL-legacy-tick", legacyListing.Symbol == "SOLUSDT" && legacyListing.TickSize == .01m);

    var validHeader = JsonNode.Parse(JsonSerializer.Serialize(new { kind = "start", version = 2, symbol = "BTCUSDT", tickSize = .10m, source = MarketFlowService.Source, bucketSeconds = 5, at = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000L) }, compact))!.AsObject();
    var invalidHeaders = new List<(string Name, JsonObject Header)>();
    foreach (var (name, property, value) in new (string, string, JsonNode?)[] { ("unknown-version", "version", JsonValue.Create(3)), ("wrong-source", "source", JsonValue.Create("https://example.invalid/aggTrades")), ("wrong-bucket", "bucketSeconds", JsonValue.Create(15)), ("unsupported-symbol", "symbol", JsonValue.Create("DOGEUSDT")), ("zero-header-tick", "tickSize", JsonValue.Create(0)), ("negative-header-tick", "tickSize", JsonValue.Create(-.1m)), ("text-header-tick", "tickSize", JsonValue.Create("bad")) })
    {
        var header = validHeader.DeepClone().AsObject(); header[property] = value; invalidHeaders.Add((name, header));
    }
    var missingTick = validHeader.DeepClone().AsObject(); missingTick.Remove("tickSize"); invalidHeaders.Add(("missing-header-tick", missingTick));
    var wrongLegacy = validHeader.DeepClone().AsObject(); wrongLegacy["version"] = 1; wrongLegacy["symbol"] = "ETHUSDT"; wrongLegacy.Remove("tickSize"); invalidHeaders.Add(("v1-wrong-symbol", wrongLegacy));
    foreach (var (name, header) in invalidHeaders)
    {
        var id = Guid.NewGuid().ToString("N"); var path = Path.Combine(ownerFolder, id + ".jsonl");
        await File.WriteAllLinesAsync(path, new[] { header.ToJsonString(), JsonSerializer.Serialize(new { kind = "end", at = DateTimeOffset.UtcNow, events = 0, gaps = 0, healthy = true }, compact) });
        var before = Snapshot(service);
        Check(name + "-load-rejected", await Rejected(() => service.LoadAsync(id)));
        Check(name + "-preserves-current-snapshot", before == Snapshot(service));
    }

    var previousOwner = context.Value;
    context.Value = previousOwner with { WorkspaceId = Guid.Parse("22222222-2222-2222-2222-222222222222") };
    Check("other-workspace-list-is-empty-and-snapshot-clears", (await service.ListAsync()).Count == 0 && service.Snapshot.Events == 0 && service.Snapshot.RecordingId is null);
    Check("other-workspace-cannot-load-known-record", await Rejected(() => service.LoadAsync(legacyId)));
    context.Value = previousOwner with { UserId = "other-multi-symbol-user" };
    Check("other-user-list-is-empty", (await service.ListAsync()).Count == 0 && service.Snapshot.Events == 0);
    Check("other-user-cannot-load-known-record", await Rejected(() => service.LoadAsync(legacyId)));
    context.Value = previousOwner;
    Check("recording-path-traversal-denied", await Rejected(() => service.LoadAsync("../escape")));
    await service.LoadAsync(legacyId);
    Check("original-owner-can-reopen-original-record", service.Snapshot.Events == 1 && service.Snapshot.Symbol == "SOLUSDT");

    await File.WriteAllTextAsync(Path.Combine(evidence, "service-results.json"), JsonSerializer.Serialize(new { passed = true, checks, output, boundary = "Synthetic HTTP fixtures through real MarketFlowService + actual JSONL disk roundtrip. No real exchange/account/order/production evidence." }, json));
    Console.WriteLine(JsonSerializer.Serialize(new { passed = true, checks = checks.Count, output }, compact));
}
catch (Exception ex)
{
    await File.WriteAllTextAsync(Path.Combine(evidence, "service-results.json"), JsonSerializer.Serialize(new { passed = false, checks, output, failure = ex.ToString() }, json));
    Console.Error.WriteLine(ex); Environment.ExitCode = 1;
}

sealed record SymbolFixture(string Symbol, string Short, decimal Price, decimal Tick);
sealed class VerifyContext : IWorkspaceExecutionContextAccessor
{
    public WorkspaceExecutionContext Value { get; set; } = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Multi-symbol E2E", "multi-symbol-fixture", WorkspaceRole.Owner);
    public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
}
sealed class FixtureHandler(string metadata, IReadOnlyDictionary<string, string> sources) : HttpMessageHandler
{
    public string MetadataBody { get; set; } = metadata;
    public HttpStatusCode MetadataStatus { get; set; } = HttpStatusCode.OK;
    public string? WrongSymbol { get; init; }
    public ConcurrentQueue<string> Requests { get; } = new();
    private int tradeCalls;
    public int TradeCalls => Volatile.Read(ref tradeCalls);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (request.Method != HttpMethod.Get || uri.Host != "fapi.binance.com") throw new InvalidOperationException("Unexpected HTTP request: " + uri);
        Requests.Enqueue(uri.ToString());
        if (uri.AbsolutePath == "/fapi/v1/exchangeInfo") return Response(MetadataBody, MetadataStatus);
        if (uri.AbsolutePath != "/fapi/v1/aggTrades") throw new InvalidOperationException("Unexpected path: " + uri);
        Interlocked.Increment(ref tradeCalls);
        var symbol = uri.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2)).Single(x => x[0] == "symbol")[1];
        var body = uri.Query.Contains("fromId=") ? "[]" : sources[symbol];
        if (WrongSymbol == symbol)
        {
            var row = JsonNode.Parse(sources[symbol])![0]!.DeepClone(); row["s"] = symbol == "BTCUSDT" ? "ETHUSDT" : "BTCUSDT"; body = new JsonArray(row).ToJsonString();
        }
        return Response(body, HttpStatusCode.OK);
    }
    private static Task<HttpResponseMessage> Response(string body, HttpStatusCode status) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
}
