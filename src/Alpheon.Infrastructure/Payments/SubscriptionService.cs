using System.Data;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Payments;

public sealed class SubscriptionService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IPaymentGateway gateway,
    IOptions<IyzicoOptions> options,
    ILogger<SubscriptionService> logger) : ISubscriptionService
{
    private static readonly SubscriptionState[] ReplaceableStates = [SubscriptionState.Trial, SubscriptionState.Active, SubscriptionState.PastDue, SubscriptionState.CancelAtPeriodEnd];
    private readonly IyzicoOptions _options = options.Value;

    public async Task<CheckoutStartResult> StartCheckoutAsync(Guid workspaceId, string userId, Guid planPriceId, string callbackUrl, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireBillingManagerAsync(db, workspaceId, userId, cancellationToken);
        var workspace = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workspaceId && x.IsActive, cancellationToken);
        var price = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan)
            .SingleOrDefaultAsync(x => x.Id == planPriceId && x.SubscriptionPlan!.IsActive, cancellationToken);
        if (workspace is null || price is null) return new(false, "Çalışma alanı veya abonelik planı bulunamadı.", null, null);

        var claim = await ClaimCheckoutAsync(workspaceId, userId, price.Id, cancellationToken);
        if (claim.Result is not null) return claim.Result;
        var paymentTransactionId = claim.PaymentTransactionId!.Value;

        var owner = await (from membership in db.WorkspaceMemberships.IgnoreQueryFilters()
                           join user in db.Users on membership.UserId equals user.Id
                           where membership.WorkspaceId == workspaceId && membership.Role == WorkspaceRole.Owner && membership.IsActive
                           select user).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var customer = new BillingCustomer(
            string.IsNullOrWhiteSpace(owner?.FirstName) ? workspace.Name : owner.FirstName,
            string.IsNullOrWhiteSpace(owner?.LastName) ? "Yetkili" : owner.LastName,
            owner?.Email ?? workspace.BillingEmail ?? "uye@alpheon.local", owner?.PhoneNumber);

        if (!gateway.IsConfigured && _options.SandboxAutoActivate)
        {
            var sandboxToken = "sandbox-" + Guid.NewGuid().ToString("N");
            await PersistCheckoutDetailsAsync(paymentTransactionId, sandboxToken, null, cancellationToken);
            var sandboxResult = new PaymentCompletionResult(true, "Geliştirme sandbox aboneliği etkinleştirildi.", "sandbox");
            var finalized = await FinalizeSuccessfulCheckoutAsync(workspaceId, paymentTransactionId, sandboxResult, cancellationToken);
            return new(finalized.Result.Succeeded, finalized.Result.Message, sandboxToken, null);
        }

        var result = await gateway.StartSubscriptionAsync(workspace, price, customer, callbackUrl, cancellationToken);
        if (!result.Ready || string.IsNullOrWhiteSpace(result.Token))
        {
            await FailCheckoutStartAsync(workspaceId, paymentTransactionId, result.Message, cancellationToken);
            return result;
        }

        await PersistCheckoutDetailsAsync(paymentTransactionId, result.Token, result.CheckoutFormContent, cancellationToken);
        var checkoutUrl = result.CheckoutUrl ?? $"/api/payments/iyzico/form/{Uri.EscapeDataString(result.Token)}";
        return result with { CheckoutUrl = checkoutUrl, CheckoutFormContent = null };
    }

    public async Task<PaymentCompletionResult> CompleteCheckoutAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!SafeToken(token)) return new(false, "Ödeme token bilgisi geçersiz.");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var transaction = await db.PaymentTransactions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProviderToken == token, cancellationToken);
        if (transaction is null) return new(false, "Ödeme işlemi bulunamadı.");
        if (transaction.State == PaymentState.Succeeded) return new(true, "Ödeme daha önce doğrulandı.", transaction.ProviderSubscriptionReference);
        if (transaction.State == PaymentState.Failed) return new(false, "Ödeme daha önce başarısız olarak doğrulandı.");

        var processingAt = DateTimeOffset.UtcNow;
        var markedProcessing = await db.PaymentTransactions.IgnoreQueryFilters()
            .Where(x => x.Id == transaction.Id && x.State != PaymentState.Succeeded && x.State != PaymentState.Failed)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.State, PaymentState.Processing)
                .SetProperty(x => x.UpdatedAt, processingAt), cancellationToken);
        if (markedProcessing == 0)
            return await ReadTerminalCompletionAsync(db, transaction.Id, cancellationToken);

        var result = await gateway.VerifyCheckoutAsync(token, cancellationToken);
        if (!result.Succeeded)
        {
            var failedAt = DateTimeOffset.UtcNow;
            var restoredPending = await db.PaymentTransactions.IgnoreQueryFilters()
                .Where(x => x.Id == transaction.Id && x.State != PaymentState.Succeeded && x.State != PaymentState.Failed)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(x => x.State, PaymentState.Pending)
                    .SetProperty(x => x.ErrorMessage, result.Message)
                    .SetProperty(x => x.UpdatedAt, failedAt), cancellationToken);
            return restoredPending == 0
                ? await ReadTerminalCompletionAsync(db, transaction.Id, cancellationToken)
                : result;
        }

        var finalized = await FinalizeSuccessfulCheckoutAsync(transaction.WorkspaceId, transaction.Id, result, cancellationToken);
        if (finalized.ActivatedPlanCode is not null)
            logger.LogInformation("Abonelik etkinleştirildi: {WorkspaceId} {PlanCode}", transaction.WorkspaceId, finalized.ActivatedPlanCode);
        return finalized.Result;
    }

    public async Task<string> GetCheckoutStatusAsync(Guid workspaceId, string userId, string token, CancellationToken cancellationToken = default)
    {
        if (!SafeToken(token)) return "unknown";
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireBillingManagerAsync(db, workspaceId, userId, cancellationToken);
        var state = await db.PaymentTransactions.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.ProviderToken == token)
            .Select(x => (PaymentState?)x.State).SingleOrDefaultAsync(cancellationToken);
        if (state is null) return "unknown";
        if (state == PaymentState.Succeeded) return "success";
        if (state == PaymentState.Failed) return "failed";
        await CompleteCheckoutAsync(token, cancellationToken);
        return await db.PaymentTransactions.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.ProviderToken == token)
            .Select(x => x.State == PaymentState.Succeeded ? "success" : x.State == PaymentState.Failed ? "failed" : "pending")
            .SingleAsync(cancellationToken);
    }

    public async Task<PlanChangeResult> SchedulePlanChangeAsync(Guid workspaceId, string userId, Guid planPriceId, CancellationToken cancellationToken = default)
    {
        var claim = await ClaimPlanChangeAsync(workspaceId, userId, planPriceId, cancellationToken);
        if (claim.Result is not null) return claim.Result;

        PlanChangeResult providerResult;
        try
        {
            if (!gateway.IsConfigured && _options.SandboxAutoActivate && claim.ProviderSubscriptionReference == "sandbox")
                providerResult = new(true, "Geliştirme sandbox plan değişikliği dönem sonu için kaydedildi.");
            else
                providerResult = await gateway.ScheduleNextPeriodPlanChangeAsync(
                    claim.ProviderSubscriptionReference!, claim.ProviderPlanReference!, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Dönem sonu plan değişikliğinin sağlayıcı sonucu doğrulanamadı. WorkspaceId={WorkspaceId}", workspaceId);
            await RecordPlanChangeUncertainAsync(claim, cancellationToken);
            return new(false, "Ödeme sağlayıcısının yanıtı doğrulanamadı. Yeniden denemeden önce kısa süre bekleyin.");
        }

        return await FinalizePlanChangeAsync(claim, providerResult, cancellationToken);
    }

    public async Task<PlanChangeResult> StopRenewalAsync(Guid workspaceId, string userId, Guid? nextPlanPriceId = null,
        CancellationToken cancellationToken = default)
    {
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();
        var claim = await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, workspaceId, cancellationToken);
            await RequireBillingManagerAsync(db, workspaceId, userId, cancellationToken);
            var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters().Include(item => item.Price)
                .Where(item => item.WorkspaceId == workspaceId && item.PlanPriceId != null && item.State != SubscriptionState.Cancelled)
                .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id).FirstOrDefaultAsync(cancellationToken);
            if (current is null || string.IsNullOrWhiteSpace(current.ProviderSubscriptionReference))
                return (Id: (Guid?)null, Reference: (string?)null, CheckFirst: false, Result: new PlanChangeResult(false, "Yenilenen abonelik bulunamadı."));
            if (current.RenewalStoppedAt is not null)
                return (Id: (Guid?)null, Reference: (string?)null, CheckFirst: false, Result: new PlanChangeResult(true, "Otomatik yenileme daha önce durduruldu."));
            if (nextPlanPriceId is Guid targetId)
            {
                var target = await db.PlanPrices.Include(item => item.SubscriptionPlan)
                    .SingleOrDefaultAsync(item => item.Id == targetId && item.SubscriptionPlan!.IsActive, cancellationToken);
                if (target is null || current.Price is null || target.Interval == current.Price.Interval)
                    return (Id: (Guid?)null, Reference: (string?)null, CheckFirst: false, Result: new PlanChangeResult(false, "Geçerli bir yeni faturalama dönemi seçin."));
            }
            if (current.PendingPlanPriceId is not null && current.CancellationRequestedAt is null)
                return (Id: (Guid?)null, Reference: (string?)null, CheckFirst: false, Result: new PlanChangeResult(false, "Sağlayıcıda bekleyen plan değişikliği sonuçlanmadan yenileme durdurulamaz."));
            if (current.CancellationRequestedAt > DateTimeOffset.UtcNow.AddMinutes(-2))
                return (Id: (Guid?)null, Reference: (string?)null, CheckFirst: false, Result: new PlanChangeResult(false, "Yenilemeyi durdurma işlemi doğrulanıyor. Kısa süre sonra yeniden kontrol edin."));
            var checkFirst = current.CancellationRequestedAt is not null;
            current.CancellationRequestedAt = DateTimeOffset.UtcNow;
            current.PendingPlanPriceId = nextPlanPriceId ?? (checkFirst ? current.PendingPlanPriceId : null);
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId, "billing.renewal-stop.requested",
                $"subscription:{current.Id:N}", new { result = "pending", nextPlanPriceId }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (Id: (Guid?)current.Id, Reference: current.ProviderSubscriptionReference, CheckFirst: checkFirst, Result: (PlanChangeResult?)null);
        });
        if (claim.Result is not null) return claim.Result;
        PlanChangeResult result;
        try
        {
            var status = claim.CheckFirst ? await gateway.GetSubscriptionStatusAsync(claim.Reference!, cancellationToken) : null;
            if (claim.CheckFirst && status is not ("ACTIVE" or "UNPAID" or "PENDING" or "CANCELED" or "CANCELLED"))
                return new(false, "Sağlayıcıdaki iptal durumu doğrulanamadı; yeni ödeme başlatılmadı.");
            result = status is "CANCELED" or "CANCELLED"
                ? new(true, "Otomatik yenileme durduruldu.")
                : await gateway.CancelSubscriptionAsync(claim.Reference!, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Yenilemeyi durdurma yanıtı doğrulanamadı. Tür={Type}", exception.GetType().Name);
            return new(false, "Sağlayıcı yanıtı doğrulanamadı. Kısa süre sonra durumu yeniden kontrol edin.");
        }
        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, workspaceId, cancellationToken);
            var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(item => item.Id == claim.Id, cancellationToken);
            if (current.RenewalStoppedAt is not null) return new PlanChangeResult(true, "Otomatik yenileme daha önce durduruldu.");
            if (result.Succeeded)
            {
                current.RenewalStoppedAt = DateTimeOffset.UtcNow;
                current.State = current.PeriodEnd > DateTimeOffset.UtcNow ? SubscriptionState.CancelAtPeriodEnd : SubscriptionState.Expired;
                current.GraceEndsAt = null;
            }
            else { current.CancellationRequestedAt = null; current.PendingPlanPriceId = null; }
            current.UpdatedAt = DateTimeOffset.UtcNow;
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId,
                result.Succeeded ? "billing.renewal-stop.confirmed" : "billing.renewal-stop.failed",
                $"subscription:{current.Id:N}", new { result = result.Succeeded ? "success" : "failed", current.PeriodEnd, nextPlanPriceId }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result.Succeeded ? new(true, "Otomatik yenileme durduruldu. Mevcut döneminizin sonuna kadar erişiminiz devam eder; yeni dönem için ayrıca ödeme yapabilirsiniz.") : result;
        });
    }

    private async Task<PlanChangeClaim> ClaimPlanChangeAsync(
        Guid workspaceId,
        string userId,
        Guid planPriceId,
        CancellationToken cancellationToken)
    {
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, workspaceId, cancellationToken);
            await RequireBillingManagerAsync(db, workspaceId, userId, cancellationToken);

            var target = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan)
                .SingleOrDefaultAsync(x => x.Id == planPriceId && x.SubscriptionPlan!.IsActive, cancellationToken);
            if (target is null)
                return PlanChangeClaim.Failed(new(false, "Hedef plan bulunamadı."));

            var now = DateTimeOffset.UtcNow;
            var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .Include(x => x.Price)
                .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
                .Where(x => x.WorkspaceId == workspaceId)
                .OrderByEffectivePriority()
                .FirstOrDefaultAsync(cancellationToken);
            if (current is null)
                return PlanChangeClaim.Failed(new(false, "Aktif abonelik bulunamadı."));
            if (current.CancellationRequestedAt is not null || current.RenewalStoppedAt is not null)
                return PlanChangeClaim.Failed(new(false, "Yenilemesi durdurulan abonelikte mevcut dönem bitince yeni ödeme yapabilirsiniz."));
            if (current.PlanPriceId == planPriceId)
                return PlanChangeClaim.Failed(new(false, "Bu plan ve faturalama dönemi zaten aktif."));
            if (current.State == SubscriptionState.CancelAtPeriodEnd && current.PendingPlanPriceId == target.Id)
                return PlanChangeClaim.Failed(new(true, "Bu plan değişikliği daha önce dönem sonu için onaylandı."));
            if (current.State == SubscriptionState.CancelAtPeriodEnd ||
                current.PendingPlanPriceId is not null && current.PendingPlanPriceId != target.Id)
                return PlanChangeClaim.Failed(new(false, "Başka bir dönem sonu plan değişikliği zaten bulunuyor."));
            if (current.PendingPlanPriceId == target.Id && (current.UpdatedAt ?? current.CreatedAt) > now.AddMinutes(-2))
                return PlanChangeClaim.Failed(new(false, "Plan değişikliği ödeme sağlayıcısında doğrulanıyor. Lütfen kısa süre sonra tekrar deneyin."));
            var sandboxChange = !gateway.IsConfigured && _options.SandboxAutoActivate &&
                string.Equals(current.ProviderSubscriptionReference, "sandbox", StringComparison.Ordinal);
            var blockCode = PaymentPlanChangePolicy.GetBlockCode(
                current.Price, target, current.ProviderSubscriptionReference, sandboxChange);
            if (blockCode is not null)
                return PlanChangeClaim.Failed(new(false, PlanChangeBlockedMessage(blockCode)));

            current.PendingPlanPriceId = target.Id;
            current.UpdatedAt = now;
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId,
                "billing.plan-change.requested", $"subscription:{current.Id:N}", new
                {
                    result = "pending",
                    subscriptionId = current.Id,
                    currentPlanPriceId = current.PlanPriceId,
                    targetPlanPriceId = target.Id,
                    targetPlanCode = target.SubscriptionPlan!.Code,
                    interval = target.Interval
                }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(current.Id, workspaceId, userId, target.Id, target.SubscriptionPlan!.Code,
                current.ProviderSubscriptionReference, target.ProviderPlanReference, null);
        });
    }

    private async Task<PlanChangeResult> FinalizePlanChangeAsync(
        PlanChangeClaim claim,
        PlanChangeResult providerResult,
        CancellationToken cancellationToken)
    {
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, claim.WorkspaceId, cancellationToken);
            var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.Id == claim.SubscriptionId && x.WorkspaceId == claim.WorkspaceId, cancellationToken);
            if (current is null || current.PendingPlanPriceId != claim.TargetPlanPriceId)
                return new PlanChangeResult(false, "Plan değişikliği kaydı güncel olmadığı için işlem doğrulanamadı.");

            var now = DateTimeOffset.UtcNow;
            if (providerResult.Succeeded)
            {
                var previousState = current.State;
                current.State = SubscriptionState.CancelAtPeriodEnd;
                current.PendingProviderSubscriptionReference = providerResult.ProviderSubscriptionReference;
                current.UpdatedAt = now;
                db.AuditLogs.Add(AuditWriter.CreateEntry(claim.WorkspaceId, claim.UserId,
                    "billing.plan-change.scheduled", $"subscription:{current.Id:N}", new
                    {
                        result = "success",
                        before = new { state = previousState },
                        after = new { state = current.State, pendingPlanPriceId = claim.TargetPlanPriceId },
                        targetPlanCode = claim.TargetPlanCode,
                        effectiveAt = current.PeriodEnd
                    }));
            }
            else
            {
                current.PendingPlanPriceId = null;
                current.UpdatedAt = now;
                db.AuditLogs.Add(AuditWriter.CreateEntry(claim.WorkspaceId, claim.UserId,
                    "billing.plan-change.failed", $"subscription:{current.Id:N}", new
                    {
                        result = "failed",
                        reasonCode = "provider_rejected",
                        targetPlanPriceId = claim.TargetPlanPriceId,
                        targetPlanCode = claim.TargetPlanCode
                    }));
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return providerResult;
        });
    }

    private async Task RecordPlanChangeUncertainAsync(PlanChangeClaim claim, CancellationToken cancellationToken)
    {
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, claim.WorkspaceId, cancellationToken);
            var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == claim.SubscriptionId && x.WorkspaceId == claim.WorkspaceId &&
                    x.PendingPlanPriceId == claim.TargetPlanPriceId, cancellationToken);
            if (current is null) return;

            db.AuditLogs.Add(AuditWriter.CreateEntry(claim.WorkspaceId, claim.UserId,
                "billing.plan-change.uncertain", $"subscription:{claim.SubscriptionId:N}", new
                {
                    result = "attention",
                    reasonCode = "provider_result_unknown",
                    targetPlanPriceId = claim.TargetPlanPriceId,
                    targetPlanCode = claim.TargetPlanCode,
                    retryAfter = DateTimeOffset.UtcNow.AddMinutes(2)
                }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    private static PaymentTransaction NewTransaction(Guid workspaceId, string? initiatedByUserId, PlanPrice price, string? token) => new()
    {
        WorkspaceId = workspaceId,
        InitiatedByUserId = initiatedByUserId,
        PlanPriceId = price.Id,
        Amount = price.Amount,
        Currency = price.Currency,
        ProviderToken = token,
        IdempotencyKey = $"{workspaceId:N}:{price.Id:N}:{Guid.NewGuid():N}",
        State = PaymentState.Pending
    };

    private async Task<CheckoutClaimResult> ClaimCheckoutAsync(
        Guid workspaceId,
        string userId,
        Guid planPriceId,
        CancellationToken cancellationToken)
    {
        await using var strategyContext = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<CheckoutClaimResult>(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, workspaceId, cancellationToken);

            if (!await db.Workspaces.IgnoreQueryFilters().AnyAsync(
                    workspace => workspace.Id == workspaceId && workspace.IsActive, cancellationToken))
                return new(null, new(false, "Çalışma alanı bulunamadı.", null, null));
            await RequireBillingManagerAsync(db, workspaceId, userId, cancellationToken);

            var price = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan)
                .SingleOrDefaultAsync(x => x.Id == planPriceId && x.SubscriptionPlan!.IsActive, cancellationToken);
            if (price is null)
                return new(null, new(false, "Abonelik planı bulunamadı.", null, null));

            var now = DateTimeOffset.UtcNow;
            var samePlanActive = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
                .AnyAsync(x => x.WorkspaceId == workspaceId && x.PlanPriceId == price.Id, cancellationToken);
            if (samePlanActive)
                return new(null, new(false, "Bu plan ve faturalama dönemi zaten aktif.", null, null));

            var otherPaid = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .Where(item => item.WorkspaceId == workspaceId && item.PlanPriceId != null && item.State != SubscriptionState.Cancelled)
                .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id).FirstOrDefaultAsync(cancellationToken);
            if (otherPaid is not null && (otherPaid.PeriodEnd > now || otherPaid.RenewalStoppedAt is null))
                return new(null, new(false, "Çifte tahsilatı önlemek için mevcut planı değiştirin veya yenilemeyi durdurup dönem sonunda yeni ödeme yapın.", null, null));

            var existing = await db.PaymentTransactions.IgnoreQueryFilters()
                .Where(x => x.WorkspaceId == workspaceId &&
                    (x.State == PaymentState.Pending || x.State == PaymentState.Processing))
                .OrderByDescending(x => x.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (existing is not null && !string.IsNullOrWhiteSpace(existing.ProviderToken))
            {
                if (existing.PlanPriceId != planPriceId)
                    return new(null, new(false, "Başka bir plan için devam eden ödemeniz var. Önce bu işlemi tamamlayın.", null, null));
                var checkoutUrl = $"/api/payments/iyzico/form/{Uri.EscapeDataString(existing.ProviderToken)}";
                return new(null, new(true, "Devam eden ödeme işleminiz açıldı.", existing.ProviderToken, checkoutUrl));
            }

            if (existing is not null)
            {
                var lastActivity = existing.UpdatedAt ?? existing.CreatedAt;
                if (lastActivity > now.AddMinutes(-2))
                    return new(null, new(false, "Bu plan için ödeme işlemi başlatılıyor. Lütfen kısa süre sonra tekrar deneyin.", null, null));
                existing.State = PaymentState.Failed;
                existing.ErrorCode = "checkout_start_timeout";
                existing.ErrorMessage = "Ödeme sağlayıcısından başlangıç yanıtı alınamadı.";
                existing.UpdatedAt = now;
                db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, existing.InitiatedByUserId,
                    "billing.checkout.failed", $"payment:{existing.Id:N}", new
                    {
                        result = "failed",
                        reasonCode = "checkout_start_timeout",
                        paymentTransactionId = existing.Id,
                        planPriceId
                    }));
            }

            var payment = NewTransaction(workspaceId, userId, price, null);
            payment.State = PaymentState.Processing;
            payment.UpdatedAt = now;
            db.PaymentTransactions.Add(payment);
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, userId,
                "billing.checkout.started", $"payment:{payment.Id:N}", new
                {
                    paymentTransactionId = payment.Id,
                    planPriceId = price.Id,
                    planCode = price.SubscriptionPlan!.Code,
                    interval = price.Interval,
                    amount = price.Amount,
                    currency = price.Currency
                }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(payment.Id, null);
        });
    }

    private async Task PersistCheckoutDetailsAsync(
        Guid paymentTransactionId,
        string providerToken,
        string? checkoutFormContent,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var updated = await db.PaymentTransactions.IgnoreQueryFilters()
            .Where(x => x.Id == paymentTransactionId && x.State == PaymentState.Processing && x.ProviderToken == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.ProviderToken, providerToken)
                .SetProperty(x => x.CheckoutFormContent, checkoutFormContent)
                .SetProperty(x => x.State, PaymentState.Pending)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        if (updated != 1)
            throw new InvalidOperationException("Ödeme başlangıç kaydı güncel olmadığı için işlem sürdürülemedi.");
    }

    private async Task FailCheckoutStartAsync(Guid workspaceId, Guid paymentTransactionId, string message, CancellationToken cancellationToken)
    {
        await using var strategyContext = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var databaseTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await LockWorkspaceAsync(db, workspaceId, cancellationToken);
            var payment = await db.PaymentTransactions.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.Id == paymentTransactionId && x.WorkspaceId == workspaceId, cancellationToken);
            if (payment is null || payment.State != PaymentState.Processing || payment.ProviderToken is not null)
                return;

            var now = DateTimeOffset.UtcNow;
            payment.State = PaymentState.Failed;
            payment.ErrorCode = "checkout_start_failed";
            payment.ErrorMessage = message;
            payment.UpdatedAt = now;
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, payment.InitiatedByUserId,
                "billing.checkout.failed", $"payment:{payment.Id:N}", new
                {
                    result = "failed",
                    reasonCode = payment.ErrorCode,
                    paymentTransactionId = payment.Id,
                    planPriceId = payment.PlanPriceId
                }));
            await db.SaveChangesAsync(cancellationToken);
            await databaseTransaction.CommitAsync(cancellationToken);
        });
    }

    private static async Task<WorkspaceSubscription> ActivateAsync(ApplicationDbContext db, Guid workspaceId, PlanPrice price, PaymentCompletionResult result, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var existing = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && ReplaceableStates.Contains(x.State)).ToListAsync(cancellationToken);
        foreach (var item in existing) { item.State = SubscriptionState.Cancelled; item.PeriodEnd = now; item.UpdatedAt = now; }
        var activated = new WorkspaceSubscription
        {
            WorkspaceId = workspaceId,
            SubscriptionPlanId = price.SubscriptionPlanId,
            PlanPriceId = price.Id,
            State = result.PeriodEnd is not null ? result.TrialEndsAt > now ? SubscriptionState.Trial : SubscriptionState.Active
                : price.TrialDays > 0 ? SubscriptionState.Trial : SubscriptionState.Active,
            PeriodStart = result.PeriodStart ?? now,
            PeriodEnd = result.PeriodEnd ?? (price.Interval == BillingInterval.Yearly ? now.AddYears(1) : now.AddMonths(1)),
            TrialEndsAt = result.PeriodEnd is not null ? result.TrialEndsAt : price.TrialDays > 0 ? now.AddDays(price.TrialDays) : null,
            ProviderSubscriptionReference = result.ProviderSubscriptionReference
        };
        db.WorkspaceSubscriptions.Add(activated);
        return activated;
    }

    private async Task<(PaymentCompletionResult Result, string? ActivatedPlanCode)> FinalizeSuccessfulCheckoutAsync(
        Guid workspaceId,
        Guid paymentTransactionId,
        PaymentCompletionResult providerResult,
        CancellationToken cancellationToken)
    {
        await using var strategyContext = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var databaseTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

            // Every successful activation for a workspace takes the same lock before it reads
            // payment/subscription state. This serializes different tokens as well as duplicate callbacks.
            await LockWorkspaceAsync(db, workspaceId, cancellationToken);

            var transaction = await db.PaymentTransactions.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.Id == paymentTransactionId && x.WorkspaceId == workspaceId, cancellationToken);
            if (transaction is null)
                return (new PaymentCompletionResult(false, "Ödeme işlemi bulunamadı."), (string?)null);
            if (transaction.State == PaymentState.Succeeded)
                return (new PaymentCompletionResult(true, "Ödeme daha önce doğrulandı.", transaction.ProviderSubscriptionReference), (string?)null);
            if (transaction.State == PaymentState.Failed)
                return (new PaymentCompletionResult(false, "Ödeme daha önce başarısız olarak doğrulandı."), (string?)null);

            var price = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan)
                .SingleAsync(x => x.Id == transaction.PlanPriceId, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            if (providerResult.ProviderPlanReference is not null && providerResult.ProviderPlanReference != price.ProviderPlanReference)
                return (new PaymentCompletionResult(false, "Sağlayıcıdan dönen plan seçilen fiyatla eşleşmedi."), (string?)null);
            var isTrial = providerResult.TrialEndsAt > now;
            if (providerResult.PaidAmount is decimal paidAmount && paidAmount != (isTrial ? 0 : price.Amount) ||
                providerResult.Currency is not null && providerResult.Currency != price.Currency)
                return (new PaymentCompletionResult(false, "Sağlayıcı ödeme tutarı veya para birimi seçilen fiyatla eşleşmedi."), (string?)null);
            transaction.State = PaymentState.Succeeded;
            transaction.Amount = providerResult.PaidAmount ?? transaction.Amount;
            transaction.PaidAt = isTrial ? null : now;
            transaction.UpdatedAt = now;
            transaction.ProviderSubscriptionReference = providerResult.ProviderSubscriptionReference;
            transaction.CheckoutFormContent = null;
            transaction.ErrorCode = null;
            transaction.ErrorMessage = null;
            var activated = await ActivateAsync(db, transaction.WorkspaceId, price, providerResult, cancellationToken);
            db.AuditLogs.Add(AuditWriter.CreateEntry(workspaceId, transaction.InitiatedByUserId,
                "billing.subscription.activated", $"subscription:{activated.Id:N}", new
                {
                    paymentTransactionId = transaction.Id,
                    subscriptionId = activated.Id,
                    planPriceId = price.Id,
                    planCode = price.SubscriptionPlan!.Code,
                    interval = price.Interval,
                    periodStart = activated.PeriodStart,
                    periodEnd = activated.PeriodEnd
                }));
            await db.SaveChangesAsync(cancellationToken);
            await databaseTransaction.CommitAsync(cancellationToken);
            return (providerResult, price.SubscriptionPlan!.Code);
        });
    }

    private static async Task<PaymentCompletionResult> ReadTerminalCompletionAsync(
        ApplicationDbContext db,
        Guid paymentTransactionId,
        CancellationToken cancellationToken)
    {
        var current = await db.PaymentTransactions.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == paymentTransactionId, cancellationToken);
        return current?.State switch
        {
            PaymentState.Succeeded => new(true, "Ödeme daha önce doğrulandı.", current.ProviderSubscriptionReference),
            PaymentState.Failed => new(false, "Ödeme daha önce başarısız olarak doğrulandı."),
            _ => new(false, "Ödeme durumu yeniden kontrol edilmelidir.")
        };
    }

    private static Task<Guid> LockWorkspaceAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        CancellationToken cancellationToken) =>
        db.Workspaces
            .FromSqlInterpolated($"SELECT * FROM [Workspaces] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {workspaceId}")
            .IgnoreQueryFilters()
            .Select(workspace => workspace.Id)
            .SingleAsync(cancellationToken);

    private static async Task RequireBillingManagerAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role)
            .SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanManage(role))
            throw new UnauthorizedAccessException("Abonelik işlemleri için Owner veya Admin yetkisi gerekir.");
    }

    private sealed record CheckoutClaimResult(Guid? PaymentTransactionId, CheckoutStartResult? Result);
    private sealed record PlanChangeClaim(
        Guid SubscriptionId,
        Guid WorkspaceId,
        string UserId,
        Guid TargetPlanPriceId,
        string TargetPlanCode,
        string? ProviderSubscriptionReference,
        string? ProviderPlanReference,
        PlanChangeResult? Result)
    {
        public static PlanChangeClaim Failed(PlanChangeResult result) =>
            new(Guid.Empty, Guid.Empty, string.Empty, Guid.Empty, string.Empty, null, null, result);
    }

    private static string PlanChangeBlockedMessage(string blockCode) => blockCode switch
    {
        "billing_interval_mismatch" => "iyzico dönem sonu değişikliğinde aylık ve yıllık faturalama dönemleri birbirine dönüştürülemez. Yeni dönem için ödeme adımı gerekir.",
        "current_product_reference_missing" or "target_product_reference_missing" or "provider_product_mismatch" =>
            "Mevcut ve hedef plan iyzico'da aynı abonelik ürünü altında yapılandırılmalıdır.",
        "subscription_reference_missing" or "target_plan_reference_missing" =>
            "Plan değişikliği için iyzico abonelik ve fiyat planı referansları eksik.",
        _ => "Mevcut aboneliğin fiyat kaydı bulunamadığı için plan değişikliği başlatılamadı."
    };

    private static bool SafeToken(string token) => token.Length is > 0 and <= 256 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
