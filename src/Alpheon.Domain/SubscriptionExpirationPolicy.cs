namespace Alpheon.Domain;

public static class SubscriptionExpirationPolicy
{
    public static string? GetReason(WorkspaceSubscription subscription, DateTimeOffset now)
    {
        if (subscription.State is SubscriptionState.Cancelled or SubscriptionState.Expired)
            return null;

        if (subscription.State == SubscriptionState.Trial)
            return subscription.TrialEndsAt is null || subscription.TrialEndsAt <= now ? "trial_ended" : null;

        if (subscription.State == SubscriptionState.PastDue)
            return subscription.GraceEndsAt is null || subscription.GraceEndsAt <= now ? "payment_grace_ended" : null;

        return subscription.PeriodEnd <= now ? "billing_period_ended" : null;
    }
}
