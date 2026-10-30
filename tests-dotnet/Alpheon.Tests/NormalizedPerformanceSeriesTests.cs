using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class NormalizedPerformanceSeriesTests
{
    [Fact]
    public void Create_NormalizesAgainstFirstValidCloseInTimeOrder()
    {
        var start = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var result = NormalizedPerformanceSeries.Create([
            (start.AddHours(2), 90m),
            (start, 100m),
            (start.AddHours(1), 110m)
        ]);

        Assert.Equal([0m, 10m, -10m], result.Select(x => x.PercentChange));
        Assert.Equal(start, result[0].Timestamp);
    }

    [Fact]
    public void Create_DropsInvalidPricesAndKeepsOnePointPerTimestamp()
    {
        var start = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var result = NormalizedPerformanceSeries.Create([
            (start, 0m),
            (start.AddHours(1), 100m),
            (start.AddHours(1), 120m),
            (start.AddHours(2), 132m)
        ]);

        Assert.Equal(2, result.Count);
        Assert.Equal(120m, 132m / (1m + result[1].PercentChange / 100m));
    }

    [Fact]
    public void Create_RequiresAtLeastTwoValidObservations()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Empty(NormalizedPerformanceSeries.Create([(now, -1m), (now.AddMinutes(1), 0m)]));
        Assert.Empty(NormalizedPerformanceSeries.Create([(now, 10m)]));
    }
}
