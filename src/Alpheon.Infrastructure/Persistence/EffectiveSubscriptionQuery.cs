using Alpheon.Domain;

namespace Alpheon.Infrastructure.Persistence;

internal static class EffectiveSubscriptionQuery
{
    /// <summary>
    /// Selects the effective subscription deterministically when inconsistent or concurrent
    /// provider events leave more than one entitled record for the same workspace.
    /// </summary>
    internal static IOrderedQueryable<WorkspaceSubscription> OrderByEffectivePriority(
        this IQueryable<WorkspaceSubscription> subscriptions) =>
        subscriptions
            .OrderByDescending(subscription => subscription.PeriodEnd)
            .ThenByDescending(subscription => subscription.CreatedAt)
            .ThenByDescending(subscription => subscription.Id);
}
