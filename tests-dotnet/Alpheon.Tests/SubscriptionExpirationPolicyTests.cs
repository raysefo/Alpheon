using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class SubscriptionExpirationPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 5, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(SubscriptionState.Trial, -1, 10, 10, "trial_ended")]
    [InlineData(SubscriptionState.Trial, 0, 10, 10, "trial_ended")]
    [InlineData(SubscriptionState.PastDue, 10, 0, 10, "payment_grace_ended")]
    [InlineData(SubscriptionState.Active, 10, 10, 0, "billing_period_ended")]
    [InlineData(SubscriptionState.CancelAtPeriodEnd, 10, 10, -1, "billing_period_ended")]
    public void ExpiredBoundary_ReturnsStableReason(
        SubscriptionState state,
        int trialDays,
        int graceDays,
        int periodDays,
        string expected)
    {
        var subscription = Subscription(state, trialDays, graceDays, periodDays);

        Assert.Equal(expected, SubscriptionExpirationPolicy.GetReason(subscription, Now));
    }

    [Theory]
    [InlineData(SubscriptionState.Active)]
    [InlineData(SubscriptionState.Trial)]
    [InlineData(SubscriptionState.PastDue)]
    [InlineData(SubscriptionState.CancelAtPeriodEnd)]
    [InlineData(SubscriptionState.Cancelled)]
    [InlineData(SubscriptionState.Expired)]
    public void NonExpiredOrTerminalSubscription_IsNotChanged(SubscriptionState state)
    {
        var subscription = Subscription(state, 1, 1, 1);

        Assert.Null(SubscriptionExpirationPolicy.GetReason(subscription, Now));
    }

    [Fact]
    public void MissingTrialOrGraceBoundary_FailsClosed()
    {
        var trial = Subscription(SubscriptionState.Trial, 1, 1, 10);
        trial.TrialEndsAt = null;
        var pastDue = Subscription(SubscriptionState.PastDue, 1, 1, 10);
        pastDue.GraceEndsAt = null;

        Assert.Equal("trial_ended", SubscriptionExpirationPolicy.GetReason(trial, Now));
        Assert.Equal("payment_grace_ended", SubscriptionExpirationPolicy.GetReason(pastDue, Now));
    }

    [Fact]
    public void PastDueGracePreventsPeriodEndFromExpiringEarly()
    {
        var subscription = Subscription(SubscriptionState.PastDue, 1, 1, -10);

        Assert.Null(SubscriptionExpirationPolicy.GetReason(subscription, Now));
    }

    private static WorkspaceSubscription Subscription(
        SubscriptionState state,
        int trialDays,
        int graceDays,
        int periodDays) => new()
        {
            WorkspaceId = Guid.NewGuid(),
            SubscriptionPlanId = Guid.NewGuid(),
            State = state,
            PeriodStart = Now.AddDays(-30),
            PeriodEnd = Now.AddDays(periodDays),
            TrialEndsAt = Now.AddDays(trialDays),
            GraceEndsAt = Now.AddDays(graceDays)
        };
}
