using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Serialization;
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

public sealed class PaperDeploymentWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PythonEngineOptions> options,
    IHostEnvironment environment,
    IHttpClientFactory httpClientFactory,
    ILogger<PaperDeploymentWorker> logger) : BackgroundService
{
    private sealed record DeploymentRuntime(
        Guid WorkspaceId,
        Guid EngineInstanceId,
        Uri BaseUri,
        string DatabasePath,
        string InternalApiKey,
        Process ApiProcess,
        long InitialNotificationCursorSequence)
    {
        public long NotificationCursorSequence { get; set; } = InitialNotificationCursorSequence;
        public long AcknowledgedNotificationCursorSequence { get; set; }
        public DateTimeOffset SummaryCheckAfter { get; set; } = DateTimeOffset.UtcNow;
    }

    private readonly PythonEngineOptions _options = options.Value;
    private readonly Dictionary<Guid, DeploymentRuntime> _runtimes = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recovered = false;
        var backoff = new WorkerFailureBackoff(TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(1));
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = TimeSpan.FromSeconds(3);
                try
                {
                    if (!recovered)
                    {
                        await RecoverInterruptedAsync(stoppingToken);
                        recovered = true;
                    }
                    await ReconcileAsync(stoppingToken);
                    backoff.Success();
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    var retry = backoff.Failure();
                    delay = retry.Delay;
                    if (retry.IncludeException)
                        logger.LogError(exception, "Paper deployment worker çevrimi başarısız oldu; host ayakta ve {RetryDelaySeconds} saniye sonra yeniden denenecek.", retry.Delay.TotalSeconds);
                    else
                        logger.LogWarning("Paper deployment worker hatası sürüyor. Hata={ErrorType}, Ardışık={FailureCount}, Bekleme={RetryDelaySeconds}s",
                            exception.GetType().Name, retry.ConsecutiveFailures, retry.Delay.TotalSeconds);
                }
                await Task.Delay(delay, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach (var runtime in _runtimes.Values)
                Stop(runtime.ApiProcess);
            _runtimes.Clear();
        }
    }

    private async Task RecoverInterruptedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var interrupted = await db.Deployments.IgnoreQueryFilters()
            .Where(x => x.Mode == DeploymentMode.Paper &&
                        (x.State == DeploymentState.Running || x.State == DeploymentState.Starting))
            .ToListAsync(cancellationToken);
        var engineIds = interrupted.Where(x => x.EngineInstanceId.HasValue).Select(x => x.EngineInstanceId!.Value).ToArray();
        var engines = await db.EngineInstances.IgnoreQueryFilters()
            .Where(x => engineIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);

        foreach (var item in interrupted)
        {
            item.State = DeploymentState.Ready;
            item.StopReason = "Uygulama yeniden başlatıldığı için paper worker güvenli biçimde yeniden hazırlanıyor.";
            if (item.EngineInstanceId is { } engineId && engines.TryGetValue(engineId, out var engine))
            {
                engine.State = EngineState.Offline;
                engine.ProcessId = null;
                engine.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await EnforceWorkerLimitsAsync(db, cancellationToken);
        var trackedIds = _runtimes.Keys.ToArray();
        var tracked = await db.Deployments.IgnoreQueryFilters()
            .Where(x => trackedIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        foreach (var pair in _runtimes.ToArray())
        {
            var runtime = pair.Value;
            if (!tracked.TryGetValue(pair.Key, out var deployment) ||
                deployment.State is DeploymentState.Stopped or DeploymentState.Stopping or DeploymentState.Archived)
            {
                Stop(runtime.ApiProcess);
                _runtimes.Remove(pair.Key);
                await MarkEngineStoppedAndSelectFallbackAsync(db, runtime, cancellationToken);
                continue;
            }

            var engine = await db.EngineInstances.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.Id == runtime.EngineInstanceId && x.WorkspaceId == runtime.WorkspaceId, cancellationToken);
            if (runtime.ApiProcess.HasExited)
            {
                deployment.State = DeploymentState.Failed;
                deployment.StopReason = $"Paper motor API'si beklenmedik biçimde kapandı (exit {runtime.ApiProcess.ExitCode}).";
                deployment.UpdatedAt = DateTimeOffset.UtcNow;
                if (engine is not null)
                {
                    engine.State = EngineState.Offline;
                    engine.ProcessId = null;
                    engine.UpdatedAt = DateTimeOffset.UtcNow;
                }
                runtime.ApiProcess.Dispose();
                _runtimes.Remove(pair.Key);
                await SelectFallbackIfActiveAsync(db, runtime.WorkspaceId, runtime.EngineInstanceId, cancellationToken);
                var telegram = scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>();
                await telegram.QueueEventAsync(
                    runtime.WorkspaceId,
                    $"paper-engine-failed:{pair.Key:N}:{deployment.UpdatedAt:O}",
                    NotificationPreferenceKeys.BotStopped,
                    $"Alpheon paper motoru beklenmedik biçimde durdu. Deployment: {deployment.Name}. Yeni sanal işlem üretilmiyor.",
                    cancellationToken);
            }
            else
            {
                var now = DateTimeOffset.UtcNow;
                deployment.LastHeartbeatAt = now;
                deployment.ClosedTradeCount = await ReadClosedTradeCountAsync(runtime, deployment.ClosedTradeCount, cancellationToken);
                if (engine is not null)
                {
                    engine.State = EngineState.Healthy;
                    engine.LastHeartbeatAt = now;
                    engine.UpdatedAt = now;
                }
                await PullNotificationOutboxAsync(scope.ServiceProvider, deployment, runtime, cancellationToken);
                await QueueDuePerformanceSummariesAsync(
                    scope.ServiceProvider, db, deployment, runtime, now, cancellationToken);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var pair in _runtimes)
        {
            if (!tracked.TryGetValue(pair.Key, out var committedDeployment))
                continue;
            pair.Value.NotificationCursorSequence = committedDeployment.NotificationCursorSequence;
            await AcknowledgeNotificationOutboxAsync(pair.Value, cancellationToken);
        }

        var ready = await db.Deployments.IgnoreQueryFilters()
            .Where(x => x.Mode == DeploymentMode.Paper && x.State == DeploymentState.Ready)
            .OrderBy(x => x.CreatedAt)
            .Take(4)
            .ToListAsync(cancellationToken);
        foreach (var deployment in ready)
        {
            var evidence = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == deployment.StrategyVersionId && x.WorkspaceId == deployment.WorkspaceId)
                .Select(x => new { x.CanonicalConfigJson, x.ConfigHash, x.InstrumentSnapshotId })
                .SingleOrDefaultAsync(cancellationToken);
            var backtest = deployment.BacktestRunId is { } backtestId
                ? await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.Id == backtestId && x.WorkspaceId == deployment.WorkspaceId, cancellationToken)
                : null;
            var failure = ValidateDeploymentEvidence(deployment, evidence?.ConfigHash, evidence?.InstrumentSnapshotId, backtest);
            failure ??= await InstrumentSnapshotReadiness.FailureAsync(db, deployment.WorkspaceId, deployment.InstrumentSnapshotId, cancellationToken);
            if (failure is not null || evidence is null)
            {
                deployment.State = DeploymentState.Failed;
                deployment.StopReason = failure ?? "Strateji sürümü bulunamadı.";
                deployment.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
                continue;
            }
            await StartAsync(db, deployment, evidence.CanonicalConfigJson, cancellationToken);
        }
    }

    private async Task<int> ReadClosedTradeCountAsync(
        DeploymentRuntime runtime,
        int currentValue,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(runtime.BaseUri, "internal/v1/performance"));
            request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", runtime.InternalApiKey);
            request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", runtime.WorkspaceId.ToString("D"));
            using var response = await httpClientFactory.CreateClient(PythonEngineProcessHostedService.HealthClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return currentValue;
            var performance = await response.Content.ReadFromJsonAsync<PerformanceDto>(cancellationToken: cancellationToken);
            return performance is null ? currentValue : Math.Max(0, performance.ClosedTrades);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogDebug(exception, "Paper kapanmış işlem sayısı bu turda okunamadı. EngineInstanceId: {EngineInstanceId}", runtime.EngineInstanceId);
            return currentValue;
        }
    }

    internal static string? ValidateDeploymentEvidence(
        Deployment deployment,
        string? currentConfigHash,
        Guid? currentSnapshotId,
        BacktestRun? backtest)
    {
        if (backtest is null || backtest.StrategyVersionId != deployment.StrategyVersionId)
            return "Deployment'a ait backtest kanıtı bulunamadı.";
        if (backtest.State != BacktestState.Succeeded)
            return "Deployment backtesti artık başarılı durumda değil.";
        if (string.IsNullOrWhiteSpace(currentConfigHash) || !string.Equals(backtest.ConfigHash, currentConfigHash, StringComparison.Ordinal))
            return "Strateji config hash'i backtest kanıtıyla eşleşmiyor.";
        if (currentSnapshotId is null || currentSnapshotId != deployment.InstrumentSnapshotId || backtest.InstrumentSnapshotId != currentSnapshotId)
            return "Enstrüman snapshotı deployment ve backtest arasında eşleşmiyor.";
        if (string.IsNullOrWhiteSpace(backtest.DataHash) || backtest.DataHash == "pending" ||
            string.IsNullOrWhiteSpace(backtest.TradeLedgerHash) || string.IsNullOrWhiteSpace(backtest.SignalLedgerHash))
            return "Backtest veri, işlem veya sinyal ledger kanıtı eksik.";
        if (!BacktestGatePolicy.AllPassed(backtest.GateResultsJson) || !BacktestGatePolicy.AllPassed(deployment.GateEvaluationJson))
            return "Backtest kabul kapılarının tamamı geçilmedi.";
        return null;
    }


    private async Task StartAsync(
        ApplicationDbContext db,
        Deployment deployment,
        string configJson,
        CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.DeploymentDataPath));
        var directory = Path.Combine(root, deployment.WorkspaceId.ToString("N"), deployment.Id.ToString("N"));
        Directory.CreateDirectory(directory);
        var configPath = Path.Combine(directory, "config.json");
        var databasePath = Path.Combine(directory, "paper.db");
        var logPath = Path.Combine(directory, "paper.log");
        await File.WriteAllTextAsync(configPath, configJson, cancellationToken);

        var dashboardScript = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.ScriptPath));
        if (!File.Exists(dashboardScript))
            throw new FileNotFoundException("Paper motor API scripti bulunamadı.", dashboardScript);
        if (string.IsNullOrWhiteSpace(_options.ApiKey) || _options.ApiKey.Length < 24)
            throw new InvalidOperationException("Paper motor API anahtarı güvenli uzunlukta değil.");

        var port = AllocateLoopbackPort();
        var baseUri = new Uri($"http://127.0.0.1:{port}/", UriKind.Absolute);
        var engine = new EngineInstance
        {
            WorkspaceId = deployment.WorkspaceId,
            State = EngineState.Starting,
            BaseUrl = baseUri.AbsoluteUri.TrimEnd('/'),
            DatabasePath = databasePath,
            Version = "paper-v2"
        };
        var engineApiKey = WorkspaceEngineApiKey.Derive(_options.ApiKey, deployment.WorkspaceId, engine.Id);
        db.EngineInstances.Add(engine);
        deployment.EngineInstanceId = engine.Id;
        deployment.State = DeploymentState.Starting;
        deployment.StopReason = null;
        deployment.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var startInfo = CreateDashboardStartInfo(
            dashboardScript,
            configPath,
            databasePath,
            logPath,
            port,
            deployment.WorkspaceId,
            engine.Id,
            _options);
        Process? process = null;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("Paper motor API süreci başlatılamadı.");
            var ready = await WaitForReadyAsync(process, baseUri, deployment.WorkspaceId, engineApiKey, cancellationToken);
            if (!ready)
                throw new InvalidOperationException("Paper motor API başlangıç süresi içinde hazır olmadı.");

            _runtimes[deployment.Id] = new(
                deployment.WorkspaceId,
                engine.Id,
                baseUri,
                databasePath,
                engineApiKey,
                process,
                deployment.NotificationCursorSequence);
            engine.State = EngineState.Healthy;
            engine.ProcessId = process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            engine.LastHeartbeatAt = DateTimeOffset.UtcNow;
            engine.UpdatedAt = DateTimeOffset.UtcNow;
            deployment.State = DeploymentState.Running;
            deployment.StartedAt ??= DateTimeOffset.UtcNow;
            deployment.LastHeartbeatAt = DateTimeOffset.UtcNow;
            var workspace = await db.Workspaces.SingleAsync(x => x.Id == deployment.WorkspaceId, cancellationToken);
            workspace.ActiveEngineInstanceId = engine.Id;
            workspace.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "İzole workspace paper deployment başlatıldı. WorkspaceId: {WorkspaceId}, DeploymentId: {DeploymentId}, EngineInstanceId: {EngineInstanceId}",
                deployment.WorkspaceId,
                deployment.Id,
                engine.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (process is not null)
                Stop(process);
            engine.State = EngineState.Offline;
            engine.ProcessId = null;
            engine.UpdatedAt = DateTimeOffset.UtcNow;
            deployment.State = DeploymentState.Failed;
            deployment.StopReason = $"Paper motor başlatılamadı: {exception.GetType().Name}";
            deployment.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            logger.LogError(exception, "Paper deployment başlatılamadı. DeploymentId: {DeploymentId}", deployment.Id);
        }
    }

    internal static ProcessStartInfo CreateDashboardStartInfo(
        string dashboardScript,
        string configPath,
        string databasePath,
        string logPath,
        int port,
        Guid workspaceId,
        Guid engineInstanceId,
        PythonEngineOptions options)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = options.PythonExecutable,
            WorkingDirectory = Path.GetDirectoryName(dashboardScript)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(dashboardScript);
        startInfo.ArgumentList.Add("--db");
        startInfo.ArgumentList.Add(databasePath);
        startInfo.ArgumentList.Add("--log");
        startInfo.ArgumentList.Add(logPath);
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--workspace-id");
        startInfo.ArgumentList.Add(workspaceId.ToString("D"));
        startInfo.ArgumentList.Add("--restart-delay");
        startInfo.ArgumentList.Add(Math.Clamp(options.RestartDelaySeconds, 3, 300).ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(configPath);
        startInfo.ArgumentList.Add("--supervise");
        startInfo.Environment["ALPHEON_INTERNAL_API_KEY"] = WorkspaceEngineApiKey.Derive(options.ApiKey, workspaceId, engineInstanceId);
        startInfo.Environment["ALPHEON_WORKSPACE_ID"] = workspaceId.ToString("D");
        startInfo.Environment.Remove("ALPHEON_TELEGRAM_BOT_TOKEN");
        startInfo.Environment.Remove("ALPHEON_TELEGRAM_CHAT_ID");
        startInfo.Environment["ALPHEON_NOTIFICATION_OUTBOX_ONLY"] = "1";
        startInfo.Environment["PYTHONUNBUFFERED"] = "1";
        return startInfo;
    }

    private async Task<bool> WaitForReadyAsync(
        Process process,
        Uri baseUri,
        Guid workspaceId,
        string engineApiKey,
        CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(Math.Clamp(_options.StartupTimeoutSeconds, 2, 120)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        while (!linked.IsCancellationRequested && !process.HasExited)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "internal/v1/status"));
                request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", engineApiKey);
                request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", workspaceId.ToString("D"));
                using var response = await httpClientFactory.CreateClient(PythonEngineProcessHostedService.HealthClientName)
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                if (response.IsSuccessStatusCode)
                    return true;
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), linked.Token);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                break;
            }
        }
        return false;
    }

    private static int AllocateLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task PullNotificationOutboxAsync(
        IServiceProvider services,
        Deployment deployment,
        DeploymentRuntime runtime,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                new Uri(runtime.BaseUri, $"internal/v1/notifications?limit=500&after_sequence={runtime.NotificationCursorSequence}"));
            request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", runtime.InternalApiKey);
            request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", runtime.WorkspaceId.ToString("D"));
            using var response = await httpClientFactory.CreateClient(PythonEngineProcessHostedService.HealthClientName)
                .SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return;
            var events = await response.Content.ReadFromJsonAsync<List<PaperNotification>>(cancellationToken: cancellationToken) ?? [];
            if (!PaperNotificationPage.IsValid(events, runtime.NotificationCursorSequence))
            {
                logger.LogWarning(
                    "Paper bildirim outbox sayfası sözleşmeye uymadığı için işlenmedi. WorkspaceId={WorkspaceId}, EngineInstanceId={EngineInstanceId}",
                    runtime.WorkspaceId,
                    runtime.EngineInstanceId);
                return;
            }
            var telegram = services.GetRequiredService<ITelegramIntegrationService>();
            foreach (var item in events)
            {
                await telegram.QueueEventAsync(
                    runtime.WorkspaceId,
                    $"paper:{item.EventKey}",
                    item.NotificationKind,
                    item.Message,
                    cancellationToken);
                deployment.NotificationCursorSequence = item.OutboxSequence;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogDebug(exception,
                "Paper bildirim outbox'ı bu turda okunamadı. WorkspaceId: {WorkspaceId}, EngineInstanceId: {EngineInstanceId}",
                runtime.WorkspaceId,
                runtime.EngineInstanceId);
        }
    }

    private async Task AcknowledgeNotificationOutboxAsync(
        DeploymentRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (runtime.NotificationCursorSequence <= 0 ||
            runtime.NotificationCursorSequence <= runtime.AcknowledgedNotificationCursorSequence)
            return;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                new Uri(runtime.BaseUri, $"internal/v1/notifications/ack?through_sequence={runtime.NotificationCursorSequence}"));
            request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", runtime.InternalApiKey);
            request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", runtime.WorkspaceId.ToString("D"));
            using var response = await httpClientFactory.CreateClient(PythonEngineProcessHostedService.HealthClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                logger.LogDebug(
                    "Paper bildirim outbox onayı reddedildi. WorkspaceId={WorkspaceId}, EngineInstanceId={EngineInstanceId}, Status={StatusCode}",
                    runtime.WorkspaceId,
                    runtime.EngineInstanceId,
                    (int)response.StatusCode);
            else
                runtime.AcknowledgedNotificationCursorSequence = runtime.NotificationCursorSequence;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogDebug(
                "Paper bildirim outbox onayı bu turda tamamlanamadı. WorkspaceId={WorkspaceId}, EngineInstanceId={EngineInstanceId}, Hata={ErrorType}",
                runtime.WorkspaceId,
                runtime.EngineInstanceId,
                exception.GetType().Name);
        }
    }

    private async Task QueueDuePerformanceSummariesAsync(
        IServiceProvider services,
        ApplicationDbContext db,
        Deployment deployment,
        DeploymentRuntime runtime,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (runtime.SummaryCheckAfter > now) return;
        runtime.SummaryCheckAfter = now.AddMinutes(15);
        try
        {
            var workspace = await db.Workspaces.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == runtime.WorkspaceId && x.IsActive && x.ActiveEngineInstanceId == runtime.EngineInstanceId)
                .Select(x => new { x.TimeZoneId })
                .SingleOrDefaultAsync(cancellationToken);
            if (workspace is null) return;
            var entitlements = services.GetRequiredService<IEntitlementService>();
            if (!await entitlements.HasFeatureAsync(runtime.WorkspaceId, PlanFeature.Telegram, cancellationToken)) return;
            var connected = await db.TelegramConnections.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => x.WorkspaceId == runtime.WorkspaceId &&
                    (x.State == TelegramConnectionState.Active || x.State == TelegramConnectionState.MutedByPlan), cancellationToken);
            if (!connected) return;

            var kinds = new[] { NotificationPreferenceKeys.DailySummary, NotificationPreferenceKeys.WeeklySummary };
            var preferences = await db.NotificationPreferences.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == runtime.WorkspaceId && kinds.Contains(x.Key))
                .ToDictionaryAsync(x => x.Key, StringComparer.Ordinal, cancellationToken);
            var telegram = services.GetRequiredService<ITelegramIntegrationService>();
            foreach (var kind in kinds)
            {
                preferences.TryGetValue(kind, out var preference);
                if (!TelegramIntegrationService.IsNotificationEnabled(kind, preference?.Enabled)) continue;
                var period = TelegramPerformanceSummaryPolicy.LatestCompleted(
                    kind,
                    preference?.TimeZoneId ?? workspace.TimeZoneId,
                    now);
                var eventExists = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(x => x.WorkspaceId == runtime.WorkspaceId && x.EventKey == period.EventKey, cancellationToken);
                if (eventExists) continue;
                var summary = await ReadPerformancePeriodAsync(runtime, period, cancellationToken);
                if (!ValidPerformanceSummary(summary, period)) continue;
                await telegram.QueueEventAsync(
                    runtime.WorkspaceId,
                    period.EventKey,
                    kind,
                    TelegramPerformanceSummaryPolicy.FormatMessage(period, summary!),
                    cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            runtime.SummaryCheckAfter = now.AddMinutes(1);
            logger.LogWarning("Telegram performans özeti hazırlanamadı. WorkspaceId={WorkspaceId}, DeploymentId={DeploymentId}, Hata={ErrorType}",
                runtime.WorkspaceId, deployment.Id, exception.GetType().Name);
        }
    }

    private async Task<PerformancePeriodDto?> ReadPerformancePeriodAsync(
        DeploymentRuntime runtime,
        TelegramPerformanceSummaryPeriod period,
        CancellationToken cancellationToken)
    {
        var from = Uri.EscapeDataString(period.StartUtc.ToString("O"));
        var to = Uri.EscapeDataString(period.EndUtc.ToString("O"));
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(runtime.BaseUri, $"internal/v1/performance-period?from={from}&to={to}"));
        request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", runtime.InternalApiKey);
        request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", runtime.WorkspaceId.ToString("D"));
        using var response = await httpClientFactory.CreateClient(PythonEngineProcessHostedService.HealthClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PerformancePeriodDto>(cancellationToken: cancellationToken);
    }

    internal static bool ValidPerformanceSummary(
        PerformancePeriodDto? summary,
        TelegramPerformanceSummaryPeriod period) =>
        summary is not null &&
        summary.PeriodStart == period.StartUtc &&
        summary.PeriodEnd == period.EndUtc &&
        summary.Trades >= 0 &&
        summary.ClosedTrades >= 0 &&
        summary.ClosedTrades <= summary.Trades &&
        summary.MaxDrawdown is >= 0 and <= 1 &&
        !string.IsNullOrWhiteSpace(summary.SettlementAsset) &&
        summary.SettlementAsset.Length <= 16 &&
        summary.SymbolContributions is not null &&
        summary.SymbolContributions.Count <= 5 &&
        summary.SymbolContributions.All(x => !string.IsNullOrWhiteSpace(x.Symbol) && x.Symbol.Length <= 32);

    private static async Task MarkEngineStoppedAndSelectFallbackAsync(
        ApplicationDbContext db,
        DeploymentRuntime runtime,
        CancellationToken cancellationToken)
    {
        var engine = await db.EngineInstances.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == runtime.EngineInstanceId && x.WorkspaceId == runtime.WorkspaceId, cancellationToken);
        if (engine is not null)
        {
            engine.State = EngineState.Stopped;
            engine.ProcessId = null;
            engine.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await SelectFallbackIfActiveAsync(db, runtime.WorkspaceId, runtime.EngineInstanceId, cancellationToken);
    }

    private static async Task EnforceWorkerLimitsAsync(
        ApplicationDbContext db,
        CancellationToken cancellationToken)
    {
        var activeStates = new[]
        {
            DeploymentState.Ready,
            DeploymentState.Starting,
            DeploymentState.Running,
            DeploymentState.Paused
        };
        var active = await db.Deployments.IgnoreQueryFilters()
            .Where(x => x.Mode == DeploymentMode.Paper && activeStates.Contains(x.State))
            .OrderByDescending(x => x.StartedAt)
            .ThenByDescending(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
        if (active.Count == 0)
            return;

        var now = DateTimeOffset.UtcNow;
        var paperLimit = await db.SubscriptionPlans
            .Where(x => x.Code == "PAPER")
            .Select(x => x.MaxWorkers)
            .SingleAsync(cancellationToken);
        foreach (var group in active.GroupBy(x => x.WorkspaceId))
        {
            var maxWorkers = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
                .Where(x => x.WorkspaceId == group.Key)
                .OrderByEffectivePriority()
                .Select(x => (int?)x.Plan!.MaxWorkers)
                .FirstOrDefaultAsync(cancellationToken) ?? paperLimit;
            foreach (var excess in group.Skip(Math.Max(0, maxWorkers)))
            {
                excess.State = DeploymentState.Stopped;
                excess.StopReason = "Abonelik planının aktif worker sınırı uygulandı.";
                excess.UpdatedAt = now;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SelectFallbackIfActiveAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        Guid stoppedEngineId,
        CancellationToken cancellationToken)
    {
        var workspace = await db.Workspaces.SingleOrDefaultAsync(x => x.Id == workspaceId, cancellationToken);
        if (workspace?.ActiveEngineInstanceId != stoppedEngineId)
            return;
        workspace.ActiveEngineInstanceId = await db.EngineInstances.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.Id != stoppedEngineId && x.State == EngineState.Healthy)
            .OrderByDescending(x => x.LastHeartbeatAt)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        workspace.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        process.Dispose();
    }

}

internal sealed record PaperNotification(
    [property: JsonPropertyName("outbox_sequence")] long OutboxSequence,
    [property: JsonPropertyName("event_key")] string EventKey,
    [property: JsonPropertyName("notification_kind")] string NotificationKind,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt);

internal static class PaperNotificationPage
{
    internal static bool IsValid(IReadOnlyList<PaperNotification> events, long afterSequence)
    {
        var previous = afterSequence;
        foreach (var item in events)
        {
            if (item.OutboxSequence <= previous ||
                string.IsNullOrWhiteSpace(item.EventKey) || item.EventKey.Length > 154 ||
                !NotificationPreferenceKeys.Defaults.ContainsKey(item.NotificationKind) ||
                string.IsNullOrWhiteSpace(item.Message) || item.Message.Length > 3500)
                return false;
            previous = item.OutboxSequence;
        }
        return true;
    }
}
