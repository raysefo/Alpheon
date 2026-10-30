namespace Alpheon.Infrastructure.Services;

internal readonly record struct WorkerRetryDecision(
    TimeSpan Delay,
    bool IncludeException,
    int ConsecutiveFailures);

internal sealed class WorkerFailureBackoff(
    TimeSpan minimumDelay,
    TimeSpan maximumDelay,
    TimeSpan? detailedLogInterval = null,
    TimeProvider? timeProvider = null)
{
    private readonly TimeSpan _detailedLogInterval = detailedLogInterval ?? TimeSpan.FromMinutes(5);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private DateTimeOffset? _lastDetailedLogAt;
    private int _consecutiveFailures;

    public WorkerRetryDecision Failure()
    {
        _consecutiveFailures = Math.Min(_consecutiveFailures + 1, 30);
        var exponent = Math.Min(_consecutiveFailures - 1, 10);
        var ticks = Math.Min(maximumDelay.Ticks, minimumDelay.Ticks * (1L << exponent));
        var now = _timeProvider.GetUtcNow();
        var includeException = _lastDetailedLogAt is null || now - _lastDetailedLogAt >= _detailedLogInterval;
        if (includeException)
            _lastDetailedLogAt = now;
        return new(TimeSpan.FromTicks(ticks), includeException, _consecutiveFailures);
    }

    public void Success()
    {
        _consecutiveFailures = 0;
        _lastDetailedLogAt = null;
    }
}
