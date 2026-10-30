using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;

namespace Alpheon.Tests;

public sealed class SubscriptionEntitlementPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 1, 6, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(SubscriptionState.Active)]
    [InlineData(SubscriptionState.CancelAtPeriodEnd)]
    [InlineData(SubscriptionState.Trial)]
    [InlineData(SubscriptionState.PastDue)]
    public void FuturePeriodNeverGrantsAccess_AndStartIsInclusive(SubscriptionState state)
    {
        var subscription = new WorkspaceSubscription
        {
            State = state, PeriodStart = Now.AddTicks(1), PeriodEnd = Now.AddDays(30),
            TrialEndsAt = Now.AddDays(7), GraceEndsAt = Now.AddDays(3)
        };
        Assert.False(SubscriptionEntitlementPolicy.IsEntitled(subscription, Now));
        Assert.False(SubscriptionEntitlementPolicy.ActiveAt(Now).Compile()(subscription));
        subscription.PeriodStart = Now;
        Assert.True(SubscriptionEntitlementPolicy.IsEntitled(subscription, Now));
        Assert.True(SubscriptionEntitlementPolicy.ActiveAt(Now).Compile()(subscription));
        subscription.PeriodEnd = Now;
        var entitledByGrace = state == SubscriptionState.PastDue;
        Assert.Equal(entitledByGrace, SubscriptionEntitlementPolicy.IsEntitled(subscription, Now));
        Assert.Equal(entitledByGrace, SubscriptionEntitlementPolicy.ActiveAt(Now).Compile()(subscription));
    }

    [Theory]
    [InlineData(SubscriptionState.Active, 30, null, null, true)]
    [InlineData(SubscriptionState.CancelAtPeriodEnd, 1, null, null, true)]
    [InlineData(SubscriptionState.Trial, 30, 1, null, true)]
    [InlineData(SubscriptionState.Trial, 30, 0, null, false)]
    [InlineData(SubscriptionState.Trial, 30, null, null, false)]
    [InlineData(SubscriptionState.PastDue, 30, null, 1, true)]
    [InlineData(SubscriptionState.PastDue, 0, null, 1, true)]
    [InlineData(SubscriptionState.PastDue, 30, null, 0, false)]
    [InlineData(SubscriptionState.PastDue, 30, null, null, false)]
    [InlineData(SubscriptionState.Active, 0, null, null, false)]
    [InlineData(SubscriptionState.Cancelled, 30, null, null, false)]
    [InlineData(SubscriptionState.Expired, 30, null, null, false)]
    public void ActiveAt_AndInMemoryPolicyAgreeAtEveryBoundary(
        SubscriptionState state,
        int periodDays,
        int? trialDays,
        int? graceDays,
        bool expected)
    {
        var subscription = new WorkspaceSubscription
        {
            WorkspaceId = Guid.NewGuid(),
            SubscriptionPlanId = Guid.NewGuid(),
            State = state,
            PeriodStart = Now.AddDays(-1),
            PeriodEnd = Now.AddDays(periodDays),
            TrialEndsAt = trialDays is null ? null : Now.AddDays(trialDays.Value),
            GraceEndsAt = graceDays is null ? null : Now.AddDays(graceDays.Value)
        };

        Assert.Equal(expected, SubscriptionEntitlementPolicy.IsEntitled(subscription, Now));
        Assert.Equal(expected, SubscriptionEntitlementPolicy.ActiveAt(Now).Compile()(subscription));
    }

    [Fact]
    public void EffectiveSubscriptionOrder_IsDeterministicAcrossEveryTieBreaker()
    {
        var periodEnd = Now.AddDays(30);
        var createdAt = Now.AddDays(-2);
        var longest = Subscription(Guid.Parse("00000000-0000-0000-0000-000000000001"), periodEnd.AddDays(1), createdAt);
        var newest = Subscription(Guid.Parse("00000000-0000-0000-0000-000000000002"), periodEnd, createdAt.AddDays(1));
        var highestId = Subscription(Guid.Parse("00000000-0000-0000-0000-000000000004"), periodEnd, createdAt);
        var lowestId = Subscription(Guid.Parse("00000000-0000-0000-0000-000000000003"), periodEnd, createdAt);

        var ordered = new[] { lowestId, newest, longest, highestId }
            .AsQueryable()
            .OrderByEffectivePriority()
            .Select(subscription => subscription.Id)
            .ToArray();

        Assert.Equal([longest.Id, newest.Id, highestId.Id, lowestId.Id], ordered);

        static WorkspaceSubscription Subscription(Guid id, DateTimeOffset end, DateTimeOffset created) => new()
        {
            Id = id,
            WorkspaceId = Guid.NewGuid(),
            SubscriptionPlanId = Guid.NewGuid(),
            State = SubscriptionState.Active,
            PeriodStart = Now.AddDays(-3),
            PeriodEnd = end,
            CreatedAt = created
        };
    }
}
