using System.Text.Json;
using Alpheon.Application;

namespace Alpheon.Infrastructure.Services;

public sealed class PriceAlertMarketClient(IHttpClientFactory clients, TimeProvider clock)
{
    public const string HttpClientName = "AlpheonPriceAlerts";
    private readonly SemaphoreSlim metadataGate = new(1, 1);
    private readonly Dictionary<string, (decimal Tick, DateTimeOffset Expires)> ticks = new(StringComparer.Ordinal);
    private DateTimeOffset quotaUntil;
    private readonly object sync = new();

    public async Task<decimal> TickSizeAsync(string symbol, CancellationToken token = default)
    {
        if (!MarketFlowSymbols.IsSupported(symbol)) throw new ArgumentException("Desteklenmeyen coin çifti.");
        await metadataGate.WaitAsync(token);
        try
        {
            if (ticks.TryGetValue(symbol, out var cached) && cached.Expires > clock.GetUtcNow()) return cached.Tick;
            using var json = await ReadAsync("/fapi/v1/exchangeInfo", 4_000_000, token);
            var tick = MarketPriceMetadata.TickSize(json.RootElement, symbol);
            ticks[symbol] = (tick, clock.GetUtcNow().AddHours(1));
            return tick;
        }
        finally { metadataGate.Release(); }
    }

    private async Task<JsonDocument> ReadAsync(string path, int limit, CancellationToken token)
    {
        lock (sync) if (quotaUntil > clock.GetUtcNow()) throw new HttpRequestException("Piyasa istek sınırı bekleniyor.");
        using var client = clients.CreateClient(HttpClientName);
        using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)response.StatusCode is 429 or 418)
        {
            var now = clock.GetUtcNow();
            var until = now.Add(response.Headers.RetryAfter?.Delta ??
                (response.Headers.RetryAfter?.Date - now) ?? TimeSpan.FromSeconds(60));
            lock (sync) quotaUntil = until > now.AddSeconds(3) ? until : now.AddSeconds(3);
        }
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Fiyat yanıtı çok büyük.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > limit) throw new InvalidDataException("Fiyat yanıtı çok büyük.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), token);
        }
        return JsonDocument.Parse(buffer.ToArray());
    }
}

internal sealed record PriceObservation(long Id, decimal Price, DateTimeOffset At, DateTimeOffset ReceivedAt);
