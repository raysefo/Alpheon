using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Engine;

public sealed class PythonEngineProcessHostedService(
    IHostEnvironment environment,
    IOptions<PythonEngineOptions> options,
    IHttpClientFactory httpClientFactory,
    ILogger<PythonEngineProcessHostedService> logger) : BackgroundService
{
    internal const string HealthClientName = "PythonEngineStartup";

    private readonly object _processLock = new();
    private Process? _ownedProcess;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.AutoStart)
        {
            logger.LogDebug("Python motoru otomatik başlatma kapalı.");
            return;
        }

        if (!TryGetLoopbackBaseUri(settings.BaseUrl, out var baseUri))
        {
            logger.LogError("PythonEngine:BaseUrl yalnızca geçerli bir loopback HTTP adresi olabilir: {BaseUrl}", settings.BaseUrl);
            return;
        }

        ProbeState initialProbe;
        try
        {
            initialProbe = await ProbeAsync(baseUri, settings.ApiKey, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        if (initialProbe == ProbeState.Ready)
        {
            logger.LogInformation("Python motor API zaten hazır: {BaseUrl}", baseUri);
            await WaitForShutdownAsync(stoppingToken);
            return;
        }
        if (initialProbe != ProbeState.Unreachable)
        {
            logger.LogError(
                "Python motor portu yanıt veriyor ancak Alpheon API doğrulanamadı ({State}). İkinci süreç başlatılmadı: {BaseUrl}",
                initialProbe,
                baseUri);
            return;
        }

        var startInfo = CreateStartInfo(settings, environment.ContentRootPath);
        if (!File.Exists(startInfo.ArgumentList[0]))
        {
            logger.LogError("Python motor scripti bulunamadı: {ScriptPath}", startInfo.ArgumentList[0]);
            return;
        }

        Process? process = null;
        try
        {
            process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, eventArgs) =>
            {
                if (!string.IsNullOrWhiteSpace(eventArgs.Data))
                    logger.LogDebug("Python motor: {Message}", eventArgs.Data);
            };
            process.ErrorDataReceived += (_, eventArgs) =>
            {
                if (!string.IsNullOrWhiteSpace(eventArgs.Data))
                    logger.LogWarning("Python motor: {Message}", eventArgs.Data);
            };
            if (!process.Start())
                throw new InvalidOperationException("Python süreci başlatılamadı.");
            lock (_processLock)
                _ownedProcess = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            logger.LogError(exception, "Python motor süreci başlatılamadı. PythonExecutable={PythonExecutable}", settings.PythonExecutable);
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception cleanupException) when (cleanupException is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    logger.LogDebug(cleanupException, "Başlatılamayan Python süreci temizlenemedi.");
                }
                process.Dispose();
                lock (_processLock)
                    _ownedProcess = null;
            }
            return;
        }

        var ready = await WaitForReadyAsync(process, baseUri, settings, stoppingToken);
        if (!ready)
        {
            if (!stoppingToken.IsCancellationRequested)
                logger.LogError("Python motor API başlangıç süresi içinde hazır olmadı: {BaseUrl}", baseUri);
            await StopOwnedProcessAsync(baseUri, settings, CancellationToken.None);
            return;
        }

        logger.LogInformation("Python motor API otomatik başlatıldı: {BaseUrl} (PID={ProcessId})", baseUri, process.Id);
        try
        {
            await process.WaitForExitAsync(stoppingToken);
            if (!stoppingToken.IsCancellationRequested)
                logger.LogError("Python motor süreci beklenmedik biçimde kapandı. ExitCode={ExitCode}", process.ExitCode);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        var settings = options.Value;
        if (TryGetLoopbackBaseUri(settings.BaseUrl, out var baseUri))
            await StopOwnedProcessAsync(baseUri, settings, cancellationToken);
    }

    internal static ProcessStartInfo CreateStartInfo(PythonEngineOptions settings, string contentRootPath)
    {
        var scriptPath = ResolvePath(contentRootPath, settings.ScriptPath);
        var databasePath = ResolvePath(contentRootPath, settings.DatabasePath);
        var logPath = ResolvePath(contentRootPath, settings.LogPath);
        var startInfo = new ProcessStartInfo
        {
            FileName = settings.PythonExecutable,
            WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? contentRootPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("--db");
        startInfo.ArgumentList.Add(databasePath);
        startInfo.ArgumentList.Add("--log");
        startInfo.ArgumentList.Add(logPath);
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(new Uri(settings.BaseUrl).Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--restart-delay");
        startInfo.ArgumentList.Add(Math.Clamp(settings.RestartDelaySeconds, 3, 300).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (Guid.TryParse(settings.WorkspaceId, out var workspaceId))
        {
            startInfo.ArgumentList.Add("--workspace-id");
            startInfo.ArgumentList.Add(workspaceId.ToString("D"));
        }
        if (settings.SuperviseWorker)
            startInfo.ArgumentList.Add("--supervise");
        startInfo.Environment["ALPHEON_INTERNAL_API_KEY"] = settings.ApiKey;
        startInfo.Environment.Remove("ALPHEON_TELEGRAM_BOT_TOKEN");
        startInfo.Environment.Remove("ALPHEON_TELEGRAM_CHAT_ID");
        startInfo.Environment["ALPHEON_NOTIFICATION_OUTBOX_ONLY"] = "1";
        startInfo.Environment["PYTHONUNBUFFERED"] = "1";
        return startInfo;
    }

    internal static string ResolvePath(string contentRootPath, string configuredPath) =>
        Path.GetFullPath(Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(contentRootPath, configuredPath));

    private async Task<bool> WaitForReadyAsync(
        Process process,
        Uri baseUri,
        PythonEngineOptions settings,
        CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(settings.StartupTimeoutSeconds, 2, 120)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        while (!linked.IsCancellationRequested && !process.HasExited)
        {
            try
            {
                if (await ProbeAsync(baseUri, settings.ApiKey, linked.Token) == ProbeState.Ready)
                    return true;
                await Task.Delay(TimeSpan.FromMilliseconds(250), linked.Token);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                break;
            }
        }
        return false;
    }

    private async Task StopOwnedProcessAsync(Uri baseUri, PythonEngineOptions settings, CancellationToken cancellationToken)
    {
        Process? process;
        lock (_processLock)
        {
            process = _ownedProcess;
            _ownedProcess = null;
        }
        if (process is null)
            return;

        try
        {
            if (!process.HasExited && settings.SuperviseWorker)
            {
                using var request = CreateRequest(HttpMethod.Post, new Uri(baseUri, "internal/v1/engine/stop"), settings.ApiKey);
                using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                stopTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await httpClientFactory.CreateClient(HealthClientName)
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stopTimeout.Token);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogDebug(exception, "Python worker için güvenli durdurma çağrısı tamamlanamadı.");
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(settings.ShutdownTimeoutSeconds, 2, 30)));
                await process.WaitForExitAsync(timeout.Token);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            logger.LogWarning(exception, "Python motor süreci kapanırken hata oluştu. PID={ProcessId}", process.Id);
        }
        finally
        {
            process.Dispose();
        }
    }

    private async Task<ProbeState> ProbeAsync(Uri baseUri, string apiKey, CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest(HttpMethod.Get, new Uri(baseUri, "internal/v1/status"), apiKey);
            using var response = await httpClientFactory.CreateClient(HealthClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
                return ProbeState.Ready;
            return response.StatusCode == HttpStatusCode.Unauthorized
                ? ProbeState.Unauthorized
                : ProbeState.Responding;
        }
        catch (HttpRequestException)
        {
            return await IsTcpEndpointOccupiedAsync(baseUri, cancellationToken)
                ? ProbeState.InvalidResponse
                : ProbeState.Unreachable;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ProbeState.Unreachable;
        }
    }

    internal static async Task<bool> IsTcpEndpointOccupiedAsync(Uri baseUri, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(750));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(baseUri.Host, baseUri.Port, timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string apiKey)
    {
        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.TryAddWithoutValidation("X-Alpheon-Internal-Key", apiKey);
        return request;
    }

    private static bool TryGetLoopbackBaseUri(string value, out Uri baseUri)
    {
        if (Uri.TryCreate(value.TrimEnd('/') + '/', UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttp
            && parsed.IsLoopback)
        {
            baseUri = parsed;
            return true;
        }
        baseUri = null!;
        return false;
    }

    private static async Task WaitForShutdownAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private enum ProbeState
    {
        Unreachable,
        Ready,
        Unauthorized,
        Responding,
        InvalidResponse
    }
}
