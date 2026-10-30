using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class BacktestRandomSeedPolicyTests
{
    [Fact]
    public void SameCohortAlwaysProducesSamePositiveSeed()
    {
        var hash = new string('a', 64);

        var first = BacktestRandomSeedPolicy.Calculate(hash);
        var second = BacktestRandomSeedPolicy.Calculate(hash.ToUpperInvariant());

        Assert.Equal(first, second);
        Assert.InRange(first, 1, int.MaxValue);
    }

    [Fact]
    public void DifferentCohortsProduceDifferentSeedsForFixture()
    {
        Assert.NotEqual(
            BacktestRandomSeedPolicy.Calculate(new string('a', 64)),
            BacktestRandomSeedPolicy.Calculate(new string('b', 64)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    public void InvalidCohortFailsClosed(string value) =>
        Assert.Throws<ArgumentException>(() => BacktestRandomSeedPolicy.Calculate(value));
}
