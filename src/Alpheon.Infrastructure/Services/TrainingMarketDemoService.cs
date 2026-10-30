using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Infrastructure.Services;

// Anonymous, read-only public data. Separate from workspace credentials, SQL and trading workers.
public sealed class TrainingMarketDemoService(IHttpClientFactory clients, string python, string script) : ITrainingMarketDemoService, IDisposable
{
    public const string ClientName = "TrainingPublicMarket";
    public const string Source = "https://data-api.binance.vision/api/v3/klines";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 24 });
    private readonly SemaphoreSlim gate = new(1, 1);
    private DateTimeOffset nextAllowed;

    public async Task<TrainingMarketResult> RunAsync(TrainingMarketRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        if (cache.TryGetValue(request, out TrainingMarketResult? hit)) return hit!;
        if (!await gate.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("Eğitim motoru başka bir örneği hazırlıyor. Biraz sonra yeniden deneyin.");
        try
        {
            if (DateTimeOffset.UtcNow < nextAllowed)
                throw new InvalidOperationException("Yeni veri isteği için birkaç saniye bekleyin.");
            nextAllowed = DateTimeOffset.UtcNow.AddSeconds(5);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var token = timeout.Token;
            var start = new DateTimeOffset(request.StartDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var end = start.AddDays(request.Days);
            var key = $"candles:{request.Symbol}:{request.StartDate:yyyy-MM-dd}:{request.Days}";
            if (!cache.TryGetValue(key, out MarketSnapshot? snapshot))
            {
                var klines = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var symbol in new[] { request.Symbol, "BTCUSDT" }.Distinct())
                {
                    var url = $"{Source}?symbol={symbol}&interval=4h&startTime={start.AddHours(-2000).ToUnixTimeMilliseconds()}&endTime={end.ToUnixTimeMilliseconds() - 1}&limit=1000";
                    using var client = clients.CreateClient(ClientName);
                    using var response = await client.GetAsync(url, token);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("Piyasa veri kaynağına erişilemiyor. Gerçek veri alınmadı; daha sonra yeniden deneyin.");
                    var body = await response.Content.ReadAsStringAsync(token);
                    if (body.Length > 400_000) throw new InvalidDataException("Piyasa veri yanıtı beklenen boyutu aşıyor.");
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() != 500 + request.Days * 6)
                        throw new InvalidDataException("Ön hazırlık veya dönem mumları eksik; sonuç üretilmedi.");
                    klines.Add(symbol, document.RootElement.Clone());
                }
                var raw = JsonSerializer.Serialize(klines, Json);
                snapshot = new(klines, DateTimeOffset.UtcNow, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw))));
            }
            var input = JsonSerializer.Serialize(new { request, klines = snapshot!.Klines }, Json);
            var info = new ProcessStartInfo(python) { RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(script)! };
            info.ArgumentList.Add(script);
            info.Environment["PYTHONIOENCODING"] = "utf-8";
            using var process = new Process { StartInfo = info };
            if (!File.Exists(script)) throw new InvalidOperationException("Eğitim motoru dosyası bu sunucuda bulunamadı.");
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("Python eğitim motoru başlatılamadı. Sunucu Python yapılandırmasını kontrol edin."); }
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(token);
                var stderr = process.StandardError.ReadToEndAsync(token);
                await process.StandardInput.WriteAsync(input.AsMemory(), token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(token);
                var output = await stdout;
                await stderr; // Drain, but don't expose internal process diagnostics to anonymous users.
                if (process.ExitCode != 0 || output.Length > 1_000_000)
                    throw new InvalidDataException("Mum kalitesi veya motor doğrulaması başarısız; sonuç üretilmedi.");
                var evidence = JsonSerializer.Deserialize<EngineEvidence>(output, Json)
                    ?? throw new InvalidDataException("Eğitim motoru kanıt üretmedi.");
                var result = new TrainingMarketResult(request, snapshot.FetchedAt, Source, snapshot.Hash,
                    500 + request.Days * 6, evidence.Candles, evidence.Backtest, evidence.Normal, evidence.Costs, evidence.ConfigHash, input);
                cache.Set(key, snapshot, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(30)));
                cache.Set(request, result, new MemoryCacheEntryOptions().SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(30)));
                return result;
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        catch (HttpRequestException) { throw new InvalidOperationException("Piyasa verisi alınamadı. Bağlantıyı kontrol edip yeniden deneyin."); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException("Veri veya motor süre sınırını aştı. Yeniden deneyin."); }
        finally { gate.Release(); }
    }

    private static void Validate(TrainingMarketRequest request)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (request.Symbol is not ("BTCUSDT" or "ETHUSDT" or "SOLUSDT") || request.Days is not (7 or 14 or 30) ||
            request.RiskPercent is not (.5m or 1m or 1.5m) || request.StartDate < new DateOnly(2020, 6, 1) || request.StartDate > today.AddDays(-request.Days))
            throw new InvalidOperationException("BTC, ETH veya SOL; 7, 14 veya 30 kapanmış geçmiş gün ve geçerli risk seçin. En erken tarih 01.06.2020 UTC.");
    }
    public void Dispose() { cache.Dispose(); gate.Dispose(); }
    private sealed record MarketSnapshot(Dictionary<string, JsonElement> Klines, DateTimeOffset FetchedAt, string Hash);
    private sealed record EngineEvidence(TrainingMarketScenario Backtest, TrainingMarketScenario Normal,
        TrainingMarketScenario Costs, string ConfigHash, IReadOnlyList<TrainingMarketCandle> Candles);
}

public static class TrainingMarketDemoRegistration
{
    public static IServiceCollection AddAlpheonTrainingMarketDemo(this IServiceCollection services, IConfiguration configuration, string contentRoot)
    {
        services.AddHttpClient(TrainingMarketDemoService.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        var python = configuration["PythonEngine:PythonExecutable"] ?? "python";
        var script = Path.GetFullPath(Path.Combine(contentRoot, configuration["TrainingDemo:ScriptPath"] ?? "../../training_demo_job.py"));
        services.AddSingleton<ITrainingMarketDemoService>(provider => new TrainingMarketDemoService(provider.GetRequiredService<IHttpClientFactory>(), python, script));
        return services;
    }
}
