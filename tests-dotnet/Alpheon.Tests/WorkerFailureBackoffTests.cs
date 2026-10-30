using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class WorkerFailureBackoffTests
{
    [Fact]
    public void Failure_UsesBoundedExponentialDelayAndSuppressesRepeatedStackTraces()
    {
        var time = new TestTimeProvider(new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero));
        var backoff = new WorkerFailureBackoff(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), time);

        var first = backoff.Failure();
        var second = backoff.Failure();
        var third = backoff.Failure();
        var fourth = backoff.Failure();
        var fifth = backoff.Failure();

        Assert.Equal(TimeSpan.FromSeconds(5), first.Delay);
        Assert.True(first.IncludeException);
        Assert.Equal(TimeSpan.FromSeconds(10), second.Delay);
        Assert.False(second.IncludeException);
        Assert.Equal(TimeSpan.FromSeconds(20), third.Delay);
        Assert.Equal(TimeSpan.FromSeconds(40), fourth.Delay);
        Assert.Equal(TimeSpan.FromMinutes(1), fifth.Delay);
    }

    [Fact]
    public void Success_ResetsFailureCountAndDetailedLoggingWindow()
    {
        var backoff = new WorkerFailureBackoff(TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(1));
        _ = backoff.Failure();
        _ = backoff.Failure();

        backoff.Success();
        var afterRecovery = backoff.Failure();

        Assert.Equal(1, afterRecovery.ConsecutiveFailures);
        Assert.Equal(TimeSpan.FromSeconds(3), afterRecovery.Delay);
        Assert.True(afterRecovery.IncludeException);
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
