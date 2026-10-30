using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Caching.Memory;

namespace Alpheon.Infrastructure.Services;

public sealed class InstrumentCatalogService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IHttpClientFactory httpClientFactory,
    IAuditWriter audit,
    IEntitlementService entitlements,
    MarketPreviewCoordinator previewCoordinator,
    ILogger<InstrumentCatalogService> logger) : IInstrumentCatalogService
{
    public const string HttpClientName = "BinancePublicCatalog";
    private static readonly Uri SpotExchangeInfo = new("https://api.binance.com/api/v3/exchangeInfo");
    private static readonly Uri FuturesExchangeInfo = new("https://fapi.binance.com/fapi/v1/exchangeInfo");
    private static readonly Uri SpotKlines = new("https://api.binance.com/api/v3/klines");
    private static readonly Uri FuturesKlines = new("https://fapi.binance.com/fapi/v1/klines");
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);

    public async Task<int> RefreshBinanceAsync(CancellationToken cancellationToken = default)
    {
        await RefreshLock.WaitAsync(cancellationToken);
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            var spotTask = ReadAsync(client, SpotExchangeInfo, MarketType.Spot, cancellationToken);
            var futuresTask = ReadAsync(client, FuturesExchangeInfo, MarketType.Perpetual, cancellationToken);
            await Task.WhenAll(spotTask, futuresTask);
            if (spotTask.Result.Count == 0 || futuresTask.Result.Count == 0)
                throw new InvalidOperationException("Binance katalog yanıtı boş; mevcut parite durumları korunuyor.");
            var observed = spotTask.Result.Concat(futuresTask.Result).ToList();
            var now = DateTimeOffset.UtcNow;

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var existing = await db.InstrumentCatalog.AsNoTracking()
                .Where(x => x.Provider == "BINANCE" && x.Environment == ExchangeEnvironment.Live)
                .ToListAsync(cancellationToken);
            var changes = BuildCatalogChanges(existing, observed, now);
            db.InstrumentCatalog.AddRange(changes);
            await db.SaveChangesAsync(cancellationToken);
            return changes.Count;
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    public async Task<IReadOnlyList<InstrumentCatalogItem>> SearchAsync(
        Guid workspaceId,
        string userId,
        MarketType marketType,
        string? quoteAsset,
        string? query,
        int limit = 50,
        bool includeUnavailable = false,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 100);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: false, cancellationToken);
        var normalizedQuote = NormalizeAssetOrNull(quoteAsset);
        var normalizedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim().ToUpperInvariant();
        var rows = await LatestCatalog(db).AsNoTracking()
            .Where(x => x.Provider == "BINANCE" && x.Environment == ExchangeEnvironment.Live && x.MarketType == marketType &&
                (normalizedQuote == null || x.QuoteAsset == normalizedQuote) &&
                (normalizedQuery == null || x.Symbol.Contains(normalizedQuery) || x.BaseAsset.Contains(normalizedQuery)))
            .Where(x => includeUnavailable || x.Status == InstrumentStatus.Active)
            .OrderBy(x => x.BaseAsset).ThenBy(x => x.Symbol)
            .Take(limit)
            .ToListAsync(cancellationToken);
        return rows.Select(Map).ToList();
    }

    public async Task<InstrumentSnapshotResult> CreateSnapshotAsync(
        Guid workspaceId,
        string userId,
        IReadOnlyCollection<Guid> instrumentIds,
        string filterConfigJson,
        CancellationToken cancellationToken = default)
    {
        if (instrumentIds.Count == 0) throw new ArgumentException("En az bir işlem çifti seçin.", nameof(instrumentIds));
        using var filterDocument = JsonDocument.Parse(filterConfigJson);
        if (filterDocument.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Snapshot filtre ayarı bir JSON nesnesi olmalıdır.", nameof(filterConfigJson));
        var filter = filterDocument.RootElement;
        if (!filter.TryGetProperty("selected_instruments", out var selectedValue) || selectedValue.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Snapshot için selected_instruments listesi zorunludur.", nameof(filterConfigJson));
        var selectedSymbols = selectedValue.EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)
            .Select(item => item is null ? string.Empty : TradingPairNormalizer.Normalize(item).Replace("/", string.Empty, StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        if (selectedSymbols.Count == 0 || selectedSymbols.Contains(string.Empty))
            throw new ArgumentException("Snapshot en az bir geçerli işlem çifti içermelidir.", nameof(filterConfigJson));
        if (!filter.TryGetProperty("benchmark_symbol", out var benchmarkValue) || benchmarkValue.ValueKind != JsonValueKind.String)
            throw new ArgumentException("Snapshot benchmark_symbol içermelidir.", nameof(filterConfigJson));
        var benchmarkSymbol = TradingPairNormalizer.Normalize(benchmarkValue.GetString()!).Replace("/", string.Empty, StringComparison.Ordinal);

        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PaperTrading, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: true, cancellationToken);
        var rows = await LatestCatalog(db).Where(x => x.Provider == "BINANCE" && x.Environment == ExchangeEnvironment.Live && instrumentIds.Contains(x.Id)).ToListAsync(cancellationToken);
        if (rows.Count != instrumentIds.Distinct().Count() || rows.Any(x => x.Status != InstrumentStatus.Active))
            throw new InvalidOperationException("Seçili işlem çiftlerinden biri güncel katalogda aktif değil. Listeyi yenileyip tekrar seçin.");
        if (rows.Select(x => x.SettlementAsset).Distinct(StringComparer.Ordinal).Count() != 1)
            throw new InvalidOperationException("Bir snapshot içindeki işlem çiftleri aynı settlement varlığını kullanmalıdır.");
        if (rows.Select(x => x.MarketType).Distinct().Count() != 1)
            throw new InvalidOperationException("Spot ve perpetual işlem çiftleri aynı snapshot içinde karıştırılamaz.");
        var catalogSymbols = rows.Select(item => item.Symbol).ToHashSet(StringComparer.Ordinal);
        if (!selectedSymbols.Append(benchmarkSymbol).ToHashSet(StringComparer.Ordinal).SetEquals(catalogSymbols))
            throw new InvalidOperationException("Snapshot işlem çiftleri ve benchmark katalog kayıtlarıyla birebir eşleşmelidir.");

        var now = DateTimeOffset.UtcNow;
        var maxUniverseSize = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(item => item.WorkspaceId == workspaceId)
            .OrderByEffectivePriority()
            .Select(item => (int?)item.Plan!.MaxUniverseSize)
            .FirstOrDefaultAsync(cancellationToken)
            ?? await db.SubscriptionPlans.Where(item => item.Code == "PAPER")
                .Select(item => item.MaxUniverseSize).SingleAsync(cancellationToken);
        if (selectedSymbols.Count > maxUniverseSize)
            throw new UnauthorizedAccessException($"Planınız en fazla {maxUniverseSize} işlem çifti seçmenize izin verir.");

        var ids = rows.Select(x => x.Id).Order().ToArray();
        var catalogVersion = rows.Max(x => x.MetadataVersion);
        var canonicalFilter = StrategyConfigCanonicalizer.Canonicalize(filterConfigJson, 1, "instrument-catalog-v1").Json;
        var hashInput = string.Join(',', ids) + '\n' + catalogVersion.ToString(CultureInfo.InvariantCulture) + '\n' + canonicalFilter;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))).ToLowerInvariant();
        var existing = await db.InstrumentSnapshots.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.SnapshotHash == hash, cancellationToken);
        if (existing is not null) return new(existing.Id, existing.SnapshotHash, existing.AsOf, rows.Select(Map).ToList());
        var snapshot = new InstrumentSnapshot
        {
            WorkspaceId = workspaceId,
            CatalogVersion = catalogVersion,
            InstrumentIdsJson = JsonSerializer.Serialize(ids),
            FilterConfigJson = canonicalFilter,
            SnapshotHash = hash,
            AsOf = DateTimeOffset.UtcNow
        };
        db.InstrumentSnapshots.Add(snapshot);
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "instrument-snapshot.created", $"instrument-snapshot:{snapshot.Id:N}", new { snapshot.SnapshotHash, count = ids.Length }, cancellationToken);
        return new(snapshot.Id, snapshot.SnapshotHash, snapshot.AsOf, rows.Select(Map).ToList());
    }

    public async Task<IReadOnlyList<CandleDto>> GetRecentClosedCandlesAsync(
        Guid workspaceId,
        string userId,
        MarketType marketType,
        string symbol,
        string timeframe,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 20, 200);
        var normalizedSymbol = TradingPairNormalizer.Normalize(symbol).Replace("/", string.Empty, StringComparison.Ordinal);
        var allowedTimeframes = new HashSet<string>(StringComparer.Ordinal) { "15m", "1h", "4h", "1d" };
        if (!allowedTimeframes.Contains(timeframe)) throw new ArgumentException("Desteklenmeyen mum zaman dilimi.", nameof(timeframe));

        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PaperTrading, cancellationToken);
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            await RequireMembershipAsync(db, workspaceId, userId, write: false, cancellationToken);
            var active = await LatestCatalog(db).AsNoTracking().AnyAsync(x =>
                x.Provider == "BINANCE" && x.Environment == ExchangeEnvironment.Live && x.MarketType == marketType &&
                x.Symbol == normalizedSymbol && x.Status == InstrumentStatus.Active, cancellationToken);
            if (!active) throw new InvalidOperationException("Seçili işlem çifti güncel Binance kataloğunda aktif değil.");
        }

        var endpoint = marketType == MarketType.Perpetual ? FuturesKlines : SpotKlines;
        var uri = new Uri($"{endpoint}?symbol={Uri.EscapeDataString(normalizedSymbol)}&interval={Uri.EscapeDataString(timeframe)}&limit={limit + 1}");
        var cacheKey = $"{marketType}:{normalizedSymbol}:{timeframe}:{limit}";
        IReadOnlyList<CandleDto> candles;
        try
        {
            candles = await previewCoordinator.GetOrCreateSharedCandlesAsync(workspaceId, userId, cacheKey,
                () => ReadClosedCandlesAsync(httpClientFactory.CreateClient(HttpClientName), uri, normalizedSymbol, limit, cancellationToken),
                cancellationToken);
        }
        catch (MarketPreviewQuotaExceededException exception)
        {
            logger.LogWarning("Market preview rate limit reached for workspace {WorkspaceId}; retry after {RetryAfterSeconds}s.",
                workspaceId, Math.Ceiling(exception.RetryAfter.TotalSeconds));
            throw new InvalidOperationException($"Çok sık fiyat önizlemesi istendi. {Math.Max(1, (int)Math.Ceiling(exception.RetryAfter.TotalSeconds))} saniye sonra yeniden deneyin.");
        }
        catch (MarketPreviewInProgressException exception)
        {
            logger.LogInformation("Market preview is being prepared by another node for workspace {WorkspaceId}; retry after {RetryAfterSeconds}s.",
                workspaceId, Math.Ceiling(exception.RetryAfter.TotalSeconds));
            throw new InvalidOperationException($"Fiyat önizlemesi başka bir sunucuda hazırlanıyor. {Math.Max(1, (int)Math.Ceiling(exception.RetryAfter.TotalSeconds))} saniye sonra yeniden deneyin.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Binance market preview request failed for {MarketType} {Symbol} {Timeframe}.", marketType, normalizedSymbol, timeframe);
            throw;
        }
        if (candles.Count == 0 || !MarketCandleFreshnessPolicy.IsFresh(candles[^1].Timestamp, timeframe, DateTimeOffset.UtcNow))
            throw new InvalidOperationException("Binance son kapanmış mum verisi güncel değil; fiyat senaryosu oluşturulmadı.");
        return candles;
    }

    internal static IQueryable<InstrumentCatalog> LatestCatalog(ApplicationDbContext db) =>
        db.InstrumentCatalog.Where(row => !db.InstrumentCatalog.Any(newer =>
            newer.Provider == row.Provider && newer.Environment == row.Environment &&
            newer.MarketType == row.MarketType && newer.Symbol == row.Symbol &&
            (newer.ObservedAt > row.ObservedAt ||
             (newer.ObservedAt == row.ObservedAt && newer.MetadataVersion > row.MetadataVersion))));

    internal static IReadOnlyList<InstrumentCatalog> BuildCatalogChanges(
        IReadOnlyList<InstrumentCatalog> existing, IReadOnlyList<InstrumentCatalog> observed, DateTimeOffset now)
    {
        var latest = existing.GroupBy(x => (x.MarketType, x.Symbol))
            .ToDictionary(x => x.Key, x => x.OrderByDescending(item => item.ObservedAt).ThenByDescending(item => item.MetadataVersion).First());
        var seen = observed.Select(x => (x.MarketType, x.Symbol)).ToHashSet();
        var candidates = observed.ToList();
        foreach (var prior in latest.Values.Where(x => x.Status == InstrumentStatus.Active && !seen.Contains((x.MarketType, x.Symbol))))
            candidates.Add(new InstrumentCatalog
            {
                Provider = prior.Provider, Environment = prior.Environment, MarketType = prior.MarketType,
                Symbol = prior.Symbol, BaseAsset = prior.BaseAsset, QuoteAsset = prior.QuoteAsset,
                SettlementAsset = prior.SettlementAsset, ContractType = prior.ContractType,
                Status = InstrumentStatus.Suspended, TickSize = prior.TickSize, StepSize = prior.StepSize,
                MinimumQuantity = prior.MinimumQuantity, MinimumNotional = prior.MinimumNotional
            });
        var changes = new List<InstrumentCatalog>();
        foreach (var item in candidates)
        {
            latest.TryGetValue((item.MarketType, item.Symbol), out var prior);
            var fingerprint = MetadataVersion(item);
            if (prior is not null && MetadataVersion(prior) == fingerprint) continue;
            var usedVersions = existing.Where(x => x.MarketType == item.MarketType && x.Symbol == item.Symbol)
                .Select(x => x.MetadataVersion).ToHashSet();
            // A -> suspended -> A is a new observation, not a duplicate of the
            // historical A row. Preserve immutable snapshot identities.
            while (usedVersions.Contains(fingerprint)) fingerprint = fingerprint == long.MaxValue ? 0 : fingerprint + 1;
            item.MetadataVersion = fingerprint;
            item.ObservedAt = prior is not null && prior.ObservedAt >= now ? prior.ObservedAt.AddTicks(1) : now;
            changes.Add(item);
        }
        return changes;
    }

    internal static async Task<List<InstrumentCatalog>> ReadAsync(HttpClient client, Uri uri, MarketType marketType, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken), new JsonDocumentOptions { MaxDepth = 32 });
        if (!payload.RootElement.TryGetProperty("symbols", out var symbols) || symbols.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Binance enstrüman kataloğu geçersiz.");
        var result = new List<InstrumentCatalog>();
        foreach (var symbol in symbols.EnumerateArray())
        {
            var code = Text(symbol, "symbol");
            var baseAsset = Text(symbol, "baseAsset");
            var quoteAsset = Text(symbol, "quoteAsset");
            if (code is null || baseAsset is null || quoteAsset is null) continue;
            if (marketType == MarketType.Perpetual && Text(symbol, "contractType") != "PERPETUAL") continue;
            var status = Text(symbol, "status") == "TRADING" ? InstrumentStatus.Active : InstrumentStatus.Suspended;
            var filters = symbol.TryGetProperty("filters", out var filterArray) && filterArray.ValueKind == JsonValueKind.Array ? filterArray : default;
            result.Add(new InstrumentCatalog
            {
                Provider = "BINANCE", Environment = ExchangeEnvironment.Live, MarketType = marketType,
                Symbol = code, BaseAsset = baseAsset, QuoteAsset = quoteAsset,
                SettlementAsset = marketType == MarketType.Perpetual ? Text(symbol, "marginAsset") ?? quoteAsset : quoteAsset,
                ContractType = marketType == MarketType.Perpetual ? "PERPETUAL" : "SPOT", Status = status,
                TickSize = FilterDecimal(filters, "PRICE_FILTER", "tickSize"),
                StepSize = FilterDecimal(filters, "LOT_SIZE", "stepSize"),
                MinimumQuantity = FilterDecimal(filters, "LOT_SIZE", "minQty"),
                MinimumNotional = Math.Max(
                    Math.Max(FilterDecimal(filters, "MIN_NOTIONAL", "notional"), FilterDecimal(filters, "MIN_NOTIONAL", "minNotional")),
                    FilterDecimal(filters, "NOTIONAL", "minNotional"))
            });
        }
        return result;
    }

    internal static async Task<IReadOnlyList<CandleDto>> ReadClosedCandlesAsync(
        HttpClient client, Uri uri, string symbol, int limit, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken), new JsonDocumentOptions { MaxDepth = 8 });
        if (payload.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Binance mum verisi geçersiz.");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = new List<CandleDto>();
        foreach (var row in payload.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 7 ||
                !row[0].TryGetInt64(out var openTime) || !row[6].TryGetInt64(out var closeTime) || closeTime >= now ||
                !TryDecimal(row[1], out var open) || !TryDecimal(row[2], out var high) ||
                !TryDecimal(row[3], out var low) || !TryDecimal(row[4], out var close) || !TryDecimal(row[5], out var volume))
                continue;
            result.Add(new(symbol, DateTimeOffset.FromUnixTimeMilliseconds(openTime), open, high, low, close, volume));
        }
        return result.OrderBy(x => x.Timestamp).TakeLast(Math.Clamp(limit, 1, 200)).ToArray();
    }

    private static bool TryDecimal(JsonElement value, out decimal result) =>
        value.ValueKind == JsonValueKind.String
            ? decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out result)
            : value.TryGetDecimal(out result);

    private static decimal FilterDecimal(JsonElement filters, string filterType, string property)
    {
        if (filters.ValueKind != JsonValueKind.Array) return 0;
        foreach (var item in filters.EnumerateArray())
            if (Text(item, "filterType") == filterType && item.TryGetProperty(property, out var value) &&
                decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) return number;
        return 0;
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim().ToUpperInvariant() : null;
    private static string? NormalizeAssetOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length is < 2 or > 15 || normalized.Any(x => !char.IsAsciiLetterOrDigit(x)))
            throw new ArgumentException("Kotasyon varlığı geçersiz.", nameof(value));
        return normalized;
    }
    private static long MetadataVersion(InstrumentCatalog item)
    {
        var value = string.Join('|', item.Provider, item.MarketType, item.Symbol, item.BaseAsset, item.QuoteAsset,
            item.SettlementAsset, item.Status, item.TickSize, item.StepSize, item.MinimumQuantity, item.MinimumNotional);
        return BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value))) & long.MaxValue;
    }
    private static InstrumentCatalogItem Map(InstrumentCatalog item) => new(item.Id, item.Provider, item.Environment, item.MarketType,
        item.Symbol, item.BaseAsset, item.QuoteAsset, item.SettlementAsset, item.Status, item.TickSize, item.StepSize,
        item.MinimumQuantity, item.MinimumNotional, item.ObservedAt);
    private static async Task RequireMembershipAsync(ApplicationDbContext db, Guid workspaceId, string userId, bool write, CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role) || write && !WorkspaceRolePermissions.CanWrite(role))
            throw new UnauthorizedAccessException("Bu enstrüman kataloğu işlemi için çalışma alanı yetkiniz yok.");
    }
}

