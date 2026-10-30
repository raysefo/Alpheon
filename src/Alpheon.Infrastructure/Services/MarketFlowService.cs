using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Alpheon.Infrastructure.Services;

// Explicitly started public-data reader. Never touches the trading engine or paper ledger.
public sealed partial class MarketFlowService(HttpClient client, IWorkspaceExecutionContextAccessor contexts, string root, bool captureDepth = false, bool streamDepth = false, Uri? depthStreamEndpoint = null, ILogger<MarketFlowService>? logger = null, IWorkspaceService? workspaces = null) : IMarketFlowService
{
    public const string Source = "https://fapi.binance.com/fapi/v1/aggTrades";
    public const string Symbol = "SOLUSDT";
    public const string MetadataSource = "https://fapi.binance.com/fapi/v1/exchangeInfo";
    private const long MaxBytes = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly object sync = new();
    private FlowAccumulator accumulator = new();
    private MarketDepthHistory? depth;
    private string depthState = "unavailable";
    private DateTimeOffset nextDepth;
    private CancellationTokenSource? captureCancellation;
    private Task? capture;
    private string state = "idle", message = "Kayıt başlatılmadı.", owner = "";
    private string? recordingId;
    private DateTimeOffset? received;
    private bool healthy = true, disposed;

    public MarketFlowSnapshot Snapshot
    {
        get
        {
            lock (sync)
            {
                var delayed = state == "live" && received < DateTimeOffset.UtcNow.AddSeconds(-15);
                var (candles, flow) = accumulator.Build();
                return new(delayed ? "delayed" : state, delayed ? "Veri 15 saniyedir güncellenmedi." : message,
                    recordingId, accumulator.Last?.Time, received, accumulator.Count, accumulator.Gaps, healthy, candles, flow, accumulator.Symbol, accumulator.TickSize,
                    depth is null ? null : new MarketDepthData(depthState == "live" && depth.LastObserved < DateTimeOffset.UtcNow.AddSeconds(-15) ? "delayed" : depthState, depth.Gaps, depth.Frames, depthInterval));
            }
        }
    }

