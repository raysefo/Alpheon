using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class BacktestHoldoutTrialSqlTests
{
    [LocalSqlFact]
    public async Task Queue_AtomicallyEnforcesThreeAttemptsAcrossVersions()
    {
        var databaseName = "AlpheonHoldoutBudgetTest_" + Guid.NewGuid().ToString("N");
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
        Exception? primaryFailure = null;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "Holdout budget", Slug = "holdout-budget" };
            db.WorkspaceMemberships.Add(new WorkspaceMembership
            {
                Workspace = workspace, UserId = "owner", Role = WorkspaceRole.Owner
            });
            db.WorkspaceSubscriptions.Add(new WorkspaceSubscription
            {
                WorkspaceId = workspace.Id,
                SubscriptionPlanId = PlanCatalog.Analysis.Id,
                State = SubscriptionState.Active,
                PeriodStart = DateTimeOffset.UtcNow.AddDays(-1),
                PeriodEnd = DateTimeOffset.UtcNow.AddDays(30)
            });
            var definition = new StrategyDefinition
            {
                WorkspaceId = workspace.Id, Name = "Cross-version budget", OwnerUserId = "owner"
            };
            var versions = Enumerable.Range(1, 6).Select(number => new StrategyVersion
            {
                WorkspaceId = workspace.Id,
                StrategyDefinition = definition,
                VersionNumber = number,
                SchemaVersion = 1,
                EngineVersion = "test",
                ConfigHash = number.ToString().PadLeft(64, (char)('a' + number)),
                CreatedByUserId = "owner",
                CanonicalConfigJson = JsonSerializer.Serialize(new
                {
                    provider = "BINANCE",
                    market_type = "spot",
                    quote_asset = "TRY",
                    settlement_asset = "TRY",
                    signal_timeframe = number == 5 ? "15m" : "1h",
                    regime_timeframe = "4h",
                    selected_instruments = number == 4
                        ? Enumerable.Range(1, 19).Select(index => $"COIN{index}/TRY").Append("NEW/TRY").ToArray()
                        : Enumerable.Range(1, 20).Select(index => $"COIN{index}/TRY").ToArray(),
                    benchmark_symbol = number == 6 ? "ETHTRY" : "BTCTRY",
                    risk_per_trade = number / 1000m
                })
            }).ToArray();
            db.StrategyVersions.AddRange(versions);
            await db.SaveChangesAsync(ct);

            var service = new StrategyOperationsService(factory, new EntitlementService(factory), new AuditWriter(factory));
            var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var end = new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
            var comparison = await service.QueueComparisonAsync(
                new(workspace.Id, "owner", [versions[0].Id, versions[1].Id], start, end), ct);
            Assert.Equal(2, comparison.Count);
            await service.QueueBacktestAsync(new(workspace.Id, "owner", versions[2].Id, start, end), ct);
            Assert.Equal(3, await db.BacktestRuns.IgnoreQueryFilters().CountAsync(ct));
            Assert.Equal(2, await db.AuditLogs.IgnoreQueryFilters().CountAsync(ct));

            var fourth = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.QueueBacktestAsync(new(workspace.Id, "owner", versions[3].Id, start, end), ct));
            Assert.Contains("3 görüntüleme hakkı doldu", fourth.Message);
            var comparisonOverflow = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.QueueComparisonAsync(new(workspace.Id, "owner", [versions[4].Id, versions[5].Id], start, end), ct));
            Assert.Contains("3 görüntüleme hakkı doldu", comparisonOverflow.Message);
            Assert.Equal(3, await db.BacktestRuns.IgnoreQueryFilters().CountAsync(ct));
            Assert.Equal(2, await db.AuditLogs.IgnoreQueryFilters().CountAsync(ct));

            var changedTimeframe = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.QueueBacktestAsync(new(workspace.Id, "owner", versions[4].Id, start, end), ct));
            Assert.Contains("3 görüntüleme hakkı doldu", changedTimeframe.Message);
            var changedBenchmark = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.QueueBacktestAsync(new(workspace.Id, "owner", versions[5].Id, start, end), ct));
            Assert.Contains("3 görüntüleme hakkı doldu", changedBenchmark.Message);

            var nearUniverse = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.QueueBacktestAsync(new(workspace.Id, "owner", versions[3].Id, start, end), ct));
            Assert.Contains("3 görüntüleme hakkı doldu", nearUniverse.Message);

            var shifted = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.QueueBacktestAsync(new(workspace.Id, "owner", versions[3].Id, start.AddDays(1), end.AddDays(1)), ct));
            Assert.Contains("3 görüntüleme hakkı doldu", shifted.Message);

            await service.QueueBacktestAsync(
                new(workspace.Id, "owner", versions[4].Id, start.AddDays(21), end.AddDays(21)), ct);
            Assert.Equal(4, await db.BacktestRuns.IgnoreQueryFilters().CountAsync(ct));

            var stored = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
            Assert.Equal(2, stored.Select(run => run.HoldoutCohortHash).Distinct().Count());
            Assert.Equal(2, stored.Select(run => run.HoldoutFamilyHash).Distinct().Count());
            Assert.Equal(2, stored.Select(run => run.HoldoutScopeHash).Distinct().Count());
            Assert.Single(stored.Select(run => run.HoldoutBoundaryKey).Distinct());
            Assert.Single(stored.Select(run => run.HoldoutInstrumentSet).Distinct());
            Assert.Equal(2, stored.Select(run => run.RandomSeed).Distinct().Count());
            Assert.All(stored, run =>
            {
                Assert.Equal(BacktestHoldoutTrialPolicy.Version, run.HoldoutPolicyVersion);
                Assert.Contains($"holdout-v{BacktestHoldoutTrialPolicy.Version}", run.DataSetId);
            });

            // Failed attempts do not reveal a successful holdout result and therefore release capacity.
            var released = stored[0];
            await db.BacktestRuns.IgnoreQueryFilters().Where(run => run.Id == released.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(run => run.State, BacktestState.Failed), ct);
            await service.QueueBacktestAsync(new(workspace.Id, "owner", versions[3].Id, start, end), ct);
            Assert.Equal(5, await db.BacktestRuns.IgnoreQueryFilters().CountAsync(ct));
        }
        catch (Exception ex)
        {
            primaryFailure = ex;
            throw;
        }
        finally
        {
            if (primaryFailure is null)
            {
                Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
                await db.Database.EnsureDeletedAsync();
            }
            else
            {
                // Cleanup is best effort after a setup/operation failure and must not hide the primary cause.
                try { await db.Database.EnsureDeletedAsync(); }
                catch { /* The original exception is the actionable test result. */ }
            }
        }
    }
}
