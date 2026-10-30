using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Payments;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class EntitlementService(IDbContextFactory<ApplicationDbContext> dbFactory) : IEntitlementService
{
    public async Task<bool> HasFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default)
    {
        if (feature == PlanFeature.None) return true;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await FeatureAccessQuery(db, workspaceId, feature, DateTimeOffset.UtcNow).AnyAsync(cancellationToken);
    }

    internal static IQueryable<Guid> FeatureAccessQuery(ApplicationDbContext db, Guid workspaceId, PlanFeature feature, DateTimeOffset now)
    {
        var active = db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(SubscriptionEntitlementPolicy.ActiveAt(now));
        var effective = db.Workspaces.IgnoreQueryFilters().Where(w => w.Id == workspaceId).Select(w => new
        {
            w.Id,
            Features = active.Where(s => s.WorkspaceId == w.Id)
                .OrderByDescending(s => s.PeriodEnd)
                .ThenByDescending(s => s.CreatedAt)
                .ThenByDescending(s => s.Id)
                .Select(s => (PlanFeature?)s.Plan!.Features).FirstOrDefault()
                ?? db.SubscriptionPlans.Where(p => p.Code == "PAPER").Select(p => (PlanFeature?)p.Features).FirstOrDefault()
                ?? PlanFeature.None
        });
        return effective.Where(x => (x.Features & feature) == feature).Select(x => x.Id);
    }

    public async Task RequireFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default)
    {
        if (!await HasFeatureAsync(workspaceId, feature, cancellationToken))
            throw new PlanFeatureRequiredException(feature);
    }
}

