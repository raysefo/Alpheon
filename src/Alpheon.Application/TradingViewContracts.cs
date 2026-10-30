using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record TradingViewConnectionSummary(
    Guid Id,
    string Name,
    Guid StrategyVersionId,
    string StrategyName,
    int VersionNumber,
    TradingViewConnectionState State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastReceivedAt);

public sealed record TradingViewSetup(
    TradingViewConnectionSummary Connection,
    string RelativeWebhookPath,
    string JsonTemplate);

public sealed record ExternalSignalSummary(
    Guid Id,
    Guid ConnectionId,
    string ConnectionName,
    string Symbol,
    ExternalSignalAction Action,
    decimal Price,
    DateTimeOffset SourceTimestamp,
    string Timeframe,
    string? Note,
    DateTimeOffset ReceivedAt);

public sealed record TradingViewIngestResult(bool Accepted, bool Duplicate, string Code);

public interface ITradingViewIntegrationService
{
    Task<IReadOnlyList<TradingViewConnectionSummary>> ListConnectionsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<TradingViewSetup> CreateAsync(Guid workspaceId, string userId, Guid strategyVersionId, string name, CancellationToken cancellationToken = default);
    Task RevokeAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default);
    Task<TradingViewIngestResult> IngestAsync(Guid connectionId, string payload, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExternalSignalSummary>> ListSignalsAsync(Guid workspaceId, string userId, int limit = 50, CancellationToken cancellationToken = default);
}

public interface ITradingViewWebhookAuthenticator
{
    bool IsValid(System.Security.Cryptography.X509Certificates.X509Certificate2? certificate);
}

public sealed record TradingViewAlert(
    string EventId,
    string Symbol,
    ExternalSignalAction Action,
    decimal Price,
    DateTimeOffset Timestamp,
    string Timeframe,
    string? Note);

public static class TradingViewAlertTemplate
{
    public const string Json = """
        {
          "event_id": "{{ticker}}|{{interval}}|{{time}}|benzersiz-kural-adi",
          "symbol": "{{ticker}}",
          "action": "BUY",
          "price": "{{close}}",
          "time": "{{time}}",
          "timeframe": "{{interval}}",
          "note": "TradingView uyarısı"
        }
        """;
}

public static class TradingViewAlertParser
{
    public const int MaximumPayloadBytes = 16 * 1024;
    private static readonly Regex SymbolPattern = new("^(?:[A-Z0-9]{2,20}:)?[A-Z0-9]{4,32}$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Timeframes = new(StringComparer.OrdinalIgnoreCase)
    {
        "1", "3", "5", "15", "30", "45", "60", "120", "180", "240", "1D", "1W"
    };

    public static TradingViewAlert Parse(string payload, DateTimeOffset receivedAt)
    {
        if (string.IsNullOrWhiteSpace(payload) || Encoding.UTF8.GetByteCount(payload) > MaximumPayloadBytes)
            throw new InvalidDataException("TradingView uyarısı boş veya boyut sınırını aşıyor.");
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != root.EnumerateObject().Count())
                throw new InvalidDataException("TradingView uyarısı geçerli ve tekil alanlı bir JSON nesnesi olmalıdır.");

            var eventId = RequiredString(root, "event_id", 160);
            var symbol = RequiredString(root, "symbol", 40).ToUpperInvariant();
            if (!SymbolPattern.IsMatch(symbol)) throw new InvalidDataException("TradingView sembolü geçersiz.");
            var action = RequiredString(root, "action", 8).ToUpperInvariant() switch
            {
                "BUY" => ExternalSignalAction.Buy,
                "SELL" => ExternalSignalAction.Sell,
                "EXIT" or "CLOSE" => ExternalSignalAction.Exit,
                _ => throw new InvalidDataException("TradingView aksiyonu BUY, SELL veya EXIT olmalıdır.")
            };
            var price = RequiredDecimal(root, "price");
            if (price <= 0 || price > 1_000_000_000_000m) throw new InvalidDataException("TradingView fiyatı güvenli aralıkta olmalıdır.");
            var timestamp = RequiredTimestamp(root, "time");
            if (timestamp > receivedAt.AddMinutes(5) || timestamp < receivedAt.AddDays(-7))
                throw new InvalidDataException("TradingView uyarı zamanı kabul edilen pencerenin dışında.");
            var timeframe = RequiredString(root, "timeframe", 8).ToUpperInvariant();
            if (!Timeframes.Contains(timeframe)) throw new InvalidDataException("TradingView zaman dilimi desteklenmiyor.");
            var note = OptionalString(root, "note", 300);
            return new(eventId, symbol, action, price, timestamp, timeframe, note);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("TradingView uyarısı geçerli JSON olmalıdır.", exception);
        }
    }

    public static string EventKeyHash(string eventId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventId))).ToLowerInvariant();

    public static bool MatchesInstrument(string providerSymbol, IReadOnlyCollection<string> selectedInstruments)
    {
        var compact = providerSymbol.Contains(':', StringComparison.Ordinal) ? providerSymbol[(providerSymbol.IndexOf(':') + 1)..] : providerSymbol;
        return selectedInstruments.Select(item => item.Replace("/", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant())
            .Count(item => string.Equals(item, compact, StringComparison.Ordinal)) == 1;
    }

    private static string RequiredString(JsonElement root, string name, int maximum) =>
        OptionalString(root, name, maximum) ?? throw new InvalidDataException($"TradingView '{name}' alanı zorunludur.");

    private static string? OptionalString(JsonElement root, string name, int maximum)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) throw new InvalidDataException($"TradingView '{name}' alanı metin olmalıdır.");
        var text = Regex.Replace(value.GetString() ?? string.Empty, @"[\p{C}\r\n\t]+", " ").Trim();
        if (text.Length == 0 || text.Length > maximum) throw new InvalidDataException($"TradingView '{name}' alanı geçersiz uzunlukta.");
        return text;
    }

    private static decimal RequiredDecimal(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) throw new InvalidDataException($"TradingView '{name}' alanı zorunludur.");
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return number;
        const NumberStyles invariantDecimal = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), invariantDecimal, CultureInfo.InvariantCulture, out number)) return number;
        throw new InvalidDataException($"TradingView '{name}' alanı sayısal olmalıdır.");
    }

    private static DateTimeOffset RequiredTimestamp(JsonElement root, string name)
    {
        var text = RequiredString(root, name, 64);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : throw new InvalidDataException("TradingView uyarı zamanı ISO-8601 biçiminde olmalıdır.");
    }
}

public static class TradingViewCertificateIdentityPolicy
{
    public static bool IsAccepted(bool chainValid, string? subject, string? email) =>
        chainValid && !string.IsNullOrWhiteSpace(subject) && !string.IsNullOrWhiteSpace(email) &&
        Regex.IsMatch(subject, "(?:^|,\\s*)O=\\\"?TradingView, Inc\\.\\\"?(?:,|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        Regex.IsMatch(subject, "(?:^|,\\s*)CN=webhook-server@tradingview\\.com(?:,|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        string.Equals(email, "webhook-server@tradingview.com", StringComparison.OrdinalIgnoreCase);
}