    private async Task<string> DirectoryAsync(CancellationToken token)
    {
        var context = await contexts.RequireAsync(token);
        if (workspaces is not null && (await workspaces.GetPrimaryAsync(context.UserId, token))?.Id != context.WorkspaceId)
            throw new UnauthorizedAccessException("Çalışma alanı erişimi değişti. Sayfayı yenileyin.");
        var key = context.WorkspaceId.ToString("N") + "/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(context.UserId)));
        if (owner.Length > 0 && owner != key)
        {
            await StopCoreAsync();
            lock (sync) { accumulator = new(); depth = null; depthState = "unavailable"; received = null; recordingId = null; state = "idle"; message = "Çalışma alanı değişti."; }
        }
        owner = key;
        return Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar));
    }

    public Task StartAsync(CancellationToken cancellationToken = default) => StartAsync(Symbol, cancellationToken);

    public async Task StartAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!MarketFlowSymbols.IsSupported(symbol)) throw new ArgumentException("Desteklenmeyen piyasa sembolü.", nameof(symbol));
        await operations.WaitAsync(cancellationToken);
        var stage = "context";
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var directory = await DirectoryAsync(cancellationToken);
            // Validate before replacing the currently reviewed/recorded session.
            stage = "metadata";
            var tickSize = await TickSizeAsync(symbol, cancellationToken);
            stage = "recording_storage";
            Directory.CreateDirectory(directory);
            var existing = new DirectoryInfo(directory).GetFiles("*.jsonl");
            if (existing.Length >= 20 || existing.Sum(x => x.Length) >= 256L * 1024 * 1024)
                throw new MarketFlowStartException("recording_quota", "Kayıt alanı sınırına ulaşıldı (20 oturum / 256 MB). Eski kayıtları arşivleyin.");
            await StopCoreAsync();
            var id = Guid.NewGuid().ToString("N");
            // Open before reporting success; disk failures cannot masquerade as an active recording.
            var writer = new StreamWriter(new FileStream(Path.Combine(directory, id + ".jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
            try { await writer.WriteLineAsync(JsonSerializer.Serialize(new { kind = "start", version = captureDepth ? streamDepth ? 4 : 3 : 2, symbol, tickSize, source = Source, bucketSeconds = 5, at = DateTimeOffset.UtcNow,
                depthSource = captureDepth ? streamDepth ? DepthStreamSource : MarketDepthHistory.Source : null, depthLevels = captureDepth ? MarketDepthHistory.Levels : 0, depthIntervalMs = captureDepth ? streamDepth ? DepthStreamInterval : MarketDepthHistory.IntervalMilliseconds : 0,
                depthSnapshotSource = captureDepth && streamDepth ? MarketDepthHistory.Source : null, depthSnapshotLevels = captureDepth && streamDepth ? 1000 : 0 }, Json)); await writer.FlushAsync(cancellationToken); }
            catch { await writer.DisposeAsync(); throw; }
            lock (sync) { accumulator = new(symbol, tickSize); depth = captureDepth ? new() : null; depthState = captureDepth ? "connecting" : "unavailable"; depthInterval = streamDepth ? DepthStreamInterval : MarketDepthHistory.IntervalMilliseconds; depthSeeds=depthUpdates=0; recordLimit=false; nextDepth = DateTimeOffset.MinValue; received = null; recordingId = id; state = "connecting"; message = "Piyasa kaynağına bağlanıyor…"; healthy = true; }
            captureCancellation = new CancellationTokenSource(TimeSpan.FromHours(1));
            capture = CaptureAsync(writer, captureCancellation.Token);
        }
        catch (Exception error) when (stage == "recording_storage" && error is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("Akış başlangıcı başarısız. Stage: {Stage}, Symbol: {Symbol}, Code: {Code}, Failure: {Failure}", stage, symbol, "recording_storage", error.GetType().Name);
            throw new MarketFlowStartException("recording_storage", "Yerel kayıt alanına yazılamadı. Kayıt klasörünün erişimini ve boş disk alanını kontrol edin.", error);
        }
        finally { operations.Release(); }
    }

    private async Task<decimal> TickSizeAsync(string symbol, CancellationToken token)
    {
        // Only the read-only preflight is retried. No file or recording exists yet.
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(token);
        preparation.CancelAfter(TimeSpan.FromSeconds(20));
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            DateTimeOffset limitedUntil; lock (sync) limitedUntil = quotaUntil;
            if (limitedUntil > DateTimeOffset.UtcNow) throw RateLimited(limitedUntil);
            try
            {
                using var response = await client.GetAsync(MetadataSource, HttpCompletionOption.ResponseHeadersRead, preparation.Token);
                SetQuota(response);
                if ((int)response.StatusCode is 429 or 418)
                { lock (sync) limitedUntil = quotaUntil; throw RateLimited(limitedUntil); }
                if (!response.IsSuccessStatusCode)
                {
                    var transient = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                    logger?.LogWarning("Akış hazırlık isteği başarısız. Stage: metadata, Symbol: {Symbol}, Attempt: {Attempt}, Status: {Status}", symbol, attempt, (int)response.StatusCode);
                    if (!transient || attempt == 3) throw new MarketFlowStartException(transient ? "source_unavailable" : "source_rejected",
                        transient ? "Piyasa bilgisi şu anda alınamıyor. Kısa süre sonra yeniden deneyin." : "Piyasa kaynağı isteği kabul etmedi. Bağlantıyı kontrol edip yeniden deneyin.");
                }
                else
                {
                    if (response.Content.Headers.ContentLength > 4_000_000) throw new InvalidDataException();
                    await using var stream = await response.Content.ReadAsStreamAsync(preparation.Token);
                    using var buffer = new MemoryStream(); var chunk = new byte[8192]; int count;
                    while ((count = await stream.ReadAsync(chunk, preparation.Token)) > 0)
                    { if (buffer.Length + count > 4_000_000) throw new InvalidDataException(); await buffer.WriteAsync(chunk.AsMemory(0, count), preparation.Token); }
                    using var doc = JsonDocument.Parse(buffer.ToArray());
                    var tick = MarketPriceMetadata.TickSize(doc.RootElement, symbol);
                    logger?.LogInformation("Akış hazırlığı tamamlandı. Stage: metadata, Symbol: {Symbol}, Attempts: {Attempts}", symbol, attempt);
                    return tick;
                }
            }
            catch (OperationCanceledException error) when (!token.IsCancellationRequested)
            {
                logger?.LogWarning("Akış hazırlık isteği zaman aşımına uğradı. Stage: metadata, Symbol: {Symbol}, Attempt: {Attempt}", symbol, attempt);
                if (preparation.IsCancellationRequested || attempt == 3) throw new MarketFlowStartException("source_timeout", "Piyasa bilgisi zamanında alınamadı. Bağlantıyı kontrol edip yeniden deneyin.", error);
            }
            catch (HttpRequestException error)
            {
                logger?.LogWarning("Akış hazırlık bağlantısı başarısız. Stage: metadata, Symbol: {Symbol}, Attempt: {Attempt}, Failure: {Failure}", symbol, attempt, error.HttpRequestError);
                if (error.HttpRequestError is not (HttpRequestError.Unknown or HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError) || attempt == 3)
                    throw new MarketFlowStartException("source_unavailable", "Piyasa bilgisine bağlanılamadı. Bağlantıyı kontrol edip yeniden deneyin.", error);
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or KeyNotFoundException or FormatException or OverflowException or InvalidOperationException && error is not MarketFlowStartException)
            {
                logger?.LogWarning("Akış hazırlık verisi geçersiz. Stage: metadata, Symbol: {Symbol}, Failure: {Failure}", symbol, error.GetType().Name);
                throw new MarketFlowStartException("metadata_invalid", "Piyasa bilgisi doğrulanamadı. Önceki kayıt korunuyor; daha sonra yeniden deneyin.", error);
            }
            catch (IOException error)
            {
                logger?.LogWarning("Akış hazırlık yanıtı kesildi. Stage: metadata, Symbol: {Symbol}, Attempt: {Attempt}, Failure: {Failure}", symbol, attempt, error.GetType().Name);
                if (attempt == 3) throw new MarketFlowStartException("source_unavailable", "Piyasa bilgisi alınırken bağlantı kesildi. Yeniden deneyin.", error);
            }
            try { await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), preparation.Token); }
            catch (OperationCanceledException error) when (!token.IsCancellationRequested)
            { throw new MarketFlowStartException("source_timeout", "Piyasa bilgisi zamanında alınamadı. Yeniden deneyin.", error); }
        }
        throw new InvalidOperationException("Unreachable preflight state.");

        MarketFlowStartException RateLimited(DateTimeOffset until)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalSeconds));
            logger?.LogWarning("Akış hazırlığı kaynak sınırında. Stage: metadata, Symbol: {Symbol}, RetryAfterSeconds: {RetryAfterSeconds}", symbol, seconds);
            return new("source_rate_limited", $"Piyasa kaynağı istek sınırında. {seconds} saniye sonra yeniden deneyin.");
        }
    }

    private static bool ValidTick(decimal value) => value is >= .00000001m and <= 1000m && value == decimal.Round(value, 8);

    private static (string Symbol, decimal TickSize) Header(JsonElement row)
    {
        var symbol = row.GetProperty("symbol").GetString(); var version = row.GetProperty("version").GetInt32();
        if (row.GetProperty("kind").GetString() != "start" || row.GetProperty("source").GetString() != Source || row.GetProperty("bucketSeconds").GetInt32() != 5
            || !MarketFlowSymbols.IsSupported(symbol) || version is not (1 or 2 or 3 or 4) || version == 1 && symbol != Symbol)
            throw new InvalidDataException("Kayıt kaynağı doğrulanamadı.");
        if (version == 3 && (row.GetProperty("depthSource").GetString() != MarketDepthHistory.Source || row.GetProperty("depthLevels").GetInt32() != MarketDepthHistory.Levels
            || row.GetProperty("depthIntervalMs").GetInt32() != MarketDepthHistory.IntervalMilliseconds)) throw new InvalidDataException("Defter kaynağı doğrulanamadı.");
        if (version == 4 && (row.GetProperty("depthSource").GetString() != DepthStreamSource || row.GetProperty("depthLevels").GetInt32() != 50 || row.GetProperty("depthIntervalMs").GetInt32() != DepthStreamInterval || row.GetProperty("depthSnapshotSource").GetString() != MarketDepthHistory.Source || row.GetProperty("depthSnapshotLevels").GetInt32() != 1000)) throw new InvalidDataException("Defter akış kaynağı doğrulanamadı.");
        var tick = version == 1 ? .01m : row.GetProperty("tickSize").GetDecimal();
        if (!ValidTick(tick)) throw new InvalidDataException("Kayıt fiyat adımı doğrulanamadı.");
        return (symbol!, tick);
    }

    private async Task CaptureAsync(StreamWriter writer, CancellationToken token)
    {
        var failures = 0;
        using var streamLifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        var streamTask=depth is not null && streamDepth ? CaptureDepthStreamAsync(writer,streamLifetime.Token) : Task.CompletedTask;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    long? cursor;
                    lock (sync) cursor = accumulator.Last?.Id + 1;
                    await WaitForQuotaAsync(token);
                    var url = $"{Source}?symbol={accumulator.Symbol}&limit=1000" + (cursor is null ? "" : $"&fromId={cursor}");
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                    SetQuota(response);
                    if (!response.IsSuccessStatusCode)
                    {
                        var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Min(30, 3 * (failures + 1)));
                        throw new FlowConnectionException(Math.Clamp((int)delay.TotalSeconds, 3, 60));
                    }
                    if (response.Content.Headers.ContentLength > 512_000) throw new InvalidDataException("Kaynak yanıtı çok büyük.");
                    await using var stream = await response.Content.ReadAsStreamAsync(token);
                    using var buffer = new MemoryStream();
                    var chunk = new byte[8192]; int n;
                    while ((n = await stream.ReadAsync(chunk, token)) > 0) { if (buffer.Length + n > 512_000) throw new InvalidDataException("Kaynak yanıtı çok büyük."); await buffer.WriteAsync(chunk.AsMemory(0, n), token); }
                    using var document = JsonDocument.Parse(buffer.ToArray());
                    if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > 1000) throw new InvalidDataException("Kaynak şeması doğrulanamadı.");
                    var at = DateTimeOffset.UtcNow;
                    foreach (var row in document.RootElement.EnumerateArray())
                    {
                        var trade = FlowTrade.Parse(row, accumulator.Symbol);
                        if (trade.Time > at.AddMinutes(1)) throw new InvalidDataException("Kaynak işlem zamanı doğrulanamadı.");
                        lock (sync) accumulator.Validate(trade);
                        bool duplicate;
                        lock (sync) duplicate = accumulator.Contains(trade.Id);
                        if (duplicate) continue;
                        await WriteJournalAsync(writer,JsonSerializer.Serialize(new { kind = "trade", receivedAt = at, data = row }, Json),token,flush:false);
                        lock (sync) { accumulator.Add(trade); received = at; }
                    }
                    await FlushJournalAsync(writer,token);
                    if (writer.BaseStream.Length >= MaxBytes) { lock (sync) message = "64 MB kayıt sınırına ulaşıldı."; break; }
                    failures = 0;
                    lock (sync) { state = "live"; message = "Kaynak bağlı · 3 saniyelik sorgulama · Yerel kayıt açık"; }
                    if (depth is not null && !streamDepth && DateTimeOffset.UtcNow >= nextDepth) await CaptureDepthAsync(writer, token);
                    // Drain full pages by ID; never jump to the latest page and silently lose events.
                    await Task.Delay(document.RootElement.GetArrayLength() == 1000 ? 250 : 3000, token);
                }
                catch (Exception ex) when (ex is HttpRequestException or FlowConnectionException or TaskCanceledException && !token.IsCancellationRequested)
                {
                    failures++;
                    await WriteJournalAsync(writer,JsonSerializer.Serialize(new { kind = "interruption", at = DateTimeOffset.UtcNow }, Json),token);
                    lock (sync) { accumulator.MarkInterruption(); state = "reconnecting"; message = $"Kaynak bağlantısı kesildi · Yeniden deneme {failures}/5"; }
                    if (failures >= 5) { lock (sync) { state = "error"; message = "Kaynağa ulaşılamadı. Kaydı yeniden başlatabilirsiniz."; } break; }
                    await Task.Delay(TimeSpan.FromSeconds(ex is FlowConnectionException connection ? connection.DelaySeconds : Math.Min(30, 3 * failures)), token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (RecordingLimitException) { ReachedRecordingLimit(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException or KeyNotFoundException)
        { lock (sync) { state = "error"; healthy = false; message = "Veri veya kayıt doğrulanamadı. Oturum durduruldu."; } }
        finally
        {
            await streamLifetime.CancelAsync(); await streamTask;
            try
            {
                int events, gaps; bool recordingHealthy;
                lock (sync) { events = accumulator.Count; gaps = accumulator.Gaps; recordingHealthy = healthy; }
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { kind = "end", at = DateTimeOffset.UtcNow, events, gaps, healthy = recordingHealthy,
                    depthFrames = depth?.Count ?? 0, depthGaps = depth?.Gaps ?? 0, depthSeeds, depthUpdates }, Json));
                await writer.FlushAsync();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { lock (sync) { healthy = false; state = "error"; message = "Kayıt diske tamamlanamadı."; } }
            await writer.DisposeAsync();
            lock (sync) { if (depth is not null) depthState = "stopped"; if (state != "error") { state = "stopped"; message = recordLimit ? "64 MB kayıt sınırına ulaşıldı." : "Kayıt durdu · Oturum tekrar açılabilir"; } }
        }
    }

    private async Task CaptureDepthAsync(StreamWriter writer, CancellationToken token)
    {
        nextDepth = DateTimeOffset.UtcNow.AddMilliseconds(MarketDepthHistory.IntervalMilliseconds);
        TimeSpan? rateDelay = null;
        try
        {
            using var response = await client.GetAsync($"{MarketDepthHistory.Source}?symbol={accumulator.Symbol}&limit={MarketDepthHistory.Levels}", HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 429 or 418)
            {
                rateDelay = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(30);
                if (rateDelay < TimeSpan.FromSeconds(3)) rateDelay = TimeSpan.FromSeconds(3);
                nextDepth = DateTimeOffset.UtcNow.Add(rateDelay.Value);
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > 65536) throw new InvalidDataException("Defter yanıtı çok büyük.");
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var buffer = new MemoryStream(); var chunk = new byte[4096]; int count;
            while ((count = await stream.ReadAsync(chunk, token)) > 0)
            { if (buffer.Length + count > 65536) throw new InvalidDataException("Defter yanıtı çok büyük."); await buffer.WriteAsync(chunk.AsMemory(0, count), token); }
            using var document = JsonDocument.Parse(buffer.ToArray()); var at = DateTimeOffset.UtcNow;
            MarketDepthFrame frame; lock (sync) frame = depth!.Parse(document.RootElement, accumulator.Symbol, accumulator.TickSize, at);
            var line = JsonSerializer.Serialize(new { kind = "depth", receivedAt = at, data = document.RootElement }, Json);
            if (line.Length > 70000) throw new InvalidDataException("Defter kayıt satırı çok büyük.");
            await writer.WriteLineAsync(line);
            await writer.FlushAsync(token);
            lock (sync) { depth!.Add(frame); depthState = "live"; }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException or FormatException or OverflowException or InvalidOperationException or ArgumentException or KeyNotFoundException
            || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { kind = "depth_interruption", at = DateTimeOffset.UtcNow }, Json)); await writer.FlushAsync(token);
            lock (sync) { depth!.Interrupt(); depthState = "reconnecting"; }
            if (rateDelay is { } delay) await Task.Delay(delay, token);
        }
    }

    public async Task StopAsync()
    {
        await operations.WaitAsync();
        try { await StopCoreAsync(); } finally { operations.Release(); }
    }
    private async Task StopCoreAsync()
    {
        if (captureCancellation is not null) await captureCancellation.CancelAsync();
        if (capture is not null) await capture;
        captureCancellation?.Dispose(); captureCancellation = null; capture = null;
    }

    public async Task<IReadOnlyList<MarketFlowRecording>> ListAsync(CancellationToken cancellationToken = default)
    {
        await operations.WaitAsync(cancellationToken);
        try
        {
            var directory = await DirectoryAsync(cancellationToken);
            if (!Directory.Exists(directory)) return [];
            var result = new List<MarketFlowRecording>();
            foreach (var file in new DirectoryInfo(directory).GetFiles("*.jsonl").Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), "N", out _)).OrderByDescending(f => f.CreationTimeUtc).Take(20))
                result.Add(await InspectRecordingAsync(file, cancellationToken));
            return result;
        }
        finally { operations.Release(); }
    }

    public async Task LoadAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(recordingId, "N", out var id)) throw new InvalidOperationException("Geçersiz kayıt seçimi.");
        await operations.WaitAsync(cancellationToken);
        try
        {
            var directory = await DirectoryAsync(cancellationToken);
            await StopCoreAsync();
            var path = Path.Combine(directory, id.ToString("N") + ".jsonl");
            if (!File.Exists(path) || new FileInfo(path).Length > MaxBytes + 512_000) throw new InvalidOperationException("Kayıt bulunamadı veya boyutu geçersiz.");
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var parsed = await ReadRecordingAsync(input, cancellationToken);
            var loaded = parsed.Accumulator; var loadedDepth = parsed.Depth; var version = parsed.Version; var seeds = parsed.Seeds; var updates = parsed.Updates; var lastReceived = parsed.LastReceived;
            lock (sync) { accumulator = loaded; depth = loadedDepth; depthInterval=version==4?DepthStreamInterval:MarketDepthHistory.IntervalMilliseconds; depthSeeds=seeds; depthUpdates=updates; depthState = loadedDepth is null ? "unavailable" : "recorded"; this.recordingId = recordingId; received = lastReceived; state = "recorded"; message = "Kayıtlı oturum · Replay kullanılabilir"; healthy = true; }
        }
        finally { operations.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return; disposed = true; await StopAsync(); client.Dispose();
    }
    private sealed class FlowConnectionException(int delaySeconds) : Exception { public int DelaySeconds { get; } = delaySeconds; }
}