public sealed class UsageMeter(IDbContextFactory<ApplicationDbContext> dbFactory) : IUsageMeter
{
    public async Task<long> GetUsageAsync(Guid workspaceId, string metric, DateTimeOffset periodStart, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.UsageCounters.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.Metric == metric && x.PeriodStart == periodStart)
            .Select(x => (long?)x.Value).SingleOrDefaultAsync(cancellationToken) ?? 0;
    }

    public async Task IncrementAsync(Guid workspaceId, string metric, long amount = 1, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var periodStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var counter = await db.UsageCounters.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Metric == metric && x.PeriodStart == periodStart, cancellationToken);
        if (counter is null)
            db.UsageCounters.Add(new UsageCounter { WorkspaceId = workspaceId, Metric = metric, Value = amount, PeriodStart = periodStart, PeriodEnd = periodStart.AddMonths(1) });
        else
            counter.Value += amount;
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class PaymentWebhookProcessor(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IPaymentGateway gateway) : IPaymentWebhookProcessor
{
    public async Task<bool> ProcessAsync(string payload, string signature, CancellationToken cancellationToken = default)
    {
        if (!gateway.VerifyWebhookSignature(payload, signature)) return false;
        if (!IyzicoSubscriptionWebhook.TryParse(payload, out var webhook) || webhook is null) return false;

        var now = DateTimeOffset.UtcNow;
        // A future-dated signed event could otherwise suppress every legitimate event that follows it.
        if (webhook.EventTime > now.AddMinutes(5)) return false;

        var eventKey = Hash($"iyzico-subscription|{webhook.IyzicoReferenceCode}");
        // Hash the authenticated semantic fields, not raw JSON formatting, so a provider retry
        // with different whitespace/property ordering remains idempotent.
        var payloadHash = Hash(JsonSerializer.Serialize(new
        {
            webhook.EventType,
            webhook.SubscriptionReferenceCode,
            webhook.OrderReferenceCode,
            webhook.CustomerReferenceCode,
            webhook.IyzicoReferenceCode,
            EventTime = webhook.EventTime.ToUnixTimeMilliseconds()
        }));
        Guid? expectedWorkspaceId;
        await using (var lookupDb = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            var workspaceIds = await lookupDb.WorkspaceSubscriptions.IgnoreQueryFilters().AsNoTracking()
                .Where(subscription => subscription.ProviderSubscriptionReference == webhook.SubscriptionReferenceCode ||
                    subscription.PendingProviderSubscriptionReference == webhook.SubscriptionReferenceCode)
                .Select(subscription => subscription.WorkspaceId)
                .Distinct()
                .Take(2)
                .ToListAsync(cancellationToken);
            if (workspaceIds.Count > 1) return false;
            expectedWorkspaceId = workspaceIds.Count == 1 ? workspaceIds[0] : null;
            var existing = await lookupDb.PaymentProviderEvents.AsNoTracking().SingleOrDefaultAsync(item => item.EventKey == eventKey, cancellationToken);
            if (existing is not null) return existing.PayloadHash == payloadHash;
        }
        if (expectedWorkspaceId is null) return false;
        ProviderSubscriptionOrder? order;
        try { order = await gateway.GetSubscriptionOrderAsync(webhook.SubscriptionReferenceCode, webhook.OrderReferenceCode, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException) { return false; }
        if (order is null || order.SubscriptionReference != webhook.SubscriptionReferenceCode || order.OrderReference != webhook.OrderReferenceCode ||
            order.Status != (webhook.Succeeded ? "SUCCESS" : "FAILED") || order.PeriodEnd <= order.PeriodStart ||
            order.PeriodStart > now.AddMinutes(5)) return false;

        await using var strategyContext = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            if (expectedWorkspaceId.HasValue)
                await LockWorkspaceAsync(db, expectedWorkspaceId.Value, cancellationToken);

            var existingEvent = await db.PaymentProviderEvents.AsNoTracking()
                .SingleOrDefaultAsync(item => item.EventKey == eventKey, cancellationToken);
            if (existingEvent is not null)
                return string.Equals(existingEvent.PayloadHash, payloadHash, StringComparison.Ordinal);

            var subscription = expectedWorkspaceId.HasValue
                ? await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                    .Where(item => (item.ProviderSubscriptionReference == webhook.SubscriptionReferenceCode ||
                        item.PendingProviderSubscriptionReference == webhook.SubscriptionReferenceCode) &&
                        item.WorkspaceId == expectedWorkspaceId.Value)
                    .OrderByDescending(item => item.CreatedAt)
                    .ThenByDescending(item => item.Id)
                    .FirstOrDefaultAsync(cancellationToken)
                : null;
            var providerEvent = new PaymentProviderEvent
            {
                EventKey = eventKey,
                EventType = webhook.EventType,
                PayloadHash = payloadHash,
                WorkspaceId = subscription?.WorkspaceId,
                WorkspaceSubscriptionId = subscription?.Id,
                ProviderEventTime = webhook.EventTime,
                ProcessedAt = now
            };
            // Keep a renewal retryable while an uncertain cancellation is being resolved.
            // If cancellation is rejected, its paid order must still be able to restore access.
            if (subscription?.CancellationRequestedAt is not null && subscription.RenewalStoppedAt is null)
                return false;
            providerEvent.ProviderOrderHash = Hash($"{webhook.SubscriptionReferenceCode}|{webhook.OrderReferenceCode}");
            providerEvent.PeriodStart = order.PeriodStart;
            providerEvent.PeriodEnd = order.PeriodEnd;
            db.PaymentProviderEvents.Add(providerEvent);

            if (subscription is not null)
            {
                var isNewer = IyzicoSubscriptionWebhookOrder.ShouldApply(
                    subscription.CreatedAt, webhook.EventTime, eventKey,
                    subscription.LastProviderEventTime, subscription.LastProviderEventKey);
                var renewalDue = order.PeriodEnd > subscription.PeriodEnd;
                // Reconciliation can expire a subscription while a paid renewal webhook is in flight.
                // A cancelled provider subscription remains terminal.
                isNewer &= IyzicoSubscriptionWebhookOrder.CanApplyTo(subscription.State) ||
                    subscription.State == SubscriptionState.Expired && webhook.Succeeded &&
                    subscription.PlanPriceId.HasValue && renewalDue;
                isNewer &= subscription.RenewalStoppedAt is null && subscription.CancellationRequestedAt is null;
                var targetPrice = subscription.PendingPlanPriceId is Guid pendingId
                    ? await db.PlanPrices.Include(price => price.SubscriptionPlan).SingleOrDefaultAsync(price => price.Id == pendingId, cancellationToken)
                    : null;
                var currentPrice = await db.PlanPrices.SingleOrDefaultAsync(price => price.Id == subscription.PlanPriceId, cancellationToken);
                var evidencePrice = targetPrice?.ProviderPlanReference == order.PlanReference ? targetPrice : currentPrice;
                if (evidencePrice is null || evidencePrice.ProviderPlanReference != order.PlanReference ||
                    evidencePrice.Amount != order.Amount || evidencePrice.Currency != order.Currency) return false;
                isNewer &= order.PeriodEnd >= subscription.PeriodEnd;

                if (isNewer)
                {
                    if (webhook.Succeeded)
                    {
                        subscription.PeriodStart = order.PeriodStart;
                        subscription.PeriodEnd = order.PeriodEnd;
                        subscription.TrialEndsAt = null;
                        if (evidencePrice.Id == subscription.PendingPlanPriceId)
                        {
                            subscription.SubscriptionPlanId = evidencePrice.SubscriptionPlanId;
                            subscription.PlanPriceId = evidencePrice.Id;
                            subscription.ProviderSubscriptionReference = webhook.SubscriptionReferenceCode;
                            subscription.PendingPlanPriceId = null;
                            subscription.PendingProviderSubscriptionReference = null;
                        }
                        subscription.State = SubscriptionState.Active;
                        subscription.GraceEndsAt = null;
                    }
                    else
                    {
                        subscription.State = SubscriptionState.PastDue;
                        subscription.GraceEndsAt ??= now.AddDays(3);
                    }
                    subscription.LastProviderEventTime = webhook.EventTime;
                    subscription.LastProviderEventKey = eventKey;
                    subscription.UpdatedAt = now;
                    providerEvent.Applied = true;
                    db.AuditLogs.Add(AuditWriter.CreateEntry(subscription.WorkspaceId, null,
                        webhook.Succeeded ? "billing.webhook.subscription.succeeded" : "billing.webhook.subscription.failed",
                        $"subscription:{subscription.Id:N}", new
                        {
                            result = webhook.Succeeded ? "success" : "failed",
                            providerEventId = providerEvent.Id,
                            subscriptionId = subscription.Id,
                            eventTime = webhook.EventTime,
                            periodStart = order.PeriodStart,
                            periodEnd = order.PeriodEnd
                        }));
                }
                else
                {
                    db.AuditLogs.Add(AuditWriter.CreateEntry(subscription.WorkspaceId, null,
                        "billing.webhook.stale", $"subscription:{subscription.Id:N}", new
                        {
                            result = "attention",
                            reasonCode = "out_of_order_terminal_or_pre_subscription_event",
                            providerEventId = providerEvent.Id,
                            subscriptionId = subscription.Id,
                            eventTime = webhook.EventTime,
                            lastAppliedEventTime = subscription.LastProviderEventTime
                        }));
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        });
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static Task<Guid> LockWorkspaceAsync(ApplicationDbContext db, Guid workspaceId, CancellationToken cancellationToken) =>
        db.Workspaces.FromSqlInterpolated($"SELECT * FROM [Workspaces] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {workspaceId}")
            .IgnoreQueryFilters().Select(workspace => workspace.Id).SingleAsync(cancellationToken);
}

public sealed class PaymentReconciliationService(IDbContextFactory<ApplicationDbContext> dbFactory) : IPaymentReconciliationService
{
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var readDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var candidateIds = await readDb.WorkspaceSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(x =>
                x.State == SubscriptionState.Trial && (x.TrialEndsAt == null || x.TrialEndsAt <= now) ||
                x.State == SubscriptionState.PastDue && (x.GraceEndsAt == null || x.GraceEndsAt <= now) ||
                x.PeriodEnd <= now && (x.State == SubscriptionState.Active || x.State == SubscriptionState.CancelAtPeriodEnd))
            .OrderBy(x => x.PeriodEnd)
            .Select(x => x.Id)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var subscriptionId in candidateIds)
        {
            await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            var strategy = strategyDb.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                var subscription = await db.WorkspaceSubscriptions
                    .FromSqlInterpolated($"SELECT * FROM [WorkspaceSubscriptions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {subscriptionId}")
                    .IgnoreQueryFilters()
                    .SingleOrDefaultAsync(cancellationToken);
                if (subscription is null) return;

                if (subscription.PendingPlanPriceId is Guid pendingPlanPriceId && subscription.PeriodEnd <= now && subscription.RenewalStoppedAt is null)
                {
                    var target = await db.PlanPrices.IgnoreQueryFilters().Include(price => price.SubscriptionPlan)
                        .SingleOrDefaultAsync(price => price.Id == pendingPlanPriceId, cancellationToken);
                    if (subscription.State == SubscriptionState.CancelAtPeriodEnd)
                    {
                        subscription.State = SubscriptionState.PastDue;
                        subscription.GraceEndsAt = now.AddDays(3);
                        subscription.UpdatedAt = now;
                        db.AuditLogs.Add(AuditWriter.CreateEntry(subscription.WorkspaceId, null,
                            "billing.plan-change.awaiting-renewal", $"subscription:{subscription.Id:N}", new
                            {
                                result = "attention",
                                reasonCode = target is null ? "target_plan_missing" : "provider_success_not_received",
                                targetPlanPriceId = pendingPlanPriceId,
                                graceEndsAt = subscription.GraceEndsAt
                            }));
                        await db.SaveChangesAsync(cancellationToken);
                        await transaction.CommitAsync(cancellationToken);
                        return;
                    }
                }

                var reasonCode = SubscriptionExpirationPolicy.GetReason(subscription, now);
                if (reasonCode is null) return;

                var previousState = subscription.State;
                subscription.State = SubscriptionState.Expired;
                subscription.UpdatedAt = now;
                db.AuditLogs.Add(AuditWriter.CreateEntry(subscription.WorkspaceId, null,
                    "billing.subscription.expired", $"subscription:{subscription.Id:N}", new
                    {
                        result = "success",
                        reasonCode,
                        before = new { state = previousState, subscription.PeriodEnd, subscription.TrialEndsAt, subscription.GraceEndsAt },
                        after = new { state = subscription.State, expiredAt = now },
                        pendingPlanPriceId = subscription.PendingPlanPriceId
                    }));
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }
    }
}
