using System.Data.Common;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class LocalSqlFactAttribute : FactAttribute
{
    public LocalSqlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ALPHEON_RUN_LOCAL_SQL_TESTS") != "1")
            Skip = "Opt-in local SQL integration test; set ALPHEON_RUN_LOCAL_SQL_TESTS=1.";
    }
}

public sealed class BacktestRetentionSqlTests
{
    [LocalSqlFact]
    public async Task RetentionMigration_PreservesLegacyRuns_WithThirtyDayMinimumGrace()
    {
        var databaseName = "AlpheonRetentionTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName,
            IntegratedSecurity = true, TrustServerCertificate = true
        };
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(identity => identity.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        await using var provider = services.BuildServiceProvider();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseApplicationServiceProvider(provider).UseSqlServer(connection.ConnectionString).Options;
        await using var db = new ApplicationDbContext(options, new CurrentWorkspace());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20260901035852_AddAuditCorrelationAndResult", timeout.Token);
            var workspace = Guid.NewGuid();
            var definition = new StrategyDefinition { WorkspaceId = workspace, Name = "Migration test", OwnerUserId = "test" };
            var version = new StrategyVersion
            {
                WorkspaceId = workspace, StrategyDefinition = definition, VersionNumber = 1,
                EngineVersion = "test", CanonicalConfigJson = "{}", ConfigHash = new string('a', 64), CreatedByUserId = "test"
            };
            db.StrategyVersions.Add(version);
            await db.SaveChangesAsync(timeout.Token);
            var serverNow = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(timeout.Token);
            var dates = new[] { serverNow.AddDays(-800), serverNow.AddDays(-340), serverNow.AddDays(-2) };
            foreach (var queuedAt in dates)
            {
                var id = Guid.NewGuid();
                const string costJson = "{}";
                const string metricsJson = "{\"preserved\":true}";
                // Use the actual pre-migration schema; the new CLR model has columns
                // which deliberately do not exist until the migration below runs.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO [BacktestRuns]
                        ([Id], [WorkspaceId], [StrategyVersionId], [RequestedByUserId], [ConfigHash],
                         [EngineVersion], [DataSetId], [DataHash], [StartAt], [EndAt], [CostModelSnapshotJson],
                         [RandomSeed], [State], [QueuedAt], [CreatedAt], [MetricsJson], [TradeLedgerHash])
                    VALUES ({id}, {workspace}, {version.Id}, N'test', {new string('a', 64)},
                        N'test', N'test', {new string('b', 64)}, {queuedAt}, {queuedAt}, {costJson},
                        0, 2, {queuedAt}, {queuedAt}, {metricsJson}, {new string('c', 64)})
                    """, timeout.Token);
            }
            var before = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(timeout.Token);
            await migrator.MigrateAsync(cancellationToken: timeout.Token);
            var after = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT SYSDATETIMEOFFSET() AS [Value]").SingleAsync(timeout.Token);
            var runs = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.QueuedAt).ToListAsync(timeout.Token);
            Assert.Equal(3, runs.Count);
            foreach (var run in runs)
            {
                Assert.Null(run.ArtifactsDeletedAt);
                Assert.Equal("{\"preserved\":true}", run.MetricsJson);
                Assert.Equal(new string('c', 64), run.TradeLedgerHash);
                Assert.NotNull(run.ArtifactRetainUntil);
            }
            Assert.InRange(runs[0].ArtifactRetainUntil!.Value, before.AddDays(30), after.AddDays(30));
            Assert.InRange(runs[1].ArtifactRetainUntil!.Value, before.AddDays(30), after.AddDays(30));
            Assert.Equal(dates[2].AddDays(365), runs[2].ArtifactRetainUntil);
            var snapshots = runs.Select(x => x.ArtifactRetainUntil).ToArray();
            await migrator.MigrateAsync(cancellationToken: timeout.Token);
            var repeated = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.QueuedAt)
                .Select(x => x.ArtifactRetainUntil).ToArrayAsync(timeout.Token);
            Assert.Equal(snapshots, repeated);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(timeout.Token));
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonRetentionTest_", databaseName);
            await db.Database.EnsureDeletedAsync();
        }
    }

    [LocalSqlFact]
    public async Task ConcurrentWorkers_CompleteOnce_AndLockedFileRollsBackForRetry()
    {
        var databaseName = "AlpheonRetentionTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName,
            IntegratedSecurity = true, TrustServerCertificate = true
        };
        var root = Directory.CreateTempSubdirectory("alpheon-sql-retention-").FullName;
        var barrier = new ClaimBarrier();
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(identity => identity.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options => options
            .UseSqlServer(connection.ConnectionString, sql => sql.EnableRetryOnFailure())
            .AddInterceptors(barrier));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await db.Database.EnsureCreatedAsync(timeout.Token);
            var workspace = Guid.NewGuid();
            var definition = new StrategyDefinition { WorkspaceId = workspace, Name = "Test", OwnerUserId = "test" };
            var version = new StrategyVersion
            {
                WorkspaceId = workspace, StrategyDefinition = definition, VersionNumber = 1,
                EngineVersion = "test", CanonicalConfigJson = "{}", ConfigHash = new string('a', 64), CreatedByUserId = "test"
            };
            BacktestRun NewRun() => new()
            {
                WorkspaceId = workspace, StrategyVersion = version, RequestedByUserId = "test",
                ConfigHash = new string('a', 64), EngineVersion = "test", DataSetId = "test", DataHash = new string('b', 64),
                CostModelSnapshotJson = "{}", State = BacktestState.Succeeded,
                ArtifactRetainUntil = DateTimeOffset.UtcNow.AddDays(-1), MetricsJson = "{\"preserved\":true}"
            };
            var run = NewRun();
            db.BacktestRuns.Add(run);
            await db.SaveChangesAsync(timeout.Token);
            string CreateArtifact(BacktestRun item)
            {
                var path = BacktestArtifactRetentionPolicy.ResolveJobDirectory(root, workspace, item.Id);
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "result.json"), "{}");
                return path;
            }
            var job = CreateArtifact(run);
            BacktestArtifactRetentionWorker Worker() => new(
                provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new PythonEngineOptions { BacktestArtifactsPath = root }),
                new TestEnvironment(root), NullLogger<BacktestArtifactRetentionWorker>.Instance);
            using var first = Worker();
            using var second = Worker();
            barrier.Enabled = true;
            await Task.WhenAll(first.CleanupBatchAsync(timeout.Token), second.CleanupBatchAsync(timeout.Token));
            barrier.Enabled = false;
            Assert.False(Directory.Exists(job));
            Assert.Equal(1, await db.AuditLogs.IgnoreQueryFilters().CountAsync(timeout.Token));
            await db.Entry(run).ReloadAsync(timeout.Token);
            Assert.NotNull(run.ArtifactsDeletedAt);
            Assert.Equal("{\"preserved\":true}", run.MetricsJson);

            // Windows file sharing denial occurs after the SQL claim; it must roll back.
            var retry = NewRun();
            db.BacktestRuns.Add(retry);
            await db.SaveChangesAsync(timeout.Token);
            var retryJob = CreateArtifact(retry);
            using (var held = new FileStream(Path.Combine(retryJob, "result.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                await first.CleanupBatchAsync(timeout.Token);
            await db.Entry(retry).ReloadAsync(timeout.Token);
            Assert.Null(retry.ArtifactsDeletedAt);
            Assert.Equal(1, await db.AuditLogs.IgnoreQueryFilters().CountAsync(timeout.Token));
            await first.CleanupBatchAsync(timeout.Token);
            await db.Entry(retry).ReloadAsync(timeout.Token);
            Assert.NotNull(retry.ArtifactsDeletedAt);
            Assert.Equal(2, await db.AuditLogs.IgnoreQueryFilters().CountAsync(timeout.Token));
        }
        finally
        {
            // Only the uniquely named database created by this fixture is eligible.
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonRetentionTest_", databaseName);
            await db.Database.EnsureDeletedAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ClaimBarrier : DbCommandInterceptor
    {
        private int arrivals;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Enabled { get; set; }
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && command.CommandText.Contains("UPDATE", StringComparison.Ordinal) && command.CommandText.Contains("ArtifactsDeletedAt", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref arrivals) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Alpheon.Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
