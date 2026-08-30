using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class BillingPortalService(IDbContextFactory<ApplicationDbContext> dbFactory) : IBillingPortalService
{
    public async Task<BillingOverview> GetAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters().Include(x => x.Plan).Include(x => x.Price)
            .Where(x => x.WorkspaceId == workspaceId && x.State != SubscriptionState.Cancelled && x.State != SubscriptionState.Expired)
            .OrderByDescending(x => x.PeriodEnd).FirstOrDefaultAsync(cancellationToken);
        var paper = await db.SubscriptionPlans.SingleAsync(x => x.Code == "PAPER", cancellationToken);
        var options = await db.PlanPrices.Include(x => x.SubscriptionPlan).Where(x => x.SubscriptionPlan!.IsActive)
            .OrderBy(x => x.SubscriptionPlan!.DisplayOrder).ThenBy(x => x.Interval)
            .Select(x => new BillingPlanOption(x.Id, x.SubscriptionPlan!.Code, x.SubscriptionPlan.Name, x.SubscriptionPlan.Description, x.Interval, x.Amount, x.Currency, x.TrialDays, x.SubscriptionPlan.MaxTeamMembers, x.SubscriptionPlan.ReportRetentionDays))
            .ToListAsync(cancellationToken);
        var history = await db.PaymentTransactions.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId)
            .Join(db.PlanPrices.Include(x => x.SubscriptionPlan), x => x.PlanPriceId, x => x.Id,
                (transaction, price) => new BillingHistoryItem(transaction.CreatedAt, price.SubscriptionPlan!.Name, transaction.Amount, transaction.Currency, transaction.State, transaction.ErrorMessage))
            .OrderByDescending(x => x.CreatedAt).Take(20).ToListAsync(cancellationToken);
        return new(workspaceId, current?.Plan?.Code ?? paper.Code, current?.Plan?.Name ?? paper.Name, current?.PlanPriceId,
            current?.Price?.Amount ?? 0, current?.State ?? SubscriptionState.Active, current?.PeriodEnd, options, history);
    }
}
