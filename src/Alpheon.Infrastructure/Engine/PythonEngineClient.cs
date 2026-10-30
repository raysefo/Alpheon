using System.Net.Http.Json;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Engine;

public sealed class PythonEngineOptions
{
    public const string SectionName = "PythonEngine";
    public string BaseUrl { get; set; } = "http://127.0.0.1:8765";
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 8;
    public bool AutoStart { get; set; }
    public bool SuperviseWorker { get; set; }
    public string PythonExecutable { get; set; } = "python";
    public string ScriptPath { get; set; } = "../../dashboard.py";
    public string DatabasePath { get; set; } = "../../paper_v2.db";
    public string LogPath { get; set; } = "../../paper_bot.log";
    public string WorkspaceId { get; set; } = string.Empty;
    public int StartupTimeoutSeconds { get; set; } = 20;
    public int ShutdownTimeoutSeconds { get; set; } = 8;
    public int RestartDelaySeconds { get; set; } = 15;
    public string BacktestScriptPath { get; set; } = "../../strategy_job.py";
    public string BacktestArtifactsPath { get; set; } = "App_Data/Backtests";
    public int BacktestTimeoutMinutes { get; set; } = 60;
    public string PaperScriptPath { get; set; } = "../../bot_dry_run.py";
    public string DeploymentDataPath { get; set; } = "App_Data/Deployments";
    public string ApiKeyFilePath { get; set; } = "App_Data/PythonEngine/api-key";
    public TelegramOptions Telegram { get; set; } = new();
}

public sealed class TelegramOptions
{
    public string BotToken { get; set; } = string.Empty;
    public string BotUsername { get; set; } = string.Empty;
    public string WebhookSecret { get; set; } = string.Empty;
    public string ApiBaseUrl { get; set; } = "https://api.telegram.org/";
}

