using System.Globalization;
using System.Text.Json;

namespace Alpheon.Infrastructure.Services;

internal static class MarketPriceMetadata
{
    internal static decimal TickSize(JsonElement root, string symbol)
    {
        var matches = root.GetProperty("symbols").EnumerateArray().Where(r => r.GetProperty("symbol").GetString() == symbol).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Piyasa bilgisi doğrulanamadı.");
        var item = matches[0];
        if (item.GetProperty("status").GetString() != "TRADING" || item.GetProperty("contractType").GetString() != "PERPETUAL" || item.GetProperty("quoteAsset").GetString() != "USDT")
            throw new InvalidDataException("Piyasa türü veya işlem durumu doğrulanamadı.");
        var filters = item.GetProperty("filters").EnumerateArray().Where(f => f.GetProperty("filterType").GetString() == "PRICE_FILTER").ToArray();
        if (filters.Length != 1 || !decimal.TryParse(filters[0].GetProperty("tickSize").GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var tick)
            || tick is < .00000001m or > 1000m || tick != decimal.Round(tick, 8))
            throw new InvalidDataException("Piyasa fiyat adımı doğrulanamadı.");
        return tick;
    }
}
