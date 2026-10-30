using Alpheon.Application;
using Alpheon.Contracts;

namespace Alpheon.Tests;

public sealed class StrategyPriceScenarioTests
{
    [Fact]
    public void Calculate_ProducesSymmetricLevelsAndRiskSizedQuantity()
    {
        var result = StrategyPriceScenarioCalculator.Calculate(Input());

        Assert.Equal(3m, result.StopDistance);
        Assert.Equal(4.8m, result.TrailingDistance);
        Assert.Equal(97m, result.LongStop);
        Assert.Equal(104.5m, result.LongTakeProfit);
        Assert.Equal(103m, result.ShortStop);
        Assert.Equal(95.5m, result.ShortTakeProfit);
        Assert.Equal(3.3m, result.Quantity);
        Assert.Equal(330m, result.Notional);
        Assert.Equal("Risk bütçesi", result.LimitingFactor);
        Assert.True(result.MeetsMinimumOrder);
    }

    [Fact]
    public void Calculate_AppliesAllocationAndExchangeMinimums()
    {
        var input = Input() with { RiskFraction = 0.10m, TargetAllocationFraction = 0.10m, MinimumNotional = 150m };
        var result = StrategyPriceScenarioCalculator.Calculate(input);

        Assert.Equal(1m, result.Quantity);
        Assert.Equal(100m, result.Notional);
        Assert.Equal("Coin tahsis tavanı", result.LimitingFactor);
        Assert.False(result.MeetsMinimumOrder);
        Assert.Contains("minimum emir tutarının altında", result.MinimumOrderReason);
    }

    [Fact]
    public void TryCalculateAtr_UsesTrueRangeFromClosedSeries()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        CandleDto[] candles =
        [
            new("BTCTRY", start, 100m, 101m, 99m, 100m, 1m),
            new("BTCTRY", start.AddHours(1), 100m, 104m, 100m, 103m, 1m),
            new("BTCTRY", start.AddHours(2), 103m, 103m, 98m, 99m, 1m)
        ];

        Assert.Equal(4.5m, StrategyPriceScenarioCalculator.TryCalculateAtr(candles, 2));
        Assert.Null(StrategyPriceScenarioCalculator.TryCalculateAtr(candles.Take(2).ToArray(), 2));
    }

    [Fact]
    public void Calculate_RejectsStopBeyondReferencePrice()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StrategyPriceScenarioCalculator.Calculate(Input() with { Atr = 100m }));
    }

    [Theory]
    [InlineData("15m", 44, true)]
    [InlineData("15m", 46, false)]
    [InlineData("4h", 719, true)]
    [InlineData("4h", 721, false)]
    [InlineData("unknown", 1, false)]
    public void FreshnessPolicy_RejectsStaleOrUnknownCandleWindows(string timeframe, int minutesOld, bool expected)
    {
        var now = new DateTimeOffset(2026, 9, 5, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, MarketCandleFreshnessPolicy.IsFresh(now.AddMinutes(-minutesOld), timeframe, now));
    }

    [Theory]
    [InlineData("15m", new string[0])]
    [InlineData("1h", new[] { "15m" })]
    [InlineData("4h", new[] { "1h", "15m" })]
    [InlineData("1d", new[] { "4h", "1h", "15m" })]
    [InlineData("unknown", new string[0])]
    public void TimeframeGuidance_OffersOnlyFinerCandidatesInNearestFirstOrder(string current, string[] expected)
    {
        Assert.Equal(expected, TimeframeCoverageGuidancePolicy.FinerCandidates(current));
    }

    [Theory]
    [InlineData("15m", "15 dakika")]
    [InlineData("1h", "1 saat")]
    [InlineData("4h", "4 saat")]
    [InlineData("1d", "1 gün")]
    public void TimeframeGuidance_UsesTurkishLabels(string timeframe, string expected)
    {
        Assert.Equal(expected, TimeframeCoverageGuidancePolicy.Label(timeframe));
    }

    private static StrategyPriceScenarioInput Input() => new(
        ReferencePrice: 100m, Atr: 2m, InitialCapital: 1_000m, RiskFraction: 0.01m,
        TargetAllocationFraction: 0.45m, MaximumSymbolFraction: 0.50m,
        StopAtrMultiplier: 1.5m, TakeProfitRMultiple: 1.5m, TrailingAtrMultiplier: 2.4m,
        TickSize: 0.1m, StepSize: 0.1m, MinimumQuantity: 0.1m, MinimumNotional: 10m);
}
