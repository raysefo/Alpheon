using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class TestnetOrderPolicyTests
{
    [Theory]
    [InlineData("LONG", "ENTRY", MarketType.Spot, "BUY", false)]
    [InlineData("LONG", "PARTIAL_TP1", MarketType.Spot, "SELL", false)]
    [InlineData("LONG", "CLOSE", MarketType.Spot, "SELL", false)]
    [InlineData("SHORT", "ENTRY", MarketType.Perpetual, "SELL", false)]
    [InlineData("SHORT", "STOP", MarketType.Perpetual, "BUY", true)]
    [InlineData("LONG", "TIME_EXIT", MarketType.Perpetual, "SELL", true)]
    public void Resolve_MapsPaperTradeToTestnetSide(
        string direction,
        string action,
        MarketType market,
        string expectedSide,
        bool expectedReduceOnly)
    {
        var result = TestnetOrderPolicy.Resolve(direction, action, market);

        Assert.Equal(expectedSide, result.Side);
        Assert.Equal(expectedReduceOnly, result.ReduceOnly);
    }

    [Fact]
    public void Resolve_RejectsSpotShortAndAccountingEvents()
    {
        Assert.Throws<InvalidOperationException>(() => TestnetOrderPolicy.Resolve("SHORT", "ENTRY", MarketType.Spot));
        Assert.Throws<ArgumentException>(() => TestnetOrderPolicy.Resolve("LONG", "FUNDING_CORRECTION", MarketType.Perpetual));
    }

    [Fact]
    public void ClientOrderId_IsDeterministicUniqueAndWithinBinanceLimit()
    {
        var deployment = Guid.Parse("de000000-0000-0000-0000-000000000001");
        var first = TestnetOrderPolicy.ClientOrderId(deployment, 42);

        Assert.Equal(first, TestnetOrderPolicy.ClientOrderId(deployment, 42));
        Assert.NotEqual(first, TestnetOrderPolicy.ClientOrderId(deployment, 43));
        Assert.StartsWith("ALP", first);
        Assert.True(first.Length <= 36);
    }

    [Fact]
    public void PaperEvidenceGate_OpensOnlyAtNinetyDays()
    {
        var now = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero);

        Assert.False(TestnetPromotionPolicy.HasMinimumPaperEvidence(null, 30, now));
        Assert.False(TestnetPromotionPolicy.HasMinimumPaperEvidence(now.AddDays(-89).AddMinutes(-59), 30, now));
        Assert.False(TestnetPromotionPolicy.HasMinimumPaperEvidence(now.AddDays(-90), 29, now));
        Assert.True(TestnetPromotionPolicy.HasMinimumPaperEvidence(now.AddDays(-90), 30, now));
    }

    [Fact]
    public void TestnetEvidenceRequiresFourteenCleanDaysAndFreshZeroDifferenceReconciliation()
    {
        var now = new DateTimeOffset(2026, 9, 6, 12, 0, 0, TimeSpan.Zero);

        Assert.True(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(now.AddDays(-14), now.AddMinutes(-9), 1, 0, now));
        Assert.False(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(now.AddDays(-13), now, 1, 0, now));
        Assert.False(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(now.AddDays(-14), now.AddMinutes(-11), 1, 0, now));
        Assert.False(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(now.AddDays(-14), now, 0, 0, now));
        Assert.False(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(now.AddDays(-14), now, 1, 1, now));
    }

    [Fact]
    public void NormalizeQuantity_RoundsDownToSnapshotStepWithoutExceedingPaperSize()
    {
        var result = TestnetOrderPolicy.NormalizeQuantity(1.239m, 0.01m, 0.01m, 100m, 5m);

        Assert.True(result.Executable);
        Assert.Equal(1.23m, result.Quantity);
        Assert.Null(result.ErrorCode);
    }

    [Theory]
    [InlineData(0.009, 0.01, 0.01, 100, 1, "below_exchange_minimum")]
    [InlineData(0.1, 0.01, 0.01, 10, 5, "below_exchange_minimum")]
    [InlineData(1, 0, 0.01, 100, 5, "instrument_snapshot_mismatch")]
    public void NormalizeQuantity_FailsClosedForExchangeFilterViolations(
        decimal quantity, decimal step, decimal minimumQuantity, decimal price, decimal minimumNotional, string error)
    {
        var result = TestnetOrderPolicy.NormalizeQuantity(quantity, step, minimumQuantity, price, minimumNotional);

        Assert.False(result.Executable);
        Assert.Equal(error, result.ErrorCode);
    }
}
