using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alpheon.Application;

public static class QuoteAmountReview
{
    // A consistency acknowledgment, not authentication or proof of human identity.
    public static string Calculate(string quoteAsset, string signalTimeframe, decimal capital, decimal minimumVolume)
    {
        var value = string.Join('|', quoteAsset.Trim().ToUpperInvariant(), signalTimeframe.Trim().ToLowerInvariant(),
            capital.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            minimumVolume.ToString("G29", System.Globalization.CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    public static void Validate(JsonElement config)
    {
        if (!TryString(config, "quote_asset", out var quote) || !TryString(config, "signal_timeframe", out var timeframe) ||
            !config.TryGetProperty("initial_capital", out var capital) || capital.ValueKind != JsonValueKind.Number || !capital.TryGetDecimal(out var capitalValue) ||
            !config.TryGetProperty("min_quote_volume", out var volume) || volume.ValueKind != JsonValueKind.Number || !volume.TryGetDecimal(out var volumeValue) ||
            !TryString(config, "quote_amounts_review_hash", out var review) ||
            !string.Equals(review, Calculate(quote, timeframe, capitalValue, volumeValue), StringComparison.Ordinal))
            throw new ArgumentException("Seçilen para birimi ve zaman dilimi için paper bakiyesi ile hacim eşiğini gözden geçirip onaylayın.");
    }

    private static bool TryString(JsonElement config, string key, out string value)
    {
        value = string.Empty;
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.String) return false;
        value = item.GetString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }
}