internal sealed class MarketPreviewQuotaExceededException(TimeSpan retryAfter) : Exception
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

internal sealed class MarketPreviewInProgressException(TimeSpan retryAfter) : Exception
{
    public TimeSpan RetryAfter { get; } = retryAfter > TimeSpan.Zero ? retryAfter : TimeSpan.FromSeconds(1);
}

public sealed class MarketPreviewCoordinator(
    IMemoryCache cache,
    TimeProvider clock,
    IMarketPreviewSharedStore? sharedStore = null)
{
    private const int PermitLimit = 12;
    private static readonly TimeSpan WindowDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CandleCacheDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FetchLeaseDuration = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan SharedResultWaitDuration = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SharedResultPollInterval = TimeSpan.FromMilliseconds(100);
    private readonly object cacheSync = new();

    public bool TryAcquire(Guid workspaceId, string userId, out TimeSpan retryAfter)
    {
        var key = $"market-preview:limit:{workspaceId:N}:{userId}";
        RequestWindow window;
        lock (cacheSync)
        {
            window = cache.GetOrCreate(key, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = WindowDuration + TimeSpan.FromSeconds(10);
                return new RequestWindow(clock.GetUtcNow());
            })!;
        }
        lock (window.Sync)
        {
            var now = clock.GetUtcNow();
            if (now - window.StartedAt >= WindowDuration)
            {
                window.StartedAt = now;
                window.Count = 0;
            }
            if (window.Count >= PermitLimit)
            {
                retryAfter = WindowDuration - (now - window.StartedAt);
                return false;
            }
            window.Count++;
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    public bool TryGetCandles(string key, out IReadOnlyList<CandleDto> candles) =>
        cache.TryGetValue(CandleKey(key), out candles!);

    public async Task<IReadOnlyList<CandleDto>> GetOrCreateSharedCandlesAsync(
        Guid workspaceId,
        string userId,
        string key,
        Func<Task<IReadOnlyList<CandleDto>>> factory,
        CancellationToken cancellationToken)
    {
        if (TryGetCandles(key, out var cached)) return cached;
        var gate = GetGate(key);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (TryGetCandles(key, out cached)) return cached;
            var now = clock.GetUtcNow();
            if (sharedStore is not null)
            {
                var shared = await sharedStore.ReadCandlesAsync(key, now, cancellationToken);
                if (shared is not null)
                {
                    cache.Set(CandleKey(key), shared, CandleCacheDuration);
                    return shared;
                }
                return await GetOrCreateWithDistributedLeaseAsync(
                    workspaceId, userId, key, factory, cancellationToken);
            }
            if (!TryAcquire(workspaceId, userId, out var retryAfter))
                throw new MarketPreviewQuotaExceededException(retryAfter);

            var created = (await factory()).ToArray();
            cache.Set(CandleKey(key), (IReadOnlyList<CandleDto>)created, CandleCacheDuration);
            return created;
        }
        finally { gate.Release(); }
    }

    private async Task<IReadOnlyList<CandleDto>> GetOrCreateWithDistributedLeaseAsync(
        Guid workspaceId,
        string userId,
        string key,
        Func<Task<IReadOnlyList<CandleDto>>> factory,
        CancellationToken cancellationToken)
    {
        var waitStarted = Stopwatch.GetTimestamp();
        var lastRetryAfter = FetchLeaseDuration;
        while (Stopwatch.GetElapsedTime(waitStarted) < SharedResultWaitDuration)
        {
            var now = clock.GetUtcNow();
            var lease = await sharedStore!.TryAcquireFetchLeaseAsync(
                key, now, FetchLeaseDuration, cancellationToken);
            if (lease.CachedCandles is not null)
            {
                cache.Set(CandleKey(key), lease.CachedCandles, CandleCacheDuration);
                return lease.CachedCandles;
            }
            if (lease.Acquired)
                return await FetchAsLeaseOwnerAsync(workspaceId, userId, key, lease.LeaseToken!, factory, cancellationToken);

            lastRetryAfter = lease.RetryAfter;
            var waitRemaining = SharedResultWaitDuration - Stopwatch.GetElapsedTime(waitStarted);
            if (waitRemaining <= TimeSpan.Zero) break;
            await Task.Delay(
                waitRemaining < SharedResultPollInterval ? waitRemaining : SharedResultPollInterval,
                cancellationToken);
        }
        throw new MarketPreviewInProgressException(lastRetryAfter);
    }

    private async Task<IReadOnlyList<CandleDto>> FetchAsLeaseOwnerAsync(
        Guid workspaceId,
        string userId,
        string key,
        string leaseToken,
        Func<Task<IReadOnlyList<CandleDto>>> factory,
        CancellationToken cancellationToken)
    {
        var ownsLease = true;
        try
        {
            var now = clock.GetUtcNow();
            var quota = await sharedStore!.TryAcquireAsync(
                workspaceId, userId, now, PermitLimit, WindowDuration, cancellationToken);
            if (!quota.Acquired) throw new MarketPreviewQuotaExceededException(quota.RetryAfter);

            var created = (await factory()).ToArray();
            if (created.Length == 0)
            {
                try { await sharedStore.ReleaseFetchLeaseAsync(key, leaseToken, CancellationToken.None); }
                catch { /* The empty provider result remains authoritative; lease expiry is the fallback. */ }
                ownsLease = false;
                return created;
            }
            var completedAt = clock.GetUtcNow();
            var completed = await sharedStore.CompleteFetchLeaseAsync(
                key, leaseToken, created, completedAt, completedAt + CandleCacheDuration, cancellationToken);
            if (!completed)
            {
                var winner = await sharedStore.ReadCandlesAsync(key, completedAt, cancellationToken);
                if (winner is not null)
                {
                    cache.Set(CandleKey(key), winner, CandleCacheDuration);
                    return winner;
                }
                throw new MarketPreviewInProgressException(TimeSpan.FromSeconds(1));
            }

            ownsLease = false;
            cache.Set(CandleKey(key), (IReadOnlyList<CandleDto>)created, CandleCacheDuration);
            return created;
        }
        finally
        {
            if (ownsLease)
            {
                try { await sharedStore!.ReleaseFetchLeaseAsync(key, leaseToken, CancellationToken.None); }
                catch { /* Preserve the provider, quota or cancellation failure. Expiry remains the safety net. */ }
            }
        }
    }

    public async Task<IReadOnlyList<CandleDto>> GetOrCreateCandlesAsync(
        string key,
        Func<Task<IReadOnlyList<CandleDto>>> factory,
        CancellationToken cancellationToken)
    {
        if (TryGetCandles(key, out var cached)) return cached;
        var gate = GetGate(key);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (TryGetCandles(key, out cached)) return cached;
            var created = (await factory()).ToArray();
            cache.Set(CandleKey(key), (IReadOnlyList<CandleDto>)created, CandleCacheDuration);
            return created;
        }
        finally { gate.Release(); }
    }

    private SemaphoreSlim GetGate(string key)
    {
        lock (cacheSync)
        {
            return cache.GetOrCreate($"market-preview:gate:{key}", entry =>
            {
                entry.SlidingExpiration = TimeSpan.FromMinutes(10);
                return new SemaphoreSlim(1, 1);
            })!;
        }
    }

    private static string CandleKey(string key) => $"market-preview:candles:{key}";

    private sealed class RequestWindow(DateTimeOffset startedAt)
    {
        public object Sync { get; } = new();
        public DateTimeOffset StartedAt { get; set; } = startedAt;
        public int Count { get; set; }
    }
}

public sealed class InstrumentCatalogRefreshWorker(IServiceScopeFactory scopeFactory, ILogger<InstrumentCatalogRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var catalog = scope.ServiceProvider.GetRequiredService<IInstrumentCatalogService>();
                var changed = await catalog.RefreshBinanceAsync(stoppingToken);
                logger.LogInformation("Binance enstrüman kataloğu yenilendi. Değişen kayıt: {ChangedCount}", changed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogWarning(exception, "Binance enstrüman kataloğu yenilenemedi; son doğrulanmış katalog korunuyor."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
