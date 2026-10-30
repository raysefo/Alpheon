using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class TestnetPromotionSqlTests
{
    [LocalSqlFact]
    public async Task PromotionPreservesMarketAndSettlement_AndRejectsInvalidEvidenceWithoutWrites()
    {
        var databaseName = "AlpheonPromotionTest_" + Guid.NewGuid().ToString("N");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName,
            IntegratedSecurity = true, TrustServerCertificate = true
        }.ConnectionString;
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(x => x.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        var failureInjector = new AuditCommitFailure();
        services.AddDbContextFactory<ApplicationDbContext>(options =>
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()).AddInterceptors(failureInjector));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "Synthetic promotion", Slug = "promotion" };
            var plan = new SubscriptionPlan
            {
                Code = "PROMOTION_TEST", Name = "Fixture", Description = "Synthetic only",
                Features = PlanFeature.PaperTrading | PlanFeature.ExchangeTestnet, MaxWorkers = 20
            };
            db.Workspaces.Add(workspace);
            db.SubscriptionPlans.Add(plan);
            db.Users.Add(new ApplicationUser
            {
                Id = "owner", UserName = "owner@example.test", NormalizedUserName = "OWNER@EXAMPLE.TEST",
                Email = "owner@example.test", NormalizedEmail = "OWNER@EXAMPLE.TEST", TwoFactorEnabled = true,
                SecurityStamp = Guid.NewGuid().ToString("N")
            });
            db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "owner", Role = WorkspaceRole.Owner });
            db.WorkspaceSubscriptions.Add(new WorkspaceSubscription
            {
                WorkspaceId = workspace.Id, SubscriptionPlanId = plan.Id, State = SubscriptionState.Active,
                PeriodStart = DateTimeOffset.UtcNow.AddDays(-1), PeriodEnd = DateTimeOffset.UtcNow.AddDays(30)
            });
            await db.SaveChangesAsync(ct);
            var operations = new StrategyOperationsService(factory, new EntitlementService(factory), new AuditWriter(factory));

            // These are synthetic instruments/evidence, not a claim of testnet pair availability or 90-day soak.
            foreach (var (market, settlement) in new[] { (MarketType.Spot, "TRY"), (MarketType.Spot, "BTC"), (MarketType.Perpetual, "USDC") })
            {
                var instrument = new InstrumentCatalog
                {
                    Provider = "BINANCE", Environment = ExchangeEnvironment.Live, MarketType = market,
                    Symbol = "FIX" + settlement, BaseAsset = "FIX", QuoteAsset = settlement, SettlementAsset = settlement,
                    Status = InstrumentStatus.Active, MetadataVersion = 1, ObservedAt = DateTimeOffset.UtcNow
                };
                var snapshot = new InstrumentSnapshot
                {
                    WorkspaceId = workspace.Id, InstrumentIdsJson = JsonSerializer.Serialize(new[] { instrument.Id }),
                    FilterConfigJson = "{}", SnapshotHash = "fixture-" + settlement, AsOf = DateTimeOffset.UtcNow
                };
                var definition = new StrategyDefinition { WorkspaceId = workspace.Id, Name = "Fixture " + settlement, OwnerUserId = "owner" };
                var version = new StrategyVersion
                {
                    WorkspaceId = workspace.Id, StrategyDefinitionId = definition.Id, VersionNumber = 1,
                    EngineVersion = "fixture", ConfigHash = "fixture", CreatedByUserId = "owner", InstrumentSnapshotId = snapshot.Id,
                    CanonicalConfigJson = JsonSerializer.Serialize(new { market_type = market.ToString(), settlement_asset = settlement })
                };
                var backtest = new BacktestRun
                {
                    WorkspaceId = workspace.Id, StrategyVersionId = version.Id, RequestedByUserId = "owner",
                    ConfigHash = version.ConfigHash, EngineVersion = version.EngineVersion, InstrumentSnapshotId = snapshot.Id,
                    DataSetId = "fixture", DataHash = "fixture", CostModelSnapshotJson = "{}",
                    State = BacktestState.Succeeded, GateResultsJson = BacktestGatePolicyTests.AllPassedFixture
                };
                var paper = new Deployment
                {
                    WorkspaceId = workspace.Id, Name = "Synthetic paper", CreatedByUserId = "owner", StrategyVersionId = version.Id,
                    InstrumentSnapshotId = snapshot.Id, BacktestRunId = backtest.Id, Mode = DeploymentMode.Paper,
                    State = DeploymentState.Running, StartedAt = DateTimeOffset.UtcNow.AddDays(-91), ClosedTradeCount = 30,
                    SettlementAsset = settlement
                };
                var exchange = new ExchangeConnection
                {
                    WorkspaceId = workspace.Id, Provider = "BINANCE", AccountLabel = "Synthetic " + settlement,
                    Environment = ExchangeEnvironment.Testnet, VaultSecretReference = "fixture-no-secret",
                    HealthState = ExchangeHealthState.Healthy, GrantedCapabilitiesJson = "[]"
                };
                db.AddRange(instrument, snapshot, definition, version, backtest, paper, exchange);
                await db.SaveChangesAsync(ct);
                var command = new CreateDeploymentCommand(workspace.Id, "owner", "Synthetic promotion", version.Id, backtest.Id,
                    DeploymentMode.Testnet, exchange.Id, paper.Id);
                var deploymentsBefore = await db.Deployments.IgnoreQueryFilters().CountAsync(ct);
                var auditsBefore = await db.AuditLogs.IgnoreQueryFilters().CountAsync(ct);
                async Task AssertNoWritesAsync()
                {
                    Assert.Equal(deploymentsBefore, await db.Deployments.IgnoreQueryFilters().CountAsync(ct));
                    Assert.Equal(auditsBefore, await db.AuditLogs.IgnoreQueryFilters().CountAsync(ct));
                    Assert.Empty(await db.TestnetOrderIntents.IgnoreQueryFilters().ToListAsync(ct));
                }
                foreach (var mismatch in new[] { "config", "engine", "snapshot", "gates" })
                {
                    backtest.GateResultsJson = mismatch == "gates" ? "{\"minimum_150_trades\":true}" : BacktestGatePolicyTests.AllPassedFixture;
                    backtest.ConfigHash = mismatch == "config" ? "different" : version.ConfigHash;
                    backtest.EngineVersion = mismatch == "engine" ? "different" : version.EngineVersion;
                    backtest.InstrumentSnapshotId = mismatch == "snapshot" ? null : snapshot.Id;
                    await db.SaveChangesAsync(ct);
                    foreach (var mode in new[] { DeploymentMode.Paper, DeploymentMode.Testnet })
                    {
                        var evidenceError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                            operations.CreateDeploymentAsync(command with { Mode = mode }, ct));
                        Assert.Contains("Backtest", evidenceError.Message);
                        await AssertNoWritesAsync();
                    }
                }
                backtest.ConfigHash = version.ConfigHash;
                backtest.EngineVersion = version.EngineVersion;
                backtest.InstrumentSnapshotId = snapshot.Id;
                backtest.GateResultsJson = BacktestGatePolicyTests.AllPassedFixture;
                await db.SaveChangesAsync(ct);
                foreach (var capabilities in new[] { "[]", "invalid", "[\"SPOT\",\"PERPETUAL\",\"TESTNET_TRADE\"]",
                    JsonSerializer.Serialize(new[] { market == MarketType.Spot ? "PERPETUAL" : "SPOT", "TESTNET_TRADE" }) })
                {
                    exchange.GrantedCapabilitiesJson = capabilities;
                    await db.SaveChangesAsync(ct);
                    var failure = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() => operations.CreateDeploymentAsync(command, ct));
                    Assert.Equal(ExchangeConnectionFailureCode.MarketUnverified, failure.Code);
                    await AssertNoWritesAsync();
                }
                exchange.GrantedCapabilitiesJson = JsonSerializer.Serialize(new[] { market.ToString().ToUpperInvariant(), "TESTNET_TRADE" });
                paper.ClosedTradeCount = 29;
                await db.SaveChangesAsync(ct);
                await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CreateDeploymentAsync(command, ct));
                await AssertNoWritesAsync();
                paper.ClosedTradeCount = 30;
                paper.StartedAt = DateTimeOffset.UtcNow.AddDays(-89);
                await db.SaveChangesAsync(ct);
                await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CreateDeploymentAsync(command, ct));
                await AssertNoWritesAsync();
                paper.StartedAt = DateTimeOffset.UtcNow.AddDays(-91);
                paper.SettlementAsset = "WRONG";
                await db.SaveChangesAsync(ct);
                await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CreateDeploymentAsync(command, ct));
                await AssertNoWritesAsync();
                paper.SettlementAsset = settlement;
                await db.SaveChangesAsync(ct);
                // Pause precisely after the initial checks, before opening the quota transaction.
                async Task RejectInterleavedChangeAsync(Func<Task> change, Func<Task> restore, DeploymentMode mode = DeploymentMode.Testnet)
                {
                    var interleavedFactory = new BeforeQuotaFactory(factory, change);
                    var guardedOperations = new StrategyOperationsService(interleavedFactory,
                        new EntitlementService(factory), new AuditWriter(factory));
                    try
                    {
                        var failure = await Record.ExceptionAsync(() => guardedOperations.CreateDeploymentAsync(command with { Mode = mode }, ct));
                        Assert.True(interleavedFactory.Changed);
                        Assert.True(failure is InvalidOperationException or UnauthorizedAccessException,
                            $"Expected promotion rejection, received {failure?.GetType().Name ?? "success"}.");
                        await AssertNoWritesAsync();
                    }
                    finally { await restore(); }
                }
                await RejectInterleavedChangeAsync(async () =>
                {
                    exchange.RevokedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                }, async () => { exchange.RevokedAt = null; await db.SaveChangesAsync(ct); });
                await RejectInterleavedChangeAsync(async () =>
                {
                    paper.State = DeploymentState.Stopped;
                    await db.SaveChangesAsync(ct);
                }, async () => { paper.State = DeploymentState.Running; await db.SaveChangesAsync(ct); });
                await RejectInterleavedChangeAsync(async () =>
                {
                    plan.Features = PlanFeature.PaperTrading;
                    await db.SaveChangesAsync(ct);
                }, async () => { plan.Features |= PlanFeature.ExchangeTestnet; await db.SaveChangesAsync(ct); });
                await RejectInterleavedChangeAsync(async () =>
                {
                    plan.Features = PlanFeature.ExchangeTestnet;
                    await db.SaveChangesAsync(ct);
                }, async () => { plan.Features |= PlanFeature.PaperTrading; await db.SaveChangesAsync(ct); }, DeploymentMode.Paper);
                foreach (var mode in new[] { DeploymentMode.Paper, DeploymentMode.Testnet })
                    await RejectInterleavedChangeAsync(async () =>
                    {
                        backtest.GateResultsJson = "{\"synthetic_gate\":false}";
                        await db.SaveChangesAsync(ct);
                    }, async () => { backtest.GateResultsJson = BacktestGatePolicyTests.AllPassedFixture; await db.SaveChangesAsync(ct); }, mode);
                failureInjector.Action = "deployment.created";
                foreach (var mode in new[] { DeploymentMode.Paper, DeploymentMode.Testnet })
                {
                    failureInjector.Armed = true;
                    await Assert.ThrowsAsync<InjectedCommitFailure>(() => operations.CreateDeploymentAsync(command with { Mode = mode }, ct));
                    Assert.False(failureInjector.Armed);
                    await AssertNoWritesAsync();
                }
                failureInjector.Action = "deployment.testnet.started";
                var promoted = await operations.CreateDeploymentAsync(command, ct);
                var persisted = await db.Deployments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == promoted.Id, ct);
                Assert.Equal(DeploymentState.Starting, persisted.State);
                Assert.Equal(DeploymentMode.Testnet, persisted.Mode);
                Assert.Equal(settlement, persisted.SettlementAsset);
                Assert.Equal(version.Id, persisted.StrategyVersionId);
                Assert.Equal(snapshot.Id, persisted.InstrumentSnapshotId);
                Assert.Equal(exchange.Id, persisted.ExchangeConnectionId);
                Assert.Equal(paper.Id, persisted.PriorDeploymentId);
                Assert.Null(persisted.StartedAt);
                Assert.Equal(deploymentsBefore + 1, await db.Deployments.IgnoreQueryFilters().CountAsync(ct));
                Assert.Equal(auditsBefore + 1, await db.AuditLogs.IgnoreQueryFilters().CountAsync(ct));
                Assert.Empty(await db.TestnetOrderIntents.IgnoreQueryFilters().ToListAsync(ct));
                var accountService = new TestnetAccountCheckpointService(factory, new EntitlementService(factory),
                    new FixedAccountGateway(settlement, market));
                var accountCheckpoint = await accountService.CaptureBaselineAsync(workspace.Id, "owner", promoted.Id, ct);
                Assert.Equal(TestnetAccountCheckpointState.Captured, accountCheckpoint.State);
                persisted = await db.Deployments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == promoted.Id, ct);
                Assert.Equal(DeploymentState.Ready, persisted.State);
                var storedCheckpoint = await db.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(x => x.DeploymentId == promoted.Id, ct);
                Assert.True(TestnetAccountSnapshotPolicy.IsStoredValid(storedCheckpoint.BaselineJson, storedCheckpoint.BaselineHash));
                using var worker = new TestnetExecutionWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                    null!, Options.Create(new PythonEngineOptions()), NullLogger<TestnetExecutionWorker>.Instance);
                async Task RejectAtStartupAsync(Func<Task> change, Func<Task> restore)
                {
                    await db.Deployments.IgnoreQueryFilters().Where(x => x.Id == promoted.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, DeploymentState.Ready), ct);
                    try
                    {
                        await change();
                        await worker.StartReadyAsync(ct);
                        var blocked = await db.Deployments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == promoted.Id, ct);
                        Assert.Equal(DeploymentState.Blocked, blocked.State);
                        Assert.Null(blocked.StartedAt);
                        Assert.NotNull(blocked.StopReason);
                        Assert.Empty(await db.TestnetOrderIntents.IgnoreQueryFilters().ToListAsync(ct));
                    }
                    finally { await restore(); }
                }
                var validCapabilities = exchange.GrantedCapabilitiesJson;
                await RejectAtStartupAsync(async () =>
                {
                    backtest.GateResultsJson = "{\"minimum_150_trades\":true}";
                    await db.SaveChangesAsync(ct);
                }, async () => { backtest.GateResultsJson = BacktestGatePolicyTests.AllPassedFixture; await db.SaveChangesAsync(ct); });
                await RejectAtStartupAsync(async () =>
                {
                    exchange.GrantedCapabilitiesJson = "[\"SPOT\",\"PERPETUAL\",\"TESTNET_TRADE\"]";
                    await db.SaveChangesAsync(ct);
                }, async () => { exchange.GrantedCapabilitiesJson = validCapabilities; await db.SaveChangesAsync(ct); });
                await RejectAtStartupAsync(async () =>
                {
                    paper.ClosedTradeCount = 29;
                    await db.SaveChangesAsync(ct);
                }, async () => { paper.ClosedTradeCount = 30; await db.SaveChangesAsync(ct); });
                await RejectAtStartupAsync(async () =>
                {
                    paper.SettlementAsset = "WRONG";
                    await db.SaveChangesAsync(ct);
                }, async () => { paper.SettlementAsset = settlement; await db.SaveChangesAsync(ct); });
                await RejectAtStartupAsync(async () =>
                {
                    plan.Features = PlanFeature.PaperTrading;
                    await db.SaveChangesAsync(ct);
                }, async () => { plan.Features |= PlanFeature.ExchangeTestnet; await db.SaveChangesAsync(ct); });
                await db.Deployments.IgnoreQueryFilters().Where(x => x.Id == promoted.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, DeploymentState.Ready), ct);
                var startsBefore = await db.AuditLogs.IgnoreQueryFilters().CountAsync(x => x.Action == "deployment.testnet.started", ct);
                failureInjector.Armed = true;
                await Assert.ThrowsAsync<InjectedCommitFailure>(() => worker.StartReadyAsync(ct));
                Assert.False(failureInjector.Armed);
                var rolledBack = await db.Deployments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == promoted.Id, ct);
                Assert.Equal(DeploymentState.Ready, rolledBack.State);
                Assert.Null(rolledBack.StartedAt);
                Assert.Equal(startsBefore, await db.AuditLogs.IgnoreQueryFilters().CountAsync(x => x.Action == "deployment.testnet.started", ct));
                using var competingWorker = new TestnetExecutionWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                    null!, Options.Create(new PythonEngineOptions()), NullLogger<TestnetExecutionWorker>.Instance);
                await Task.WhenAll(worker.StartReadyAsync(ct), competingWorker.StartReadyAsync(ct));
                var started = await db.Deployments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == promoted.Id, ct);
                Assert.Equal(DeploymentState.Running, started.State);
                Assert.NotNull(started.StartedAt);
                Assert.Null(started.StopReason);
                Assert.Equal(startsBefore + 1, await db.AuditLogs.IgnoreQueryFilters().CountAsync(x => x.Action == "deployment.testnet.started", ct));
                await worker.StartReadyAsync(ct);
                var repeated = await db.Deployments.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == promoted.Id, ct);
                Assert.Equal(started.StartedAt, repeated.StartedAt);
                Assert.Equal(startsBefore + 1, await db.AuditLogs.IgnoreQueryFilters().CountAsync(x => x.Action == "deployment.testnet.started", ct));
                exchange.RevokedAt = DateTimeOffset.UtcNow;
                exchange.HealthState = ExchangeHealthState.Revoked;
                await db.SaveChangesAsync(ct);
            }
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonPromotionTest_", databaseName);
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class InjectedCommitFailure : Exception;

    private sealed class FixedAccountGateway(string settlementAsset, MarketType marketType) : ITestnetExchangeGateway
    {
        public Task<TestnetAccountSnapshot> GetAccountSnapshotAsync(TestnetAccountRequest request, CancellationToken cancellationToken = default)
        {
            Assert.Equal(marketType, request.MarketType);
            return Task.FromResult(new TestnetAccountSnapshot(
                [new TestnetAssetBalance(settlementAsset, 10_000m, 10_000m)], [], DateTimeOffset.UtcNow));
        }

        public Task<TestnetOrderResult?> FindByClientOrderIdAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TestnetOrderResult> SubmitMarketOrderAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class AuditCommitFailure : SaveChangesInterceptor
    {
        public bool Armed { get; set; }
        public string Action { get; set; } = "deployment.testnet.started";
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<AuditLog>()
                .Any(x => x.Entity.Action == Action))
            {
                Armed = false;
                Assert.NotNull(eventData.Context.Database.CurrentTransaction);
                throw new InjectedCommitFailure();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class BeforeQuotaFactory(IDbContextFactory<ApplicationDbContext> inner, Func<Task> change)
        : IDbContextFactory<ApplicationDbContext>
    {
        private int created;
        public bool Changed { get; private set; }
        public ApplicationDbContext CreateDbContext() => throw new NotSupportedException("Async test path required.");
        public async Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref created) == 2)
            {
                await change();
                Changed = true;
            }
            return await inner.CreateDbContextAsync(cancellationToken);
        }
    }
}
