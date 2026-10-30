using System.Data;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class TestnetAccountCheckpointService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    ITestnetExchangeGateway gateway) : ITestnetAccountCheckpointService
{
    public async Task<TestnetAccountCheckpointSummary> CaptureBaselineAsync(
        Guid workspaceId,
        string userId,
        Guid deploymentId,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty || deploymentId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("Workspace, kullanıcı ve testnet motoru zorunludur.");
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExchangeTestnet, cancellationToken);

        Guid connectionId;
        MarketType marketType;
        await using (var readDb = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            await RequireOperatorAsync(readDb, workspaceId, userId, cancellationToken);
            var existing = await readDb.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken);
            if (existing is not null)
            {
                if (!TestnetAccountSnapshotPolicy.IsStoredValid(existing.BaselineJson, existing.BaselineHash))
                    throw new InvalidOperationException("Saklanan testnet başlangıç bakiyesi doğrulanamadı; motor başlatılamaz.");
                return Map(existing);
            }

            var deployment = await readDb.Deployments.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deploymentId && x.Mode == DeploymentMode.Testnet,
                    cancellationToken)
                ?? throw new KeyNotFoundException("Testnet motoru bulunamadı.");
            if (deployment.State != DeploymentState.Starting)
                throw new InvalidOperationException("Başlangıç bakiyesi yalnız testnet motoru hazırlanırken alınabilir.");
            if (deployment.ExchangeConnectionId is null)
                throw new InvalidOperationException("Testnet motoruna bağlı borsa hesabı bulunamadı.");
            if (await readDb.TestnetOrderIntents.IgnoreQueryFilters().AnyAsync(
                    x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken))
                throw new InvalidOperationException("Emir geçmişi oluşmuş bir testnet motorunun başlangıç bakiyesi sıfırlanamaz.");
            var config = await readDb.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == workspaceId && x.Id == deployment.StrategyVersionId)
                .Select(x => x.CanonicalConfigJson).SingleAsync(cancellationToken);
            marketType = MarketFromConfig(config);
            connectionId = deployment.ExchangeConnectionId.Value;
            var connectionMarket = await readDb.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == workspaceId && x.Id == connectionId && x.Environment == ExchangeEnvironment.Testnet &&
                            x.RevokedAt == null && x.HealthState == ExchangeHealthState.Healthy)
                .Select(x => x.GrantedCapabilitiesJson).SingleOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("Sağlıklı testnet bağlantısı bulunamadı.");
            ExchangeConnectionService.RequireTradingMarket(connectionMarket, marketType);
        }

        // Never hold database locks while calling the exchange.
        var snapshot = await gateway.GetAccountSnapshotAsync(
            new TestnetAccountRequest(workspaceId, connectionId, marketType), cancellationToken);
        if (marketType == MarketType.Perpetual && snapshot.MultiAssetsMargin)
            throw new InvalidOperationException("Futures Çoklu Varlık Modu henüz desteklenmiyor. Binance Futures hesabını Tek Varlık Modu'na alın ve yeniden doğrulayın.");
        var (baselineJson, baselineHash) = TestnetAccountSnapshotPolicy.Canonicalize(snapshot);
        var emptyFunding = TestnetAccountSnapshotPolicy.CanonicalizeFunding([]);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = db.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var writeDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await writeDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await RequireOperatorAsync(writeDb, workspaceId, userId, cancellationToken);
            if (!await EntitlementService.FeatureAccessQuery(writeDb, workspaceId, PlanFeature.ExchangeTestnet, DateTimeOffset.UtcNow)
                    .AnyAsync(cancellationToken))
                throw new UnauthorizedAccessException("Testnet özelliği mevcut abonelik planınıza dahil değildir.");
            var existing = await writeDb.TestnetAccountCheckpoints.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken);
            if (existing is not null)
            {
                if (!TestnetAccountSnapshotPolicy.IsStoredValid(existing.BaselineJson, existing.BaselineHash))
                    throw new InvalidOperationException("Saklanan testnet başlangıç bakiyesi doğrulanamadı; motor başlatılamaz.");
                await transaction.CommitAsync(cancellationToken);
                return Map(existing);
            }

            var deployment = await writeDb.Deployments.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deploymentId && x.Mode == DeploymentMode.Testnet,
                    cancellationToken)
                ?? throw new KeyNotFoundException("Testnet motoru bulunamadı.");
            if (deployment.State != DeploymentState.Starting || deployment.ExchangeConnectionId != connectionId)
                throw new InvalidOperationException("Testnet motoru veya bağlı hesap başlangıç doğrulaması sırasında değişti.");
            if (await writeDb.TestnetOrderIntents.IgnoreQueryFilters().AnyAsync(
                    x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken))
                throw new InvalidOperationException("Emir geçmişi oluşmuş bir testnet motorunun başlangıç bakiyesi sıfırlanamaz.");

            var now = DateTimeOffset.UtcNow;
            var checkpoint = new TestnetAccountCheckpoint
            {
                WorkspaceId = workspaceId,
                DeploymentId = deploymentId,
                ExchangeConnectionId = connectionId,
                MarketType = marketType,
                State = TestnetAccountCheckpointState.Captured,
                BaselineJson = baselineJson,
                BaselineHash = baselineHash,
                FundingEvidenceJson = emptyFunding.Json,
                FundingEvidenceHash = emptyFunding.Hash,
                FundingCursorAt = snapshot.ObservedAt,
                CapturedAt = snapshot.ObservedAt,
                CapturedByUserId = userId
            };
            writeDb.TestnetAccountCheckpoints.Add(checkpoint);
            deployment.State = DeploymentState.Ready;
            deployment.StopReason = null;
            deployment.UpdatedAt = now;
            writeDb.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId,
                "testnet.account-baseline.captured", $"deployment:{deploymentId:N}",
                new { result = "success", market = marketType.ToString(), assetCount = snapshot.Assets.Count, positionCount = snapshot.Positions.Count, baselineHash }));
            await writeDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Map(checkpoint);
        });
    }

    public async Task<TestnetAccountCheckpointSummary> RecheckAsync(
        Guid workspaceId,
        string userId,
        Guid deploymentId,
        CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExchangeTestnet, cancellationToken);
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
            await RequireOperatorAsync(db, workspaceId, userId, cancellationToken);
        try { return await VerifyCoreAsync(workspaceId, deploymentId, userId, cancellationToken); }
        catch
        {
            await MarkFailedAsync(workspaceId, deploymentId, userId, cancellationToken);
            throw;
        }
    }

    internal async Task<TestnetAccountCheckpointSummary> RecheckForWorkerAsync(
        Guid workspaceId,
        Guid deploymentId,
        CancellationToken cancellationToken)
    {
        try { return await VerifyCoreAsync(workspaceId, deploymentId, null, cancellationToken); }
        catch
        {
            await MarkFailedAsync(workspaceId, deploymentId, null, cancellationToken);
            throw;
        }
    }

    private async Task<TestnetAccountCheckpointSummary> VerifyCoreAsync(
        Guid workspaceId,
        Guid deploymentId,
        string? actorUserId,
        CancellationToken cancellationToken)
    {
        Guid connectionId;
        TestnetAccountSnapshot baseline;
        IReadOnlyList<TestnetAccountMovement> movements;
        IReadOnlyList<TestnetIncomeEvidence> existingFunding;
        DateTimeOffset fundingCursor;
        MarketType marketType;
        await using (var readDb = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            var deployment = await readDb.Deployments.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deploymentId &&
                                           x.Mode == DeploymentMode.Testnet, cancellationToken)
                ?? throw new KeyNotFoundException("Testnet motoru bulunamadı.");
            if (deployment.State is not (DeploymentState.Running or DeploymentState.Paused or DeploymentState.Ready))
                throw new InvalidOperationException("Hesap bakiyesi bu testnet durumunda yeniden doğrulanamaz.");
            var checkpoint = await readDb.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId,
                    cancellationToken)
                ?? throw new InvalidOperationException("Testnet başlangıç bakiyesi bulunamadı.");
            if (!TestnetAccountSnapshotPolicy.IsStoredValid(checkpoint.BaselineJson, checkpoint.BaselineHash))
                throw new InvalidOperationException("Testnet başlangıç bakiyesi kanıtı doğrulanamadı.");
            baseline = TestnetAccountSnapshotPolicy.ParseCanonical(checkpoint.BaselineJson);
            connectionId = checkpoint.ExchangeConnectionId;
            marketType = checkpoint.MarketType;
            existingFunding = TestnetAccountSnapshotPolicy.ParseFunding(
                checkpoint.FundingEvidenceJson, checkpoint.FundingEvidenceHash);
            fundingCursor = checkpoint.FundingCursorAt ?? checkpoint.CapturedAt;

            var intents = await readDb.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId && x.State == TestnetOrderState.Filled)
                .OrderBy(x => x.SourceTimestamp).ThenBy(x => x.Id).ToListAsync(cancellationToken);
            var snapshot = await readDb.InstrumentSnapshots.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deployment.InstrumentSnapshotId,
                    cancellationToken)
                ?? throw new InvalidOperationException("Testnet enstrüman snapshot'ı bulunamadı.");
            Guid[] instrumentIds;
            try { instrumentIds = JsonSerializer.Deserialize<Guid[]>(snapshot.InstrumentIdsJson) ?? []; }
            catch (JsonException error) { throw new InvalidOperationException("Testnet enstrüman snapshot'ı okunamadı.", error); }
            var instruments = await readDb.InstrumentCatalog.AsNoTracking().Where(x => instrumentIds.Contains(x.Id))
                .Select(x => new { x.Symbol, x.BaseAsset, x.QuoteAsset, x.SettlementAsset }).ToListAsync(cancellationToken);
            var bySymbol = instruments.GroupBy(x => x.Symbol, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.Single(), StringComparer.Ordinal);
            var movementList = new List<TestnetAccountMovement>(intents.Count);
            foreach (var intent in intents)
            {
                if (!TestnetFillEvidencePolicy.IsStoredValid(intent.ExecutedQuantity, intent.AveragePrice,
                        intent.FillEvidenceJson, intent.FillEvidenceHash, intent.CommissionSummaryJson) ||
                    !bySymbol.TryGetValue(intent.Symbol, out var instrument))
                    throw new InvalidOperationException("Testnet fill veya enstrüman kanıtı hesap mutabakatıyla eşleşmiyor.");
                TestnetFillEvidence[] fills;
                try { fills = JsonSerializer.Deserialize<TestnetFillEvidence[]>(intent.FillEvidenceJson!) ?? []; }
                catch (JsonException error) { throw new InvalidOperationException("Testnet fill kanıtı okunamadı.", error); }
                movementList.Add(new(intent.Symbol, instrument.BaseAsset, instrument.QuoteAsset, intent.Side, fills,
                    instrument.SettlementAsset));
            }
            movements = movementList;
        }

        var current = await gateway.GetAccountSnapshotAsync(
            new TestnetAccountRequest(workspaceId, connectionId, marketType,
                marketType == MarketType.Perpetual ? fundingCursor : null), cancellationToken);
        var (latestJson, latestHash) = TestnetAccountSnapshotPolicy.Canonicalize(current);
        var combinedFunding = TestnetAccountSnapshotPolicy.CanonicalizeFunding(
            MergeFunding(existingFunding, current.FundingIncome ?? []));
        var decision = marketType == MarketType.Spot
            ? TestnetAccountSnapshotPolicy.ReconcileSpot(baseline, current, movements)
            : TestnetAccountSnapshotPolicy.ReconcilePerpetual(baseline, current, movements, combinedFunding.Evidence);

        await using var writeDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var stored = await writeDb.TestnetAccountCheckpoints.IgnoreQueryFilters()
            .SingleAsync(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken);
        var deploymentToUpdate = await writeDb.Deployments.IgnoreQueryFilters()
            .SingleAsync(x => x.WorkspaceId == workspaceId && x.Id == deploymentId, cancellationToken);
        stored.LatestJson = latestJson;
        stored.LatestHash = latestHash;
        stored.FundingEvidenceJson = combinedFunding.Json;
        stored.FundingEvidenceHash = combinedFunding.Hash;
        stored.FundingCursorAt = current.ObservedAt;
        stored.LastCheckedAt = current.ObservedAt;
        stored.DifferenceCount = decision.DifferenceCount;
        stored.State = decision.Valid && decision.DifferenceCount == 0
            ? TestnetAccountCheckpointState.Matched
            : TestnetAccountCheckpointState.DifferencesFound;
        stored.CleanEvidenceStartedAt = stored.State == TestnetAccountCheckpointState.Matched
            ? stored.CleanEvidenceStartedAt ?? current.ObservedAt
            : null;
        stored.UpdatedAt = DateTimeOffset.UtcNow;
        if (stored.State == TestnetAccountCheckpointState.DifferencesFound && deploymentToUpdate.State == DeploymentState.Running)
        {
            deploymentToUpdate.State = DeploymentState.Paused;
            deploymentToUpdate.StopReason = "Testnet hesap bakiyesi beklenen fill ve komisyon hareketleriyle eşleşmiyor; yeni emirler durduruldu.";
            deploymentToUpdate.UpdatedAt = DateTimeOffset.UtcNow;
        }
        if (stored.State == TestnetAccountCheckpointState.DifferencesFound)
            writeDb.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, actorUserId,
                "testnet.account-reconciliation.difference", $"deployment:{deploymentId:N}",
                new { result = "failure", differenceCount = decision.DifferenceCount, assets = decision.DifferenceAssets }));
        await writeDb.SaveChangesAsync(cancellationToken);
        return Map(stored);
    }

    private async Task MarkFailedAsync(Guid workspaceId, Guid deploymentId, string? actorUserId,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var checkpoint = await db.TestnetAccountCheckpoints.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken);
        var deployment = await db.Deployments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deploymentId, cancellationToken);
        if (checkpoint is null || deployment is null) return;
        var newlyFailed = checkpoint.State != TestnetAccountCheckpointState.Failed;
        checkpoint.State = TestnetAccountCheckpointState.Failed;
        checkpoint.CleanEvidenceStartedAt = null;
        checkpoint.LastCheckedAt = DateTimeOffset.UtcNow;
        checkpoint.UpdatedAt = DateTimeOffset.UtcNow;
        if (deployment.State == DeploymentState.Running)
        {
            deployment.State = DeploymentState.Paused;
            deployment.StopReason = "Testnet hesap bakiyesi doğrulanamadı; yeni emirler güvenli biçimde durduruldu.";
            deployment.UpdatedAt = DateTimeOffset.UtcNow;
        }
        if (newlyFailed)
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, actorUserId,
                "testnet.account-reconciliation.failed", $"deployment:{deploymentId:N}", new { result = "failure" }));
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task RequireOperatorAsync(ApplicationDbContext db, Guid workspaceId, string userId,
        CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanManage(role))
            throw new UnauthorizedAccessException("Testnet başlangıç bakiyesi için çalışma alanı yöneticisi yetkisi gerekir.");
        var twoFactor = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(x => x.Id == userId)
            .Select(x => (bool?)x.TwoFactorEnabled).SingleOrDefaultAsync(cancellationToken);
        if (twoFactor is null) throw new UnauthorizedAccessException("Kullanıcı hesabı bulunamadı.");
        AccountSecurityPolicy.RequireTwoFactor(twoFactor.Value);
    }

    private static MarketType MarketFromConfig(string json)
    {
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement.TryGetProperty("market_type", out var market) ? market.GetString() : null;
        return string.Equals(value, "Spot", StringComparison.OrdinalIgnoreCase) ? MarketType.Spot :
            string.Equals(value, "Perpetual", StringComparison.OrdinalIgnoreCase) ? MarketType.Perpetual :
            throw new InvalidOperationException("Stratejinin testnet piyasa türü geçersiz.");
    }

    private static IReadOnlyList<TestnetIncomeEvidence> MergeFunding(
        IEnumerable<TestnetIncomeEvidence> existing,
        IEnumerable<TestnetIncomeEvidence> incoming)
    {
        var values = new Dictionary<string, TestnetIncomeEvidence>(StringComparer.Ordinal);
        foreach (var value in existing.Concat(incoming))
        {
            if (values.TryGetValue(value.TransactionId, out var previous) && previous != value)
                throw new InvalidOperationException("Testnet funding işlem kimliği çelişkili.");
            values[value.TransactionId] = value;
        }
        return values.Values.ToArray();
    }

    private static TestnetAccountCheckpointSummary Map(TestnetAccountCheckpoint value) =>
        new(value.DeploymentId, value.State, value.CapturedAt, value.LastCheckedAt, value.DifferenceCount);
}
