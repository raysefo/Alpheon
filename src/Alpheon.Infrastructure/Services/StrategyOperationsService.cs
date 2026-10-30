using System.Data;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class StrategyOperationsService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    IAuditWriter audit) : IStrategyOperationsService
{
    public async Task<BacktestSummary> QueueBacktestAsync(QueueBacktestCommand command, CancellationToken cancellationToken = default)
    {
        if (command.EndAt <= command.StartAt) throw new ArgumentException("Backtest bitiş tarihi başlangıçtan sonra olmalıdır.");
        if (command.EndAt > DateTimeOffset.UtcNow.AddDays(1)) throw new ArgumentException("Gelecek tarih için backtest oluşturulamaz.");
        await entitlements.RequireFeatureAsync(command.WorkspaceId, PlanFeature.PaperTrading, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, write: true, cancellationToken);
        var version = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == command.StrategyVersionId, cancellationToken)
            ?? throw new KeyNotFoundException("Strateji sürümü bulunamadı.");
        var retention = await ActivePlanRetentionAsync(db, command.WorkspaceId, cancellationToken);
        if ((command.EndAt - command.StartAt).TotalDays > retention)
            throw new InvalidOperationException($"Planınız en fazla {retention} günlük backtest aralığına izin veriyor.");
        var artifactRetentionDays = await ActiveArtifactRetentionDaysAsync(db, command.WorkspaceId, cancellationToken);
        var queuedAt = DateTimeOffset.UtcNow;
        using var config = JsonDocument.Parse(version.CanonicalConfigJson);
        var settlement = RequiredString(config.RootElement, "settlement_asset");
        var market = RequiredString(config.RootElement, "market_type");
        var costModel = JsonSerializer.Serialize(new
        {
            settlement_asset = settlement,
            taker_fee_rate = Number(config.RootElement, "taker_fee_rate", 0.00075m),
            spread_bps = Number(config.RootElement, "spread_bps", 2m),
            slippage_bps = Number(config.RootElement, "slippage_bps", 5m),
            funding_interval_hours = Number(config.RootElement, "funding_interval_hours", 8m)
        });
        var candidate = PrepareCandidate(command.WorkspaceId, version, config.RootElement, market, settlement,
            costModel, command.StartAt, command.EndAt);
        var run = (await QueueUnderHoldoutBudgetAsync(db, command.WorkspaceId, command.UserId, [candidate],
            command.StartAt, command.EndAt, command.ComparisonGroupId, queuedAt, artifactRetentionDays,
            PlanFeature.PaperTrading, "backtest.queued", cancellationToken))[0];
        return Map(run, settlement);
    }

    public async Task<IReadOnlyList<BacktestSummary>> ListBacktestsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: false, cancellationToken);
        var runs = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking().Where(x => x.WorkspaceId == workspaceId)
            .OrderByDescending(x => x.QueuedAt).Take(100).ToListAsync(cancellationToken);
        return runs.Select(x => Map(x, SettlementFromCost(x.CostModelSnapshotJson))).ToList();
    }

    public async Task<IReadOnlyList<BacktestSummary>> QueueComparisonAsync(
        QueueBacktestComparisonCommand command,
        CancellationToken cancellationToken = default)
    {
        var versionIds = command.StrategyVersionIds.Distinct().ToArray();
        if (versionIds.Length is < 2 or > 3)
            throw new ArgumentOutOfRangeException(nameof(command.StrategyVersionIds), "Karşılaştırma için iki veya üç farklı strateji sürümü seçin.");
        if (command.EndAt <= command.StartAt || command.EndAt > DateTimeOffset.UtcNow.AddDays(1))
            throw new ArgumentException("Geçerli bir geçmiş backtest tarih aralığı seçin.");
        await entitlements.RequireFeatureAsync(command.WorkspaceId, PlanFeature.StrategyLab, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, write: true, cancellationToken);
        var retention = await ActivePlanRetentionAsync(db, command.WorkspaceId, cancellationToken);
        if ((command.EndAt - command.StartAt).TotalDays > retention)
            throw new InvalidOperationException($"Planınız en fazla {retention} günlük karşılaştırma aralığına izin veriyor.");
        var artifactRetentionDays = await ActiveArtifactRetentionDaysAsync(db, command.WorkspaceId, cancellationToken);
        var queuedAt = DateTimeOffset.UtcNow;
        var versions = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == command.WorkspaceId && versionIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        if (versions.Count != versionIds.Length)
            throw new KeyNotFoundException("Karşılaştırma sürümlerinden biri bu workspace'te bulunamadı.");
        var groupId = Guid.NewGuid();
        var candidates = new List<BacktestQueueCandidate>();
        foreach (var versionId in versionIds)
        {
            var version = versions.Single(x => x.Id == versionId);
            using var config = JsonDocument.Parse(version.CanonicalConfigJson);
            var settlement = RequiredString(config.RootElement, "settlement_asset");
            var market = RequiredString(config.RootElement, "market_type");
            var costModel = JsonSerializer.Serialize(new
            {
                settlement_asset = settlement,
                taker_fee_rate = Number(config.RootElement, "taker_fee_rate", 0.00075m),
                spread_bps = Number(config.RootElement, "spread_bps", 2m),
                slippage_bps = Number(config.RootElement, "slippage_bps", 5m),
                funding_interval_hours = Number(config.RootElement, "funding_interval_hours", 8m)
            });
            candidates.Add(PrepareCandidate(command.WorkspaceId, version, config.RootElement, market, settlement,
                costModel, command.StartAt, command.EndAt));
        }
        var runs = await QueueUnderHoldoutBudgetAsync(db, command.WorkspaceId, command.UserId, candidates,
            command.StartAt, command.EndAt, groupId, queuedAt, artifactRetentionDays,
            PlanFeature.StrategyLab, "backtest.comparison.queued", cancellationToken);
        return runs.Zip(candidates, (run, candidate) => Map(run, candidate.Settlement)).ToList();
    }

    public async Task<DeploymentSummary> CreateDeploymentAsync(CreateDeploymentCommand command, CancellationToken cancellationToken = default)
    {
        if (command.Mode == DeploymentMode.Live)
            throw new InvalidOperationException("Canlı emir modu hukuk, testnet ve operasyon onay kapıları tamamlanmadan açılamaz.");
        if (command.Mode is not (DeploymentMode.Paper or DeploymentMode.Testnet))
            throw new ArgumentOutOfRangeException(nameof(command.Mode), "Geçerli bir paper veya testnet çalışma modu seçin.");
        await entitlements.RequireFeatureAsync(command.WorkspaceId,
            command.Mode == DeploymentMode.Testnet ? PlanFeature.ExchangeTestnet : PlanFeature.PaperTrading,
            cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, write: true, cancellationToken);
        var version = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == command.StrategyVersionId, cancellationToken)
            ?? throw new KeyNotFoundException("Strateji sürümü bulunamadı.");
        var backtest = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == command.BacktestRunId && x.StrategyVersionId == version.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Strateji sürümüne ait backtest bulunamadı.");
        RequireDeploymentEvidence(version, backtest);
        using var config = JsonDocument.Parse(version.CanonicalConfigJson);
        var settlement = RequiredString(config.RootElement, "settlement_asset");
        if (command.Mode == DeploymentMode.Testnet)
            await ValidateTestnetPromotionAsync(db, command, version, settlement, config.RootElement, cancellationToken);
        var deployment = await CreateUnderWorkerQuotaAsync(
            db,
            command,
            version,
            backtest,
            settlement,
            cancellationToken);
        return Map(deployment);
    }

    public async Task<IReadOnlyList<DeploymentSummary>> ListDeploymentsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: false, cancellationToken);
        return await db.Deployments.IgnoreQueryFilters().AsNoTracking().Where(x => x.WorkspaceId == workspaceId)
            .OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new DeploymentSummary(
                x.Id, x.Name, x.Mode, x.State, x.SettlementAsset, x.StartedAt, x.StopReason,
                x.StrategyVersionId, x.BacktestRunId, x.ExchangeConnectionId, x.PriorDeploymentId, x.LastReconciliationAt, x.ClosedTradeCount)).ToListAsync(cancellationToken);
    }

    public async Task<int> EmergencyStopAsync(Guid workspaceId, string userId, string reason, CancellationToken cancellationToken = default)
    {
        var safeReason = string.IsNullOrWhiteSpace(reason) ? "Kullanıcı acil durdurması" : reason.Trim();
        if (safeReason.Length > 300) safeReason = safeReason[..300];
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, write: true, cancellationToken);
        var activeStates = new[] { DeploymentState.Ready, DeploymentState.Starting, DeploymentState.Running, DeploymentState.Paused };
        var deployments = await db.Deployments.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && activeStates.Contains(x.State)).ToListAsync(cancellationToken);
        foreach (var item in deployments) { item.State = DeploymentState.Stopped; item.StopReason = safeReason; item.UpdatedAt = DateTimeOffset.UtcNow; }
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "workspace.emergency-stop", $"workspace:{workspaceId:N}", new { count = deployments.Count, reason = safeReason }, cancellationToken);
        return deployments.Count;
    }

    internal static void RequireDeploymentEvidence(StrategyVersion version, BacktestRun backtest)
    {
        if (backtest.State != BacktestState.Succeeded)
            throw new InvalidOperationException("Deployment için backtest başarıyla tamamlanmalıdır.");
        if (string.IsNullOrWhiteSpace(version.ConfigHash) || string.IsNullOrWhiteSpace(version.EngineVersion) ||
            version.InstrumentSnapshotId is null || backtest.WorkspaceId != version.WorkspaceId ||
            backtest.StrategyVersionId != version.Id || backtest.InstrumentSnapshotId != version.InstrumentSnapshotId ||
            !string.Equals(backtest.ConfigHash, version.ConfigHash, StringComparison.Ordinal) ||
            !string.Equals(backtest.EngineVersion, version.EngineVersion, StringComparison.Ordinal))
            throw new InvalidOperationException("Backtest kanıtı seçilen strateji ayarları, motor sürümü veya enstrüman snapshot'ıyla eşleşmiyor. Yeniden backtest çalıştırın.");
        if (!BacktestGatePolicy.AllPassed(backtest.GateResultsJson))
            throw new InvalidOperationException("Backtest kabul kapılarının tamamını geçmedi.");
    }

    private static decimal Number(JsonElement root, string key, decimal fallback) => root.TryGetProperty(key, out var value) && value.TryGetDecimal(out var number) ? number : fallback;
    private static string RequiredString(JsonElement root, string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()! : throw new InvalidOperationException($"Strateji ayarında {key} eksik.");
    private static BacktestQueueCandidate PrepareCandidate(
        Guid workspaceId,
        StrategyVersion version,
        JsonElement config,
        string market,
        string settlement,
        string costModel,
        DateTimeOffset startAt,
        DateTimeOffset endAt)
    {
        if (!config.TryGetProperty("selected_instruments", out var selected) || selected.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Strateji ayarında selected_instruments eksik.");
        var instruments = selected.EnumerateArray()
            .Select(value => value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty)
            .ToArray();
        var hash = BacktestHoldoutTrialPolicy.CalculateCohortHash(
            workspaceId,
            market,
            RequiredString(config, "quote_asset"),
            settlement,
            RequiredString(config, "signal_timeframe"),
            RequiredString(config, "regime_timeframe"),
            instruments,
            RequiredString(config, "benchmark_symbol"),
            startAt,
            endAt);
        var familyHash = BacktestHoldoutTrialPolicy.CalculateFamilyHash(
            workspaceId,
            market,
            RequiredString(config, "quote_asset"),
            settlement,
            RequiredString(config, "signal_timeframe"),
            RequiredString(config, "regime_timeframe"),
            instruments,
            RequiredString(config, "benchmark_symbol"));
        var legacyCohortHash = BacktestHoldoutTrialPolicy.CalculateLegacyV1CohortHash(
            workspaceId,
            market,
            RequiredString(config, "quote_asset"),
            settlement,
            RequiredString(config, "signal_timeframe"),
            RequiredString(config, "regime_timeframe"),
            instruments,
            RequiredString(config, "benchmark_symbol"),
            startAt,
            endAt);
        var scopeHash = BacktestHoldoutTrialPolicy.CalculateScopeHash(
            workspaceId,
            market,
            RequiredString(config, "quote_asset"),
            settlement,
            RequiredString(config, "signal_timeframe"),
            RequiredString(config, "regime_timeframe"),
            RequiredString(config, "benchmark_symbol"));
        var boundaryKey = BacktestHoldoutTrialPolicy.CalculateBoundaryKey(
            // Backtest data always comes from Binance; older Studio versions omitted provider.
            "BINANCE",
            market,
            RequiredString(config, "quote_asset"),
            settlement);
        var instrumentSet = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(instruments);
        return new BacktestQueueCandidate(
            version, settlement, market, costModel, hash, familyHash, legacyCohortHash, scopeHash, boundaryKey, instrumentSet);
    }

    private async Task<IReadOnlyList<BacktestRun>> QueueUnderHoldoutBudgetAsync(
        ApplicationDbContext strategyContext,
        Guid workspaceId,
        string userId,
        IReadOnlyList<BacktestQueueCandidate> candidates,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        Guid? comparisonGroupId,
        DateTimeOffset queuedAt,
        int artifactRetentionDays,
        PlanFeature requiredFeature,
        string auditAction,
        CancellationToken cancellationToken)
    {
        var executionStrategy = strategyContext.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var quotaDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await quotaDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await RequireMembershipAsync(quotaDb, workspaceId, userId, write: true, cancellationToken);
            if (!await EntitlementService.FeatureAccessQuery(quotaDb, workspaceId, requiredFeature, DateTimeOffset.UtcNow)
                    .AnyAsync(cancellationToken))
                throw new UnauthorizedAccessException("Backtest özelliği mevcut abonelik planınıza dahil değildir.");

            var countedStates = new[] { BacktestState.Queued, BacktestState.Running, BacktestState.Succeeded };
            foreach (var candidate in candidates)
            {
                var cohortHashes = new[] { candidate.CohortHash, candidate.LegacyCohortHash };
                var priorWindows = await quotaDb.BacktestRuns.IgnoreQueryFilters()
                    .Where(run => run.WorkspaceId == workspaceId &&
                           run.HoldoutPolicyVersion >= BacktestHoldoutTrialPolicy.EarliestCountedVersion &&
                           run.HoldoutPolicyVersion <= BacktestHoldoutTrialPolicy.Version &&
                           (run.HoldoutBoundaryKey == candidate.BoundaryKey ||
                            run.HoldoutScopeHash == candidate.ScopeHash ||
                             (run.HoldoutScopeHash == null && run.HoldoutCohortHash != null && cohortHashes.Contains(run.HoldoutCohortHash))) &&
                           countedStates.Contains(run.State))
                    .Select(run => new
                    {
                        run.HoldoutCohortHash, run.HoldoutFamilyHash, run.HoldoutScopeHash, run.HoldoutBoundaryKey,
                        run.HoldoutInstrumentSet, run.StartAt, run.EndAt
                    })
                    .ToListAsync(cancellationToken);
                var existing = priorWindows.Count(run => BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
                    run.HoldoutCohortHash,
                    run.HoldoutFamilyHash,
                    run.HoldoutScopeHash,
                    run.HoldoutBoundaryKey,
                    run.HoldoutInstrumentSet,
                    run.StartAt,
                    run.EndAt,
                    candidate.CohortHash,
                    candidate.LegacyCohortHash,
                    candidate.FamilyHash,
                    candidate.ScopeHash,
                    candidate.BoundaryKey,
                    candidate.InstrumentSet,
                    startAt,
                    endAt));
                var requestedEquivalent = candidates.Count(other =>
                    string.Equals(other.BoundaryKey, candidate.BoundaryKey, StringComparison.Ordinal) &&
                    BacktestHoldoutTrialPolicy.AreEquivalentInstrumentSets(other.InstrumentSet, candidate.InstrumentSet));
                BacktestHoldoutTrialPolicy.RequireCapacity(existing, requestedEquivalent);
            }

            var runs = candidates.Select(candidate => new BacktestRun
            {
                WorkspaceId = workspaceId,
                StrategyVersionId = candidate.Version.Id,
                RequestedByUserId = userId,
                ConfigHash = candidate.Version.ConfigHash,
                EngineVersion = candidate.Version.EngineVersion,
                DataSetId = $"binance:{candidate.Market}:{candidate.Settlement}:holdout-v{BacktestHoldoutTrialPolicy.Version}:{candidate.CohortHash}",
                DataHash = "pending",
                StartAt = startAt,
                EndAt = endAt,
                InstrumentSnapshotId = candidate.Version.InstrumentSnapshotId,
                CostModelSnapshotJson = candidate.CostModel,
                RandomSeed = BacktestRandomSeedPolicy.Calculate(candidate.CohortHash),
                ComparisonGroupId = comparisonGroupId,
                QueuedAt = queuedAt,
                ArtifactRetainUntil = BacktestArtifactRetentionPolicy.RetainUntil(queuedAt, artifactRetentionDays),
                HoldoutCohortHash = candidate.CohortHash,
                HoldoutFamilyHash = candidate.FamilyHash,
                HoldoutScopeHash = candidate.ScopeHash,
                HoldoutBoundaryKey = candidate.BoundaryKey,
                HoldoutInstrumentSet = candidate.InstrumentSet,
                HoldoutPolicyVersion = BacktestHoldoutTrialPolicy.Version
            }).ToList();
            quotaDb.BacktestRuns.AddRange(runs);
            var target = comparisonGroupId is null ? $"backtest:{runs[0].Id:N}" : $"comparison:{comparisonGroupId:N}";
            quotaDb.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId, auditAction, target,
                new { count = runs.Count, startAt, endAt, holdout_policy_version = BacktestHoldoutTrialPolicy.Version }));
            await quotaDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return runs;
        });
    }

    private sealed record BacktestQueueCandidate(
        StrategyVersion Version,
        string Settlement,
        string Market,
        string CostModel,
        string CohortHash,
        string FamilyHash,
        string LegacyCohortHash,
        string ScopeHash,
        string BoundaryKey,
        string InstrumentSet);

    private static string SettlementFromCost(string json) { using var document = JsonDocument.Parse(json); return RequiredString(document.RootElement, "settlement_asset"); }
    private static string ValidateName(string value) { var name = value.Trim(); return name.Length is >= 3 and <= 160 ? name : throw new ArgumentOutOfRangeException(nameof(value), "Deployment adı 3 ile 160 karakter arasında olmalıdır."); }
    private static async Task<int> ActivePlanRetentionAsync(ApplicationDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(x => x.WorkspaceId == workspaceId).OrderByEffectivePriority()
            .Select(x => (int?)x.Plan!.ReportRetentionDays).FirstOrDefaultAsync(cancellationToken)
            ?? await db.SubscriptionPlans.Where(x => x.Code == "PAPER").Select(x => x.ReportRetentionDays).SingleAsync(cancellationToken);
    }
    private static async Task<int> ActivePlanWorkersAsync(ApplicationDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(x => x.WorkspaceId == workspaceId).OrderByEffectivePriority()
            .Select(x => (int?)x.Plan!.MaxWorkers).FirstOrDefaultAsync(cancellationToken)
            ?? await db.SubscriptionPlans.Where(x => x.Code == "PAPER").Select(x => x.MaxWorkers).SingleAsync(cancellationToken);
    }
    private static async Task<int> ActiveArtifactRetentionDaysAsync(ApplicationDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var planCode = await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(x => x.WorkspaceId == workspaceId).OrderByEffectivePriority()
            .Select(x => x.Plan!.Code).FirstOrDefaultAsync(cancellationToken);
        return PlanCatalog.All.FirstOrDefault(x => string.Equals(x.Code, planCode, StringComparison.Ordinal))?.ArtifactRetentionDays
               ?? PlanCatalog.Paper.ArtifactRetentionDays;
    }
    private async Task<Deployment> CreateUnderWorkerQuotaAsync(
        ApplicationDbContext strategyContext,
        CreateDeploymentCommand command,
        StrategyVersion version,
        BacktestRun backtest,
        string settlement,
        CancellationToken cancellationToken)
    {
        var executionStrategy = strategyContext.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var quotaDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await quotaDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await RequireMembershipAsync(quotaDb, command.WorkspaceId, command.UserId, write: true, cancellationToken);
            var currentBacktest = await quotaDb.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == backtest.Id, cancellationToken)
                ?? throw new InvalidOperationException("Backtest kanıtı artık bulunamıyor.");
            RequireDeploymentEvidence(version, currentBacktest);
            if (command.Mode == DeploymentMode.Testnet)
            {
                // Re-read mutable promotion evidence under the same serializable transaction as the insert.
                if (!await EntitlementService.FeatureAccessQuery(quotaDb, command.WorkspaceId,
                    PlanFeature.ExchangeTestnet, DateTimeOffset.UtcNow).AnyAsync(cancellationToken))
                    throw new UnauthorizedAccessException("Testnet özelliği mevcut abonelik planınıza dahil değildir.");
                using var config = JsonDocument.Parse(version.CanonicalConfigJson);
                await ValidateTestnetPromotionAsync(quotaDb, command, version, settlement, config.RootElement, cancellationToken);
            }
            var catalogFailure = await InstrumentSnapshotReadiness.FailureAsync(quotaDb, command.WorkspaceId, version.InstrumentSnapshotId, cancellationToken);
            if (catalogFailure is not null)
                throw new InvalidOperationException(catalogFailure);
            if (command.Mode == DeploymentMode.Paper &&
                !await EntitlementService.FeatureAccessQuery(quotaDb, command.WorkspaceId,
                    PlanFeature.PaperTrading, DateTimeOffset.UtcNow).AnyAsync(cancellationToken))
                throw new UnauthorizedAccessException("Paper özelliği mevcut abonelik planınıza dahil değildir.");
            var activeStates = new[] { DeploymentState.Ready, DeploymentState.Starting, DeploymentState.Running, DeploymentState.Paused };
            var activeCount = await quotaDb.Deployments.IgnoreQueryFilters()
                .CountAsync(x => x.WorkspaceId == command.WorkspaceId && activeStates.Contains(x.State), cancellationToken);
            var maxWorkers = await ActivePlanWorkersAsync(quotaDb, command.WorkspaceId, cancellationToken);
            if (activeCount >= maxWorkers)
                throw new InvalidOperationException($"Planınız aynı anda en fazla {maxWorkers} aktif paper worker çalıştırabilir.");

            var deployment = new Deployment
            {
                WorkspaceId = command.WorkspaceId,
                Name = ValidateName(command.Name),
                StrategyVersionId = version.Id,
                CreatedByUserId = command.UserId,
                Mode = command.Mode,
                State = command.Mode == DeploymentMode.Testnet ? DeploymentState.Starting : DeploymentState.Ready,
                InstrumentSnapshotId = version.InstrumentSnapshotId,
                SettlementAsset = settlement,
                BacktestRunId = backtest.Id,
                GateEvaluationJson = currentBacktest.GateResultsJson
            };
            if (command.Mode == DeploymentMode.Testnet)
            {
                deployment.ExchangeConnectionId = command.ExchangeConnectionId;
                deployment.PriorDeploymentId = command.PriorDeploymentId;
                deployment.StopReason = "Testnet başlangıç bakiyesi doğrulanmayı bekliyor.";
            }
            quotaDb.Deployments.Add(deployment);
            quotaDb.AuditLogs.Add(AuditWriter.CreateEntry(command.WorkspaceId, command.UserId,
                "deployment.created", $"deployment:{deployment.Id:N}", new { command.Mode, version.ConfigHash }));
            await quotaDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return deployment;
        });
    }
    internal static async Task ValidateTestnetPromotionAsync(
        ApplicationDbContext db,
        CreateDeploymentCommand command,
        StrategyVersion version,
        string settlement,
        JsonElement config,
        CancellationToken cancellationToken)
    {
        if (command.ExchangeConnectionId is null || command.PriorDeploymentId is null)
            throw new InvalidOperationException("Testnet için doğrulanmış bağlantı ve kaynak paper deployment seçilmelidir.");
        var connection = await db.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == command.ExchangeConnectionId &&
                                       x.Environment == ExchangeEnvironment.Testnet && x.RevokedAt == null, cancellationToken)
            ?? throw new InvalidOperationException("Testnet bağlantısı bulunamadı.");
        if (connection.HealthState != ExchangeHealthState.Healthy)
            throw new InvalidOperationException("Testnet bağlantısı yeniden doğrulanmalıdır.");
        var market = RequiredString(config, "market_type");
        var marketType = market.ToUpperInvariant() switch
        {
            "SPOT" => MarketType.Spot,
            "PERPETUAL" => MarketType.Perpetual,
            _ => throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.MarketUnsupported)
        };
        ExchangeConnectionService.RequireTradingMarket(connection.GrantedCapabilitiesJson, marketType);
        var source = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == command.PriorDeploymentId && x.Mode == DeploymentMode.Paper, cancellationToken)
            ?? throw new InvalidOperationException("Kaynak paper deployment bulunamadı.");
        if (source.StrategyVersionId != version.Id || source.InstrumentSnapshotId != version.InstrumentSnapshotId ||
            !string.Equals(source.SettlementAsset, settlement, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Testnet yalnız aynı strateji sürümü, coin snapshotı ve settlement kullanan paper deployment'tan üretilebilir.");
        if (source.State != DeploymentState.Running || source.StartedAt is null)
            throw new InvalidOperationException("Kaynak paper deployment çalışıyor olmalıdır.");
        if (!TestnetPromotionPolicy.HasMinimumPaperEvidence(source.StartedAt, source.ClosedTradeCount, DateTimeOffset.UtcNow))
            throw new InvalidOperationException($"Testnet'e geçmeden önce aynı sürümle en az 90 günlük kesintisiz paper kanıtı ve {TestnetPromotionPolicy.MinimumClosedPaperTrades} kapanmış işlem gerekir.");
    }
    private static async Task RequireMembershipAsync(ApplicationDbContext db, Guid workspaceId, string userId, bool write, CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive).Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (role is null || write && role == WorkspaceRole.Viewer) throw new UnauthorizedAccessException("Bu işlem için çalışma alanı yetkiniz yok.");
    }
    private static BacktestSummary Map(BacktestRun run, string settlement) => new(run.Id, run.StrategyVersionId, run.State, run.StartAt, run.EndAt, run.QueuedAt, run.CompletedAt, run.FailureCode, run.MetricsJson, run.GateResultsJson, settlement, run.ComparisonGroupId, run.DataHash, run.TradeLedgerHash, run.SignalLedgerHash, run.ArtifactRetainUntil, run.ArtifactsDeletedAt);
    private static DeploymentSummary Map(Deployment item) => new(
        item.Id, item.Name, item.Mode, item.State, item.SettlementAsset, item.StartedAt, item.StopReason,
        item.StrategyVersionId, item.BacktestRunId, item.ExchangeConnectionId, item.PriorDeploymentId, item.LastReconciliationAt, item.ClosedTradeCount);
}
