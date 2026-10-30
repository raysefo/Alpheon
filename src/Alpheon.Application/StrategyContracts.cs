using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alpheon.Application;

public enum StrategyEditorMode { Simple, Expert }

public sealed record CreateStrategyCommand(
    Guid WorkspaceId,
    string UserId,
    string Name,
    string? Description,
    StrategyEditorMode EditorMode,
    string ConfigJson,
    int SchemaVersion,
    string EngineVersion,
    Guid? InstrumentSnapshotId,
    string? ChangeNote);

public sealed record CreateStrategyVersionCommand(
    Guid WorkspaceId,
    string UserId,
    Guid StrategyDefinitionId,
    StrategyEditorMode EditorMode,
    string ConfigJson,
    int SchemaVersion,
    string EngineVersion,
    Guid? InstrumentSnapshotId,
    string? ChangeNote);

public sealed record StrategyVersionSummary(
    Guid Id,
    int VersionNumber,
    string ConfigHash,
    int SchemaVersion,
    string EngineVersion,
    DateTimeOffset CreatedAt,
    string? ChangeNote,
    string CanonicalConfigJson,
    Guid? InstrumentSnapshotId);

public sealed record StrategySummary(
    Guid Id,
    string Name,
    string? Description,
    string Status,
    StrategyVersionSummary? LatestVersion);

public interface IStrategyCatalogService
{
    Task<StrategySummary> CreateAsync(CreateStrategyCommand command, CancellationToken cancellationToken = default);
    Task<StrategyVersionSummary> CreateVersionAsync(CreateStrategyVersionCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StrategySummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StrategyVersionOption>> ListVersionsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
}

public sealed record StrategyVersionOption(
    Guid StrategyDefinitionId,
    string StrategyName,
    Guid VersionId,
    int VersionNumber,
    string ConfigHash,
    DateTimeOffset CreatedAt,
    string? ChangeNote,
    string CanonicalConfigJson);

public static class TradingPairNormalizer
{
    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("İşlem çifti boş olamaz.", nameof(value));
        var compact = value.Trim().ToUpperInvariant().Replace('-', '/').Replace('_', '/');
        var parts = compact.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            if (!IsAsset(parts[0])) throw new ArgumentException("Enstrüman sembolü geçersiz.", nameof(value));
            return parts[0];
        }
        if (parts.Length != 2 || !IsAsset(parts[0]) || !IsAsset(parts[1]) || parts[0] == parts[1])
            throw new ArgumentException("İşlem çiftini BTC/TRY veya ETH/USDC biçiminde girin.", nameof(value));
        return $"{parts[0]}/{parts[1]}";
    }

    public static bool TrySplit(string value, out string baseAsset, out string quoteAsset)
    {
        var normalized = Normalize(value);
        var separator = normalized.IndexOf('/');
        if (separator < 0) { baseAsset = quoteAsset = string.Empty; return false; }
        baseAsset = normalized[..separator];
        quoteAsset = normalized[(separator + 1)..];
        return true;
    }

    public static string ToExplicitPair(string value, string quoteAsset)
    {
        var normalized = Normalize(value);
        if (TrySplit(normalized, out _, out _)) return normalized;
        var quote = quoteAsset.Trim().ToUpperInvariant();
        if (!IsAsset(quote) || normalized.Length <= quote.Length ||
            !normalized.EndsWith(quote, StringComparison.Ordinal))
            throw new ArgumentException("Sembol seçilen kotasyon varlığıyla ayrıştırılamadı.", nameof(value));
        return Normalize($"{normalized[..^quote.Length]}/{quote}");
    }

    private static bool IsAsset(string value) =>
        value.Length is >= 2 and <= 15 && value.All(character => character is >= 'A' and <= 'Z' or >= '0' and <= '9');
}

public sealed record CanonicalStrategyConfig(string Json, string Hash);

public static class StrategyConfigCanonicalizer
{
    public static CanonicalStrategyConfig Canonicalize(
        string configJson,
        int schemaVersion,
        string engineVersion,
        string? instrumentSnapshotHash = null)
    {
        if (schemaVersion <= 0)
            throw new ArgumentOutOfRangeException(nameof(schemaVersion), "Şema sürümü sıfırdan büyük olmalıdır.");
        if (string.IsNullOrWhiteSpace(engineVersion))
            throw new ArgumentException("Motor sürümü zorunludur.", nameof(engineVersion));

        using var document = JsonDocument.Parse(configJson, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 64
        });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Strateji ayarı bir JSON nesnesi olmalıdır.", nameof(configJson));

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
            WriteCanonical(writer, document.RootElement);
        var canonicalJson = Encoding.UTF8.GetString(stream.ToArray());
        var hashInput = string.Join('\n',
            schemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            engineVersion.Trim(),
            instrumentSnapshotHash?.Trim() ?? string.Empty,
            canonicalJson);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))).ToLowerInvariant();
        return new(canonicalJson, hash);
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) WriteCanonical(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer)) writer.WriteNumberValue(integer);
                else if (element.TryGetDecimal(out var decimalValue))
                    writer.WriteRawValue(decimalValue.ToString("G29", System.Globalization.CultureInfo.InvariantCulture));
                else writer.WriteRawValue(element.GetRawText(), skipInputValidation: false);
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new ArgumentException("Strateji ayarı desteklenmeyen bir JSON değeri içeriyor.");
        }
    }
}
