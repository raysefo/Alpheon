using System.Security.Cryptography;
using System.Text;

namespace Alpheon.Application;

public sealed record BacktestEvidenceVerification(
    Guid RunId, string StrategyName, int VersionNumber, DateTimeOffset StartAt, DateTimeOffset EndAt,
    DateTimeOffset? CompletedAt, DateTimeOffset IssuedAt, DateTimeOffset ValidUntil, string EngineVersion,
    string DataSetId, string SettlementAsset, string MarketType, IReadOnlyList<string> Instruments,
    bool AllGatesPassed, IReadOnlyDictionary<string, string> EvidenceHashes);

public sealed record BacktestEvidenceIssued(string VerificationCode, BacktestEvidenceVerification Evidence)
{
    public string RelativeVerificationPath => $"/rapor-dogrula/{Uri.EscapeDataString(VerificationCode)}";
}

public interface IBacktestEvidenceAttestationService
{
    Task<BacktestEvidenceIssued> IssueAsync(Guid workspaceId, string userId, Guid runId, CancellationToken cancellationToken = default);
    Task<BacktestEvidenceVerification?> VerifyAsync(string? verificationCode, CancellationToken cancellationToken = default);
}

public static class BacktestEvidenceCode
{
    public const string Prefix = "alpvr_";
    public const int MaximumLength = 96;

    public static string Issue(Guid id)
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Prefix}{id:N}.{secret}";
    }

    public static (Guid Id, string Code)? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumLength || !value.StartsWith(Prefix, StringComparison.Ordinal) ||
            value.Count(character => character == '.') != 1) return null;
        var dot = value.IndexOf('.');
        var idText = value[Prefix.Length..dot];
        var secret = value[(dot + 1)..];
        return idText.Length == 32 && secret.Length is >= 40 and <= 64 && Guid.TryParseExact(idText, "N", out var id) &&
               secret.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
            ? (id, value)
            : null;
    }

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static bool FixedTimeHashEquals(string expectedHex, string value)
    {
        if (expectedHex.Length != 64) return false;
        try { return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expectedHex), SHA256.HashData(Encoding.UTF8.GetBytes(value))); }
        catch (FormatException) { return false; }
    }
}
