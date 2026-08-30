using System.Net.Http.Json;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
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
    public int StartupTimeoutSeconds { get; set; } = 20;
    public int ShutdownTimeoutSeconds { get; set; } = 8;
    public int RestartDelaySeconds { get; set; } = 15;
    public string ApiKeyFilePath { get; set; } = "App_Data/PythonEngine/api-key";
}

public sealed class PythonEngineClient(
    HttpClient httpClient,
    IOptions<PythonEngineOptions> options,
    ILogger<PythonEngineClient> logger) : IEngineClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };
    private readonly PythonEngineOptions _options = options.Value;

    public Task<BotHealthDto?> GetStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<BotHealthDto>("/internal/v1/status", cancellationToken);
    public Task<UniverseSnapshotDto?> GetUniverseAsync(CancellationToken cancellationToken = default) =>
        GetAsync<UniverseSnapshotDto>("/internal/v1/universe", cancellationToken);
    public async Task<IReadOnlyList<SignalEvaluationDto>> GetSignalsAsync(int limit = 100, CancellationToken cancellationToken = default) =>
        await GetAsync<List<SignalEvaluationDto>>($"/internal/v1/signals?limit={Math.Clamp(limit, 1, 500)}", cancellationToken) ?? [];
    public async Task<IReadOnlyList<PositionDto>> GetPositionsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<PositionDto>>("/internal/v1/positions", cancellationToken) ?? [];
    public async Task<IReadOnlyList<TradeDto>> GetTradesAsync(int limit = 100, CancellationToken cancellationToken = default) =>
        await GetAsync<List<TradeDto>>($"/internal/v1/trades?limit={Math.Clamp(limit, 1, 500)}", cancellationToken) ?? [];
    public Task<PerformanceDto?> GetPerformanceAsync(CancellationToken cancellationToken = default) =>
        GetAsync<PerformanceDto>("/internal/v1/performance", cancellationToken);
    public Task<StrategyComparisonDto?> GetStrategyComparisonAsync(CancellationToken cancellationToken = default) =>
        GetAsync<StrategyComparisonDto>("/internal/v1/strategy-comparison", cancellationToken);
    public Task<ReadinessDto?> GetReadinessAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ReadinessDto>("/internal/v1/readiness", cancellationToken);

    public async Task<EngineCommandResultDto> SendCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        if (command is not ("start" or "stop" or "restart"))
            return new(false, "Geçersiz motor komutu.", "unknown");
        try
        {
            using var request = CreateRequest(HttpMethod.Post, $"/internal/v1/engine/{command}");
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new(false, $"Motor servisi {(int)response.StatusCode} yanıtı verdi.", "offline");
            return await response.Content.ReadFromJsonAsync<EngineCommandResultDto>(JsonOptions, cancellationToken)
                ?? new(false, "Motor servisi boş yanıt verdi.", "unknown");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Python motor komutu gönderilemedi: {Command}", command);
            return new(false, "Python motoruna ulaşılamadı.", "offline");
        }
    }

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var request = CreateRequest(HttpMethod.Get, path);
                using var response = await httpClient.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
            }
            catch (Exception ex) when (attempt == 1 && ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogDebug(ex, "Python motor isteği tekrar denenecek: {Path}", path);
                await Task.Delay(150, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                logger.LogWarning(ex, "Python motor verisi okunamadı: {Path}", path);
                return default;
            }
        }
        return default;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var baseUri = new Uri(_options.BaseUrl.TrimEnd('/') + '/', UriKind.Absolute);
        var request = new HttpRequestMessage(method, new Uri(baseUri, path.TrimStart('/')));
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", _options.ApiKey);
        return request;
    }
}
