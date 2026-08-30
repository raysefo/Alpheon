using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class EntitlementService(IDbContextFactory<ApplicationDbContext> dbFactory) : IEntitlementService
{
    public async Task<bool> HasFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default)
    {
        if (feature == PlanFeature.None) return true;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var planFeatures = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.PeriodEnd > now &&
                (x.State == SubscriptionState.Active || x.State == SubscriptionState.Trial || x.State == SubscriptionState.PastDue || x.State == SubscriptionState.CancelAtPeriodEnd))
            .OrderByDescending(x => x.PeriodEnd).Select(x => (PlanFeature?)x.Plan!.Features).FirstOrDefaultAsync(cancellationToken);
        if (planFeatures is null)
            planFeatures = await db.SubscriptionPlans.Where(x => x.Code == "PAPER").Select(x => (PlanFeature?)x.Features).SingleAsync(cancellationToken);
        var features = planFeatures ?? PlanFeature.None;
        return (features & feature) == feature;
    }

    public async Task RequireFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default)
    {
        if (!await HasFeatureAsync(workspaceId, feature, cancellationToken))
            throw new UnauthorizedAccessException("Bu özellik mevcut abonelik planınıza dahil değildir.");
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
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var eventType = Value(root, "eventType");
        var subscriptionReference = Value(root, "subscriptionReferenceCode");
        var orderReference = Value(root, "orderReferenceCode");
        var customerReference = Value(root, "customerReferenceCode");
        var eventKey = string.Join('|', eventType, subscriptionReference, orderReference, customerReference);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (await db.PaymentProviderEvents.AnyAsync(x => x.EventKey == eventKey, cancellationToken)) return true;
        var providerEvent = new PaymentProviderEvent { EventKey = eventKey, EventType = eventType, PayloadHash = hash };
        db.PaymentProviderEvents.Add(providerEvent);

        var subscription = string.IsNullOrWhiteSpace(subscriptionReference) ? null : await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(x => x.ProviderSubscriptionReference == subscriptionReference, cancellationToken);
        if (subscription is not null)
        {
            if (eventType.Contains("SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                subscription.State = SubscriptionState.Active;
                subscription.GraceEndsAt = null;
            }
            else if (eventType.Contains("FAIL", StringComparison.OrdinalIgnoreCase))
            {
                subscription.State = SubscriptionState.PastDue;
                subscription.GraceEndsAt = DateTimeOffset.UtcNow.AddDays(3);
            }
            subscription.UpdatedAt = DateTimeOffset.UtcNow;
        }
        providerEvent.ProcessedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static string Value(JsonElement root, string name) => root.TryGetProperty(name, out var item) ? item.GetString() ?? string.Empty : string.Empty;
}

public sealed class PaymentReconciliationService(IDbContextFactory<ApplicationDbContext> dbFactory) : IPaymentReconciliationService
{
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var expired = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(x => (x.State == SubscriptionState.PastDue && x.GraceEndsAt < now) || (x.PeriodEnd < now && x.State != SubscriptionState.Expired && x.State != SubscriptionState.Cancelled))
            .ToListAsync(cancellationToken);
        foreach (var subscription in expired)
        {
            subscription.State = SubscriptionState.Expired;
            subscription.UpdatedAt = now;
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
