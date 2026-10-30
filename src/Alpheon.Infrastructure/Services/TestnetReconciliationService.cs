using System.Data;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class TestnetReconciliationService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    ITestnetExchangeGateway gateway,
    IEntitlementService entitlements) : ITestnetReconciliationService
{
    public async Task<TestnetRecheckResult> RecheckAsync(
        Guid workspaceId,
        string userId,
        Guid intentId,
        CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExchangeTestnet, cancellationToken);
        await using var readDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireOperatorAsync(readDb, workspaceId, userId, cancellationToken);
        var context = await (from candidate in readDb.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                             join candidateDeployment in readDb.Deployments.IgnoreQueryFilters().AsNoTracking()
                                 on candidate.DeploymentId equals candidateDeployment.Id
                             join candidateConnection in readDb.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
                                 on candidateDeployment.ExchangeConnectionId equals candidateConnection.Id
                             where candidate.Id == intentId && candidate.WorkspaceId == workspaceId &&
                                   candidateDeployment.WorkspaceId == workspaceId && candidateDeployment.Mode == DeploymentMode.Testnet
                             select new RecheckContext(
                                 candidate.Id, candidate.DeploymentId, candidate.ClientOrderId, candidate.Symbol, candidate.Side,
                                 candidate.Action, candidate.RequestedQuantity, candidate.ReduceOnly, candidate.State,
                                 candidate.ExchangeOrderId, candidate.ExecutedQuantity, candidateConnection.Id,
                                 candidateConnection.GrantedCapabilitiesJson, candidateConnection.HealthState, candidateConnection.RevokedAt))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Mutabakat emri bu çalışma alanında bulunamadı.");
        if (context.State is not (TestnetOrderState.ReconciliationRequired or TestnetOrderState.Rejected))
            throw new InvalidOperationException("Yalnız mutabakat bekleyen veya reddedilen emir borsadan yeniden doğrulanabilir.");
        if (context.RevokedAt is not null || context.HealthState != ExchangeHealthState.Healthy)
            throw new InvalidOperationException("Testnet bağlantısı sağlıklı değil. Önce bağlantıyı yeniden doğrulayın.");
        var market = ExchangeConnectionService.MarketFromCapabilities(context.CapabilitiesJson)
            ?? throw new InvalidOperationException("Testnet bağlantısının piyasa kapsamı doğrulanamadı.");
        var request = new TestnetOrderRequest(workspaceId, context.ConnectionId, market, context.ClientOrderId,
            context.Symbol, context.Side, context.RequestedQuantity, context.ReduceOnly);

        // This operation is lookup-only. It never submits, replaces or cancels an exchange order.
        var observed = await gateway.FindByClientOrderIdAsync(request, cancellationToken);
        var decision = TestnetManualReconciliationPolicy.Evaluate(context.Action, observed, context.ClientOrderId,
            context.RequestedQuantity, context.ExchangeOrderId, context.ExecutedQuantity);
        var evidence = observed is null ? null : TestnetFillEvidencePolicy.Evaluate(observed);
        var now = DateTimeOffset.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var intent = await db.TestnetOrderIntents.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == intentId && x.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new KeyNotFoundException("Mutabakat emri artık bulunamıyor.");
        if (intent.State is not (TestnetOrderState.ReconciliationRequired or TestnetOrderState.Rejected))
            throw new InvalidOperationException("Emir durumu siz kontrol ederken değişti. Sayfayı yenileyin.");
        if (decision.ApplyObservation && observed is not null)
        {
            intent.ExchangeOrderId = observed.ExchangeOrderId;
            intent.ExecutedQuantity = observed.ExecutedQuantity;
            if (observed.AveragePrice is > 0) intent.AveragePrice = observed.AveragePrice;
            intent.SubmittedAt ??= observed.ObservedAt;
            if (evidence is { Valid: true })
            {
                intent.FillEvidenceJson = evidence.CanonicalJson;
                intent.FillEvidenceHash = evidence.EvidenceHash;
                intent.CommissionSummaryJson = evidence.CommissionSummaryJson;
            }
        }
        intent.State = decision.State;
        intent.LastErrorCode = decision.ErrorCode;
        intent.NextAttemptAt = null;
        intent.UpdatedAt = now;
        if (decision.State == TestnetOrderState.Filled) intent.FilledAt = observed!.ObservedAt;
        if (decision.State == TestnetOrderState.Filled && intent.Action == TestnetResidualClosePolicy.RecoveryAction &&
            TestnetResidualClosePolicy.TryReadRootIntentId(intent, out var recoveryRootIntentId))
        {
            var prefix = TestnetResidualClosePolicy.IdempotencyPrefix(recoveryRootIntentId);
            var resolved = await db.TestnetOrderIntents.IgnoreQueryFilters()
                .Where(x => x.WorkspaceId == workspaceId && x.DeploymentId == intent.DeploymentId &&
                    (x.Id == recoveryRootIntentId || x.Id != intent.Id && x.IdempotencyKey.StartsWith(prefix)))
                .ToListAsync(cancellationToken);
            foreach (var prior in resolved)
            {
                prior.State = TestnetOrderState.Cancelled;
                prior.LastErrorCode = prior.Id == recoveryRootIntentId ? "partial_exposure_resolved" : "partial_recovery_superseded";
                prior.NextAttemptAt = null;
                prior.UpdatedAt = now;
            }
        }
        var deployment = await db.Deployments.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == intent.DeploymentId && x.WorkspaceId == workspaceId && x.Mode == DeploymentMode.Testnet, cancellationToken);
        deployment.LastReconciliationAt = now;
        deployment.UpdatedAt = now;
        db.TestnetReconciliationRuns.Add(new TestnetReconciliationRun
        {
            WorkspaceId = workspaceId,
            DeploymentId = intent.DeploymentId,
            StartedAt = now,
            CompletedAt = now,
            State = TestnetReconciliationState.DifferencesFound,
            IntentCount = 1,
            MatchedCount = 0,
            MissingCount = 1,
            QuantityMismatchCount = decision.State == TestnetOrderState.ReconciliationRequired && observed?.ExecutedQuantity is > 0 ? 1 : 0,
            EvidenceMismatchCount = decision.ErrorCode is "exchange_fill_evidence_missing" or "exchange_fill_evidence_mismatch" ? 1 : 0,
            MaximumSlippageBps = 0,
            ResultJson = JsonSerializer.Serialize(new
            {
                manualRecheck = true,
                intentId = intent.Id,
                decision.Resolved,
                state = decision.State.ToString()
            }),
            FailureCode = decision.Resolved ? "manual_reconciliation_intervention" : decision.ErrorCode
        });
        var auditAction = decision.Resolved && intent.Action == TestnetResidualClosePolicy.RecoveryAction
            ? "testnet.reconciliation.residual_close_resolved"
            : decision.Resolved ? "testnet.reconciliation.resolved" : "testnet.reconciliation.difference";
        db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId, auditAction,
            $"testnet-intent:{intent.Id:N}", new
            {
                intent.DeploymentId,
                state = decision.State.ToString(),
                decision.Resolved,
                result = decision.Resolved ? "success" : "attention"
            }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(intent.Id, intent.State, decision.Resolved, Message(decision));
    }

    public async Task<TestnetResidualCloseResult> QueueResidualCloseAsync(
        Guid workspaceId,
        string userId,
        Guid intentId,
        CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExchangeTestnet, cancellationToken);
        await using var readDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireOperatorAsync(readDb, workspaceId, userId, cancellationToken);
        var context = await (from candidate in readDb.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                             join candidateDeployment in readDb.Deployments.IgnoreQueryFilters().AsNoTracking()
                                 on candidate.DeploymentId equals candidateDeployment.Id
                             join candidateConnection in readDb.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
                                 on candidateDeployment.ExchangeConnectionId equals candidateConnection.Id
                             where candidate.Id == intentId && candidate.WorkspaceId == workspaceId &&
                                   candidateDeployment.WorkspaceId == workspaceId && candidateDeployment.Mode == DeploymentMode.Testnet
                             select new ResidualCloseContext(
                                 candidate.Id, candidate.DeploymentId, candidate.SourceDeploymentId, candidate.SourceTradeId,
                                 candidate.IdempotencyKey, candidate.ClientOrderId, candidate.PositionId, candidate.Symbol,
                                 candidate.Side, candidate.Action, candidate.RequestedQuantity, candidate.ReferencePrice,
                                 candidate.ReduceOnly, candidate.State, candidate.ExchangeOrderId, candidate.ExecutedQuantity,
                                 candidateConnection.Id, candidateConnection.GrantedCapabilitiesJson,
                                 candidateConnection.HealthState, candidateConnection.RevokedAt, candidateDeployment.State))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Kısmi gerçekleşen testnet emri bu çalışma alanında bulunamadı.");
        if (context.State != TestnetOrderState.ReconciliationRequired)
            throw new InvalidOperationException("Yalnız mutabakat bekleyen kısmi emir için kapatma işlemi hazırlanabilir.");
        if (context.DeploymentState != DeploymentState.Paused)
            throw new InvalidOperationException("Kısmi gerçekleşme kapatılırken testnet motoru duraklatılmış olmalıdır.");
        if (context.RevokedAt is not null || context.HealthState != ExchangeHealthState.Healthy)
            throw new InvalidOperationException("Testnet bağlantısı sağlıklı değil. Önce bağlantıyı yeniden doğrulayın.");
        var market = ExchangeConnectionService.MarketFromCapabilities(context.CapabilitiesJson)
            ?? throw new InvalidOperationException("Testnet bağlantısının piyasa kapsamı doğrulanamadı.");
        if (!TestnetResidualClosePolicy.TryReadRootIntentId(context.Action, context.IdempotencyKey, context.IntentId, out var rootIntentId))
            throw new InvalidOperationException("Düzeltme emrinin kök mutabakat kaydı doğrulanamadı.");
        var lookupRequest = new TestnetOrderRequest(workspaceId, context.ConnectionId, market, context.ClientOrderId,
            context.Symbol, context.Side, context.RequestedQuantity, context.ReduceOnly);
        var observed = await gateway.FindByClientOrderIdAsync(lookupRequest, cancellationToken);
        var decision = TestnetResidualClosePolicy.Evaluate(context.Action, context.Side, context.ReduceOnly, market,
            observed, context.ClientOrderId, context.RequestedQuantity, context.ExchangeOrderId, context.ExecutedQuantity);
        if (!decision.Allowed)
            throw new InvalidOperationException(ResidualCloseFailure(decision.ErrorCode));

        var now = DateTimeOffset.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var target = await db.TestnetOrderIntents.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == intentId && x.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new KeyNotFoundException("Kısmi gerçekleşen emir artık bulunamıyor.");
        if (target.State != TestnetOrderState.ReconciliationRequired)
            throw new InvalidOperationException("Emir durumu siz onay verirken değişti. Sayfayı yenileyin.");
        var currentDecision = TestnetResidualClosePolicy.Evaluate(target.Action, target.Side, target.ReduceOnly, market,
            observed, target.ClientOrderId, target.RequestedQuantity, target.ExchangeOrderId, target.ExecutedQuantity);
        if (!currentDecision.Allowed)
            throw new InvalidOperationException(ResidualCloseFailure(currentDecision.ErrorCode));
        var root = await db.TestnetOrderIntents.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == rootIntentId && x.WorkspaceId == workspaceId && x.DeploymentId == target.DeploymentId, cancellationToken)
            ?? throw new InvalidOperationException("Kök mutabakat emri bulunamadı.");
        if (root.SourceTradeId <= 0)
            throw new InvalidOperationException("Kök paper işlem kimliği düzeltme emri için uygun değil.");
        var prefix = TestnetResidualClosePolicy.IdempotencyPrefix(rootIntentId);
        var existingRecoveries = await db.TestnetOrderIntents.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.DeploymentId == target.DeploymentId && x.IdempotencyKey.StartsWith(prefix))
            .ToListAsync(cancellationToken);
        var active = existingRecoveries
            .Where(x => x.State is not (TestnetOrderState.Filled or TestnetOrderState.Cancelled))
            .OrderByDescending(x => RecoverySequence(x.IdempotencyKey))
            .FirstOrDefault();
        if (active is not null && active.Id != target.Id)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(target.Id, active.Id, active.RequestedQuantity,
                "Bu kısmi gerçekleşme için daha yeni bir kapatma emri zaten izleniyor. Önce o emrin sonucunu doğrulayın; yeni emir oluşturulmadı.");
        }
        var nextSequence = existingRecoveries.Select(x => RecoverySequence(x.IdempotencyKey)).DefaultIfEmpty(0).Max() + 1;
        if (nextSequence > TestnetResidualClosePolicy.MaximumRecoverySequence)
            throw new InvalidOperationException("Kısmi gerçekleşme güvenli düzeltme sınırını aştı. Motor duraklatılmış kaldı; destek incelemesi gerekiyor.");
        var recovery = new TestnetOrderIntent
        {
            WorkspaceId = workspaceId,
            DeploymentId = target.DeploymentId,
            SourceDeploymentId = target.SourceDeploymentId,
            SourceTradeId = TestnetResidualClosePolicy.RecoverySourceTradeId(root.SourceTradeId, nextSequence),
            IdempotencyKey = TestnetResidualClosePolicy.IdempotencyKey(rootIntentId, nextSequence),
            ClientOrderId = TestnetResidualClosePolicy.ClientOrderId(rootIntentId, nextSequence),
            PositionId = root.PositionId,
            Symbol = target.Symbol,
            Side = currentDecision.Side,
            Action = TestnetResidualClosePolicy.RecoveryAction,
            SourceQuantity = currentDecision.Quantity,
            RequestedQuantity = currentDecision.Quantity,
            ReferencePrice = observed?.AveragePrice is > 0 ? observed.AveragePrice.Value : target.ReferencePrice,
            ReduceOnly = currentDecision.ReduceOnly,
            SourceTimestamp = now,
            State = TestnetOrderState.Pending
        };
        if (observed is not null)
        {
            target.ExchangeOrderId = observed.ExchangeOrderId;
            target.ExecutedQuantity = observed.ExecutedQuantity;
            if (observed.AveragePrice is > 0) target.AveragePrice = observed.AveragePrice;
        }
        target.LastErrorCode = "partial_fill_recovery_queued";
        target.UpdatedAt = now;
        db.TestnetOrderIntents.Add(recovery);
        db.TestnetReconciliationRuns.Add(new TestnetReconciliationRun
        {
            WorkspaceId = workspaceId,
            DeploymentId = target.DeploymentId,
            StartedAt = now,
            CompletedAt = now,
            State = TestnetReconciliationState.DifferencesFound,
            IntentCount = 1,
            MatchedCount = 0,
            MissingCount = 0,
            QuantityMismatchCount = 1,
            MaximumSlippageBps = 0,
            ResultJson = JsonSerializer.Serialize(new
            {
                residualCloseQueued = true,
                sourceIntentId = target.Id,
                recoveryIntentId = recovery.Id,
                sequence = nextSequence,
                quantity = recovery.RequestedQuantity
            }),
            FailureCode = "partial_fill_recovery_queued"
        });
        db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId, "testnet.reconciliation.residual_close_queued",
            $"testnet-intent:{target.Id:N}", new
            {
                target.DeploymentId,
                recoveryIntentId = recovery.Id,
                sequence = nextSequence,
                quantity = recovery.RequestedQuantity,
                side = recovery.Side,
                result = "queued"
            }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(target.Id, recovery.Id, recovery.RequestedQuantity,
            $"{recovery.RequestedQuantity:0.########} {recovery.Symbol} miktarı için yalnız testnet'te güvenli kapatma emri sıraya alındı. Motor, sonuç mutabakatı tamamlanana kadar duraklatılmış kalacak.");
    }

    public async Task ResumeAsync(
        Guid workspaceId,
        string userId,
        Guid deploymentId,
        CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExchangeTestnet, cancellationToken);
        await using var accessDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireOperatorAsync(accessDb, workspaceId, userId, cancellationToken);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var deployment = await db.Deployments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == deploymentId && x.WorkspaceId == workspaceId && x.Mode == DeploymentMode.Testnet, cancellationToken)
            ?? throw new KeyNotFoundException("Testnet motoru bu çalışma alanında bulunamadı.");
        if (deployment.State != DeploymentState.Paused)
            throw new InvalidOperationException("Yalnız mutabakat için duraklatılmış testnet motoru devam ettirilebilir.");
        if (deployment.ExchangeConnectionId is null)
            throw new InvalidOperationException("Testnet motorunun borsa bağlantısı bulunmuyor.");
        var healthyConnection = await db.ExchangeConnections.IgnoreQueryFilters().AsNoTracking().AnyAsync(x =>
            x.Id == deployment.ExchangeConnectionId && x.WorkspaceId == workspaceId && x.RevokedAt == null &&
            x.HealthState == ExchangeHealthState.Healthy, cancellationToken);
        if (!healthyConnection)
            throw new InvalidOperationException("Testnet bağlantısı sağlıklı değil. Önce bağlantıyı yeniden doğrulayın.");
        var accountCheckpoint = await db.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId, cancellationToken)
            ?? throw new InvalidOperationException("Testnet başlangıç bakiyesi bulunamadı.");
        if (!TestnetAccountSubmissionPolicy.CanSubmit(
                accountCheckpoint.State, accountCheckpoint.DifferenceCount,
                accountCheckpoint.BaselineJson, accountCheckpoint.BaselineHash,
                accountCheckpoint.LatestJson, accountCheckpoint.LatestHash,
                accountCheckpoint.LastCheckedAt, DateTimeOffset.UtcNow, recoveryOrder: false))
            throw new InvalidOperationException("Devam edilemez: spot veya futures testnet hesabı son iki dakika içinde yeniden doğrulanmalı, kanıt bütünlüğü geçerli olmalı ve sıfır fark göstermelidir.");
        var intents = await db.TestnetOrderIntents.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId).ToListAsync(cancellationToken);
        if (intents.Count == 0)
            throw new InvalidOperationException("Devam kararı için doğrulanabilir testnet emir kaydı bulunamadı.");
        var unresolved = intents.Count(x => x.State is not (TestnetOrderState.Filled or TestnetOrderState.Cancelled));
        var quantityMismatch = intents.Count(x => x.State == TestnetOrderState.Filled &&
            Math.Abs((x.ExecutedQuantity ?? 0) - x.RequestedQuantity) > Math.Max(0.00000001m, x.RequestedQuantity * 0.001m));
        var evidenceMismatch = intents.Count(x => x.State == TestnetOrderState.Filled &&
            !TestnetFillEvidencePolicy.IsStoredValid(x.ExecutedQuantity, x.AveragePrice,
                x.FillEvidenceJson, x.FillEvidenceHash, x.CommissionSummaryJson));
        if (unresolved > 0 || quantityMismatch > 0 || evidenceMismatch > 0)
            throw new InvalidOperationException($"Devam edilemez: {unresolved} emir çözümlenmedi, {quantityMismatch} miktar farkı, {evidenceMismatch} fill/komisyon kanıtı farkı var.");

        var now = DateTimeOffset.UtcNow;
        var cancelled = intents.Count(x => x.State == TestnetOrderState.Cancelled);
        deployment.State = DeploymentState.Running;
        deployment.StopReason = null;
        deployment.LastReconciliationAt = now;
        deployment.UpdatedAt = now;
        db.TestnetReconciliationRuns.Add(new TestnetReconciliationRun
        {
            WorkspaceId = workspaceId,
            DeploymentId = deploymentId,
            StartedAt = now,
            CompletedAt = now,
            State = TestnetReconciliationState.Matched,
            IntentCount = intents.Count,
            MatchedCount = intents.Count,
            MissingCount = 0,
            QuantityMismatchCount = 0,
            EvidenceMismatchCount = 0,
            MaximumSlippageBps = MaximumSlippage(intents),
            ResultJson = JsonSerializer.Serialize(new { manualResume = true, filled = intents.Count - cancelled, cancelled })
        });
        db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId, "testnet.reconciliation.resumed",
            $"deployment:{deploymentId:N}", new { intentCount = intents.Count, cancelled }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static decimal MaximumSlippage(IEnumerable<TestnetOrderIntent> intents)
    {
        var values = intents.Where(x => x.State == TestnetOrderState.Filled && x.AveragePrice > 0 && x.ReferencePrice > 0)
            .Select(x => Math.Abs(x.AveragePrice!.Value - x.ReferencePrice) / x.ReferencePrice * 10_000m).ToArray();
        return values.Length == 0 ? 0 : values.Max();
    }

    private static async Task RequireOperatorAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanManage(role))
            throw new UnauthorizedAccessException("Testnet mutabakatı için çalışma alanı yöneticisi yetkisi gerekir.");
        var twoFactor = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(x => x.Id == userId)
            .Select(x => (bool?)x.TwoFactorEnabled).SingleOrDefaultAsync(cancellationToken);
        if (twoFactor is null) throw new UnauthorizedAccessException("Kullanıcı hesabı bulunamadı.");
        AccountSecurityPolicy.RequireTwoFactor(twoFactor.Value);
    }

    private static string Message(TestnetManualReconciliationDecision decision) => decision.State switch
    {
        TestnetOrderState.Filled => "Borsa emri tam gerçekleşmiş olarak doğrulandı. Tüm açık farklar çözüldüyse motoru güvenli devam kontrolünden geçirebilirsiniz.",
        TestnetOrderState.Cancelled => "Pozisyon açılış emrinin hiç gerçekleşmediği borsadan doğrulandı. Bu giriş gönderilmedi olarak kapatıldı.",
        _ when decision.ErrorCode is "exchange_fill_evidence_missing" or "exchange_fill_evidence_mismatch" => "Borsa emri görünse de fill ve komisyon kanıtı eksik veya tutarsız. Yeni emir gönderilmedi; motor duraklatılmış durumda kaldı.",
        _ => "Borsa kaydı kesin ve tam bir sonuç göstermiyor. Yeni emir gönderilmedi; motor duraklatılmış durumda kaldı."
    };

    private static int RecoverySequence(string idempotencyKey)
    {
        var separator = idempotencyKey.LastIndexOf(':');
        return separator >= 0 && int.TryParse(idempotencyKey[(separator + 1)..], out var value) ? value : 0;
    }

    private static string ResidualCloseFailure(string? errorCode) => errorCode switch
    {
        "exchange_order_not_visible" => "Borsa emri henüz kesin olarak görülemiyor. Yeni kapatma emri oluşturulmadı.",
        "exchange_result_mismatch" => "Borsa sonucu önceki gözlemle çelişiyor. Yeni kapatma emri oluşturulmadı.",
        _ => "Kapatma işlemi yalnız terminal durumda kısmen gerçekleşmiş emir için kullanılabilir. Önce borsadan yeniden doğrulayın."
    };

    private sealed record RecheckContext(
        Guid IntentId,
        Guid DeploymentId,
        string ClientOrderId,
        string Symbol,
        string Side,
        string Action,
        decimal RequestedQuantity,
        bool ReduceOnly,
        TestnetOrderState State,
        string? ExchangeOrderId,
        decimal? ExecutedQuantity,
        Guid ConnectionId,
        string CapabilitiesJson,
        ExchangeHealthState HealthState,
        DateTimeOffset? RevokedAt);

    private sealed record ResidualCloseContext(
        Guid IntentId,
        Guid DeploymentId,
        Guid SourceDeploymentId,
        long SourceTradeId,
        string IdempotencyKey,
        string ClientOrderId,
        string PositionId,
        string Symbol,
        string Side,
        string Action,
        decimal RequestedQuantity,
        decimal ReferencePrice,
        bool ReduceOnly,
        TestnetOrderState State,
        string? ExchangeOrderId,
        decimal? ExecutedQuantity,
        Guid ConnectionId,
        string CapabilitiesJson,
        ExchangeHealthState HealthState,
        DateTimeOffset? RevokedAt,
        DeploymentState DeploymentState);
}
