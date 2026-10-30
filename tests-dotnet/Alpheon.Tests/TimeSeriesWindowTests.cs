using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class TimeSeriesWindowTests
{
    [Fact]
    public void Resolve_RendersOnlyRequestedTailWindowFromTenThousandPoints()
    {
        var result = TimeSeriesWindow.Resolve(10_000, 180, 0);

        Assert.Equal(9_820, result.Start);
        Assert.Equal(180, result.Count);
        Assert.Equal(0, result.OffsetFromEnd);
    }

    [Fact]
    public void Resolve_PansBackWithoutLeavingSeries()
    {
        Assert.Equal(new TimeSeriesWindowRange(9_640, 180, 180), TimeSeriesWindow.Resolve(10_000, 180, 180));
        Assert.Equal(new TimeSeriesWindowRange(0, 180, 9_820), TimeSeriesWindow.Resolve(10_000, 180, int.MaxValue));
    }

    [Fact]
    public void Resolve_ClampsWindowAndHandlesShortSeries()
    {
        Assert.Equal(new TimeSeriesWindowRange(0, 12, 0), TimeSeriesWindow.Resolve(12, 5, 99));
        Assert.Equal(500, TimeSeriesWindow.Resolve(1_000, 5_000, 0).Count);
    }

    [Theory]
    [InlineData(10_000, 180, 5_000, 4_910, 4_910)]
    [InlineData(10_000, 180, 3, 0, 9_820)]
    [InlineData(10_000, 180, 9_999, 9_820, 0)]
    public void ResolveForFocus_CentersEventAndClampsAtSeriesEdges(
        int total, int size, int focus, int expectedStart, int expectedOffset)
    {
        var result = TimeSeriesWindow.ResolveForFocus(total, size, focus);

        Assert.Equal(expectedStart, result.Start);
        Assert.Equal(expectedOffset, result.OffsetFromEnd);
        Assert.InRange(focus, result.Start, result.Start + result.Count - 1);
    }
}