public sealed class PythonEngineClient(
    HttpClient httpClient,
    IOptions<PythonEngineOptions> options,
    IWorkspaceExecutionContextAccessor executionContexts,
    IEngineRouteResolver routes,
    IEntitlementService entitlements,
    IAuditWriter audit,
    IDbContextFactory<ApplicationDbContext> dbFactory,
    ILogger<PythonEngineClient> logger) : IEngineClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };
    private readonly PythonEngineOptions _options = options.Value;

    public Task<BotHealthDto?> GetStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<BotHealthDto>("/internal/v1/status", PlanFeature.PaperTrading, cancellationToken);
    public Task<UniverseSnapshotDto?> GetUniverseAsync(CancellationToken cancellationToken = default) =>
        GetAsync<UniverseSnapshotDto>("/internal/v1/universe", PlanFeature.PaperTrading, cancellationToken);
    public async Task<IReadOnlyList<SignalEvaluationDto>> GetSignalsAsync(int limit = 100, CancellationToken cancellationToken = default) =>
        await GetAsync<List<SignalEvaluationDto>>($"/internal/v1/signals?limit={Math.Clamp(limit, 1, 500)}", PlanFeature.PaperTrading, cancellationToken) ?? [];
    public async Task<IReadOnlyList<PositionDto>> GetPositionsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<PositionDto>>("/internal/v1/positions", PlanFeature.PaperTrading, cancellationToken) ?? [];
    public async Task<IReadOnlyList<TradeDto>> GetTradesAsync(int limit = 100, CancellationToken cancellationToken = default) =>
        await GetAsync<List<TradeDto>>($"/internal/v1/trades?limit={Math.Clamp(limit, 1, 500)}", PlanFeature.PaperTrading, cancellationToken) ?? [];
    public async Task<IReadOnlyList<EquityPointDto>> GetEquityAsync(int limit = 500, CancellationToken cancellationToken = default) =>
        await GetAsync<List<EquityPointDto>>($"/internal/v1/equity?limit={Math.Clamp(limit, 1, 500)}", PlanFeature.PaperTrading, cancellationToken) ?? [];
    public async Task<IReadOnlyList<CandleDto>> GetCandlesAsync(string symbol, int limit = 200, CancellationToken cancellationToken = default)
    {
        var normalized = TradingPairNormalizer.Normalize(symbol).Replace("/", string.Empty, StringComparison.Ordinal);
        return await GetAsync<List<CandleDto>>($"/internal/v1/candles?symbol={Uri.EscapeDataString(normalized)}&limit={Math.Clamp(limit, 20, 10_000)}", PlanFeature.PaperTrading, cancellationToken) ?? [];
    }
    public Task<PerformanceDto?> GetPerformanceAsync(CancellationToken cancellationToken = default) =>
        GetAsync<PerformanceDto>("/internal/v1/performance", PlanFeature.PaperTrading, cancellationToken);
    public Task<StrategyComparisonDto?> GetStrategyComparisonAsync(CancellationToken cancellationToken = default) =>
        GetAsync<StrategyComparisonDto>("/internal/v1/strategy-comparison", PlanFeature.StrategyLab, cancellationToken);
    public Task<ReadinessDto?> GetReadinessAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ReadinessDto>("/internal/v1/readiness", PlanFeature.StrategyLab, cancellationToken);
    public Task<EngineSettingsDto?> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<EngineSettingsDto>("/internal/v1/settings", PlanFeature.PaperTrading, cancellationToken);

    public Task<EngineCommandResultDto> SetRiskPerTradeAsync(decimal riskPerTrade, CancellationToken cancellationToken = default) =>
        PostAsync("/internal/v1/engine/risk", new { risk_per_trade = riskPerTrade }, PlanFeature.PaperTrading, "engine.risk.changed", cancellationToken);

    public Task<EngineCommandResultDto> TestTelegramAsync(CancellationToken cancellationToken = default) =>
        PostAsync("/internal/v1/engine/telegram-test", new { }, PlanFeature.Telegram, "telegram.test.requested", cancellationToken, ownerOrAdmin: true);

    public async Task<EngineCommandResultDto> SendCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        if (command is not ("start" or "stop" or "restart"))
            return new(false, "Geçersiz motor komutu.", "unknown");
        return await PostAsync($"/internal/v1/engine/{command}", new { }, PlanFeature.PaperTrading,
            $"engine.{command}", cancellationToken);
    }

    private async Task<EngineCommandResultDto> PostAsync(
        string path,
        object payload,
        PlanFeature feature,
        string auditAction,
        CancellationToken cancellationToken,
        bool ownerOrAdmin = false)
    {
        WorkspaceExecutionContext? execution = null;
        try
        {
            var resolvedContext = await ResolveAsync(feature, cancellationToken, write: true, ownerOrAdmin: ownerOrAdmin);
            execution = resolvedContext.Execution;
            var route = resolvedContext.Route;
            using var request = CreateRequest(HttpMethod.Post, path, execution, route);
            request.Content = JsonContent.Create(payload, options: JsonOptions);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            var result = await response.Content.ReadFromJsonAsync<EngineCommandResultDto>(JsonOptions, cancellationToken);
            var resolved = result ?? new(false, "Motor servisi boş yanıt verdi.", "unknown");
            await audit.WriteAsync(execution.WorkspaceId, execution.UserId, auditAction,
                $"engine:{route.EngineInstanceId:N}", new { resolved.Succeeded, resolved.State, StatusCode = (int)response.StatusCode }, cancellationToken);
            return resolved;
        }
        catch (UnauthorizedAccessException ex)
        {
            logger.LogInformation(ex, "Motor işlemi plan veya çalışma alanı yetkisi nedeniyle reddedildi: {Path}", path);
            return new(false, ex.Message, "blocked");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Python motor ayarı gönderilemedi: {Path}", path);
            if (execution is not null)
                await audit.WriteAsync(execution.WorkspaceId, execution.UserId, auditAction, "engine:unresolved",
                    new { Succeeded = false, Error = ex.GetType().Name }, CancellationToken.None);
            var message = ex is InvalidOperationException
                ? "Motor işlemi şu anda tamamlanamadı. Paper motoru durumunu kontrol edip tekrar deneyin."
                : "Python motoruna ulaşılamadı.";
            return new(false, message, "offline");
        }
    }

    private async Task<T?> GetAsync<T>(string path, PlanFeature feature, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var (execution, route) = await ResolveAsync(feature, cancellationToken);
                using var request = CreateRequest(HttpMethod.Get, path, execution, route);
                using var response = await httpClient.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
            }
            catch (Exception ex) when (attempt == 1 && ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogDebug(ex, "Python motor isteği tekrar denenecek: {Path}", path);
                await Task.Delay(150, cancellationToken);
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogInformation(ex, "Motor verisi plan veya çalışma alanı yetkisi nedeniyle reddedildi: {Path}", path);
                return default;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Python motor verisi okunamadı: {Path}", path);
                return default;
            }
        }
        return default;
    }

    private async Task<(WorkspaceExecutionContext Execution, WorkspaceEngineRoute Route)> ResolveAsync(
        PlanFeature feature,
        CancellationToken cancellationToken,
        bool write = false,
        bool ownerOrAdmin = false)
    {
        var execution = await executionContexts.RequireAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var currentRole = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(item => item.WorkspaceId == execution.WorkspaceId && item.UserId == execution.UserId && item.IsActive)
            .Select(item => (WorkspaceRole?)item.Role)
            .SingleOrDefaultAsync(cancellationToken);
        if (currentRole is null)
            throw new UnauthorizedAccessException("Bu motor işlemi için güncel çalışma alanı üyeliğiniz yok.");
        var resolvedRole = currentRole.Value;
        if (write && !WorkspaceRolePermissions.CanWrite(resolvedRole) ||
            ownerOrAdmin && !WorkspaceRolePermissions.CanManage(resolvedRole))
            throw new UnauthorizedAccessException("Bu motor işlemi için güncel çalışma alanı yetkiniz yok.");
        await entitlements.RequireFeatureAsync(execution.WorkspaceId, feature, cancellationToken);
        var route = await routes.ResolveAsync(execution.WorkspaceId, cancellationToken);
        return (execution with { Role = resolvedRole }, route);
    }

    private HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        WorkspaceExecutionContext execution,
        WorkspaceEngineRoute route)
    {
        var request = new HttpRequestMessage(method, new Uri(route.BaseUri, path.TrimStart('/')));
        var routeKey = WorkspaceEngineApiKey.Derive(_options.ApiKey, execution.WorkspaceId, route.EngineInstanceId);
        request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", routeKey);
        request.Headers.TryAddWithoutValidation("X-Alpheon-Workspace-Id", execution.WorkspaceId.ToString("D"));
        return request;
    }
}
