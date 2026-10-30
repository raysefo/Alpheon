using System.Data;
using System.Net.Http.Json;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed class TestnetExecutionWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    IOptions<PythonEngineOptions> options,
    ILogger<TestnetExecutionWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    private readonly PythonEngineOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = new WorkerFailureBackoff(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(5);
            try
            {
                await EnforceEntitlementsAsync(stoppingToken);
                await StartReadyAsync(stoppingToken);
                await SyncRunningAsync(stoppingToken);
                await ReconcileAccountBalancesDueAsync(stoppingToken);
                await ProcessOneAsync(stoppingToken);
                await ReconcileDueAsync(stoppingToken);
                backoff.Success();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                var retry = backoff.Failure();
                delay = retry.Delay;
                if (retry.IncludeException)
                    logger.LogError(exception, "Testnet execution worker çevrimi başarısız oldu; canlı emir kilidi kapalı ve {RetryDelaySeconds} saniye sonra yeniden denenecek.", retry.Delay.TotalSeconds);
                else
                    logger.LogWarning("Testnet execution worker hatası sürüyor; canlı emir kilidi kapalı. Hata={ErrorType}, Ardışık={FailureCount}, Bekleme={RetryDelaySeconds}s",
                        exception.GetType().Name, retry.ConsecutiveFailures, retry.Delay.TotalSeconds);
            }
            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task ReconcileAccountBalancesDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var dueBefore = now.AddMinutes(-1);
        var invalidFutureAfter = now + TestnetAccountSubmissionPolicy.MaximumClockSkew;
        var missingCheckpoints = await db.Deployments.IgnoreQueryFilters()
            .Where(deployment => deployment.Mode == DeploymentMode.Testnet && deployment.State == DeploymentState.Running &&
                !db.TestnetAccountCheckpoints.IgnoreQueryFilters().Any(checkpoint =>
                    checkpoint.WorkspaceId == deployment.WorkspaceId && checkpoint.DeploymentId == deployment.Id &&
                    checkpoint.ExchangeConnectionId == deployment.ExchangeConnectionId))
            .OrderBy(x => x.CreatedAt).Take(10).ToListAsync(cancellationToken);
        foreach (var deployment in missingCheckpoints)
        {
            deployment.State = DeploymentState.Paused;
            deployment.StopReason = "Testnet hesap checkpoint'i bulunamadı veya bağlantıyla eşleşmiyor; emir gönderimi durduruldu.";
            deployment.UpdatedAt = now;
            db.AuditLogs.Add(AuditWriter.CreateEntry(deployment.WorkspaceId, null,
                "testnet.account.submission_blocked", $"deployment:{deployment.Id:N}",
                new { reason = "missing_account_checkpoint" }));
        }
        if (missingCheckpoints.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
        var due = await db.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
            .Join(db.Deployments.IgnoreQueryFilters().AsNoTracking(), checkpoint => checkpoint.DeploymentId,
                deployment => deployment.Id, (checkpoint, deployment) => new { checkpoint, deployment })
            .Where(x => x.deployment.Mode == DeploymentMode.Testnet &&
                        (x.deployment.State == DeploymentState.Running ||
                         x.deployment.State == DeploymentState.Paused && db.TestnetOrderIntents.IgnoreQueryFilters().Any(intent =>
                             intent.WorkspaceId == x.checkpoint.WorkspaceId && intent.DeploymentId == x.deployment.Id &&
                             intent.Action == TestnetResidualClosePolicy.RecoveryAction &&
                             (intent.State == TestnetOrderState.Pending || intent.State == TestnetOrderState.RetryScheduled ||
                              intent.State == TestnetOrderState.Submitting || intent.State == TestnetOrderState.Acknowledged))) &&
                        (x.checkpoint.LastCheckedAt == null || x.checkpoint.LastCheckedAt <= dueBefore ||
                         x.checkpoint.LastCheckedAt > invalidFutureAfter))
            .OrderBy(x => x.checkpoint.LastCheckedAt).ThenBy(x => x.checkpoint.CreatedAt).Take(10)
            .Select(x => new { x.checkpoint.WorkspaceId, x.checkpoint.DeploymentId }).ToListAsync(cancellationToken);
        if (due.Count == 0) return;
        var service = (TestnetAccountCheckpointService)scope.ServiceProvider.GetRequiredService<ITestnetAccountCheckpointService>();
        foreach (var item in due)
        {
            try { await service.RecheckForWorkerAsync(item.WorkspaceId, item.DeploymentId, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                logger.LogWarning("Testnet hesap bakiyesi doğrulanamadı; deployment güvenli biçimde duraklatıldı. Hata={ErrorType}",
                    error.GetType().Name);
            }
        }
    }

    private async Task EnforceEntitlementsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var activeStates = new[] { DeploymentState.Ready, DeploymentState.Starting, DeploymentState.Running, DeploymentState.Paused };
        var testnet = await db.Deployments.IgnoreQueryFilters()
            .Where(x => x.Mode == DeploymentMode.Testnet && activeStates.Contains(x.State))
            .OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.CreatedAt).ToListAsync(cancellationToken);
        if (testnet.Count == 0) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var group in testnet.GroupBy(x => x.WorkspaceId))
        {
            var plan = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
                .Where(x => x.WorkspaceId == group.Key)
                .OrderByEffectivePriority()
                .Select(x => new { x.Plan!.Features, x.Plan.MaxWorkers }).FirstOrDefaultAsync(cancellationToken);
            var allowed = plan is not null && (plan.Features & PlanFeature.ExchangeTestnet) == PlanFeature.ExchangeTestnet;
            if (!allowed)
            {
                foreach (var deployment in group)
                {
                    deployment.State = DeploymentState.Blocked;
                    deployment.StopReason = "Mevcut plan testnet yürütme hakkı içermiyor; bağlantı silinmedi.";
                    deployment.UpdatedAt = now;
                }
                continue;
            }
            var allActive = await db.Deployments.IgnoreQueryFilters()
                .CountAsync(x => x.WorkspaceId == group.Key && activeStates.Contains(x.State), cancellationToken);
            var excess = Math.Max(0, allActive - plan!.MaxWorkers);
            foreach (var deployment in group.Take(excess))
            {
                deployment.State = DeploymentState.Blocked;
                deployment.StopReason = "Abonelik planının toplam worker sınırı uygulandı.";
                deployment.UpdatedAt = now;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    internal async Task StartReadyAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyContext = await factory.CreateDbContextAsync(cancellationToken);
        await strategyContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(() => StartReadyBatchAsync(factory, cancellationToken));
    }

    private static async Task<List<Deployment>> StartReadyBatchAsync(
        IDbContextFactory<ApplicationDbContext> factory, CancellationToken cancellationToken)
    {
        // Fresh context on every retry; no external calls while the bounded batch holds SQL locks.
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var ready = await db.Deployments.IgnoreQueryFilters()
            .Where(x => x.Mode == DeploymentMode.Testnet && x.State == DeploymentState.Ready)
            .OrderBy(x => x.CreatedAt).Take(10).ToListAsync(cancellationToken);
        if (ready.Count == 0) return ready;
        var now = DateTimeOffset.UtcNow;
        foreach (var deployment in ready)
        {
            var catalogFailure = await InstrumentSnapshotReadiness.FailureAsync(db, deployment.WorkspaceId, deployment.InstrumentSnapshotId, cancellationToken);
            if (catalogFailure is not null)
            {
                deployment.State = DeploymentState.Blocked;
                deployment.StopReason = catalogFailure;
                deployment.UpdatedAt = now;
                continue;
            }
            try
            {
                if (!await EntitlementService.FeatureAccessQuery(db, deployment.WorkspaceId,
                    PlanFeature.ExchangeTestnet, DateTimeOffset.UtcNow).AnyAsync(cancellationToken))
                    throw new InvalidOperationException("Testnet plan hakkı doğrulanamadı.");
                var version = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.WorkspaceId == deployment.WorkspaceId && x.Id == deployment.StrategyVersionId, cancellationToken);
                if (version is null || version.InstrumentSnapshotId != deployment.InstrumentSnapshotId)
                    throw new InvalidOperationException("Strateji snapshot'ı değişti.");
                var backtest = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.WorkspaceId == deployment.WorkspaceId && x.Id == deployment.BacktestRunId, cancellationToken)
                    ?? throw new InvalidOperationException("Backtest kanıtı bulunamadı.");
                StrategyOperationsService.RequireDeploymentEvidence(version, backtest);
                if (!BacktestGatePolicy.AllPassed(deployment.GateEvaluationJson))
                    throw new InvalidOperationException("Deployment kabul kapıları eksik.");
                var checkpoint = await db.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.WorkspaceId == deployment.WorkspaceId && x.DeploymentId == deployment.Id,
                        cancellationToken);
                if (checkpoint is null || checkpoint.ExchangeConnectionId != deployment.ExchangeConnectionId ||
                    !TestnetAccountSnapshotPolicy.IsStoredValid(checkpoint.BaselineJson, checkpoint.BaselineHash))
                    throw new InvalidOperationException("Testnet başlangıç bakiyesi doğrulanmadı.");
                using var config = JsonDocument.Parse(version.CanonicalConfigJson);
                if (!config.RootElement.TryGetProperty("settlement_asset", out var settlement) ||
                    settlement.ValueKind != JsonValueKind.String ||
                    !string.Equals(settlement.GetString(), deployment.SettlementAsset, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Hesaplama para birimi değişti.");
                await StrategyOperationsService.ValidateTestnetPromotionAsync(db,
                    new CreateDeploymentCommand(deployment.WorkspaceId, deployment.CreatedByUserId, deployment.Name,
                        version.Id, deployment.BacktestRunId ?? Guid.Empty, DeploymentMode.Testnet,
                        deployment.ExchangeConnectionId, deployment.PriorDeploymentId),
                    version, deployment.SettlementAsset, config.RootElement, cancellationToken);
                deployment.State = DeploymentState.Running;
                deployment.StartedAt = now;
                deployment.LastHeartbeatAt = now;
                deployment.StopReason = null;
            }
            catch (Exception error) when (error is InvalidOperationException or JsonException)
            {
                deployment.State = DeploymentState.Blocked;
                deployment.StopReason = "Başlangıç koşulları yeniden doğrulanamadı. Plan hakkını, bağlantı piyasasını ve kaynak paper sürümü, para birimi, süre ve işlem kanıtını kontrol edin.";
            }
            deployment.UpdatedAt = now;
        }
        foreach (var deployment in ready)
            db.AuditLogs.Add(AuditWriter.CreateEntry(deployment.WorkspaceId, null,
                deployment.State == DeploymentState.Running ? "deployment.testnet.started" : "deployment.testnet.blocked",
                $"deployment:{deployment.Id:N}", new { state = deployment.State.ToString(), reason = deployment.StopReason }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ready;
    }

    private async Task SyncRunningAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var deployments = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Mode == DeploymentMode.Testnet && x.State == DeploymentState.Running)
            .Select(x => new { x.Id, x.WorkspaceId, x.PriorDeploymentId, x.StrategyVersionId, x.InstrumentSnapshotId })
            .ToListAsync(cancellationToken);
        foreach (var deployment in deployments)
        {
            if (deployment.PriorDeploymentId is null) continue;
            var source = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == deployment.WorkspaceId && x.Id == deployment.PriorDeploymentId &&
                            x.Mode == DeploymentMode.Paper && x.State == DeploymentState.Running && x.EngineInstanceId != null)
                .Select(x => new { x.Id, x.EngineInstanceId })
                .SingleOrDefaultAsync(cancellationToken);
            if (source is null) { await PauseAsync(deployment.Id, "Kaynak paper deployment veya motoru çalışmıyor.", cancellationToken); continue; }
            var engine = await db.EngineInstances.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkspaceId == deployment.WorkspaceId && x.Id == source.EngineInstanceId, cancellationToken);
            if (engine is null || engine.State != EngineState.Healthy || !SafeLoopback(engine.BaseUrl, out var baseUri))
            {
                await PauseAsync(deployment.Id, "Kaynak paper motoru sağlıklı veya güvenli loopback adresinde değil.", cancellationToken);
                continue;
            }
            var afterId = await db.TestnetOrderIntents.IgnoreQueryFilters().Where(x => x.DeploymentId == deployment.Id)
                .Select(x => (long?)x.SourceTradeId).MaxAsync(cancellationToken) ?? 0;
            var intents = await FetchIntentsAsync(baseUri!, deployment.WorkspaceId, engine.Id, afterId, cancellationToken);
            if (intents.Count == 0) { await HeartbeatAsync(deployment.Id, cancellationToken); continue; }
            var config = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == deployment.WorkspaceId && x.Id == deployment.StrategyVersionId)
                .Select(x => x.CanonicalConfigJson).SingleAsync(cancellationToken);
            var market = MarketFromConfig(config);
            await PersistIntentsAsync(deployment.Id, deployment.WorkspaceId, source.Id, deployment.InstrumentSnapshotId, market, intents, cancellationToken);
            await HeartbeatAsync(deployment.Id, cancellationToken);
        }
    }

    private async Task<IReadOnlyList<ExecutionIntentDto>> FetchIntentsAsync(Uri baseUri, Guid workspaceId, Guid engineInstanceId, long afterId, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(PythonEngineProcessHostedService.HealthClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, $"internal/v1/execution-intents?after_id={afterId}&limit=100"));
        request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", WorkspaceEngineApiKey.Derive(_options.ApiKey, workspaceId, engineInstanceId));
        request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", workspaceId.ToString("D"));
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ExecutionIntentDto>>(JsonOptions, cancellationToken) ?? [];
    }

    private async Task PersistIntentsAsync(Guid deploymentId, Guid workspaceId, Guid sourceDeploymentId, Guid? snapshotId, MarketType market, IReadOnlyList<ExecutionIntentDto> source, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        if (snapshotId is null) { await PauseAsync(deploymentId, "Testnet enstrüman snapshotı bulunamadı.", cancellationToken); return; }
        var snapshotJson = await db.InstrumentSnapshots.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Id == snapshotId).Select(x => x.InstrumentIdsJson).SingleOrDefaultAsync(cancellationToken);
        var instrumentIds = string.IsNullOrWhiteSpace(snapshotJson) ? [] : JsonSerializer.Deserialize<Guid[]>(snapshotJson) ?? [];
        var catalog = await db.InstrumentCatalog.AsNoTracking().Where(x => instrumentIds.Contains(x.Id) && x.MarketType == market)
            .ToDictionaryAsync(x => x.Symbol, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var existingIds = await db.TestnetOrderIntents.IgnoreQueryFilters().Where(x => x.DeploymentId == deploymentId && source.Select(item => item.Id).Contains(x.SourceTradeId))
            .Select(x => x.SourceTradeId).ToListAsync(cancellationToken);
        foreach (var item in source.Where(x => !existingIds.Contains(x.Id)))
        {
            if (item.Id <= 0 || item.Quantity <= 0 || item.ReferencePrice <= 0) continue;
            var (side, reduceOnly) = TestnetOrderPolicy.Resolve(item.Direction, item.Action, market);
            var clientOrderId = TestnetOrderPolicy.ClientOrderId(deploymentId, item.Id);
            var normalizedSymbol = item.Symbol.Trim().ToUpperInvariant();
            var validInstrument = catalog.TryGetValue(normalizedSymbol, out var instrument);
            var quantityDecision = validInstrument
                ? TestnetOrderPolicy.NormalizeQuantity(item.Quantity, instrument!.StepSize, instrument.MinimumQuantity, item.ReferencePrice, instrument.MinimumNotional)
                : new TestnetQuantityDecision(0, false, "instrument_snapshot_mismatch");
            db.TestnetOrderIntents.Add(new TestnetOrderIntent
            {
                WorkspaceId = workspaceId,
                DeploymentId = deploymentId,
                SourceDeploymentId = sourceDeploymentId,
                SourceTradeId = item.Id,
                IdempotencyKey = $"{deploymentId:N}:{item.Id}",
                ClientOrderId = clientOrderId,
                PositionId = item.PositionId,
                Symbol = normalizedSymbol,
                Side = side,
                Action = item.Action.Trim().ToUpperInvariant(),
                SourceQuantity = item.Quantity,
                RequestedQuantity = quantityDecision.Quantity,
                ReferencePrice = item.ReferencePrice,
                ReduceOnly = reduceOnly,
                SourceTimestamp = item.Timestamp,
                State = quantityDecision.Executable ? TestnetOrderState.Pending : TestnetOrderState.ReconciliationRequired,
                LastErrorCode = quantityDecision.ErrorCode
            });
        }
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException) { logger.LogDebug("Testnet intent başka worker tarafından daha önce kaydedildi."); }
        if (db.ChangeTracker.Entries<TestnetOrderIntent>().Any(x => x.Entity.State == TestnetOrderState.ReconciliationRequired))
            await PauseAsync(deploymentId, "Paper miktarı borsa step/minimum filtresini karşılamadı; testnet emirleri durduruldu.", cancellationToken);
    }

    internal async Task ProcessOneAsync(CancellationToken cancellationToken)
    {
        var intent = await ClaimAsync(cancellationToken);
        if (intent is null) return;
        await using var scope = scopeFactory.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<ITestnetExchangeGateway>();
        var request = new TestnetOrderRequest(intent.WorkspaceId, intent.ExchangeConnectionId, intent.MarketType,
            intent.ClientOrderId, intent.Symbol, intent.Side, intent.Quantity, intent.ReduceOnly);
        try
        {
            var existing = await gateway.FindByClientOrderIdAsync(request, cancellationToken);
            if (existing is null && intent.HasPriorAcknowledgement)
            {
                await RetryAsync(intent.IntentId, intent.AttemptCount, "acknowledged_order_not_visible", cancellationToken);
                return;
            }
            if (existing is null && await BlockNewSubmissionAsync(intent.IntentId, intent.AttemptCount, cancellationToken)) return;
            if (existing is null && !await ReserveSubmissionAsync(intent.IntentId, intent.AttemptCount, cancellationToken))
            {
                await RetryAsync(intent.IntentId, intent.AttemptCount, "submission_requires_lookup", cancellationToken);
                return;
            }
            var result = existing ?? await gateway.SubmitMarketOrderAsync(request, cancellationToken);
            await CompleteAsync(intent.IntentId, result, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await RetryAsync(intent.IntentId, intent.AttemptCount, "exchange_timeout", cancellationToken);
        }
        catch (TestnetRateLimitException exception)
        {
            await RetryAsync(intent.IntentId, intent.AttemptCount,
                (int?)exception.StatusCode == 418 ? "exchange_ip_banned" : "exchange_rate_limited",
                cancellationToken, exception.RetryAfter);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is null || (int)exception.StatusCode >= 500 || (int)exception.StatusCode == 429)
        {
            await RetryAsync(intent.IntentId, intent.AttemptCount, "transport_or_provider", cancellationToken);
        }
        catch (JsonException)
        {
            await RetryAsync(intent.IntentId, intent.AttemptCount, "invalid_exchange_response", cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or ArgumentException or JsonException)
        {
            logger.LogWarning("Testnet intent {IntentId} güvenli biçimde durduruldu: {ErrorType}", intent.IntentId, exception.GetType().Name);
            await RejectAndPauseAsync(intent.IntentId, intent.AttemptCount, "permanent_exchange_error", cancellationToken);
        }
    }

    internal async Task<bool> BlockNewSubmissionAsync(Guid intentId, int expectedAttemptCount, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var item = await db.TestnetOrderIntents
                .FromSqlInterpolated($"SELECT * FROM [TestnetOrderIntents] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {intentId}")
                .IgnoreQueryFilters().SingleAsync(cancellationToken);
            if (item.State != TestnetOrderState.Submitting || item.AttemptCount != expectedAttemptCount)
                return true;
            var deployment = await db.Deployments.IgnoreQueryFilters().SingleAsync(x => x.Id == item.DeploymentId && x.WorkspaceId == item.WorkspaceId, cancellationToken);
            var recoveryWhilePaused = item.Action == TestnetResidualClosePolicy.RecoveryAction && deployment.State == DeploymentState.Paused;
            if (deployment.Mode != DeploymentMode.Testnet || deployment.State != DeploymentState.Running && !recoveryWhilePaused)
                return true;
            string? code = null;
            if (item.Action == "ENTRY")
            {
                if (await InstrumentSnapshotReadiness.FailureAsync(db, item.WorkspaceId, deployment.InstrumentSnapshotId, cancellationToken) is not null)
                    code = "catalog_changed_entry_blocked";
            }
            else if (await db.TestnetOrderIntents.IgnoreQueryFilters().AnyAsync(x =>
                x.WorkspaceId == item.WorkspaceId && x.DeploymentId == item.DeploymentId && x.PositionId == item.PositionId &&
                x.Action == "ENTRY" && x.State == TestnetOrderState.Cancelled && x.LastErrorCode == "manual_reconciliation_entry_not_filled", cancellationToken))
            {
                // A paper position proven never to have opened on testnet must not create an orphan closing order.
                code = "manual_unfilled_entry_exit_skipped";
            }
            else if (await db.TestnetOrderIntents.IgnoreQueryFilters().AnyAsync(x =>
                x.WorkspaceId == item.WorkspaceId && x.DeploymentId == item.DeploymentId && x.PositionId == item.PositionId &&
                x.Action == "ENTRY" && x.State == TestnetOrderState.Cancelled && x.LastErrorCode == "partial_exposure_resolved", cancellationToken))
            {
                // A partially filled opening that was explicitly flattened during reconciliation has no exposure left to close.
                code = "partial_entry_recovery_exit_skipped";
            }
            else if (await db.TestnetOrderIntents.IgnoreQueryFilters().AnyAsync(x =>
                x.WorkspaceId == item.WorkspaceId && x.DeploymentId == item.DeploymentId && x.PositionId == item.PositionId &&
                x.Action == "ENTRY" && x.State == TestnetOrderState.Cancelled && x.LastErrorCode == "catalog_changed_entry_blocked", cancellationToken))
            {
                // A paper-only position whose opening was never submitted must not sell unrelated spot holdings.
                code = "catalog_blocked_entry_exit_skipped";
            }
            if (code is null) return false;
            if (item.AttemptCount > 1)
            {
                // A missing lookup after a timeout is not proof that the exchange never accepted the order.
                await transaction.CommitAsync(cancellationToken);
                await RetryAsync(intentId, expectedAttemptCount, "catalog_changed_lookup_required", cancellationToken);
                return true;
            }
            item.State = TestnetOrderState.Cancelled;
            item.LastErrorCode = code;
            item.NextAttemptAt = null;
            item.UpdatedAt = DateTimeOffset.UtcNow;
            deployment.StopReason = "Katalog değişti: yeni açılışlar engelleniyor; mevcut pozisyonların kapanış ve emir sorguları sürüyor. Yeni sürüm ve backtest gerekir.";
            deployment.UpdatedAt = item.UpdatedAt;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await AuditAsync(item.WorkspaceId, "testnet.order.catalog_blocked", $"testnet-intent:{item.Id:N}",
                new { item.DeploymentId, item.Action, errorCode = code }, cancellationToken);
            return true;
        });
    }

    private async Task<ClaimedIntent?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var claimDb = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await claimDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var freshAfter = now - TestnetAccountSubmissionPolicy.MaximumEvidenceAge;
            var futureBefore = now + TestnetAccountSubmissionPolicy.MaximumClockSkew;
            var item = await claimDb.TestnetOrderIntents.IgnoreQueryFilters()
                .Where(x => (x.State == TestnetOrderState.Pending || x.State == TestnetOrderState.RetryScheduled && x.NextAttemptAt <= now ||
                             x.State == TestnetOrderState.Acknowledged && x.UpdatedAt <= now.AddSeconds(-5) ||
                             x.State == TestnetOrderState.Submitting && x.UpdatedAt <= now.AddMinutes(-1)) &&
                             claimDb.Deployments.IgnoreQueryFilters().Any(d => d.Id == x.DeploymentId && d.WorkspaceId == x.WorkspaceId &&
                                 d.Mode == DeploymentMode.Testnet && (d.State == DeploymentState.Running ||
                                 d.State == DeploymentState.Paused && (x.Action == TestnetResidualClosePolicy.RecoveryAction ||
                                     x.State == TestnetOrderState.Acknowledged || x.ExchangeOrderId != null || x.SubmittedAt != null)) &&
                                 (x.State == TestnetOrderState.Acknowledged || x.ExchangeOrderId != null || x.SubmittedAt != null ||
                                  claimDb.TestnetAccountCheckpoints.IgnoreQueryFilters().Any(checkpoint =>
                                     checkpoint.WorkspaceId == x.WorkspaceId && checkpoint.DeploymentId == d.Id &&
                                     checkpoint.ExchangeConnectionId == d.ExchangeConnectionId &&
                                     checkpoint.LastCheckedAt >= freshAfter && checkpoint.LastCheckedAt <= futureBefore &&
                                     checkpoint.LatestJson != null && checkpoint.LatestHash != null &&
                                     (x.Action == TestnetResidualClosePolicy.RecoveryAction
                                         ? checkpoint.State == TestnetAccountCheckpointState.Matched ||
                                           checkpoint.State == TestnetAccountCheckpointState.DifferencesFound
                                         : checkpoint.State == TestnetAccountCheckpointState.Matched && checkpoint.DifferenceCount == 0)))))
                .OrderBy(x => x.SourceTradeId).FirstOrDefaultAsync(cancellationToken);
            if (item is null) return null;
            var context = await (from deployment in claimDb.Deployments.IgnoreQueryFilters()
                                 join connection in claimDb.ExchangeConnections.IgnoreQueryFilters() on deployment.ExchangeConnectionId equals connection.Id
                                 join version in claimDb.StrategyVersions.IgnoreQueryFilters() on deployment.StrategyVersionId equals version.Id
                                 where deployment.Id == item.DeploymentId && deployment.WorkspaceId == item.WorkspaceId && connection.RevokedAt == null
                                 select new { Deployment = deployment, deployment.ExchangeConnectionId, version.CanonicalConfigJson })
                .SingleAsync(cancellationToken);
            var checkpoint = await claimDb.TestnetAccountCheckpoints.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.WorkspaceId == item.WorkspaceId && x.DeploymentId == item.DeploymentId &&
                    x.ExchangeConnectionId == context.ExchangeConnectionId, cancellationToken);
            var recoveryOrder = item.Action == TestnetResidualClosePolicy.RecoveryAction;
            var hasPriorAcknowledgement = item.State == TestnetOrderState.Acknowledged || item.ExchangeOrderId != null || item.SubmittedAt != null;
            if (!hasPriorAcknowledgement && (checkpoint is null || !TestnetAccountSubmissionPolicy.CanSubmit(
                    checkpoint.State, checkpoint.DifferenceCount,
                    checkpoint.BaselineJson, checkpoint.BaselineHash,
                    checkpoint.LatestJson, checkpoint.LatestHash,
                    checkpoint.LastCheckedAt, now, recoveryOrder)))
            {
                if (checkpoint is not null)
                {
                    checkpoint.State = TestnetAccountCheckpointState.Failed;
                    checkpoint.CleanEvidenceStartedAt = null;
                }
                context.Deployment.State = DeploymentState.Paused;
                context.Deployment.StopReason = "Testnet hesap kanıtının bütünlüğü doğrulanamadı; emir gönderimi durduruldu.";
                context.Deployment.UpdatedAt = now;
                claimDb.AuditLogs.Add(AuditWriter.CreateEntry(item.WorkspaceId, null,
                    "testnet.account.submission_blocked", $"deployment:{item.DeploymentId:N}",
                    new { reason = "invalid_account_evidence" }));
                await claimDb.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return null;
            }
            item.State = TestnetOrderState.Submitting;
            item.AttemptCount++;
            item.UpdatedAt = now;
            await claimDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new ClaimedIntent(item.Id, item.WorkspaceId, context.ExchangeConnectionId!.Value, MarketFromConfig(context.CanonicalConfigJson),
                item.ClientOrderId, item.Symbol, item.Side, item.RequestedQuantity, item.ReduceOnly, hasPriorAcknowledgement, item.AttemptCount);
        });
    }

    internal async Task<bool> ReserveSubmissionAsync(Guid intentId, int expectedAttemptCount, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var item = await db.TestnetOrderIntents
                .FromSqlInterpolated($"SELECT * FROM [TestnetOrderIntents] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {intentId}")
                .IgnoreQueryFilters().SingleOrDefaultAsync(cancellationToken);
            if (item is null || item.State != TestnetOrderState.Submitting || item.AttemptCount != expectedAttemptCount ||
                item.SubmittedAt is not null)
                return false;

            var context = await (from deployment in db.Deployments.IgnoreQueryFilters()
                                 join checkpoint in db.TestnetAccountCheckpoints.IgnoreQueryFilters() on deployment.Id equals checkpoint.DeploymentId
                                 where deployment.Id == item.DeploymentId && deployment.WorkspaceId == item.WorkspaceId &&
                                       checkpoint.WorkspaceId == item.WorkspaceId && checkpoint.ExchangeConnectionId == deployment.ExchangeConnectionId
                                 select new { Deployment = deployment, Checkpoint = checkpoint }).SingleOrDefaultAsync(cancellationToken);
            var recoveryOrder = item.Action == TestnetResidualClosePolicy.RecoveryAction;
            if (context is null || context.Deployment.Mode != DeploymentMode.Testnet ||
                context.Deployment.State != DeploymentState.Running &&
                !(context.Deployment.State == DeploymentState.Paused && recoveryOrder))
                return false;

            var now = DateTimeOffset.UtcNow;
            if (!TestnetAccountSubmissionPolicy.CanSubmit(
                    context.Checkpoint.State, context.Checkpoint.DifferenceCount,
                    context.Checkpoint.BaselineJson, context.Checkpoint.BaselineHash,
                    context.Checkpoint.LatestJson, context.Checkpoint.LatestHash,
                    context.Checkpoint.LastCheckedAt, now, recoveryOrder))
                return false;

            // Persist before the external side effect. Uncertain completion must only be queried, never blindly resubmitted.
            item.SubmittedAt = now;
            item.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        });
    }

    internal async Task CompleteAsync(Guid intentId, TestnetOrderResult result, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        var outcome = await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            // Serialize result merges per order. A later reader must see the committed cumulative fill.
            var item = await db.TestnetOrderIntents
                .FromSqlInterpolated($"SELECT * FROM [TestnetOrderIntents] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {intentId}")
                .IgnoreQueryFilters().SingleAsync(cancellationToken);
            if (item.State is TestnetOrderState.Filled or TestnetOrderState.Cancelled or TestnetOrderState.Rejected)
            {
                await transaction.CommitAsync(cancellationToken);
                return (Item: item, Applied: false);
            }
            var decision = TestnetOrderResultPolicy.Evaluate(result, item.ClientOrderId, item.RequestedQuantity,
                item.ExchangeOrderId, item.ExecutedQuantity);
            var evidence = TestnetFillEvidencePolicy.Evaluate(result);
            if (decision.ApplyObservation)
            {
                item.ExchangeOrderId = result.ExchangeOrderId;
                if (result.AveragePrice is > 0 || item.ExecutedQuantity != result.ExecutedQuantity)
                    item.AveragePrice = result.AveragePrice;
                item.ExecutedQuantity = result.ExecutedQuantity;
                item.SubmittedAt ??= result.ObservedAt;
                if (evidence.Valid)
                {
                    item.FillEvidenceJson = evidence.CanonicalJson;
                    item.FillEvidenceHash = evidence.EvidenceHash;
                    item.CommissionSummaryJson = evidence.CommissionSummaryJson;
                }
            }
            item.State = decision.State;
            if (item.State == TestnetOrderState.Filled) item.FilledAt = result.ObservedAt;
            item.LastErrorCode = decision.ErrorCode;
            item.NextAttemptAt = null;
            item.UpdatedAt = result.ObservedAt;
            if (decision.State == TestnetOrderState.Filled && item.Action == TestnetResidualClosePolicy.RecoveryAction &&
                TestnetResidualClosePolicy.TryReadRootIntentId(item, out var rootIntentId))
            {
                var prefix = TestnetResidualClosePolicy.IdempotencyPrefix(rootIntentId);
                var resolved = await db.TestnetOrderIntents.IgnoreQueryFilters()
                    .Where(x => x.WorkspaceId == item.WorkspaceId && x.DeploymentId == item.DeploymentId &&
                        (x.Id == rootIntentId || x.Id != item.Id && x.IdempotencyKey.StartsWith(prefix)))
                    .ToListAsync(cancellationToken);
                foreach (var prior in resolved)
                {
                    prior.State = TestnetOrderState.Cancelled;
                    prior.LastErrorCode = prior.Id == rootIntentId ? "partial_exposure_resolved" : "partial_recovery_superseded";
                    prior.NextAttemptAt = null;
                    prior.UpdatedAt = result.ObservedAt;
                }
            }
            if (decision.State == TestnetOrderState.ReconciliationRequired)
            {
                var deployment = await db.Deployments.IgnoreQueryFilters().SingleAsync(x => x.Id == item.DeploymentId && x.WorkspaceId == item.WorkspaceId, cancellationToken);
                deployment.State = DeploymentState.Paused;
                deployment.StopReason = "Borsa emri tamamlanmadan sonlandı veya sonuç tutarsız; gerçekleşen miktarı kontrol ederek manuel mutabakat yapın.";
                deployment.UpdatedAt = result.ObservedAt;
            }
            var auditAction = item.State == TestnetOrderState.ReconciliationRequired ? "testnet.order.reconciliation_required" :
                item.State == TestnetOrderState.Filled && item.Action == TestnetResidualClosePolicy.RecoveryAction ? "testnet.reconciliation.residual_close_filled" :
                item.State == TestnetOrderState.Filled ? "testnet.order.filled" : "testnet.order.acknowledged";
            db.AuditLogs.Add(AuditWriter.CreateEntry(item.WorkspaceId, null, auditAction,
                $"testnet-intent:{item.Id:N}", new { item.DeploymentId, item.Symbol, item.Action, state = item.State.ToString() }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (Item: item, Applied: true);
        });
        if (!outcome.Applied) return;
        var item = outcome.Item;
        if (item.State == TestnetOrderState.ReconciliationRequired)
            await NotifyAsync(item.WorkspaceId, $"testnet-reconciliation-required:{item.Id:N}",
                "Testnet emri kesin olarak tamamlanmadı; yeni emirler durduruldu. Borsa Bağlantıları ekranında yeniden doğrulama yapın.", cancellationToken);
        else if (item.State == TestnetOrderState.Filled && item.Action == TestnetResidualClosePolicy.RecoveryAction)
            await NotifyAsync(item.WorkspaceId, $"testnet-residual-close-filled:{item.Id:N}",
                "Kısmi gerçekleşme için testnet kapatma emri tamamlandı. Motoru açmadan önce güvenli devam kontrolünü çalıştırın.", cancellationToken);
    }

    internal async Task RetryAsync(Guid intentId, int expectedAttemptCount, string errorCode, CancellationToken cancellationToken, TimeSpan? minimumDelay = null)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        var exhaustedWorkspace = await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync<Guid?>(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var item = await db.TestnetOrderIntents
                .FromSqlInterpolated($"SELECT * FROM [TestnetOrderIntents] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {intentId}")
                .IgnoreQueryFilters().SingleAsync(cancellationToken);
            if (item.State != TestnetOrderState.Submitting || item.AttemptCount != expectedAttemptCount)
                return null;
            var exhausted = item.AttemptCount >= 8;
            if (exhausted)
            {
                item.State = TestnetOrderState.ReconciliationRequired;
                item.LastErrorCode = "retry_exhausted";
                var deployment = await db.Deployments.IgnoreQueryFilters().SingleAsync(x => x.Id == item.DeploymentId, cancellationToken);
                deployment.State = DeploymentState.Paused;
                deployment.StopReason = "Testnet emir sonucu sekiz denemede doğrulanamadı; manuel mutabakat gerekiyor.";
                db.AuditLogs.Add(AuditWriter.CreateEntry(item.WorkspaceId, null, "testnet.order.reconciliation_required",
                    $"testnet-intent:{item.Id:N}", new { item.DeploymentId, item.Symbol, item.Action, result = "failure", errorCode = "retry_exhausted" }));
            }
            else
            {
                item.State = TestnetOrderState.RetryScheduled;
                item.NextAttemptAt = DateTimeOffset.UtcNow.Add(TestnetRetryPolicy.Delay(item.AttemptCount, minimumDelay));
                item.LastErrorCode = errorCode;
            }
            item.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return exhausted ? item.WorkspaceId : null;
        });
        if (exhaustedWorkspace is { } workspaceId)
            await NotifyAsync(workspaceId, $"testnet-reconciliation-required:{intentId:N}",
                "Testnet emir sonucu doğrulanamadı; yeni emirler durduruldu ve manuel mutabakat gerekiyor.", cancellationToken);
    }

    internal async Task RejectAndPauseAsync(Guid intentId, int expectedAttemptCount, string errorCode, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        var item = await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync<TestnetOrderIntent?>(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var item = await db.TestnetOrderIntents
                .FromSqlInterpolated($"SELECT * FROM [TestnetOrderIntents] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {intentId}")
                .IgnoreQueryFilters().SingleAsync(cancellationToken);
            if (item.State != TestnetOrderState.Submitting || item.AttemptCount != expectedAttemptCount)
                return null;
            item.State = item.ExchangeOrderId is not null || item.ExecutedQuantity > 0
                ? TestnetOrderState.ReconciliationRequired : TestnetOrderState.Rejected;
            item.LastErrorCode = errorCode;
            item.UpdatedAt = DateTimeOffset.UtcNow;
            var deployment = await db.Deployments.IgnoreQueryFilters().SingleAsync(x => x.Id == item.DeploymentId, cancellationToken);
            deployment.State = DeploymentState.Paused;
            deployment.StopReason = item.State == TestnetOrderState.ReconciliationRequired
                ? "Daha önce kabul edilen testnet emrinin sonucu doğrulanamadı; manuel mutabakat gerekiyor."
                : "Testnet emri reddedildi; yeni emirler durduruldu.";
            deployment.UpdatedAt = DateTimeOffset.UtcNow;
            var auditAction = item.State == TestnetOrderState.Rejected ? "testnet.order.rejected" : "testnet.order.reconciliation_required";
            db.AuditLogs.Add(AuditWriter.CreateEntry(item.WorkspaceId, null, auditAction, $"testnet-intent:{item.Id:N}",
                new { item.DeploymentId, item.Symbol, item.Action, result = "failure", errorCode }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return item;
        });
        if (item is null) return;
        await NotifyAsync(item.WorkspaceId, $"testnet-rejected:{item.Id:N}",
            "Testnet emir işlemi tamamlanamadı; yeni testnet emirleri durduruldu. Borsa bağlantısı ve mutabakat ekranını kontrol edin.", cancellationToken);
    }

    private async Task ReconcileDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var deployments = await db.Deployments.IgnoreQueryFilters()
            .Where(x => x.Mode == DeploymentMode.Testnet && (x.State == DeploymentState.Running || x.State == DeploymentState.Paused) &&
                        (x.LastReconciliationAt == null || x.LastReconciliationAt <= now.AddMinutes(-5)))
            .Take(20).ToListAsync(cancellationToken);
        foreach (var deployment in deployments)
        {
            var intents = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking().Where(x => x.DeploymentId == deployment.Id).ToListAsync(cancellationToken);
            if (intents.Count == 0) { deployment.LastReconciliationAt = now; continue; }
            var quantityMismatch = intents.Count(x => x.State == TestnetOrderState.Filled &&
                Math.Abs((x.ExecutedQuantity ?? 0) - x.RequestedQuantity) > Math.Max(0.00000001m, x.RequestedQuantity * 0.001m));
            var evidenceMismatch = intents.Count(x => x.State == TestnetOrderState.Filled &&
                !TestnetFillEvidencePolicy.IsStoredValid(x.ExecutedQuantity, x.AveragePrice,
                    x.FillEvidenceJson, x.FillEvidenceHash, x.CommissionSummaryJson));
            var missing = intents.Count(x => x.State is TestnetOrderState.Rejected or TestnetOrderState.ReconciliationRequired ||
                                             x.State == TestnetOrderState.Acknowledged && x.UpdatedAt <= now.AddMinutes(-1));
            var slippages = intents.Where(x => x.State == TestnetOrderState.Filled && x.AveragePrice > 0 && x.ReferencePrice > 0)
                .Select(x => Math.Abs(x.AveragePrice!.Value - x.ReferencePrice) / x.ReferencePrice * 10_000m).ToArray();
            var maximumSlippage = slippages.Length == 0 ? 0 : slippages.Max();
            var matched = intents.Count(x => x.State is TestnetOrderState.Filled or TestnetOrderState.Cancelled) - quantityMismatch - evidenceMismatch;
            var differences = missing + quantityMismatch + evidenceMismatch;
            db.TestnetReconciliationRuns.Add(new TestnetReconciliationRun
            {
                WorkspaceId = deployment.WorkspaceId,
                DeploymentId = deployment.Id,
                StartedAt = now,
                CompletedAt = now,
                State = differences == 0 ? TestnetReconciliationState.Matched : TestnetReconciliationState.DifferencesFound,
                IntentCount = intents.Count,
                MatchedCount = Math.Max(0, matched),
                MissingCount = missing,
                QuantityMismatchCount = quantityMismatch,
                EvidenceMismatchCount = evidenceMismatch,
                MaximumSlippageBps = maximumSlippage,
                ResultJson = JsonSerializer.Serialize(new { intents = intents.Count, matched, missing, quantityMismatch, evidenceMismatch, maximumSlippageBps = maximumSlippage })
            });
            deployment.LastReconciliationAt = now;
            deployment.UpdatedAt = now;
            if (differences > 0 && deployment.State == DeploymentState.Running)
            {
                deployment.State = DeploymentState.Paused;
                deployment.StopReason = "Paper–testnet mutabakat farkı bulundu; yeni emirler durduruldu.";
            }
            if (differences > 0)
                await AuditAsync(deployment.WorkspaceId, "testnet.reconciliation.difference", $"deployment:{deployment.Id:N}",
                    new { result = "failure", missing, quantityMismatch, evidenceMismatch, maximumSlippage }, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task HeartbeatAsync(Guid deploymentId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var deployment = await db.Deployments.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == deploymentId && x.Mode == DeploymentMode.Testnet, cancellationToken);
        if (deployment is null) return;
        deployment.LastHeartbeatAt = deployment.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task PauseAsync(Guid deploymentId, string reason, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var deployment = await db.Deployments.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == deploymentId && x.Mode == DeploymentMode.Testnet, cancellationToken);
        if (deployment is null) return;
        deployment.State = DeploymentState.Paused;
        deployment.StopReason = reason;
        deployment.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static MarketType MarketFromConfig(string json)
    {
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement.TryGetProperty("market_type", out var market) ? market.GetString() : null;
        return string.Equals(value, "Spot", StringComparison.OrdinalIgnoreCase) ? MarketType.Spot :
            string.Equals(value, "Perpetual", StringComparison.OrdinalIgnoreCase) ? MarketType.Perpetual :
            throw new InvalidOperationException("Stratejinin testnet piyasa türü geçersiz.");
    }

    private static bool SafeLoopback(string value, out Uri? uri)
    {
        if (!Uri.TryCreate(value.TrimEnd('/') + '/', UriKind.Absolute, out uri)) return false;
        return uri.Scheme is "http" or "https" && uri.IsLoopback;
    }

    private async Task AuditAsync(Guid workspaceId, string action, string subject, object detail, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditWriter>();
        await audit.WriteAsync(workspaceId, null, action, subject, detail, cancellationToken);
    }

    private async Task NotifyAsync(Guid workspaceId, string eventKey, string message, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var telegram = scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>();
            await telegram.QueueEventAsync(workspaceId, eventKey, NotificationPreferenceKeys.DataConnectionIssue, message, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Testnet güvenlik bildirimi kuyruğa alınamadı; execution worker etkilenmedi.");
        }
    }

    private sealed record ClaimedIntent(Guid IntentId, Guid WorkspaceId, Guid ExchangeConnectionId, MarketType MarketType,
        string ClientOrderId, string Symbol, string Side, decimal Quantity, bool ReduceOnly, bool HasPriorAcknowledgement, int AttemptCount);
}

public sealed class TestnetExecutionService(IDbContextFactory<ApplicationDbContext> dbFactory) : ITestnetExecutionService
{
    public async Task<TestnetOrderHistoryPage> OrdersAsync(Guid workspaceId, string userId, Guid deploymentId, int page = 1, CancellationToken cancellationToken = default)
    {
        if (page < 1 || page > 1_000_000) throw new ArgumentOutOfRangeException(nameof(page), "Geçerli bir sayfa numarası seçin.");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive, cancellationToken))
            throw new UnauthorizedAccessException("Emir geçmişi için çalışma alanı üyeliği gerekir.");
        var settlement = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == deploymentId && x.WorkspaceId == workspaceId && x.Mode == DeploymentMode.Testnet)
            .Select(x => x.SettlementAsset).SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Testnet yürütmesi bu çalışma alanında bulunamadı.");
        var query = db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.DeploymentId == deploymentId);
        var count = await query.CountAsync(cancellationToken);
        const int pageSize = 10;
        var items = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new TestnetOrderHistoryItem(x.Id, x.Symbol, x.Action, x.Side, x.RequestedQuantity,
                x.ExecutedQuantity, x.AveragePrice, settlement, x.State, x.LastErrorCode, x.CreatedAt, x.NextAttemptAt,
                x.CommissionSummaryJson, x.FillEvidenceHash != null && x.FillEvidenceJson != null))
            .ToListAsync(cancellationToken);
        return new(items, count, page, pageSize);
    }

    public async Task<IReadOnlyList<TestnetExecutionSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var member = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive, cancellationToken);
        if (!member) throw new UnauthorizedAccessException("Testnet kayıtları için workspace üyeliği gerekir.");
        var deployments = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Mode == DeploymentMode.Testnet)
            .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(cancellationToken);
        var ids = deployments.Select(x => x.Id).ToArray();
        var intents = await db.TestnetOrderIntents.IgnoreQueryFilters().AsNoTracking().Where(x => ids.Contains(x.DeploymentId)).ToListAsync(cancellationToken);
        var reconciliationRuns = db.TestnetReconciliationRuns.IgnoreQueryFilters().AsNoTracking().Where(x => ids.Contains(x.DeploymentId));
        var latest = await reconciliationRuns
            .GroupBy(x => x.DeploymentId).Select(x => x.OrderByDescending(item => item.StartedAt).First()).ToDictionaryAsync(x => x.DeploymentId, cancellationToken);
        var latestDifference = await reconciliationRuns.Where(x => x.State == TestnetReconciliationState.DifferencesFound)
            .GroupBy(x => x.DeploymentId).Select(x => x.OrderByDescending(item => item.StartedAt).First())
            .ToDictionaryAsync(x => x.DeploymentId, cancellationToken);
        var accountCheckpoints = await db.TestnetAccountCheckpoints.IgnoreQueryFilters().AsNoTracking()
            .Where(x => ids.Contains(x.DeploymentId)).ToDictionaryAsync(x => x.DeploymentId, cancellationToken);
        return deployments.Select(deployment =>
        {
            var own = intents.Where(x => x.DeploymentId == deployment.Id).ToArray();
            latest.TryGetValue(deployment.Id, out var reconciliation);
            latestDifference.TryGetValue(deployment.Id, out var lastDifference);
            accountCheckpoints.TryGetValue(deployment.Id, out var accountCheckpoint);
            var orderCleanEvidenceStartedAt = lastDifference?.CompletedAt ?? lastDifference?.StartedAt ?? deployment.StartedAt;
            DateTimeOffset? cleanEvidenceStartedAt = accountCheckpoint?.CleanEvidenceStartedAt is { } accountClean &&
                                                    orderCleanEvidenceStartedAt is { } orderClean
                ? (accountClean > orderClean ? accountClean : orderClean)
                : null;
            var currentMissing = own.Count(x => x.State is TestnetOrderState.Rejected or TestnetOrderState.ReconciliationRequired ||
                x.State == TestnetOrderState.Acknowledged && x.UpdatedAt <= DateTimeOffset.UtcNow.AddMinutes(-1));
            var currentQuantityMismatch = own.Count(x => x.State == TestnetOrderState.Filled &&
                Math.Abs((x.ExecutedQuantity ?? 0) - x.RequestedQuantity) > Math.Max(0.00000001m, x.RequestedQuantity * 0.001m));
            var currentEvidenceMismatch = own.Count(x => x.State == TestnetOrderState.Filled &&
                !TestnetFillEvidencePolicy.IsStoredValid(x.ExecutedQuantity, x.AveragePrice,
                    x.FillEvidenceJson, x.FillEvidenceHash, x.CommissionSummaryJson));
            var accountDifference = accountCheckpoint is null ||
                                    accountCheckpoint.State != TestnetAccountCheckpointState.Matched ||
                                    !TestnetAccountSnapshotPolicy.IsStoredValid(accountCheckpoint.BaselineJson, accountCheckpoint.BaselineHash) ||
                                    accountCheckpoint.LatestJson is null || accountCheckpoint.LatestHash is null ||
                                    !TestnetAccountSnapshotPolicy.IsStoredValid(accountCheckpoint.LatestJson, accountCheckpoint.LatestHash)
                ? 1
                : accountCheckpoint.DifferenceCount;
            return new TestnetExecutionSummary(deployment.Id, deployment.State, own.Length,
                own.Count(x => x.State == TestnetOrderState.Filled),
                own.Count(x => x.State is TestnetOrderState.Pending or TestnetOrderState.Submitting or TestnetOrderState.RetryScheduled or TestnetOrderState.Acknowledged),
                currentMissing + currentQuantityMismatch + currentEvidenceMismatch + accountDifference,
                currentEvidenceMismatch,
                reconciliation?.MaximumSlippageBps ?? 0,
                deployment.LastReconciliationAt,
                cleanEvidenceStartedAt,
                accountCheckpoint?.State,
                accountDifference);
        }).ToList();
    }
}
