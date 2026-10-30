using System.Security.Cryptography;
using System.Text;
using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record WorkspaceApiTokenSummary(Guid Id, string Name, string DisplayPrefix, ApiAccessScope Scopes,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt, long AuthenticatedRequestCount)
{
    public bool IsActiveAt(DateTimeOffset now) => ExpiresAt > now;
    public bool NeedsRotationAt(DateTimeOffset now) => IsActiveAt(now) && ExpiresAt <= now.AddDays(14);
}
public sealed record WorkspaceApiTokenIssued(WorkspaceApiTokenSummary Token, string PlainTextToken);
public sealed record WorkspaceApiIdentity(Guid TokenId, Guid WorkspaceId, string UserId, ApiAccessScope Scopes);

public interface IWorkspaceApiTokenService
{
    Task<IReadOnlyList<WorkspaceApiTokenSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<WorkspaceApiTokenIssued> CreateAsync(Guid workspaceId, string userId, string name, ApiAccessScope scopes, int lifetimeDays = 90, CancellationToken cancellationToken = default);
    Task RevokeAsync(Guid workspaceId, string userId, Guid tokenId, CancellationToken cancellationToken = default);
    Task<WorkspaceApiIdentity?> AuthenticateAsync(string? authorizationHeader, ApiAccessScope requiredScope, CancellationToken cancellationToken = default);
}

public static class WorkspaceApiTokenFormat
{
    public const string Scheme = "Bearer";
    public const string Prefix = "alp_";
    public const int MaximumHeaderLength = 256;

    public static (Guid Id, string Token)? ParseAuthorization(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Length > MaximumHeaderLength) return null;
        var separator = header.IndexOf(' ');
        if (separator <= 0 || !string.Equals(header[..separator], Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var token = header[(separator + 1)..].Trim();
        if (!token.StartsWith(Prefix, StringComparison.Ordinal) || token.Count(character => character == '.') != 1) return null;
        var dot = token.IndexOf('.');
        var idText = token[Prefix.Length..dot];
        var secret = token[(dot + 1)..];
        return idText.Length == 32 && secret.Length is >= 40 and <= 64 && Guid.TryParseExact(idText, "N", out var id) &&
               secret.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
            ? (id, token)
            : null;
    }

    public static string Issue(Guid id)
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Prefix}{id:N}.{secret}";
    }

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public static bool FixedTimeHashEquals(string expectedHex, string token)
    {
        if (expectedHex.Length != 64) return false;
        try { return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expectedHex), SHA256.HashData(Encoding.UTF8.GetBytes(token))); }
        catch (FormatException) { return false; }
    }
}
