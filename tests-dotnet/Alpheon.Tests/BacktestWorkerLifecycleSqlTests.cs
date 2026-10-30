using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class BacktestWorkerLifecycleSqlTests
{
    [LocalSqlFact]
    public async Task Finalization_IsOwnedIdempotentAndAuditedAtomically()
    {
        var databaseName = "AlpheonWorkerLifecycleTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName,
            IntegratedSecurity = true, TrustServerCertificate = true
        };
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(identity => identity.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options =>
            options.UseSqlServer(connection.ConnectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "Worker lifecycle", Slug = "worker-lifecycle" };
            var definition = new StrategyDefinition
            {
                WorkspaceId = workspace.Id, Name = "Lifecycle strategy", OwnerUserId = "owner"
            };
            var version = new StrategyVersion
            {
                WorkspaceId = workspace.Id,
                StrategyDefinition = definition,
                VersionNumber = 1,
                EngineVersion = "alpheon-core-v1",
                CanonicalConfigJson = "{}",
                ConfigHash = new string('a', 64),
                CreatedByUserId = "owner"
            };
            var successful = NewRunningRun(workspace.Id, version, "worker-a");
            var failed = NewRunningRun(workspace.Id, version, "worker-b");
            var cancelled = NewRunningRun(workspace.Id, version, "worker-c");
            cancelled.State = BacktestState.Cancelled;
            db.AddRange(workspace, definition, version, successful, failed, cancelled);
            await db.SaveChangesAsync(ct);

            var worker = new BacktestJobWorker(
                provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new PythonEngineOptions()),
                new TestEnvironment(),
                NullLogger<BacktestJobWorker>.Instance);
            var contract = new BacktestJobWorker.BacktestResultContract(
                new string('b', 64), new string('c', 64), new string('d', 64),
                new string('e', 64), new string('f', 64), "{\"ok\":true}", "{}");

            await worker.CompleteAsync(successful, contract, "{\"version\":2}", ct);
            await worker.CompleteAsync(successful, contract, "{\"version\":2}", ct);
            await worker.FailAsync(cancelled, "late_failure", ct);
            var wrongOwner = NewRunningRun(workspace.Id, version, "worker-x");
            wrongOwner.Id = failed.Id;
            await worker.FailAsync(wrongOwner, "wrong_worker", ct);
            await worker.FailAsync(failed, "invalid_result_contract", ct);

            db.ChangeTracker.Clear();
            var storedSuccess = await db.BacktestRuns.IgnoreQueryFilters().SingleAsync(run => run.Id == successful.Id, ct);
            var storedFailure = await db.BacktestRuns.IgnoreQueryFilters().SingleAsync(run => run.Id == failed.Id, ct);
            var storedCancelled = await db.BacktestRuns.IgnoreQueryFilters().SingleAsync(run => run.Id == cancelled.Id, ct);
            Assert.Equal(BacktestState.Succeeded, storedSuccess.State);
            Assert.Equal(contract.TradeHash, storedSuccess.TradeLedgerHash);
            Assert.Equal(BacktestState.Failed, storedFailure.State);
            Assert.Equal("invalid_result_contract", storedFailure.FailureCode);
            Assert.Equal(BacktestState.Cancelled, storedCancelled.State);
            Assert.Null(storedCancelled.FailureCode);

            var audits = await db.AuditLogs.IgnoreQueryFilters()
                .Where(log => log.Subject == $"backtest:{successful.Id:N}" || log.Subject == $"backtest:{failed.Id:N}")
                .OrderBy(log => log.CreatedAt).ToListAsync(ct);
            Assert.Equal(2, audits.Count);
            Assert.Contains(audits, log => log.Action == "backtest.succeeded" && log.ResultCode == "SUCCEEDED");
            Assert.Contains(audits, log => log.Action == "backtest.failed" && log.ResultCode == "FAILED");
            Assert.DoesNotContain(await db.AuditLogs.IgnoreQueryFilters().ToListAsync(ct),
                log => log.Subject == $"backtest:{cancelled.Id:N}");
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static BacktestRun NewRunningRun(Guid workspaceId, StrategyVersion version, string workerId) => new()
    {
        WorkspaceId = workspaceId,
        StrategyVersionId = version.Id,
        StrategyVersion = version,
        RequestedByUserId = "owner",
        ConfigHash = version.ConfigHash,
        EngineVersion = version.EngineVersion,
        DataSetId = "test-data",
        DataHash = new string('0', 64),
        StartAt = DateTimeOffset.UtcNow.AddDays(-30),
        EndAt = DateTimeOffset.UtcNow,
        CostModelSnapshotJson = "{}",
        RandomSeed = 42,
        State = BacktestState.Running,
        StartedAt = DateTimeOffset.UtcNow,
        WorkerId = workerId
    };

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Alpheon.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
