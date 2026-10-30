using Alpheon.Contracts;
using Alpheon.Infrastructure.Services;
using Microsoft.Extensions.Caching.Memory;

namespace Alpheon.Tests;

public sealed class MarketPreviewCoordinatorTests
{
    [Fact]
    public void RequestGate_IsWorkspaceUserScopedAndResetsAfterWindow()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 5, 12, 0, 0, TimeSpan.Zero));
        var coordinator = new MarketPreviewCoordinator(cache, clock);
        var workspace = Guid.NewGuid();

        for (var index = 0; index < 12; index++)
            Assert.True(coordinator.TryAcquire(workspace, "user-a", out _));

        Assert.False(coordinator.TryAcquire(workspace, "user-a", out var retryAfter));
        Assert.InRange(retryAfter, TimeSpan.FromSeconds(59), TimeSpan.FromMinutes(1));
        Assert.True(coordinator.TryAcquire(workspace, "user-b", out _));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(coordinator.TryAcquire(workspace, "user-a", out _));
    }

    [Fact]
    public async Task CandleCache_CoalescesConcurrentMissesAndReturnsImmutableSnapshot()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var coordinator = new MarketPreviewCoordinator(cache, TimeProvider.System);
        var calls = 0;
        var candle = new CandleDto("BTCTRY", DateTimeOffset.UtcNow.AddHours(-1), 10m, 12m, 9m, 11m, 100m);

        async Task<IReadOnlyList<CandleDto>> Factory()
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(30);
            return [candle];
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => coordinator.GetOrCreateCandlesAsync("Spot:BTCTRY:1h:30", Factory, CancellationToken.None)));

        Assert.Equal(1, calls);
        Assert.All(results, result => Assert.Equal(candle, Assert.Single(result)));
        Assert.True(coordinator.TryGetCandles("Spot:BTCTRY:1h:30", out var cached));
        Assert.Equal(candle, Assert.Single(cached));
    }

    [Fact]
    public async Task SharedCache_PreventsSecondNodeFromCallingProviderOrSpendingQuota()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        using var firstCache = new MemoryCache(new MemoryCacheOptions());
        using var secondCache = new MemoryCache(new MemoryCacheOptions());
        var firstNode = new MarketPreviewCoordinator(firstCache, clock, store);
        var secondNode = new MarketPreviewCoordinator(secondCache, clock, store);
        var calls = 0;
        var candle = new CandleDto("ETHTRY", clock.GetUtcNow().AddHours(-1), 10m, 12m, 9m, 11m, 100m);

        Task<IReadOnlyList<CandleDto>> Factory()
        {
            calls++;
            return Task.FromResult<IReadOnlyList<CandleDto>>([candle]);
        }

        var first = await firstNode.GetOrCreateSharedCandlesAsync(Guid.NewGuid(), "user", "Spot:ETHTRY:1h:30", Factory, CancellationToken.None);
        var second = await secondNode.GetOrCreateSharedCandlesAsync(Guid.NewGuid(), "other", "Spot:ETHTRY:1h:30", Factory, CancellationToken.None);

        Assert.Equal(candle, Assert.Single(first));
        Assert.Equal(candle, Assert.Single(second));
        Assert.Equal(1, calls);
        Assert.Equal(1, store.Acquisitions);
    }

    [Fact]
    public async Task SharedQuota_IsObservedAcrossCoordinatorInstances()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        using var firstCache = new MemoryCache(new MemoryCacheOptions());
        using var secondCache = new MemoryCache(new MemoryCacheOptions());
        var nodes = new[]
        {
            new MarketPreviewCoordinator(firstCache, clock, store),
            new MarketPreviewCoordinator(secondCache, clock, store)
        };
        var workspace = Guid.NewGuid();

        for (var index = 0; index < 12; index++)
            await nodes[index % 2].GetOrCreateSharedCandlesAsync(workspace, "user", $"key-{index}",
                () => Task.FromResult<IReadOnlyList<CandleDto>>([Candle(index)]), CancellationToken.None);

        var error = await Assert.ThrowsAsync<MarketPreviewQuotaExceededException>(() =>
            nodes[0].GetOrCreateSharedCandlesAsync(workspace, "user", "key-blocked",
                () => Task.FromResult<IReadOnlyList<CandleDto>>([Candle(99)]), CancellationToken.None));

        Assert.InRange(error.RetryAfter, TimeSpan.FromSeconds(59), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task DistributedLease_AllowsOnlyOneProviderCallAndWaiterReturnsSharedResult()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        using var firstCache = new MemoryCache(new MemoryCacheOptions());
        using var secondCache = new MemoryCache(new MemoryCacheOptions());
        var firstNode = new MarketPreviewCoordinator(firstCache, clock, store);
        var secondNode = new MarketPreviewCoordinator(secondCache, clock, store);
        var ownerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOwner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFactoryCalls = 0;
        var candle = Candle(1);

        async Task<IReadOnlyList<CandleDto>> OwnerFactory()
        {
            ownerEntered.SetResult();
            await releaseOwner.Task;
            return [candle];
        }

        var ownerTask = firstNode.GetOrCreateSharedCandlesAsync(
            Guid.NewGuid(), "owner", "same-key", OwnerFactory, CancellationToken.None);
        await ownerEntered.Task;
        var waiterTask = secondNode.GetOrCreateSharedCandlesAsync(
            Guid.NewGuid(), "waiter", "same-key", () =>
            {
                Interlocked.Increment(ref secondFactoryCalls);
                return Task.FromResult<IReadOnlyList<CandleDto>>([Candle(2)]);
            }, CancellationToken.None);

        await Task.Delay(50);
        Assert.Equal(0, Volatile.Read(ref secondFactoryCalls));
        releaseOwner.SetResult();
        var results = await Task.WhenAll(ownerTask, waiterTask);

        Assert.All(results, result => Assert.Equal(candle, Assert.Single(result)));
        Assert.Equal(0, secondFactoryCalls);
        Assert.Equal(1, store.Acquisitions);
    }

    [Fact]
    public async Task DistributedLease_IsReleasedAfterProviderFailure()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        using var firstCache = new MemoryCache(new MemoryCacheOptions());
        using var secondCache = new MemoryCache(new MemoryCacheOptions());
        var key = "recoverable-key";

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new MarketPreviewCoordinator(firstCache, clock, store).GetOrCreateSharedCandlesAsync(
                Guid.NewGuid(), "owner", key,
                () => throw new InvalidOperationException("provider failed"), CancellationToken.None));

        var recovered = await new MarketPreviewCoordinator(secondCache, clock, store).GetOrCreateSharedCandlesAsync(
            Guid.NewGuid(), "next-owner", key,
            () => Task.FromResult<IReadOnlyList<CandleDto>>([Candle(3)]), CancellationToken.None);

        Assert.Equal(Candle(3), Assert.Single(recovered));
        Assert.Equal(2, store.Acquisitions);
    }

    [Fact]
    public async Task DistributedLease_ExpiredOwnerCannotOverwriteSuccessor()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        var first = await store.TryAcquireFetchLeaseAsync("stale-key", clock.GetUtcNow(), TimeSpan.FromSeconds(25), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(26));
        var second = await store.TryAcquireFetchLeaseAsync("stale-key", clock.GetUtcNow(), TimeSpan.FromSeconds(25), CancellationToken.None);

        Assert.True(first.Acquired);
        Assert.True(second.Acquired);
        Assert.False(await store.CompleteFetchLeaseAsync(
            "stale-key", first.LeaseToken!, [Candle(1)], clock.GetUtcNow(), clock.GetUtcNow().AddSeconds(30), CancellationToken.None));
        Assert.True(await store.CompleteFetchLeaseAsync(
            "stale-key", second.LeaseToken!, [Candle(2)], clock.GetUtcNow(), clock.GetUtcNow().AddSeconds(30), CancellationToken.None));
        Assert.Equal(Candle(2), Assert.Single((await store.ReadCandlesAsync(
            "stale-key", clock.GetUtcNow(), CancellationToken.None))!));
    }

    [Fact]
    public async Task DistributedLease_BoundedWaitDoesNotSpendQuotaOrCallProvider()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var key = "busy-key";
        var activeLease = await store.TryAcquireFetchLeaseAsync(
            key, clock.GetUtcNow(), TimeSpan.FromSeconds(25), CancellationToken.None);
        var providerCalls = 0;

        var error = await Assert.ThrowsAsync<MarketPreviewInProgressException>(() =>
            new MarketPreviewCoordinator(cache, clock, store).GetOrCreateSharedCandlesAsync(
                Guid.NewGuid(), "waiter", key, () =>
                {
                    providerCalls++;
                    return Task.FromResult<IReadOnlyList<CandleDto>>([Candle(4)]);
                }, CancellationToken.None));

        Assert.True(activeLease.Acquired);
        Assert.InRange(error.RetryAfter, TimeSpan.FromSeconds(24), TimeSpan.FromSeconds(25));
        Assert.Equal(0, providerCalls);
        Assert.Equal(0, store.Acquisitions);
    }

    [Fact]
    public async Task DistributedLease_EmptyProviderResultDoesNotStrandLease()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var store = new RecordingSharedStore();
        using var firstCache = new MemoryCache(new MemoryCacheOptions());
        using var secondCache = new MemoryCache(new MemoryCacheOptions());
        var key = "empty-key";

        var empty = await new MarketPreviewCoordinator(firstCache, clock, store).GetOrCreateSharedCandlesAsync(
            Guid.NewGuid(), "first", key,
            () => Task.FromResult<IReadOnlyList<CandleDto>>([]), CancellationToken.None);
        var recovered = await new MarketPreviewCoordinator(secondCache, clock, store).GetOrCreateSharedCandlesAsync(
            Guid.NewGuid(), "second", key,
            () => Task.FromResult<IReadOnlyList<CandleDto>>([Candle(5)]), CancellationToken.None);

        Assert.Empty(empty);
        Assert.Equal(Candle(5), Assert.Single(recovered));
        Assert.Equal(2, store.Acquisitions);
    }

    private static CandleDto Candle(int index) =>
        new($"BTC{index}TRY", DateTimeOffset.Parse("2026-09-07T11:00:00Z"), 10m, 12m, 9m, 11m, 100m);

    private sealed class RecordingSharedStore : IMarketPreviewSharedStore
    {
        private readonly object sync = new();
        private readonly Dictionary<string, (IReadOnlyList<CandleDto> Candles, DateTimeOffset ExpiresAt)> candles = [];
        private readonly Dictionary<string, (string Token, DateTimeOffset ExpiresAt)> leases = [];
        private readonly Dictionary<(Guid WorkspaceId, string UserId), (DateTimeOffset StartedAt, int Count)> windows = [];
        public int Acquisitions { get; private set; }

        public Task<IReadOnlyList<CandleDto>?> ReadCandlesAsync(string cacheKey, DateTimeOffset now, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                var value = candles.TryGetValue(cacheKey, out var found) && found.ExpiresAt > now ? found.Candles : null;
                return Task.FromResult(value);
            }
        }

        public Task<MarketPreviewFetchLeaseDecision> TryAcquireFetchLeaseAsync(
            string cacheKey, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                if (candles.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > now)
                    return Task.FromResult(new MarketPreviewFetchLeaseDecision(false, null, TimeSpan.Zero, cached.Candles));
                if (leases.TryGetValue(cacheKey, out var active) && active.ExpiresAt > now)
                    return Task.FromResult(new MarketPreviewFetchLeaseDecision(false, null, active.ExpiresAt - now));
                var token = Guid.NewGuid().ToString("N");
                leases[cacheKey] = (token, now + leaseDuration);
                return Task.FromResult(new MarketPreviewFetchLeaseDecision(true, token, TimeSpan.Zero));
            }
        }

        public Task<bool> CompleteFetchLeaseAsync(
            string cacheKey, string leaseToken, IReadOnlyList<CandleDto> value,
            DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                if (!leases.TryGetValue(cacheKey, out var lease) || lease.Token != leaseToken || lease.ExpiresAt <= now || value.Count == 0)
                    return Task.FromResult(false);
                candles[cacheKey] = (value.ToArray(), expiresAt);
                leases.Remove(cacheKey);
                return Task.FromResult(true);
            }
        }

        public Task ReleaseFetchLeaseAsync(string cacheKey, string leaseToken, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                if (leases.TryGetValue(cacheKey, out var lease) && lease.Token == leaseToken)
                    leases.Remove(cacheKey);
                return Task.CompletedTask;
            }
        }

        public Task<MarketPreviewQuotaDecision> TryAcquireAsync(
            Guid workspaceId, string userId, DateTimeOffset now, int permitLimit, TimeSpan window, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                Acquisitions++;
                var key = (workspaceId, userId);
                if (!windows.TryGetValue(key, out var value) || now - value.StartedAt >= window)
                {
                    windows[key] = (now, 1);
                    return Task.FromResult(new MarketPreviewQuotaDecision(true, TimeSpan.Zero));
                }
                if (value.Count >= permitLimit)
                    return Task.FromResult(new MarketPreviewQuotaDecision(false, window - (now - value.StartedAt)));
                windows[key] = (value.StartedAt, value.Count + 1);
                return Task.FromResult(new MarketPreviewQuotaDecision(true, TimeSpan.Zero));
            }
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan duration) => current += duration;
    }
}
