using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed record MarketPreviewQuotaDecision(bool Acquired, TimeSpan RetryAfter);
public sealed record MarketPreviewFetchLeaseDecision(
    bool Acquired,
    string? LeaseToken,
    TimeSpan RetryAfter,
    IReadOnlyList<CandleDto>? CachedCandles = null);

public interface IMarketPreviewSharedStore
{
    Task<IReadOnlyList<CandleDto>?> ReadCandlesAsync(string cacheKey, DateTimeOffset now, CancellationToken cancellationToken);
    Task<MarketPreviewFetchLeaseDecision> TryAcquireFetchLeaseAsync(
        string cacheKey, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken);
    Task<bool> CompleteFetchLeaseAsync(
        string cacheKey, string leaseToken, IReadOnlyList<CandleDto> candles,
        DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken);
    Task ReleaseFetchLeaseAsync(string cacheKey, string leaseToken, CancellationToken cancellationToken);
    Task<MarketPreviewQuotaDecision> TryAcquireAsync(
        Guid workspaceId, string userId, DateTimeOffset now, int permitLimit, TimeSpan window, CancellationToken cancellationToken);
}

internal sealed class SqlMarketPreviewSharedStore(IDbContextFactory<ApplicationDbContext> dbFactory) : IMarketPreviewSharedStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<CandleDto>?> ReadCandlesAsync(
        string cacheKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var keyHash = Hash(cacheKey);
        var row = await db.MarketPreviewCacheEntries.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CacheKeyHash == keyHash && x.ExpiresAt > now, cancellationToken);
        return ReadValidatedCandles(row);
    }

    public async Task<MarketPreviewFetchLeaseDecision> TryAcquireFetchLeaseAsync(
        string cacheKey, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var keyHash = Hash(cacheKey);
        var leaseToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var leaseTokenHash = Hash(leaseToken);
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var row = await db.MarketPreviewCacheEntries
                .FromSqlInterpolated($"SELECT * FROM [MarketPreviewCacheEntries] WITH (UPDLOCK, HOLDLOCK) WHERE [CacheKeyHash] = {keyHash}")
                .SingleOrDefaultAsync(cancellationToken);
            var cached = row is not null && row.ExpiresAt > now ? ReadValidatedCandles(row) : null;
            if (cached is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return new MarketPreviewFetchLeaseDecision(false, null, TimeSpan.Zero, cached);
            }
            if (row?.FetchLeaseExpiresAt > now && row.FetchLeaseTokenHash is { Length: 64 })
            {
                var retryAfter = row.FetchLeaseExpiresAt.Value - now;
                await transaction.CommitAsync(cancellationToken);
                return new MarketPreviewFetchLeaseDecision(false, null, retryAfter);
            }
            if (row is null)
            {
                db.MarketPreviewCacheEntries.Add(new MarketPreviewCacheEntry
                {
                    CacheKeyHash = keyHash,
                    ExpiresAt = DateTimeOffset.MinValue,
                    FetchLeaseTokenHash = leaseTokenHash,
                    FetchLeaseExpiresAt = now + leaseDuration
                });
            }
            else
            {
                row.FetchLeaseTokenHash = leaseTokenHash;
                row.FetchLeaseExpiresAt = now + leaseDuration;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new MarketPreviewFetchLeaseDecision(true, leaseToken, TimeSpan.Zero);
        });
    }

    public async Task<bool> CompleteFetchLeaseAsync(
        string cacheKey, string leaseToken, IReadOnlyList<CandleDto> candles,
        DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        if (candles.Count == 0) return false;
        var keyHash = Hash(cacheKey);
        var leaseTokenHash = Hash(leaseToken);
        var payloadJson = JsonSerializer.Serialize(candles, JsonOptions);
        var payloadHash = Hash(payloadJson);
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var row = await db.MarketPreviewCacheEntries
                .FromSqlInterpolated($"SELECT * FROM [MarketPreviewCacheEntries] WITH (UPDLOCK, HOLDLOCK) WHERE [CacheKeyHash] = {keyHash}")
                .SingleOrDefaultAsync(cancellationToken);
            if (row is null || row.FetchLeaseExpiresAt <= now || !FixedHashEquals(leaseTokenHash, row.FetchLeaseTokenHash))
            {
                await transaction.CommitAsync(cancellationToken);
                return false;
            }
            row.PayloadJson = payloadJson;
            row.PayloadHash = payloadHash;
            row.ExpiresAt = expiresAt;
            row.FetchLeaseTokenHash = null;
            row.FetchLeaseExpiresAt = null;
            row.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        });
    }

    public async Task ReleaseFetchLeaseAsync(string cacheKey, string leaseToken, CancellationToken cancellationToken)
    {
        var keyHash = Hash(cacheKey);
        var leaseTokenHash = Hash(leaseToken);
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var row = await db.MarketPreviewCacheEntries
                .FromSqlInterpolated($"SELECT * FROM [MarketPreviewCacheEntries] WITH (UPDLOCK, HOLDLOCK) WHERE [CacheKeyHash] = {keyHash}")
                .SingleOrDefaultAsync(cancellationToken);
            if (row is not null && FixedHashEquals(leaseTokenHash, row.FetchLeaseTokenHash))
            {
                row.FetchLeaseTokenHash = null;
                row.FetchLeaseExpiresAt = null;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        });
    }

    public async Task<MarketPreviewQuotaDecision> TryAcquireAsync(
        Guid workspaceId, string userId, DateTimeOffset now, int permitLimit, TimeSpan window, CancellationToken cancellationToken)
    {
        if (workspaceId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            return new(false, window);
        var userKeyHash = Hash($"{workspaceId:N}\n{userId.Trim()}");
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var row = await db.MarketPreviewRequestWindows
                .FromSqlInterpolated($"SELECT * FROM [MarketPreviewRequestWindows] WITH (UPDLOCK, HOLDLOCK) WHERE [WorkspaceId] = {workspaceId} AND [UserKeyHash] = {userKeyHash}")
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(cancellationToken);
            MarketPreviewQuotaDecision decision;
            if (row is null)
            {
                db.MarketPreviewRequestWindows.Add(new MarketPreviewRequestWindow
                {
                    WorkspaceId = workspaceId,
                    UserKeyHash = userKeyHash,
                    WindowStartedAt = now,
                    RequestCount = 1
                });
                decision = new(true, TimeSpan.Zero);
            }
            else if (now - row.WindowStartedAt >= window || now < row.WindowStartedAt)
            {
                row.WindowStartedAt = now;
                row.RequestCount = 1;
                row.UpdatedAt = now;
                decision = new(true, TimeSpan.Zero);
            }
            else if (row.RequestCount >= permitLimit)
            {
                decision = new(false, window - (now - row.WindowStartedAt));
            }
            else
            {
                row.RequestCount++;
                row.UpdatedAt = now;
                decision = new(true, TimeSpan.Zero);
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return decision;
        });
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static IReadOnlyList<CandleDto>? ReadValidatedCandles(MarketPreviewCacheEntry? row)
    {
        if (row?.PayloadJson is null || !FixedHashEquals(Hash(row.PayloadJson), row.PayloadHash)) return null;
        try
        {
            var candles = JsonSerializer.Deserialize<CandleDto[]>(row.PayloadJson, JsonOptions);
            return candles is { Length: > 0 } ? candles : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool FixedHashEquals(string valueHash, string? expectedHash)
    {
        if (valueHash is not { Length: 64 } || expectedHash is not { Length: 64 }) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(valueHash.ToLowerInvariant()), Encoding.ASCII.GetBytes(expectedHash.ToLowerInvariant()));
    }
}
