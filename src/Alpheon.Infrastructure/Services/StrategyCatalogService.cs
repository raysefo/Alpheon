using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class StrategyCatalogService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements) : IStrategyCatalogService
{
    public async Task<StrategySummary> CreateAsync(
        CreateStrategyCommand command,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(command.WorkspaceId, command.UserId);
        var name = ValidateName(command.Name);
        await RequireEditorEntitlementAsync(command.WorkspaceId, command.EditorMode, cancellationToken);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, write: true, cancellationToken);
        var snapshotHash = await GetSnapshotHashAsync(db, command.WorkspaceId, command.InstrumentSnapshotId, cancellationToken);
        var modeSafeConfig = EnforceEditorMode(command.ConfigJson, command.EditorMode);
        var canonical = StrategyConfigCanonicalizer.Canonicalize(
            modeSafeConfig, command.SchemaVersion, command.EngineVersion, snapshotHash);
        await ValidateProductRulesAsync(db, command.WorkspaceId, command.InstrumentSnapshotId, canonical.Json, cancellationToken);

        var definition = new StrategyDefinition
        {
            WorkspaceId = command.WorkspaceId,
            Name = name,
            Description = TrimToNull(command.Description),
            OwnerUserId = command.UserId
        };
        var version = new StrategyVersion
        {
            WorkspaceId = command.WorkspaceId,
            StrategyDefinitionId = definition.Id,
            VersionNumber = 1,
            SchemaVersion = command.SchemaVersion,
            EngineVersion = command.EngineVersion.Trim(),
            CanonicalConfigJson = canonical.Json,
            ConfigHash = canonical.Hash,
            InstrumentSnapshotId = command.InstrumentSnapshotId,
            CreatedByUserId = command.UserId,
            ChangeNote = TrimToNull(command.ChangeNote)
        };
        definition.Versions.Add(version);
        db.StrategyDefinitions.Add(definition);
        db.AuditLogs.Add(Audit(command.WorkspaceId, command.UserId, "strategy.created", definition.Id, null, canonical.Hash));
        await db.SaveChangesAsync(cancellationToken);
        return Map(definition, version);
    }

    public async Task<StrategyVersionSummary> CreateVersionAsync(
        CreateStrategyVersionCommand command,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(command.WorkspaceId, command.UserId);
        await RequireEditorEntitlementAsync(command.WorkspaceId, command.EditorMode, cancellationToken);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, write: true, cancellationToken);
        var snapshotHash = await GetSnapshotHashAsync(db, command.WorkspaceId, command.InstrumentSnapshotId, cancellationToken);
        var modeSafeConfig = EnforceEditorMode(command.ConfigJson, command.EditorMode);
        var canonical = StrategyConfigCanonicalizer.Canonicalize(
            modeSafeConfig, command.SchemaVersion, command.EngineVersion, snapshotHash);
        await ValidateProductRulesAsync(db, command.WorkspaceId, command.InstrumentSnapshotId, canonical.Json, cancellationToken);

        var version = await CreateVersionSerializableAsync(db, command, canonical, cancellationToken);
        return Map(version);
    }

    public async Task<IReadOnlyList<StrategySummary>> ListAsync(
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(workspaceId, userId);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: false, cancellationToken);
        var definitions = await db.StrategyDefinitions.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                Definition = x,
                Latest = x.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        return definitions.Select(x => Map(x.Definition, x.Latest)).ToList();
    }

    public async Task<IReadOnlyList<StrategyVersionOption>> ListVersionsAsync(
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity(workspaceId, userId);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: false, cancellationToken);
        return await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderBy(x => x.StrategyDefinition!.Name)
            .ThenByDescending(x => x.VersionNumber)
            .Select(x => new StrategyVersionOption(
                x.StrategyDefinitionId,
                x.StrategyDefinition!.Name,
                x.Id,
                x.VersionNumber,
                x.ConfigHash,
                x.CreatedAt,
                x.ChangeNote,
                x.CanonicalConfigJson))
            .ToListAsync(cancellationToken);
    }

    private async Task RequireEditorEntitlementAsync(Guid workspaceId, StrategyEditorMode editorMode, CancellationToken cancellationToken)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PaperTrading, cancellationToken);
        if (editorMode == StrategyEditorMode.Expert)
            await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.StrategyLab, cancellationToken);
    }

    private async Task<StrategyVersion> CreateVersionSerializableAsync(
        ApplicationDbContext strategyContext,
        CreateStrategyVersionCommand command,
        CanonicalStrategyConfig canonical,
        CancellationToken cancellationToken)
    {
        var executionStrategy = strategyContext.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var versionDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await versionDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await RequireMembershipAsync(versionDb, command.WorkspaceId, command.UserId, write: true, cancellationToken);
            var definition = await versionDb.StrategyDefinitions.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.Id == command.StrategyDefinitionId && x.WorkspaceId == command.WorkspaceId, cancellationToken)
                ?? throw new KeyNotFoundException("Strateji bulunamadı.");
            if (definition.Status == StrategyStatus.Archived)
                throw new InvalidOperationException("Arşivlenmiş stratejiye yeni sürüm eklenemez.");
            var previous = await versionDb.StrategyVersions.IgnoreQueryFilters()
                .Where(x => x.StrategyDefinitionId == definition.Id && x.WorkspaceId == command.WorkspaceId)
                .OrderByDescending(x => x.VersionNumber)
                .FirstOrDefaultAsync(cancellationToken);
            var version = new StrategyVersion
            {
                WorkspaceId = command.WorkspaceId,
                StrategyDefinitionId = definition.Id,
                VersionNumber = (previous?.VersionNumber ?? 0) + 1,
                SchemaVersion = command.SchemaVersion,
                EngineVersion = command.EngineVersion.Trim(),
                CanonicalConfigJson = canonical.Json,
                ConfigHash = canonical.Hash,
                InstrumentSnapshotId = command.InstrumentSnapshotId,
                CreatedByUserId = command.UserId,
                SupersedesVersionId = previous?.Id,
                ChangeNote = TrimToNull(command.ChangeNote)
            };
            versionDb.StrategyVersions.Add(version);
            versionDb.AuditLogs.Add(Audit(command.WorkspaceId, command.UserId, "strategy.version.created", version.Id, previous?.ConfigHash, canonical.Hash));
            await versionDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return version;
        });
    }

    private static async Task RequireMembershipAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        string userId,
        bool write,
        CancellationToken cancellationToken)
    {
        var membership = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (membership is null || write && membership == WorkspaceRole.Viewer)
            throw new UnauthorizedAccessException("Bu çalışma alanında gerekli yetkiniz yok.");
    }

    private static async Task<string?> GetSnapshotHashAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        Guid? snapshotId,
        CancellationToken cancellationToken)
    {
        if (snapshotId is null) return null;
        return await db.InstrumentSnapshots.IgnoreQueryFilters()
            .Where(x => x.Id == snapshotId && x.WorkspaceId == workspaceId)
            .Select(x => x.SnapshotHash).SingleOrDefaultAsync(cancellationToken)
            ?? throw new ArgumentException("Enstrüman snapshot'ı bu çalışma alanında bulunamadı.", nameof(snapshotId));
    }

    private static async Task ValidateProductRulesAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        Guid? instrumentSnapshotId,
        string canonicalJson,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(canonicalJson);
        var root = document.RootElement;
        QuoteAmountReview.Validate(root);
        var risk = Decimal(root, "risk_per_trade");
        if (risk is not null && (risk < 0.005m || risk > 0.02m))
            throw new ArgumentOutOfRangeException("risk_per_trade", "İşlem başına risk %0,50 ile %2,00 arasında olmalıdır.");
        var maxTotalRisk = Decimal(root, "max_total_risk");
        if (risk is not null && maxTotalRisk is not null && risk > maxTotalRisk)
            throw new ArgumentException("İşlem başına risk toplam risk sınırını aşamaz.");
        ValidateTimeframes(root);
        ValidateRiskAndAllocation(root);
        ValidateExpertRanges(root);
        ValidateDirections(root);
        ValidateMarketAndSettlement(root);
        await ValidateSnapshotMatchesConfigAsync(db, workspaceId, instrumentSnapshotId, root, cancellationToken);

        var selectedCount = CountDistinctStrings(root, "selected_instruments");
        if (selectedCount is null) return;
        var universeSize = Integer(root, "universe_size");
        if (universeSize is not null && (universeSize < 1 || universeSize > selectedCount))
            throw new ArgumentOutOfRangeException("universe_size", "Dinamik coin evreni büyüklüğü seçili işlem çifti sayısı içinde olmalıdır.");
        var now = DateTimeOffset.UtcNow;
        var maxUniverseSize = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderByEffectivePriority()
            .Select(x => (int?)x.Plan!.MaxUniverseSize)
            .FirstOrDefaultAsync(cancellationToken)
            ?? await db.SubscriptionPlans.Where(x => x.Code == "PAPER")
                .Select(x => x.MaxUniverseSize).SingleAsync(cancellationToken);
        if (selectedCount == 0 || selectedCount > maxUniverseSize)
            throw new ArgumentOutOfRangeException("selected_instruments",
                $"En az bir, en fazla planınızın izin verdiği {maxUniverseSize} enstrüman seçebilirsiniz.");
    }

    internal static string EnforceEditorMode(string configJson, StrategyEditorMode editorMode)
    {
        var root = JsonNode.Parse(configJson, documentOptions: new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 64
        }) as JsonObject ?? throw new ArgumentException("Strateji ayarı bir JSON nesnesi olmalıdır.", nameof(configJson));
        // Borsa/kontrat kaynaklı maliyetler kullanıcı payload'ıyla sıfırlanamaz. Bağlantı
        // bazlı ücret tarifesi geldiğinde bu muhafazakâr snapshot'ın yerini o değer alır.
        root["taker_fee_rate"] = 0.00075m;
        root["spread_bps"] = 2m;
        root["funding_interval_hours"] = 8;
        if (editorMode == StrategyEditorMode.Expert)
        {
            root["editor_mode"] = StrategyEditorMode.Expert.ToString();
            return root.ToJsonString();
        }
        root["stop_atr_multiplier"] = Choice(root, "stop_atr_multiplier", 1.5m, 1.2m, 1.5m, 2m);
        root["trailing_atr_multiplier"] = Choice(root, "trailing_atr_multiplier", 2.4m, 1.5m, 2m, 2.4m, 3m);
        root["tp1_r_multiple"] = Choice(root, "tp1_r_multiple", 1.5m, 1m, 1.5m, 2m, 3m);
        root["tp1_fraction"] = Choice(root, "tp1_fraction", 0.40m, 0.25m, 0.40m, 0.50m, 0.75m);
        root["max_hold_hours"] = Choice(root, "max_hold_hours", 72m, 24m, 48m, 72m, 120m);
        root["max_drawdown"] = Choice(root, "max_drawdown", 0.10m, 0.05m, 0.075m, 0.10m);
        root["daily_loss_limit"] = Choice(root, "daily_loss_limit", 0.025m, 0.01m, 0.015m, 0.025m);
        root["max_consecutive_losses"] = (int)Choice(root, "max_consecutive_losses", 4m, 3m, 4m, 5m);
        root["adx_threshold"] = 22m;
        root["min_quote_volume"] ??= 5_000_000m;
        root["slippage_bps"] = 5m;
        root["cooldown_bars"] = 2;
        var risk = root["risk_per_trade"]?.GetValue<decimal>() ?? 0.01m;
        var positions = root["max_positions"] is null
            ? 2
            : root["max_positions"] is JsonValue positionValue && positionValue.TryGetValue<int>(out var submittedPositions)
                ? submittedPositions
                : throw new ArgumentException("Pozisyon sayısı tam sayı olmalıdır.", "max_positions");
        if (positions is < 1 or > 4) throw new ArgumentOutOfRangeException("max_positions", "Basit modda pozisyon sayısı 1 ile 4 arasında olmalıdır.");
        root["max_total_risk"] = Math.Min(0.10m, risk * Math.Clamp(positions, 1, 20));
        var allocation = Choice(root, "target_position_allocation", 0.45m, 0.15m, 0.30m, 0.45m);
        root["target_position_allocation"] = allocation;
        root["max_symbol_notional"] = allocation switch { 0.15m => 0.20m, 0.30m => 0.35m, _ => 0.50m };
        root["max_gross_notional"] = 0.90m;
        root["max_cluster_risk"] = Math.Min(risk, 0.02m);
        root["max_cluster_positions"] = 1;
        root["daily_loss_halt_hours"] = 24;
        root["universe_lookback_days"] = 30;
        root["max_hold_bars"] = 0;
        root["atr_period"] = 20;
        root["adx_period"] = 14;
        root["tp1_fraction"] ??= 0.40m;
        root["efficiency_threshold"] = 0.18m;
        root["continuation_adx_threshold"] = Math.Max(root["adx_threshold"]?.GetValue<decimal>() ?? 22m, 22m);
        root["continuation_efficiency_threshold"] = 0.40m;
        root["continuation_momentum_atr"] = 0.25m;
        root["breakout_lookback"] = 20;
        root["trigger_volume_ratio"] = 1.05m;
        root["max_extension_atr"] = 2.75m;
        root["regime_atr_floor_ratio"] = 0.50m;
        root["beta_min"] = 0.60m;
        root["beta_max"] = 2.20m;
        root["max_atr_pct"] = 4.8m;
        root["min_net_r_multiple"] = 1m;
        root["gap_slippage_pct"] = 0m;
        root["editor_mode"] = StrategyEditorMode.Simple.ToString();
        return root.ToJsonString();
    }

    private static decimal Choice(JsonObject root, string key, decimal fallback, params decimal[] allowed)
    {
        if (root[key] is not JsonValue value || !value.TryGetValue<decimal>(out var selected)) return fallback;
        return allowed.Contains(selected) ? selected : fallback;
    }

    private static async Task ValidateSnapshotMatchesConfigAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        Guid? snapshotId,
        JsonElement root,
        CancellationToken cancellationToken)
    {
        if (snapshotId is null)
            throw new ArgumentException("İşlem çiftleri için doğrulanmış enstrüman snapshot'ı zorunludur.", nameof(snapshotId));
        var snapshot = await db.InstrumentSnapshots.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == snapshotId && x.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new ArgumentException("Enstrüman snapshot'ı bu çalışma alanında bulunamadı.", nameof(snapshotId));
        var instrumentIds = JsonSerializer.Deserialize<Guid[]>(snapshot.InstrumentIdsJson) ?? [];
        var catalog = await InstrumentCatalogService.LatestCatalog(db).AsNoTracking()
            .Where(x => instrumentIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        if (catalog.Count != instrumentIds.Distinct().Count() || catalog.Any(x => x.Status != InstrumentStatus.Active))
            throw new InvalidOperationException("İşlem çifti bilgileri değişmiş veya parite işleme kapatılmış. Kataloğu yenileyip işlem çiftlerini yeniden seçin.");
        if (!root.TryGetProperty("selected_instruments", out var selected) || selected.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("selected_instruments bir liste olmalıdır.");
        var selectedSymbols = selected.EnumerateArray()
            .Select(x => x.GetString() ?? string.Empty)
            .Select(x => TradingPairNormalizer.TrySplit(x, out var baseAsset, out var quoteAsset) ? baseAsset + quoteAsset : TradingPairNormalizer.Normalize(x))
            .ToHashSet(StringComparer.Ordinal);
        var catalogSymbols = catalog.Select(x => x.Symbol).ToHashSet(StringComparer.Ordinal);
        var benchmark = root.TryGetProperty("benchmark_symbol", out var benchmarkValue) && benchmarkValue.ValueKind == JsonValueKind.String
            ? TradingPairNormalizer.Normalize(benchmarkValue.GetString()!).Replace("/", string.Empty, StringComparison.Ordinal)
            : throw new ArgumentException("benchmark_symbol zorunludur.");
        var expectedSnapshotSymbols = selectedSymbols.Append(benchmark).ToHashSet(StringComparer.Ordinal);
        if (!expectedSnapshotSymbols.SetEquals(catalogSymbols))
            throw new InvalidOperationException("Strateji işlem çiftleri ve benchmark değişmez enstrüman snapshot'ıyla birebir eşleşmelidir.");
        if (root.TryGetProperty("excluded_instruments", out var excluded))
        {
            if (excluded.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("excluded_instruments bir liste olmalıdır.");
            var excludedSymbols = excluded.EnumerateArray()
                .Select(x => x.GetString() ?? string.Empty)
                .Select(x => TradingPairNormalizer.TrySplit(x, out var baseAsset, out var quoteAsset) ? baseAsset + quoteAsset : TradingPairNormalizer.Normalize(x))
                .ToList();
            if (excludedSymbols.Any(string.IsNullOrWhiteSpace) || excludedSymbols.Distinct(StringComparer.Ordinal).Count() != excludedSymbols.Count)
                throw new ArgumentException("Denylist geçersiz veya tekrar eden işlem çifti içeriyor.");
            if (excludedSymbols.Any(x => !selectedSymbols.Contains(x)))
                throw new ArgumentException("Denylist yalnız seçili enstrümanların alt kümesi olabilir.");
        }
        var market = root.GetProperty("market_type").GetString();
        var expectedMarket = market == "spot" ? MarketType.Spot : MarketType.Perpetual;
        var quote = root.GetProperty("quote_asset").GetString();
        var settlement = root.GetProperty("settlement_asset").GetString();
        if (catalog.Any(x => x.MarketType != expectedMarket || x.QuoteAsset != quote || x.SettlementAsset != settlement))
            throw new InvalidOperationException("Strateji piyasa, quote veya settlement ayarı enstrüman snapshot'ıyla eşleşmiyor.");
        if (!catalog.Any(x => x.Symbol == benchmark))
            throw new InvalidOperationException("Benchmark paritesi enstrüman snapshot'ında bulunmuyor.");
    }

    private static decimal? Decimal(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var result)
            ? result : null;

    private static int? Integer(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result)
            ? result : null;

    private static int? CountDistinctStrings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.Array)
            throw new ArgumentException($"{name} bir liste olmalıdır.");
        var values = value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()?.Trim() : null).ToList();
        if (values.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException($"{name} yalnız geçerli semboller içermelidir.");
        foreach (var instrument in values)
            TradingPairNormalizer.Normalize(instrument!);
        var explicitQuotes = values
            .Select(item => TradingPairNormalizer.TrySplit(item!, out _, out var quote) ? quote : null)
            .Where(item => item is not null)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (explicitQuotes.Count > 1)
            throw new ArgumentException("Tek bir strateji sürümündeki işlem çiftleri aynı kotasyon/settlement varlığını kullanmalıdır.");
        if (values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Count)
            throw new ArgumentException($"{name} tekrar eden sembol içeremez.");
        return values.Count;
    }

    private static void ValidateDirections(JsonElement root)
    {
        if (!root.TryGetProperty("allowed_directions", out var value)) return;
        if (value.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("allowed_directions bir liste olmalıdır.");
        var directions = value.EnumerateArray().Select(x => x.GetString()).ToList();
        if (directions.Count == 0 || directions.Any(x => x is not ("LONG" or "SHORT")))
            throw new ArgumentException("Yön seçimi LONG ve/veya SHORT olmalıdır.");
    }

    private static void ValidateTimeframes(JsonElement root)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["15m"] = 15,
            ["1h"] = 60,
            ["4h"] = 240,
            ["1d"] = 1_440
        };
        var signal = root.TryGetProperty("signal_timeframe", out var signalValue) ? signalValue.GetString() : null;
        var regime = root.TryGetProperty("regime_timeframe", out var regimeValue) ? regimeValue.GetString() : null;
        if (signal is null || !ranks.TryGetValue(signal, out var signalRank))
            throw new ArgumentException("Sinyal zaman dilimi 15m, 1h, 4h veya 1d olmalıdır.");
        if (regime is null || !ranks.TryGetValue(regime, out var regimeRank))
            throw new ArgumentException("Rejim zaman dilimi 1h, 4h veya 1d olmalıdır.");
        if (regimeRank < signalRank)
            throw new ArgumentException("Rejim zaman dilimi sinyal zaman diliminden kısa olamaz.");
    }

    private static void ValidateRiskAndAllocation(JsonElement root)
    {
        RequireRange(root, "max_total_risk", 0.005m, 0.10m, "Toplam risk %0,50 ile %10 arasında olmalıdır.");
        RequireRange(root, "max_gross_notional", 0.25m, 1m, "Brüt pozisyon tavanı %25 ile %100 arasında olmalıdır.");
        RequireRange(root, "max_symbol_notional", 0.20m, 1m, "Sembol tavanı %20 ile %100 arasında olmalıdır.");
        RequireRange(root, "target_position_allocation", 0.15m, 1m, "Hedef tahsis %15 ile %100 arasında olmalıdır.");
        RequireRange(root, "max_drawdown", 0.05m, 0.10m, "Maksimum düşüş sınırı %5 ile %10 arasında olmalıdır.");
        RequireRange(root, "daily_loss_limit", 0.01m, 0.025m, "Günlük kayıp sınırı %1 ile %2,50 arasında olmalıdır.");
        var gross = Decimal(root, "max_gross_notional");
        var symbol = Decimal(root, "max_symbol_notional");
        var allocation = Decimal(root, "target_position_allocation");
        if (symbol is not null && gross is not null && symbol > gross)
            throw new ArgumentException("Sembol tavanı brüt pozisyon tavanını aşamaz.");
        if (allocation is not null && symbol is not null && allocation > symbol)
            throw new ArgumentException("Hedef tahsis sembol tavanını aşamaz.");
    }

    internal static void ValidateExpertRanges(JsonElement root)
    {
        RequireRange(root, "initial_capital", 0.00000001m, 100_000_000m, "Paper başlangıç bakiyesi seçilen varlıkta 0,00000001 ile 100.000.000 arasında olmalıdır.");
        RequireIntegerRange(root, "max_positions", 1, 20, "Pozisyon sayısı");
        RequireIntegerRange(root, "max_hold_hours", 24, 120, "Maksimum tutma süresi");
        RequireRange(root, "max_cluster_risk", 0.005m, 0.02m, "Cluster riski %0,50 ile %2 arasında olmalıdır.");
        RequireIntegerRange(root, "daily_loss_halt_hours", 12, 48, "Günlük kayıp bekleme süresi");
        RequireIntegerRange(root, "universe_size", 1, 50, "Dinamik coin evreni büyüklüğü");
        RequireIntegerRange(root, "universe_lookback_days", 14, 90, "Evren hacim penceresi");
        RequireIntegerRange(root, "atr_period", 10, 50, "ATR periyodu");
        RequireIntegerRange(root, "adx_period", 7, 30, "ADX periyodu");
        RequireRange(root, "stop_atr_multiplier", 1m, 3m, "Stop ATR çarpanı 1 ile 3 arasında olmalıdır.");
        RequireRange(root, "trailing_atr_multiplier", 1m, 4m, "Trailing ATR çarpanı 1 ile 4 arasında olmalıdır.");
        RequireRange(root, "tp1_r_multiple", 1m, 3m, "TP1 değeri 1R ile 3R arasında olmalıdır.");
        RequireRange(root, "tp1_fraction", 0.25m, 0.75m, "TP1 kapatma oranı %25 ile %75 arasında olmalıdır.");
        RequireRange(root, "adx_threshold", 12m, 35m, "ADX eşiği 12 ile 35 arasında olmalıdır.");
        RequireRange(root, "efficiency_threshold", 0.10m, 0.60m, "Efficiency eşiği 0,10 ile 0,60 arasında olmalıdır.");
        RequireRange(root, "continuation_adx_threshold", 12m, 45m, "Continuation ADX eşiği 12 ile 45 arasında olmalıdır.");
        RequireRange(root, "continuation_efficiency_threshold", 0.10m, 0.80m, "Continuation efficiency eşiği 0,10 ile 0,80 arasında olmalıdır.");
        RequireRange(root, "continuation_momentum_atr", 0.10m, 1m, "Continuation momentum 0,10 ile 1 ATR arasında olmalıdır.");
        RequireIntegerRange(root, "breakout_lookback", 5, 100, "Breakout lookback");
        RequireRange(root, "trigger_volume_ratio", 0.8m, 3m, "Hacim oranı 0,8 ile 3 arasında olmalıdır.");
        RequireRange(root, "max_extension_atr", 1m, 5m, "Maksimum uzama 1 ile 5 ATR arasında olmalıdır.");
        RequireRange(root, "regime_atr_floor_ratio", 0.25m, 1.5m, "Rejim ATR oranı 0,25 ile 1,50 arasında olmalıdır.");
        RequireRange(root, "beta_min", 0m, 1.5m, "Minimum beta 0 ile 1,5 arasında olmalıdır.");
        RequireRange(root, "beta_max", 1m, 3m, "Maksimum beta 1 ile 3 arasında olmalıdır.");
        RequireRange(root, "max_atr_pct", 2m, 8m, "Maksimum ATR yüzdesi 2 ile 8 arasında olmalıdır.");
        RequireRange(root, "min_net_r_multiple", 0.75m, 2m, "Minimum net R 0,75 ile 2 arasında olmalıdır.");
        RequireRange(root, "slippage_bps", 0m, 100m, "Slippage 0 ile 100 bps arasında olmalıdır.");
        RequireRange(root, "min_quote_volume", 0.00000001m, 1_000_000_000m, "Likidite eşiği seçilen kotasyon varlığında 0,00000001 ile 1.000.000.000 arasında olmalıdır.");
        var adx = Decimal(root, "adx_threshold");
        var continuationAdx = Decimal(root, "continuation_adx_threshold");
        if (adx is not null && continuationAdx is not null && continuationAdx < adx)
            throw new ArgumentException("Continuation ADX eşiği temel ADX eşiğinden düşük olamaz.");
        var efficiency = Decimal(root, "efficiency_threshold");
        var continuationEfficiency = Decimal(root, "continuation_efficiency_threshold");
        if (efficiency is not null && continuationEfficiency is not null && continuationEfficiency < efficiency)
            throw new ArgumentException("Continuation efficiency eşiği temel eşikten düşük olamaz.");
        RequireIntegerRange(root, "cooldown_bars", 0, 8, "Bekleme süresi");
        RequireIntegerRange(root, "max_cluster_positions", 1, 2, "Cluster pozisyon sayısı");
        RequireIntegerRange(root, "max_consecutive_losses", 3, 5, "Ardışık kayıp sınırı");
        var betaMin = Decimal(root, "beta_min");
        var betaMax = Decimal(root, "beta_max");
        if (betaMin is not null && betaMax is not null && betaMin >= betaMax)
            throw new ArgumentException("Minimum beta maksimum betadan düşük olmalıdır.");
    }

    private static void RequireRange(JsonElement root, string key, decimal minimum, decimal maximum, string message)
    {
        var value = Decimal(root, key);
        if (value is not null && (value < minimum || value > maximum))
            throw new ArgumentOutOfRangeException(key, message);
    }

    private static void RequireIntegerRange(JsonElement root, string key, int minimum, int maximum, string label)
    {
        if (!root.TryGetProperty(key, out var value)) return;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new ArgumentException($"{label} tam sayı olmalıdır.", key);
        if (number < minimum || number > maximum)
            throw new ArgumentOutOfRangeException(key, $"{label} {minimum} ile {maximum} arasında olmalıdır.");
    }

    private static void ValidateMarketAndSettlement(JsonElement root)
    {
        var market = root.TryGetProperty("market_type", out var marketValue) ? marketValue.GetString() : "perpetual";
        if (market is not ("spot" or "perpetual"))
            throw new ArgumentException("market_type spot veya perpetual olmalıdır.");
        var quote = RequiredAsset(root, "quote_asset");
        var settlement = RequiredAsset(root, "settlement_asset");
        if (market == "spot" && !string.Equals(quote, settlement, StringComparison.Ordinal))
            throw new ArgumentException("Spot stratejide quote ve settlement varlığı aynı olmalıdır.");
        if (market == "spot" && root.TryGetProperty("allowed_directions", out var directions) &&
            directions.EnumerateArray().Any(item => item.GetString() == "SHORT"))
            throw new ArgumentException("Spot paper stratejisinde SHORT yönü desteklenmez.");
        if (root.TryGetProperty("selected_instruments", out var instruments))
            foreach (var item in instruments.EnumerateArray())
                if (TradingPairNormalizer.TrySplit(item.GetString()!, out _, out var pairQuote) && pairQuote != quote)
                    throw new ArgumentException("Tüm işlem çiftleri quote_asset ile eşleşmelidir.");
        if (!root.TryGetProperty("benchmark_symbol", out var benchmarkValue) || benchmarkValue.ValueKind != JsonValueKind.String)
            throw new ArgumentException("benchmark_symbol zorunludur.");
        var normalizedBenchmark = TradingPairNormalizer.Normalize(benchmarkValue.GetString()!);
        if (TradingPairNormalizer.TrySplit(normalizedBenchmark, out _, out var benchmarkQuote) && benchmarkQuote != quote)
            throw new ArgumentException("Benchmark quote_asset ile eşleşmelidir.");
    }

    private static string RequiredAsset(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"{key} zorunludur.");
        var asset = value.GetString()?.Trim().ToUpperInvariant() ?? string.Empty;
        if (asset.Length is < 2 or > 15 || asset.Any(character => !char.IsAsciiLetterOrDigit(character)))
            throw new ArgumentException($"{key} geçersizdir.");
        return asset;
    }

    private static void ValidateIdentity(Guid workspaceId, string userId)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("Kullanıcı zorunludur.", nameof(userId));
    }

    private static string ValidateName(string name)
    {
        var value = name.Trim();
        if (value.Length is < 3 or > 160)
            throw new ArgumentOutOfRangeException(nameof(name), "Strateji adı 3 ile 160 karakter arasında olmalıdır.");
        return value;
    }

    private static string? TrimToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static AuditLog Audit(Guid workspaceId, string userId, string action, Guid subjectId, string? previousConfigHash, string configHash) => new()
    {
        WorkspaceId = workspaceId,
        UserId = userId,
        Action = action,
        Subject = $"strategy:{subjectId:N}",
        CorrelationId = AuditWriter.ResolveCorrelationId(System.Diagnostics.Activity.Current),
        ResultCode = "SUCCEEDED",
        DetailJson = JsonSerializer.Serialize(new { result = "success", before = previousConfigHash, after = configHash })
    };

    private static StrategyVersionSummary Map(StrategyVersion version) => new(
        version.Id, version.VersionNumber, version.ConfigHash, version.SchemaVersion,
        version.EngineVersion, version.CreatedAt, version.ChangeNote,
        version.CanonicalConfigJson, version.InstrumentSnapshotId);

    private static StrategySummary Map(StrategyDefinition definition, StrategyVersion? version) => new(
        definition.Id, definition.Name, definition.Description, definition.Status.ToString(),
        version is null ? null : Map(version));
}
