using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class BillingPortalService(IDbContextFactory<ApplicationDbContext> dbFactory) : IBillingPortalService
{
    public async Task<BillingOverview> GetAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role)
            .SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role))
            throw new UnauthorizedAccessException("Abonelik bilgileri için çalışma alanı üyeliği gerekir.");
        var now = DateTimeOffset.UtcNow;
        var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters().Include(x => x.Plan).Include(x => x.Price)
            .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderByEffectivePriority().FirstOrDefaultAsync(cancellationToken);
        var previous = current?.PlanPriceId is not null ? current : await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(item => item.WorkspaceId == workspaceId && item.PlanPriceId != null && item.State != SubscriptionState.Cancelled)
            .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        var pendingPlanName = previous?.PendingPlanPriceId is Guid pendingPlanPriceId
            ? await db.PlanPrices.IgnoreQueryFilters().Where(price => price.Id == pendingPlanPriceId)
                .Select(price => price.SubscriptionPlan!.Name).SingleOrDefaultAsync(cancellationToken)
            : null;
        var paper = await db.SubscriptionPlans.SingleAsync(x => x.Code == "PAPER", cancellationToken);
        var rawOptions = await db.PlanPrices.Include(x => x.SubscriptionPlan).Where(x => x.SubscriptionPlan!.IsActive)
            .OrderBy(x => x.SubscriptionPlan!.DisplayOrder).ThenBy(x => x.Interval)
            .Select(x => new BillingPlanOption(x.Id, x.SubscriptionPlan!.Code, x.SubscriptionPlan.Name, x.SubscriptionPlan.Description,
                x.Interval, x.Amount, x.Currency, x.TrialDays, x.SubscriptionPlan.Features, x.SubscriptionPlan.MaxWorkers,
                x.SubscriptionPlan.MaxTeamMembers, x.SubscriptionPlan.MaxUniverseSize, x.SubscriptionPlan.ReportRetentionDays, 0))
            .ToListAsync(cancellationToken);
        var options = rawOptions.Select(option => option with
        {
            ArtifactRetentionDays = PlanCatalog.All.FirstOrDefault(plan => string.Equals(plan.Code, option.PlanCode, StringComparison.Ordinal))?.ArtifactRetentionDays
                                    ?? PlanCatalog.Paper.ArtifactRetentionDays
        }).ToList();
        IReadOnlyList<BillingHistoryItem> history = [];
        if (WorkspaceRolePermissions.CanManage(role))
        {
            var historyRows = await db.PaymentTransactions.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId)
                .Join(db.PlanPrices, transaction => transaction.PlanPriceId, price => price.Id,
                    (transaction, price) => new { transaction, price })
                .Join(db.SubscriptionPlans, item => item.price.SubscriptionPlanId, plan => plan.Id,
                    (item, plan) => new { item.transaction, PlanName = plan.Name })
                .OrderByDescending(x => x.transaction.CreatedAt).Take(20)
                .Select(x => new
                {
                    x.transaction.CreatedAt,
                    x.PlanName,
                    x.transaction.Amount,
                    x.transaction.Currency,
                    x.transaction.State,
                    x.transaction.ErrorMessage
                })
                .ToListAsync(cancellationToken);
            history = historyRows
                .Select(x => new BillingHistoryItem(x.CreatedAt, x.PlanName, x.Amount, x.Currency, x.State, x.ErrorMessage))
                .ToList();
        }
        return new(workspaceId, current?.Plan?.Code ?? paper.Code, current?.Plan?.Name ?? paper.Name, current?.PlanPriceId,
            current?.Price?.Amount ?? 0, current?.State ?? SubscriptionState.Active, current?.PeriodEnd,
            previous?.PendingPlanPriceId, pendingPlanName,
            current?.RenewalStoppedAt is null && current?.CancellationRequestedAt is null &&
                current?.State is SubscriptionState.CancelAtPeriodEnd or SubscriptionState.PastDue,
            options, history, current?.RenewalStoppedAt is not null,
            previous?.CancellationRequestedAt is not null && previous.RenewalStoppedAt is null);
    }
}
