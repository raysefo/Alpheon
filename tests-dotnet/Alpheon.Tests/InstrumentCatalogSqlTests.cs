using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Alpheon.Tests;

public sealed class InstrumentCatalogSqlTests
{
    [LocalSqlFact]
    public async Task Search_UsesLatestPerSymbolBeforeLimit_AndSnapshotRejectsStaleSelection()
    {
        var databaseName = "AlpheonCatalogTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder { DataSource = "localhost", InitialCatalog = databaseName, IntegratedSecurity = true, TrustServerCertificate = true };
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(identity => identity.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        var gateway = new RecordingGateway();
        services.AddSingleton<ITestnetExchangeGateway>(gateway);
        services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(connection.ConnectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        Exception? primaryFailure = null;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "Catalog test", Slug = "catalog" };
            db.Users.Add(new ApplicationUser { Id = "owner", UserName = "owner", TwoFactorEnabled = true });
            db.WorkspaceMemberships.Add(new WorkspaceMembership { Workspace = workspace, UserId = "owner", Role = WorkspaceRole.Owner });
            var now = DateTimeOffset.UtcNow;
            InstrumentCatalog Item(string asset, long version, InstrumentStatus status = InstrumentStatus.Active) => new()
            {
                Provider = "BINANCE", Environment = ExchangeEnvironment.Live, MarketType = MarketType.Spot,
                Symbol = asset + "TRY", BaseAsset = asset, QuoteAsset = "TRY", SettlementAsset = "TRY",
                MetadataVersion = version, ObservedAt = now.AddSeconds(version), Status = status,
                TickSize = 1, StepSize = 0.0001m, MinimumQuantity = 0.0001m, MinimumNotional = 10
            };
            // Many historical versions used to exhaust Take(2000), hiding AAA.
            db.InstrumentCatalog.AddRange(Enumerable.Range(1, 2001).Select(version => Item("ZZZ", version)));
            var selected = Item("AAA", 0);
            var stale = Item("SUSP", 0);
            db.InstrumentCatalog.AddRange(selected, stale, Item("SUSP", 1, InstrumentStatus.Suspended));
            await db.SaveChangesAsync(ct);
            using var previewCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
            var previewCoordinator = new MarketPreviewCoordinator(previewCache, TimeProvider.System);
            var catalog = new InstrumentCatalogService(factory, null!, new AuditWriter(factory), new AllowedEntitlement(), previewCoordinator, NullLogger<InstrumentCatalogService>.Instance);
            var results = await catalog.SearchAsync(workspace.Id, "owner", MarketType.Spot, "TRY", null, cancellationToken: ct);
            Assert.Equal(new[] { "AAATRY", "ZZZTRY" }, results.Select(x => x.Symbol));
            Assert.Equal(2, results.Count);
            Assert.Empty(await catalog.SearchAsync(workspace.Id, "owner", MarketType.Spot, "TRY", "SUSP", cancellationToken: ct));
            var unavailable = await catalog.SearchAsync(workspace.Id, "owner", MarketType.Spot, "TRY", "SUSP", includeUnavailable: true, cancellationToken: ct);
            Assert.Equal(InstrumentStatus.Suspended, Assert.Single(unavailable).Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.CreateSnapshotAsync(workspace.Id, "owner", new[] { stale.Id },
                "{\"selected_instruments\":[\"SUSPTRY\"],\"benchmark_symbol\":\"SUSPTRY\"}", ct));
            Assert.Empty(await db.InstrumentSnapshots.IgnoreQueryFilters().ToListAsync(ct));
            Assert.Equal(2004, await db.InstrumentCatalog.CountAsync(ct)); // historical versions preserved

            var firstObservation = Assert.Single(InstrumentCatalogService.BuildCatalogChanges([], [Item("CYCLE", 0)], now));
            db.InstrumentCatalog.Add(firstObservation);
            await db.SaveChangesAsync(ct);
            var suspended = Assert.Single(InstrumentCatalogService.BuildCatalogChanges([selected, firstObservation], [selected], now.AddMinutes(1)));
            Assert.Equal(InstrumentStatus.Suspended, suspended.Status);
            db.InstrumentCatalog.Add(suspended);
            await db.SaveChangesAsync(ct);
            var relisted = Assert.Single(InstrumentCatalogService.BuildCatalogChanges([selected, firstObservation, suspended], [selected, Item("CYCLE", 0)], now.AddMinutes(2)));
            Assert.Equal(InstrumentStatus.Active, relisted.Status);
            Assert.NotEqual(firstObservation.MetadataVersion, relisted.MetadataVersion);
            Assert.NotEqual(firstObservation.Id, relisted.Id);
            db.InstrumentCatalog.Add(relisted);
            await db.SaveChangesAsync(ct); // validates actual unique metadata index
            Assert.Empty(InstrumentCatalogService.BuildCatalogChanges([selected, firstObservation, suspended, relisted], [selected, Item("CYCLE", 0)], now.AddMinutes(3)));
            Assert.Equal(InstrumentStatus.Active, firstObservation.Status);
            var activeCycle = await catalog.SearchAsync(workspace.Id, "owner", MarketType.Spot, "TRY", "CYCLE", cancellationToken: ct);
            Assert.Equal(relisted.Id, Assert.Single(activeCycle).Id);

            var snapshot = await catalog.CreateSnapshotAsync(workspace.Id, "owner", [selected.Id],
                "{\"selected_instruments\":[\"AAA/TRY\"],\"benchmark_symbol\":\"AAATRY\"}", ct);
            var strategies = new StrategyCatalogService(factory, new AllowedEntitlement());
            Assert.Null(await InstrumentSnapshotReadiness.FailureAsync(db, workspace.Id, snapshot.Id, ct));
            Assert.NotNull(await InstrumentSnapshotReadiness.FailureAsync(db, Guid.NewGuid(), snapshot.Id, ct));
            Assert.NotNull(await InstrumentSnapshotReadiness.FailureAsync(db, workspace.Id, null, ct));
            var config = new JsonObject
            {
                ["market_type"] = "spot", ["quote_asset"] = "TRY", ["settlement_asset"] = "TRY",
                ["signal_timeframe"] = "1h", ["regime_timeframe"] = "4h",
                ["initial_capital"] = 0.1m, ["min_quote_volume"] = 0.05m,
                ["risk_per_trade"] = 0.01m, ["max_positions"] = 2,
                ["allowed_directions"] = new JsonArray("LONG"),
                ["selected_instruments"] = new JsonArray("AAA/TRY"), ["benchmark_symbol"] = "AAATRY"
            };
            CreateStrategyCommand CreateCommand() => new(workspace.Id, "owner", "Quote review test", null,
                StrategyEditorMode.Simple, config.ToJsonString(), 1, "test", snapshot.Id, null);
            await Assert.ThrowsAsync<ArgumentException>(() => strategies.CreateAsync(CreateCommand(), ct));
            Assert.Empty(await db.StrategyDefinitions.IgnoreQueryFilters().ToListAsync(ct));
            config["quote_amounts_review_hash"] = QuoteAmountReview.Calculate("TRY", "1h", 0.1m, 0.05m);
            var created = await strategies.CreateAsync(CreateCommand(), ct);
            Assert.NotNull(created.LatestVersion);
            using (var saved = JsonDocument.Parse(created.LatestVersion.CanonicalConfigJson))
            {
                Assert.Equal(0.1m, saved.RootElement.GetProperty("initial_capital").GetDecimal());
                Assert.Equal(0.05m, saved.RootElement.GetProperty("min_quote_volume").GetDecimal());
                QuoteAmountReview.Validate(saved.RootElement);
            }
            config["initial_capital"] = 0.2m;
            CreateStrategyVersionCommand VersionCommand() => new(workspace.Id, "owner", created.Id,
                StrategyEditorMode.Simple, config.ToJsonString(), 1, "test", snapshot.Id, null);
            await Assert.ThrowsAsync<ArgumentException>(() => strategies.CreateVersionAsync(VersionCommand(), ct));
            Assert.Equal(1, await db.StrategyVersions.IgnoreQueryFilters().CountAsync(ct));
            config["quote_amounts_review_hash"] = QuoteAmountReview.Calculate("TRY", "1h", 0.2m, 0.05m);
            var revised = await strategies.CreateVersionAsync(VersionCommand(), ct);
            Assert.Equal(2, revised.VersionNumber);
            var original = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == created.LatestVersion.Id, ct);
            Assert.Equal(created.LatestVersion.CanonicalConfigJson, original.CanonicalConfigJson);

            // An already-created snapshot must not bypass a later suspension when saving a new version.
            db.InstrumentCatalog.Add(Item("AAA", 1, InstrumentStatus.Suspended));
            await db.SaveChangesAsync(ct);
            Assert.NotNull(await InstrumentSnapshotReadiness.FailureAsync(db, workspace.Id, snapshot.Id, ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => strategies.CreateVersionAsync(VersionCommand(), ct));
            Assert.Equal(2, await db.StrategyVersions.IgnoreQueryFilters().CountAsync(ct));
            Assert.Equal(snapshot.Id, original.InstrumentSnapshotId);
            // Synthetic successful evidence isolates the catalog gate; no backtest or exchange is executed.
            var backtest = new BacktestRun
            {
                WorkspaceId = workspace.Id, StrategyVersionId = original.Id, RequestedByUserId = "owner",
                ConfigHash = original.ConfigHash, EngineVersion = original.EngineVersion,
                DataSetId = "fixture", DataHash = "fixture", CostModelSnapshotJson = "{}",
                InstrumentSnapshotId = snapshot.Id, State = BacktestState.Succeeded, GateResultsJson = BacktestGatePolicyTests.AllPassedFixture
            };
            db.BacktestRuns.Add(backtest);
            await db.SaveChangesAsync(ct);
            var operations = new StrategyOperationsService(factory, new AllowedEntitlement(), new AuditWriter(factory));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CreateDeploymentAsync(
                new CreateDeploymentCommand(workspace.Id, "owner", "Stale catalog", original.Id, backtest.Id, DeploymentMode.Paper), ct));
            Assert.Contains("Kataloğu yenileyin", failure.Message);
            Assert.Empty(await db.Deployments.IgnoreQueryFilters().ToListAsync(ct));
            var queued = new Deployment
            {
                WorkspaceId = workspace.Id, Name = "Queued before suspension", CreatedByUserId = "owner",
                StrategyVersionId = original.Id, InstrumentSnapshotId = snapshot.Id,
                BacktestRunId = backtest.Id, SettlementAsset = "TRY", Mode = DeploymentMode.Testnet,
                State = DeploymentState.Ready
            };
            db.Deployments.Add(queued);
            await db.SaveChangesAsync(ct);
            using var worker = new TestnetExecutionWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                null!, Options.Create(new PythonEngineOptions()), NullLogger<TestnetExecutionWorker>.Instance);
            await worker.StartReadyAsync(ct); // Does not run the background loop or access an exchange.
            await db.Entry(queued).ReloadAsync(ct);
            Assert.Equal(DeploymentState.Blocked, queued.State);
            Assert.Contains("Kataloğu yenileyin", queued.StopReason);
            Assert.Null(queued.StartedAt);
            Assert.True(await db.AuditLogs.IgnoreQueryFilters().AnyAsync(x => x.WorkspaceId == workspace.Id && x.Action == "deployment.testnet.blocked", ct));
            var connectionRow = new ExchangeConnection
            {
                WorkspaceId = workspace.Id, Provider = "BINANCE", AccountLabel = "Fake gateway only",
                Environment = ExchangeEnvironment.Testnet, VaultSecretReference = "fixture", GrantedCapabilitiesJson = "[\"SPOT\"]",
                HealthState = ExchangeHealthState.Healthy
            };
            db.ExchangeConnections.Add(connectionRow);
            queued.ExchangeConnectionId = connectionRow.Id;
            queued.State = DeploymentState.Running;
            TestnetOrderIntent Intent(long id, string action, string position) => new()
            {
                WorkspaceId = workspace.Id, DeploymentId = queued.Id, SourceDeploymentId = queued.Id,
                SourceTradeId = id, IdempotencyKey = $"fixture:{id}", ClientOrderId = $"fixture{id}",
                PositionId = position, Symbol = "AAATRY", Side = action == "ENTRY" ? "BUY" : "SELL",
                Action = action, SourceQuantity = 1, RequestedQuantity = 1, ReferencePrice = 10,
                State = TestnetOrderState.Pending
            };
            TestnetAccountCheckpoint AccountCheckpoint(Deployment deployment)
            {
                var observed = DateTimeOffset.UtcNow;
                var evidence = TestnetAccountSnapshotPolicy.Canonicalize(
                    new TestnetAccountSnapshot([new("TRY", 1000m, 1000m)], [], observed));
                var funding = TestnetAccountSnapshotPolicy.CanonicalizeFunding([]);
                return new TestnetAccountCheckpoint
                {
                    WorkspaceId = workspace.Id,
                    DeploymentId = deployment.Id,
                    ExchangeConnectionId = connectionRow.Id,
                    MarketType = MarketType.Spot,
                    State = TestnetAccountCheckpointState.Matched,
                    BaselineJson = evidence.Json,
                    BaselineHash = evidence.Hash,
                    LatestJson = evidence.Json,
                    LatestHash = evidence.Hash,
                    FundingEvidenceJson = funding.Json,
                    FundingEvidenceHash = funding.Hash,
                    FundingCursorAt = observed,
                    DifferenceCount = 0,
                    CapturedAt = observed,
                    LastCheckedAt = observed,
                    CleanEvidenceStartedAt = observed,
                    CapturedByUserId = "owner"
                };
            }
            db.TestnetAccountCheckpoints.Add(AccountCheckpoint(queued));
            var blockedEntry = Intent(1, "ENTRY", "never-opened");
            var blockedExit = Intent(2, "CLOSE", "never-opened");
            var existingExit = Intent(3, "CLOSE", "already-open");
            var acknowledgedEntry = Intent(4, "ENTRY", "exchange-accepted");
            var uncertainEntry = Intent(5, "ENTRY", "uncertain");
            uncertainEntry.AttemptCount = 1;
            var priorFill = Intent(6, "ENTRY", "already-open");
            priorFill.State = TestnetOrderState.Filled;
            priorFill.ExchangeOrderId = "prior-fill";
            priorFill.ExecutedQuantity = 1;
            ApplyEvidence(priorFill, Result("prior-fill", priorFill.ClientOrderId, "FILLED", 1, 10));
            db.TestnetOrderIntents.AddRange(blockedEntry, blockedExit, existingExit, acknowledgedEntry, uncertainEntry, priorFill);
            gateway.ExistingClientId = acknowledgedEntry.ClientOrderId;
            await db.SaveChangesAsync(ct);
            for (var i = 0; i < 5; i++) await worker.ProcessOneAsync(ct);
            foreach (var item in new[] { blockedEntry, blockedExit, existingExit, acknowledgedEntry, uncertainEntry })
                await db.Entry(item).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Cancelled, blockedEntry.State);
            Assert.Equal("catalog_changed_entry_blocked", blockedEntry.LastErrorCode);
            Assert.Equal(TestnetOrderState.Cancelled, blockedExit.State);
            Assert.Equal(TestnetOrderState.Filled, existingExit.State);
            Assert.Equal(TestnetOrderState.Filled, acknowledgedEntry.State);
            Assert.Equal(TestnetOrderState.RetryScheduled, uncertainEntry.State);
            Assert.Equal("catalog_changed_lookup_required", uncertainEntry.LastErrorCode);
            Assert.Equal(existingExit.ClientOrderId, Assert.Single(gateway.Submitted));
            Assert.Equal(5, gateway.Lookups);
            await db.Entry(queued).ReloadAsync(ct);
            Assert.Equal(DeploymentState.Running, queued.State);
            var expired = Intent(7, "CLOSE", "partially-closed");
            db.TestnetOrderIntents.Add(expired);
            uncertainEntry.NextAttemptAt = DateTimeOffset.UtcNow.AddHours(1);
            await db.SaveChangesAsync(ct);
            gateway.ExistingClientId = expired.ClientOrderId;
            gateway.ExistingStatus = "EXPIRED";
            gateway.ExistingQuantity = 0.5m;
            await worker.ProcessOneAsync(ct);
            await db.Entry(expired).ReloadAsync(ct);
            await db.Entry(queued).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.ReconciliationRequired, expired.State);
            Assert.Equal(0.5m, expired.ExecutedQuantity);
            Assert.Null(expired.FilledAt);
            Assert.Equal("exchange_order_terminal_unfilled", expired.LastErrorCode);
            Assert.Equal(DeploymentState.Paused, queued.State);
            Assert.Single(gateway.Submitted); // Terminal exchange order was queried, never resubmitted.
            var submittedAt = expired.SubmittedAt;
            foreach (var badResult in new[]
            {
                Result("wrong-order", expired.ClientOrderId, "FILLED", 1, 99),
                Result("fixture-order", "wrong-client", "FILLED", 1, 99),
                Result("fixture-order", expired.ClientOrderId, "PARTIALLY_FILLED", 0.25m, 99)
            })
            {
                await worker.CompleteAsync(expired.Id, badResult, ct);
                await db.Entry(expired).ReloadAsync(ct);
                Assert.Equal("fixture-order", expired.ExchangeOrderId);
                Assert.Equal(0.5m, expired.ExecutedQuantity);
                Assert.Equal(10m, expired.AveragePrice);
                Assert.Equal(submittedAt, expired.SubmittedAt);
                Assert.Equal("exchange_result_mismatch", expired.LastErrorCode);
                Assert.Equal(TestnetOrderState.ReconciliationRequired, expired.State);
            }
            await Task.WhenAll(new[] { 0.6m, 0.9m, 0.7m, 0.8m }.Select(quantity => worker.CompleteAsync(expired.Id,
                Result("fixture-order", expired.ClientOrderId, "PARTIALLY_FILLED", quantity, 10), ct)));
            await db.Entry(expired).ReloadAsync(ct);
            Assert.Equal(0.9m, expired.ExecutedQuantity);
            Assert.Equal("fixture-order", expired.ExchangeOrderId);
            Assert.Equal(submittedAt, expired.SubmittedAt);
            await worker.RetryAsync(existingExit.Id, existingExit.AttemptCount, "late_failure", ct);
            await db.Entry(existingExit).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Filled, existingExit.State);
            Assert.Null(existingExit.NextAttemptAt);
            uncertainEntry.State = TestnetOrderState.Submitting;
            uncertainEntry.AttemptCount = 3;
            uncertainEntry.NextAttemptAt = null;
            await db.SaveChangesAsync(ct);
            await worker.RetryAsync(uncertainEntry.Id, 2, "old_worker_failure", ct);
            await db.Entry(uncertainEntry).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Submitting, uncertainEntry.State);
            Assert.Null(uncertainEntry.NextAttemptAt);
            await worker.RetryAsync(uncertainEntry.Id, 3, "current_failure", ct);
            await db.Entry(uncertainEntry).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.RetryScheduled, uncertainEntry.State);
            Assert.Equal("current_failure", uncertainEntry.LastErrorCode);
            var racing = Intent(9, "CLOSE", "retry-race");
            racing.State = TestnetOrderState.Submitting;
            racing.AttemptCount = 1;
            db.TestnetOrderIntents.Add(racing);
            await db.SaveChangesAsync(ct);
            await Task.WhenAll(
                worker.CompleteAsync(racing.Id, Result("race-order", racing.ClientOrderId, "FILLED", 1, 10), ct),
                worker.RetryAsync(racing.Id, 1, "racing_failure", ct));
            await db.Entry(racing).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Filled, racing.State);
            Assert.Equal(1m, racing.ExecutedQuantity);
            Assert.NotNull(racing.FillEvidenceJson);
            Assert.Equal(64, racing.FillEvidenceHash!.Length);
            Assert.Contains("USDT", racing.CommissionSummaryJson);
            Assert.Null(racing.NextAttemptAt);
            var terminalAuditCount = await db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(x => x.Subject == $"testnet-intent:{racing.Id:N}" && x.Action == "testnet.order.filled", ct);
            Assert.Equal(1, terminalAuditCount);
            await worker.CompleteAsync(racing.Id,
                Result("race-order", racing.ClientOrderId, "PARTIALLY_FILLED", 0.5m, 10), ct);
            await db.Entry(racing).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Filled, racing.State);
            Assert.Equal(1m, racing.ExecutedQuantity);
            Assert.Equal(terminalAuditCount, await db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(x => x.Subject == $"testnet-intent:{racing.Id:N}" && x.Action == "testnet.order.filled", ct));
            var rejectedTerminal = Intent(14, "ENTRY", "rejected-terminal");
            rejectedTerminal.State = TestnetOrderState.Rejected;
            db.TestnetOrderIntents.Add(rejectedTerminal);
            await db.SaveChangesAsync(ct);
            await worker.CompleteAsync(rejectedTerminal.Id,
                Result("late-order", rejectedTerminal.ClientOrderId, "FILLED", 1, 10), ct);
            await db.Entry(rejectedTerminal).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Rejected, rejectedTerminal.State);
            Assert.Equal(0m, rejectedTerminal.ExecutedQuantity);
            Assert.False(await db.AuditLogs.IgnoreQueryFilters()
                .AnyAsync(x => x.Subject == $"testnet-intent:{rejectedTerminal.Id:N}", ct));
            await db.Entry(queued).ReloadAsync(ct);
            queued.State = DeploymentState.Running;
            queued.StopReason = null;
            await db.SaveChangesAsync(ct);
            await worker.RejectAndPauseAsync(racing.Id, 1, "late_rejection", ct);
            await db.Entry(racing).ReloadAsync(ct);
            await db.Entry(queued).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Filled, racing.State);
            Assert.Equal(DeploymentState.Running, queued.State);
            var rejection = Intent(10, "ENTRY", "rejection-test");
            rejection.State = TestnetOrderState.Submitting;
            rejection.AttemptCount = 2;
            rejection.ExchangeOrderId = "previously-accepted";
            rejection.ExecutedQuantity = 0.4m;
            db.TestnetOrderIntents.Add(rejection);
            await db.SaveChangesAsync(ct);
            await worker.RejectAndPauseAsync(rejection.Id, 1, "old_attempt", ct);
            await db.Entry(rejection).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Submitting, rejection.State);
            await worker.RejectAndPauseAsync(rejection.Id, 2, "current_failure", ct);
            await db.Entry(rejection).ReloadAsync(ct);
            await db.Entry(queued).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.ReconciliationRequired, rejection.State);
            Assert.Equal("previously-accepted", rejection.ExchangeOrderId);
            Assert.Equal(0.4m, rejection.ExecutedQuantity);
            Assert.Equal(DeploymentState.Paused, queued.State);
            var rejectionAudit = await db.AuditLogs.IgnoreQueryFilters()
                .SingleAsync(x => x.Subject == $"testnet-intent:{rejection.Id:N}" && x.Action == "testnet.order.reconciliation_required", ct);
            Assert.Equal("ATTENTION", rejectionAudit.ResultCode);
            Assert.True(await worker.BlockNewSubmissionAsync(racing.Id, 1, ct));
            await db.Entry(racing).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Filled, racing.State);
            Assert.Equal(1m, racing.ExecutedQuantity);
            var stoppedSubmission = Intent(11, "ENTRY", "stopped-submission");
            stoppedSubmission.State = TestnetOrderState.Submitting;
            stoppedSubmission.AttemptCount = 2;
            db.TestnetOrderIntents.Add(stoppedSubmission);
            await db.SaveChangesAsync(ct);
            Assert.True(await worker.BlockNewSubmissionAsync(stoppedSubmission.Id, 1, ct));
            Assert.True(await worker.BlockNewSubmissionAsync(stoppedSubmission.Id, 2, ct));
            await db.Entry(stoppedSubmission).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Submitting, stoppedSubmission.State);
            Assert.Equal(2, stoppedSubmission.AttemptCount);
            Assert.Null(stoppedSubmission.LastErrorCode);
            var timeoutDeployment = new Deployment
            {
                WorkspaceId = workspace.Id, Name = "Timeout fixture", CreatedByUserId = "owner",
                StrategyVersionId = original.Id, InstrumentSnapshotId = snapshot.Id, SettlementAsset = "TRY",
                Mode = DeploymentMode.Testnet, State = DeploymentState.Running, ExchangeConnectionId = connectionRow.Id
            };
            db.Deployments.Add(timeoutDeployment);
            db.TestnetAccountCheckpoints.Add(AccountCheckpoint(timeoutDeployment));
            var lookupTimeout = Intent(12, "CLOSE", "lookup-timeout");
            lookupTimeout.DeploymentId = timeoutDeployment.Id;
            db.TestnetOrderIntents.Add(lookupTimeout);
            await db.SaveChangesAsync(ct);
            gateway.OnLookup = () => throw new TaskCanceledException("Simulated HTTP timeout");
            var submissionsBeforeTimeout = gateway.Submitted.Count;
            await worker.ProcessOneAsync(ct);
            await db.Entry(lookupTimeout).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.RetryScheduled, lookupTimeout.State);
            Assert.Equal("exchange_timeout", lookupTimeout.LastErrorCode);
            Assert.Equal(submissionsBeforeTimeout, gateway.Submitted.Count);
            lookupTimeout.NextAttemptAt = DateTimeOffset.UtcNow.AddHours(1);
            var hostCancelled = Intent(13, "CLOSE", "host-cancel");
            hostCancelled.DeploymentId = timeoutDeployment.Id;
            db.TestnetOrderIntents.Add(hostCancelled);
            await db.SaveChangesAsync(ct);
            using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(ct);
            gateway.OnLookup = () => { shutdown.Cancel(); throw new OperationCanceledException(shutdown.Token); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.ProcessOneAsync(shutdown.Token));
            await db.Entry(hostCancelled).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Submitting, hostCancelled.State);
            Assert.Null(hostCancelled.LastErrorCode);
            gateway.OnLookup = null;
            gateway.TimeoutOnSubmit = true;
            var submitTimeout = Intent(14, "CLOSE", "submit-timeout");
            submitTimeout.DeploymentId = timeoutDeployment.Id;
            db.TestnetOrderIntents.Add(submitTimeout);
            await db.SaveChangesAsync(ct);
            await worker.ProcessOneAsync(ct);
            await db.Entry(submitTimeout).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.RetryScheduled, submitTimeout.State);
            Assert.Equal("exchange_timeout", submitTimeout.LastErrorCode);
            Assert.Null(submitTimeout.ExecutedQuantity);
            Assert.Equal(submissionsBeforeTimeout + 1, gateway.Submitted.Count);
            Assert.NotNull(submitTimeout.SubmittedAt);
            submitTimeout.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync(ct);
            await worker.ProcessOneAsync(ct);
            await db.Entry(submitTimeout).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.RetryScheduled, submitTimeout.State);
            Assert.Equal("acknowledged_order_not_visible", submitTimeout.LastErrorCode);
            Assert.Equal(submissionsBeforeTimeout + 1, gateway.Submitted.Count);
            var reservation = Intent(15, "CLOSE", "reservation-race");
            reservation.DeploymentId = timeoutDeployment.Id;
            reservation.State = TestnetOrderState.Submitting;
            reservation.AttemptCount = 1;
            db.TestnetOrderIntents.Add(reservation);
            await db.SaveChangesAsync(ct);
            var winners = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => worker.ReserveSubmissionAsync(reservation.Id, 1, ct)));
            Assert.Equal(1, winners.Count(x => x));
            await db.Entry(reservation).ReloadAsync(ct);
            Assert.NotNull(reservation.SubmittedAt);
            db.TestnetOrderIntents.AddRange(Enumerable.Range(100, 12).Select(id => Intent(id, "ENTRY", $"history-{id}")));
            await db.SaveChangesAsync(ct);
            var historyService = new TestnetExecutionService(factory);
            var firstPage = await historyService.OrdersAsync(workspace.Id, "owner", queued.Id, 1, ct);
            var secondPage = await historyService.OrdersAsync(workspace.Id, "owner", queued.Id, 2, ct);
            Assert.Equal(10, firstPage.Items.Count);
            Assert.Equal(10, secondPage.Items.Count);
            Assert.Equal(await db.TestnetOrderIntents.IgnoreQueryFilters().CountAsync(x => x.DeploymentId == queued.Id, ct), firstPage.TotalCount);
            Assert.Empty(firstPage.Items.Select(x => x.Id).Intersect(secondPage.Items.Select(x => x.Id)));
            Assert.All(firstPage.Items, x => Assert.Equal("TRY", x.SettlementAsset));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => historyService.OrdersAsync(workspace.Id, "outsider", queued.Id, cancellationToken: ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => historyService.OrdersAsync(Guid.NewGuid(), "owner", queued.Id, cancellationToken: ct));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => historyService.OrdersAsync(workspace.Id, "owner", Guid.NewGuid(), cancellationToken: ct));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => historyService.OrdersAsync(workspace.Id, "owner", queued.Id, 0, ct));

            var manualDeployment = new Deployment
            {
                WorkspaceId = workspace.Id, Name = "Manual reconciliation", CreatedByUserId = "owner",
                StrategyVersionId = original.Id, InstrumentSnapshotId = snapshot.Id, BacktestRunId = backtest.Id,
                SettlementAsset = "TRY", Mode = DeploymentMode.Testnet, State = DeploymentState.Paused,
                ExchangeConnectionId = connectionRow.Id, StartedAt = DateTimeOffset.UtcNow.AddDays(-20),
                StopReason = "Manuel mutabakat gerekiyor."
            };
            var manualIntent = Intent(999, "ENTRY", "manual-zero-fill");
            manualIntent.DeploymentId = manualDeployment.Id;
            manualIntent.SourceDeploymentId = manualDeployment.Id;
            manualIntent.State = TestnetOrderState.ReconciliationRequired;
            manualIntent.ExchangeOrderId = "manual-order";
            db.Deployments.Add(manualDeployment);
            db.TestnetAccountCheckpoints.Add(AccountCheckpoint(manualDeployment));
            db.TestnetOrderIntents.Add(manualIntent);
            await db.SaveChangesAsync(ct);
            gateway.ExistingClientId = manualIntent.ClientOrderId;
            gateway.ExistingStatus = "CANCELED";
            gateway.ExistingQuantity = 0;
            var reconciliation = new TestnetReconciliationService(factory, gateway, new AllowedEntitlement());
            var submissionsBeforeRecheck = gateway.Submitted.Count;

            var rechecked = await reconciliation.RecheckAsync(workspace.Id, "owner", manualIntent.Id, ct);
            Assert.True(rechecked.Resolved);
            Assert.Equal(TestnetOrderState.Cancelled, rechecked.State);
            Assert.Equal(submissionsBeforeRecheck, gateway.Submitted.Count);
            await reconciliation.ResumeAsync(workspace.Id, "owner", manualDeployment.Id, ct);
            await db.Entry(manualDeployment).ReloadAsync(ct);
            await db.Entry(manualIntent).ReloadAsync(ct);
            Assert.Equal(DeploymentState.Running, manualDeployment.State);
            Assert.Equal("manual_reconciliation_entry_not_filled", manualIntent.LastErrorCode);
            Assert.Null(manualDeployment.StopReason);
            Assert.True(await db.AuditLogs.IgnoreQueryFilters().AnyAsync(x => x.Action == "testnet.reconciliation.resolved", ct));
            Assert.True(await db.AuditLogs.IgnoreQueryFilters().AnyAsync(x => x.Action == "testnet.reconciliation.resumed", ct));
            Assert.True(await db.TestnetReconciliationRuns.IgnoreQueryFilters().AnyAsync(x =>
                x.DeploymentId == manualDeployment.Id && x.State == TestnetReconciliationState.Matched, ct));
            var summary = Assert.Single(await historyService.ListAsync(workspace.Id, "owner", ct), x => x.DeploymentId == manualDeployment.Id);
            Assert.NotNull(summary.CleanEvidenceStartedAt);
            Assert.True(summary.CleanEvidenceStartedAt >= DateTimeOffset.UtcNow.AddMinutes(-1));
            Assert.False(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(summary.CleanEvidenceStartedAt,
                summary.LastReconciledAt, summary.FilledIntents, summary.DifferenceCount, DateTimeOffset.UtcNow));

            var partialEntryDeployment = new Deployment
            {
                WorkspaceId = workspace.Id, Name = "Partial entry recovery", CreatedByUserId = "owner",
                StrategyVersionId = original.Id, InstrumentSnapshotId = snapshot.Id, BacktestRunId = backtest.Id,
                SettlementAsset = "TRY", Mode = DeploymentMode.Testnet, State = DeploymentState.Paused,
                ExchangeConnectionId = connectionRow.Id, StartedAt = DateTimeOffset.UtcNow.AddDays(-20),
                StopReason = "Kısmi giriş mutabakatı gerekiyor."
            };
            var partialEntry = Intent(1000, "ENTRY", "partial-entry");
            partialEntry.DeploymentId = partialEntryDeployment.Id;
            partialEntry.SourceDeploymentId = manualDeployment.Id;
            partialEntry.State = TestnetOrderState.ReconciliationRequired;
            partialEntry.ExchangeOrderId = "partial-entry-order";
            partialEntry.ExecutedQuantity = 0.4m;
            db.Deployments.Add(partialEntryDeployment);
            db.TestnetAccountCheckpoints.Add(AccountCheckpoint(partialEntryDeployment));
            db.TestnetOrderIntents.Add(partialEntry);
            await db.SaveChangesAsync(ct);
            gateway.ExistingClientId = partialEntry.ClientOrderId;
            gateway.ExistingStatus = "CANCELED";
            gateway.ExistingQuantity = 0.4m;
            var beforeEntryRecoverySubmit = gateway.Submitted.Count;

            var queuedEntryRecovery = await reconciliation.QueueResidualCloseAsync(workspace.Id, "owner", partialEntry.Id, ct);

            Assert.Equal(0.4m, queuedEntryRecovery.Quantity);
            Assert.Equal(beforeEntryRecoverySubmit, gateway.Submitted.Count); // Service only queues; worker owns the side effect.
            var entryRecovery = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.Id == queuedEntryRecovery.RecoveryIntentId, ct);
            Assert.Equal("SELL", entryRecovery.Side);
            Assert.Equal(TestnetResidualClosePolicy.RecoveryAction, entryRecovery.Action);
            Assert.Equal(TestnetOrderState.Pending, entryRecovery.State);
            gateway.ExistingClientId = null;
            await worker.ProcessOneAsync(ct);
            await db.Entry(partialEntry).ReloadAsync(ct);
            entryRecovery = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.Id == queuedEntryRecovery.RecoveryIntentId, ct);
            await db.Entry(partialEntryDeployment).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Cancelled, partialEntry.State);
            Assert.Equal("partial_exposure_resolved", partialEntry.LastErrorCode);
            Assert.Equal(TestnetOrderState.Filled, entryRecovery.State);
            Assert.Equal(DeploymentState.Paused, partialEntryDeployment.State);
            await reconciliation.ResumeAsync(workspace.Id, "owner", partialEntryDeployment.Id, ct);
            var paperExitAfterFlatten = Intent(16, "CLOSE", "partial-entry");
            paperExitAfterFlatten.DeploymentId = partialEntryDeployment.Id;
            paperExitAfterFlatten.SourceDeploymentId = manualDeployment.Id;
            db.TestnetOrderIntents.Add(paperExitAfterFlatten);
            await db.SaveChangesAsync(ct);
            var beforeSkippedPaperExit = gateway.Submitted.Count;
            gateway.ExistingClientId = null;
            await worker.ProcessOneAsync(ct);
            await db.Entry(paperExitAfterFlatten).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Cancelled, paperExitAfterFlatten.State);
            Assert.Equal("partial_entry_recovery_exit_skipped", paperExitAfterFlatten.LastErrorCode);
            Assert.Equal(beforeSkippedPaperExit, gateway.Submitted.Count);

            var partialExitDeployment = new Deployment
            {
                WorkspaceId = workspace.Id, Name = "Partial exit recovery chain", CreatedByUserId = "owner",
                StrategyVersionId = original.Id, InstrumentSnapshotId = snapshot.Id, BacktestRunId = backtest.Id,
                SettlementAsset = "TRY", Mode = DeploymentMode.Testnet, State = DeploymentState.Paused,
                ExchangeConnectionId = connectionRow.Id, StartedAt = DateTimeOffset.UtcNow.AddDays(-20),
                StopReason = "Kısmi çıkış mutabakatı gerekiyor."
            };
            var partialExit = Intent(1001, "CLOSE", "partial-exit");
            partialExit.DeploymentId = partialExitDeployment.Id;
            partialExit.SourceDeploymentId = manualDeployment.Id;
            partialExit.State = TestnetOrderState.ReconciliationRequired;
            partialExit.ExchangeOrderId = "partial-exit-order";
            partialExit.ExecutedQuantity = 0.4m;
            db.Deployments.Add(partialExitDeployment);
            db.TestnetAccountCheckpoints.Add(AccountCheckpoint(partialExitDeployment));
            db.TestnetOrderIntents.Add(partialExit);
            await db.SaveChangesAsync(ct);
            gateway.ExistingClientId = partialExit.ClientOrderId;
            gateway.ExistingStatus = "EXPIRED";
            gateway.ExistingQuantity = 0.4m;

            var firstExitRecoveryResult = await reconciliation.QueueResidualCloseAsync(workspace.Id, "owner", partialExit.Id, ct);
            Assert.Equal(0.6m, firstExitRecoveryResult.Quantity);
            var firstExitRecovery = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.Id == firstExitRecoveryResult.RecoveryIntentId, ct);
            gateway.ExistingClientId = firstExitRecovery.ClientOrderId;
            gateway.ExistingStatus = "EXPIRED";
            gateway.ExistingQuantity = 0.2m;
            await worker.ProcessOneAsync(ct);
            firstExitRecovery = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.Id == firstExitRecoveryResult.RecoveryIntentId, ct);
            Assert.Equal(TestnetOrderState.ReconciliationRequired, firstExitRecovery.State);

            var secondExitRecoveryResult = await reconciliation.QueueResidualCloseAsync(workspace.Id, "owner", firstExitRecovery.Id, ct);
            Assert.Equal(0.4m, secondExitRecoveryResult.Quantity);
            gateway.ExistingClientId = null;
            await worker.ProcessOneAsync(ct);
            await db.Entry(partialExit).ReloadAsync(ct);
            firstExitRecovery = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.Id == firstExitRecoveryResult.RecoveryIntentId, ct);
            var secondExitRecovery = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.Id == secondExitRecoveryResult.RecoveryIntentId, ct);
            await db.Entry(partialExitDeployment).ReloadAsync(ct);
            Assert.Equal(TestnetOrderState.Cancelled, partialExit.State);
            Assert.Equal("partial_exposure_resolved", partialExit.LastErrorCode);
            Assert.Equal(TestnetOrderState.Cancelled, firstExitRecovery.State);
            Assert.Equal("partial_recovery_superseded", firstExitRecovery.LastErrorCode);
            Assert.Equal(TestnetOrderState.Filled, secondExitRecovery.State);
            Assert.Equal(DeploymentState.Paused, partialExitDeployment.State);
            await reconciliation.ResumeAsync(workspace.Id, "owner", partialExitDeployment.Id, ct);
            await db.Entry(secondExitRecovery).ReloadAsync(ct);
            secondExitRecovery.CommissionSummaryJson = "{\"USDT\":999}";
            await db.SaveChangesAsync(ct);
            var tamperedSummary = Assert.Single(await historyService.ListAsync(workspace.Id, "owner", ct),
                x => x.DeploymentId == partialExitDeployment.Id);
            Assert.Equal(1, tamperedSummary.EvidenceDifferenceCount);
            Assert.True(tamperedSummary.DifferenceCount > 0);
            Assert.False(TestnetPromotionPolicy.HasMinimumCleanTestnetEvidence(tamperedSummary.CleanEvidenceStartedAt,
                tamperedSummary.LastReconciledAt, tamperedSummary.FilledIntents, tamperedSummary.DifferenceCount, DateTimeOffset.UtcNow));
            Assert.True(await db.AuditLogs.IgnoreQueryFilters().AnyAsync(x => x.Action == "testnet.reconciliation.residual_close_queued", ct));
            Assert.True(await db.AuditLogs.IgnoreQueryFilters().AnyAsync(x => x.Action == "testnet.reconciliation.residual_close_filled", ct));
        }
        catch (Exception ex)
        {
            primaryFailure = ex;
            throw;
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonCatalogTest_", databaseName);
            if (primaryFailure is null)
                await db.Database.EnsureDeletedAsync();
            else
            {
                // Cleanup must not replace the actionable setup/operation failure with a second connection error.
                try { await db.Database.EnsureDeletedAsync(); }
                catch { /* Preserve the original exception and stack trace. */ }
            }
        }
    }

    private sealed class AllowedEntitlement : IEntitlementService
    {
        public Task<bool> HasFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task RequireFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static TestnetOrderResult Result(string orderId, string clientOrderId, string status, decimal quantity, decimal price)
    {
        IReadOnlyList<TestnetFillEvidence> fills = quantity > 0
            ? [new("trade-1", quantity, price, quantity * price, 0.01m, "USDT", null)]
            : [];
        return new(orderId, clientOrderId, status, quantity, price, DateTimeOffset.UtcNow, fills);
    }

    private static void ApplyEvidence(TestnetOrderIntent intent, TestnetOrderResult result)
    {
        var evidence = TestnetFillEvidencePolicy.Evaluate(result);
        Assert.True(evidence.Valid);
        intent.AveragePrice = result.AveragePrice;
        intent.FillEvidenceJson = evidence.CanonicalJson;
        intent.FillEvidenceHash = evidence.EvidenceHash;
        intent.CommissionSummaryJson = evidence.CommissionSummaryJson;
    }

    private sealed class RecordingGateway : ITestnetExchangeGateway
    {
        public string? ExistingClientId { get; set; }
        public string ExistingStatus { get; set; } = "FILLED";
        public decimal? ExistingQuantity { get; set; }
        public Action? OnLookup { get; set; }
        public bool TimeoutOnSubmit { get; set; }
        public List<string> Submitted { get; } = [];
        public int Lookups { get; private set; }
        private static TestnetOrderResult Observed(TestnetOrderRequest request, string status, decimal quantity) =>
            Result("fixture-order", request.ClientOrderId, status, quantity, 10);
        public Task<TestnetOrderResult?> FindByClientOrderIdAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default)
        {
            Lookups++;
            OnLookup?.Invoke();
            return Task.FromResult(request.ClientOrderId == ExistingClientId
                ? Observed(request, ExistingStatus, ExistingQuantity ?? request.Quantity) : null);
        }
        public Task<TestnetOrderResult> SubmitMarketOrderAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default)
        {
            Submitted.Add(request.ClientOrderId);
            if (TimeoutOnSubmit) throw new TaskCanceledException("Simulated submit timeout");
            return Task.FromResult(Observed(request, "FILLED", request.Quantity));
        }
        public Task<TestnetAccountSnapshot> GetAccountSnapshotAsync(TestnetAccountRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TestnetAccountSnapshot([new("TRY", 1000m, 1000m)], [], DateTimeOffset.UtcNow));
    }
}
