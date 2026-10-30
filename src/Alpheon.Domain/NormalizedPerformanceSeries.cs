namespace Alpheon.Domain;

public sealed record NormalizedPerformancePoint(DateTimeOffset Timestamp, decimal PercentChange);

public static class NormalizedPerformanceSeries
{
    public static IReadOnlyList<NormalizedPerformancePoint> Create(
        IEnumerable<(DateTimeOffset Timestamp, decimal Close)> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);
        var ordered = observations
            .Where(item => item.Close > 0)
            .OrderBy(item => item.Timestamp)
            .GroupBy(item => item.Timestamp)
            .Select(group => group.Last())
            .ToArray();
        if (ordered.Length < 2)
            return [];

        var baseline = ordered[0].Close;
        return ordered
            .Select(item => new NormalizedPerformancePoint(
                item.Timestamp,
                decimal.Round((item.Close / baseline - 1m) * 100m, 8, MidpointRounding.ToEven)))
            .ToArray();
    }
}
