using System.Linq.Expressions;

namespace Alpheon.Domain;

public static class SubscriptionEntitlementPolicy
{
    public static Expression<Func<WorkspaceSubscription, bool>> ActiveAt(DateTimeOffset now) => subscription =>
        subscription.PeriodStart <= now &&
        (subscription.PeriodEnd > now &&
             (subscription.State == SubscriptionState.Active ||
              subscription.State == SubscriptionState.CancelAtPeriodEnd ||
              subscription.State == SubscriptionState.Trial && subscription.TrialEndsAt != null && subscription.TrialEndsAt > now) ||
         subscription.State == SubscriptionState.PastDue && subscription.GraceEndsAt != null && subscription.GraceEndsAt > now);

    public static bool IsEntitled(WorkspaceSubscription subscription, DateTimeOffset now) =>
        subscription.PeriodStart <= now &&
        (subscription.PeriodEnd > now &&
             (subscription.State is SubscriptionState.Active or SubscriptionState.CancelAtPeriodEnd ||
              subscription.State == SubscriptionState.Trial && subscription.TrialEndsAt is not null && subscription.TrialEndsAt > now) ||
         subscription.State == SubscriptionState.PastDue && subscription.GraceEndsAt is not null && subscription.GraceEndsAt > now);
}
