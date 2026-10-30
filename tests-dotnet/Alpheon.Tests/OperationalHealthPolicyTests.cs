using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class OperationalHealthPolicyTests
{
    [Fact]
    public void Overall_IgnoresOptionalUnconfiguredIntegrations()
    {
        var result = OperationalHealthPolicy.Overall([
            OperationalHealthLevel.Healthy,
            OperationalHealthLevel.NotConfigured,
            OperationalHealthLevel.Healthy
        ]);

        Assert.Equal(OperationalHealthLevel.Healthy, result);
    }

    [Theory]
    [InlineData(OperationalHealthLevel.Attention)]
    [InlineData(OperationalHealthLevel.Critical)]
    public void Overall_PropagatesMaterialProblems(OperationalHealthLevel problem)
    {
        var result = OperationalHealthPolicy.Overall([
            OperationalHealthLevel.Healthy,
            problem,
            OperationalHealthLevel.NotConfigured
        ]);

        Assert.Equal(problem, result);
    }

    [Fact]
    public void Freshness_UsesExplicitAttentionAndCriticalBoundaries()
    {
        var now = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);

        Assert.Equal(OperationalHealthLevel.Healthy,
            OperationalHealthPolicy.Freshness(now.AddHours(-7), now, TimeSpan.FromHours(8), TimeSpan.FromHours(24)));
        Assert.Equal(OperationalHealthLevel.Attention,
            OperationalHealthPolicy.Freshness(now.AddHours(-8), now, TimeSpan.FromHours(8), TimeSpan.FromHours(24)));
        Assert.Equal(OperationalHealthLevel.Critical,
            OperationalHealthPolicy.Freshness(now.AddHours(-24), now, TimeSpan.FromHours(8), TimeSpan.FromHours(24)));
        Assert.Equal(OperationalHealthLevel.Critical,
            OperationalHealthPolicy.Freshness(null, now, TimeSpan.FromHours(8), TimeSpan.FromHours(24)));
    }
}
