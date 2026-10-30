namespace Alpheon.Domain;

public readonly record struct TimeSeriesWindowRange(int Start, int Count, int OffsetFromEnd);

public static class TimeSeriesWindow
{
    public static TimeSeriesWindowRange Resolve(int totalCount, int requestedWindowSize, int requestedOffsetFromEnd)
    {
        if (totalCount < 0) throw new ArgumentOutOfRangeException(nameof(totalCount));
        var windowSize = Math.Clamp(requestedWindowSize, 20, 500);
        var count = Math.Min(totalCount, windowSize);
        var maximumOffset = Math.Max(0, totalCount - count);
        var offset = Math.Clamp(requestedOffsetFromEnd, 0, maximumOffset);
        return new(Math.Max(0, totalCount - count - offset), count, offset);
    }

    public static TimeSeriesWindowRange ResolveForFocus(int totalCount, int requestedWindowSize, int focusIndex)
    {
        if (totalCount < 0) throw new ArgumentOutOfRangeException(nameof(totalCount));
        if (totalCount == 0) return Resolve(0, requestedWindowSize, 0);
        var clampedFocus = Math.Clamp(focusIndex, 0, totalCount - 1);
        var count = Math.Min(totalCount, Math.Clamp(requestedWindowSize, 20, 500));
        var maximumStart = Math.Max(0, totalCount - count);
        var start = Math.Clamp(clampedFocus - count / 2, 0, maximumStart);
        return new(start, count, totalCount - count - start);
    }
}