internal sealed record FlowTrade(long Id, DateTimeOffset Time, decimal Price, decimal Quantity, bool BuyerMaker)
{
    public static FlowTrade Parse(JsonElement row, string expectedSymbol = MarketFlowService.Symbol)
    {
        if (row.TryGetProperty("s", out var symbol) && symbol.GetString() != expectedSymbol) throw new InvalidDataException("Kaynak sembolü eşleşmiyor.");
        var trade = new FlowTrade(row.GetProperty("a").GetInt64(), DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("T").GetInt64()),
            decimal.Parse(row.GetProperty("p").GetString()!, CultureInfo.InvariantCulture), decimal.Parse(row.GetProperty("q").GetString()!, CultureInfo.InvariantCulture), row.GetProperty("m").GetBoolean());
        if (trade.Id < 0 || trade.Price <= 0 || trade.Price > 1_000_000 || trade.Quantity <= 0 || trade.Quantity > 1_000_000_000 || trade.Time.ToUnixTimeMilliseconds() <= 0) throw new InvalidDataException("Geçersiz kaynak işlemi.");
        return trade;
    }
}

internal sealed class FlowAccumulator(string symbol = MarketFlowService.Symbol, decimal tickSize = .01m)
{
    public string Symbol { get; } = symbol;
    public decimal TickSize { get; } = tickSize;
    private readonly Dictionary<long, FlowTrade> trades = [];
    private readonly SortedDictionary<long, Bucket> buckets = [];
    public FlowTrade? Last { get; private set; }
    public int Count => trades.Count;
    public int Gaps { get; private set; }
    private bool interrupted;
    public bool Contains(long id) => trades.ContainsKey(id);
    public void Validate(FlowTrade trade)
    {
        if (trades.TryGetValue(trade.Id, out var existing)) { if (existing != trade) throw new InvalidDataException("Aynı kimlikte farklı işlem."); return; }
        if (Count >= 250_000 || Last is not null && (trade.Id < Last.Id || trade.Time < Last.Time)) throw new InvalidDataException("İşlem sırası veya kayıt sınırı doğrulanamadı.");
    }
    public void MarkInterruption()
    {
        Gaps++; interrupted = true;
        if (buckets.Count > 0) { buckets.Last().Value.Partial = true; buckets.Last().Value.Discontinuous = true; }
    }
    public void Add(FlowTrade trade)
    {
        Validate(trade); if (trades.ContainsKey(trade.Id)) return;
        var key = trade.Time.ToUnixTimeSeconds() / 5 * 5;
        var missing = Last is not null && trade.Id != Last.Id + 1;
        if (missing) { Gaps++; buckets.Last().Value.Partial = true; buckets.Last().Value.Discontinuous = true; }
        if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = new Bucket(trade.Price);
        bucket.Partial |= buckets.Count == 1 || missing || interrupted;
        bucket.Discontinuous |= missing || interrupted;
        interrupted = false;
        bucket.High = Math.Max(bucket.High, trade.Price); bucket.Low = Math.Min(bucket.Low, trade.Price); bucket.Close = trade.Price; bucket.Volume += trade.Quantity;
        if (trade.BuyerMaker) bucket.Sell += trade.Price * trade.Quantity; else bucket.Buy += trade.Price * trade.Quantity;
        var level = bucket.Levels.GetValueOrDefault(trade.Price) ?? new MarketFlowLevel(trade.Price, 0, 0);
        bucket.Levels[trade.Price] = trade.BuyerMaker
            ? level with { SellQuote = level.SellQuote + trade.Price * trade.Quantity }
            : level with { BuyQuote = level.BuyQuote + trade.Price * trade.Quantity };
        trades[trade.Id] = trade; Last = trade;
    }
    public (IReadOnlyList<CandleDto>, IReadOnlyList<MarketFlowBar>) Build()
    {
        var candles = new List<CandleDto>(); var flow = new List<MarketFlowBar>();
        var lastTime = buckets.Count == 0 ? long.MinValue : buckets.Last().Key;
        foreach (var (time, b) in buckets)
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(time);
            candles.Add(new(Symbol, at, b.Open, b.High, b.Low, b.Close, b.Volume));
            flow.Add(new(at, b.Buy, b.Sell, b.Partial || time == lastTime, b.Levels.Values.OrderByDescending(x => x.Price).ToArray(), b.Discontinuous));
        }
        return (candles, flow);
    }
    private sealed class Bucket(decimal open)
    {
        public decimal Open { get; } = open;
        public decimal High = open, Low = open, Close = open, Volume, Buy, Sell;
        public bool Partial;
        public bool Discontinuous;
        public Dictionary<decimal, MarketFlowLevel> Levels { get; } = [];
    }
}

public static class MarketFlowRegistration
{
    public static IServiceCollection AddAlpheonMarketFlow(this IServiceCollection services, string contentRoot)
    {
        services.AddHttpClient("MarketFlow", client => client.Timeout = TimeSpan.FromSeconds(12))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddScoped<IMarketFlowService>(sp => new MarketFlowService(sp.GetRequiredService<IHttpClientFactory>().CreateClient("MarketFlow"),
            sp.GetRequiredService<IWorkspaceExecutionContextAccessor>(), Path.Combine(contentRoot, "App_Data", "MarketFlow"), captureDepth: true, streamDepth: true, logger: sp.GetRequiredService<ILogger<MarketFlowService>>(), workspaces: sp.GetRequiredService<IWorkspaceService>()));
        return services;
    }
}
