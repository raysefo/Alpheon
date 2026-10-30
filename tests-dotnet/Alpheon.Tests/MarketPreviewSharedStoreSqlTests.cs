using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class MarketPreviewSharedStoreSqlTests
{
    [LocalSqlFact]
    public async Task SharedQuotaAndFetchLease_AreAtomicAndCacheRejectsTamperedPayload()
    {
        var databaseName = "AlpheonPreviewStoreTest_" + Guid.NewGuid().ToString("N");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = "localhost",
            InitialCatalog = databaseName,
            IntegratedSecurity = true,
            TrustServerCertificate = true
        }.ConnectionString;
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options =>
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var cancellationToken = timeout.Token;
        Exception? primaryFailure = null;
        try
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
            var store = new SqlMarketPreviewSharedStore(factory);
            var workspaceId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;

            var decisions = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ =>
                store.TryAcquireAsync(workspaceId, "same-user", now, 12, TimeSpan.FromMinutes(1), cancellationToken)));

            Assert.Equal(12, decisions.Count(x => x.Acquired));
            Assert.All(decisions.Where(x => !x.Acquired), x =>
                Assert.InRange(x.RetryAfter, TimeSpan.FromSeconds(59), TimeSpan.FromMinutes(1)));

            const string cacheKey = "Spot:BTCTRY:1h:30";
            var leases = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ =>
                store.TryAcquireFetchLeaseAsync(cacheKey, now, TimeSpan.FromSeconds(25), cancellationToken)));
            var owner = Assert.Single(leases, x => x.Acquired);
            Assert.All(leases.Where(x => !x.Acquired), x =>
                Assert.InRange(x.RetryAfter, TimeSpan.FromSeconds(24), TimeSpan.FromSeconds(25)));

            var candle = new CandleDto("BTCTRY", now.AddHours(-1), 100m, 110m, 90m, 105m, 1_000m);
            Assert.False(await store.CompleteFetchLeaseAsync(
                cacheKey, "not-the-owner", [candle], now, now.AddMinutes(1), cancellationToken));
            Assert.True(await store.CompleteFetchLeaseAsync(
                cacheKey, owner.LeaseToken!, [candle], now, now.AddMinutes(1), cancellationToken));
            Assert.Equal(candle, Assert.Single((await store.ReadCandlesAsync(
                cacheKey, now, cancellationToken))!));

            await db.MarketPreviewCacheEntries.ExecuteUpdateAsync(
                update => update.SetProperty(x => x.PayloadJson, "[]"), cancellationToken);
            Assert.Null(await store.ReadCandlesAsync(cacheKey, now, cancellationToken));
        }
        catch (Exception error)
        {
            primaryFailure = error;
            throw;
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonPreviewStoreTest_", databaseName);
            if (primaryFailure is null)
                await db.Database.EnsureDeletedAsync();
            else
            {
                try { await db.Database.EnsureDeletedAsync(); }
                catch { /* Preserve the original setup or operation failure. */ }
            }
        }
    }
}
