using System.Text.Json;
using System.Security.Cryptography;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed class BacktestArtifactService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    IAuditWriter audit,
    IOptions<PythonEngineOptions> options,
    IHostEnvironment environment) : IBacktestArtifactService
{
    private readonly PythonEngineOptions _options = options.Value;

    public async Task<BacktestArtifactFile> ResolveAsync(
        Guid workspaceId,
        string userId,
        Guid runId,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty || runId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            throw new UnauthorizedAccessException("Backtest artefaktı için geçerli kullanıcı ve çalışma alanı gerekir.");
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PriorityReports, cancellationToken);
        if (!BacktestArtifactPolicy.TryResolve(fileName, out var rule) || rule is null)
            throw new FileNotFoundException("İstenen backtest artefaktı desteklenmiyor.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId && item.UserId == userId && item.IsActive)
            .Select(item => (WorkspaceRole?)item.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role))
            throw new UnauthorizedAccessException("Bu backtest artefaktını indirme yetkiniz yok.");

        var run = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.Id == runId && item.WorkspaceId == workspaceId && item.State == BacktestState.Succeeded)
            .Select(item => new { item.ArtifactManifestJson, item.TradeLedgerHash, item.SignalLedgerHash, item.ArtifactRetainUntil, item.ArtifactsDeletedAt })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new FileNotFoundException("Backtest artefaktı bulunamadı.");
        if (!BacktestArtifactRetentionPolicy.IsAvailable(run.ArtifactRetainUntil, run.ArtifactsDeletedAt, DateTimeOffset.UtcNow))
            throw new FileNotFoundException("Backtest artefaktının saklama süresi dolmuş.");
        if (!ManifestContains(run.ArtifactManifestJson, rule.FileName))
            throw new FileNotFoundException("Artefakt bu backtest manifestinde bulunmuyor.");

        var artifactsRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.BacktestArtifactsPath));
        var jobDirectory = BacktestArtifactRetentionPolicy.ResolveJobDirectory(artifactsRoot, workspaceId, runId);
        var candidate = Path.GetFullPath(Path.Combine(jobDirectory, rule.FileName));
        if (!BacktestArtifactPolicy.IsWithinJobDirectory(jobDirectory, candidate) || !File.Exists(candidate))
            throw new FileNotFoundException("Backtest artefakt dosyası bulunamadı.");
        var ledgerHash = rule.FileName.Equals("trades.csv", StringComparison.OrdinalIgnoreCase)
            ? run.TradeLedgerHash
            : rule.FileName.Equals("signals.csv", StringComparison.OrdinalIgnoreCase) ? run.SignalLedgerHash : null;
        var manifestHash = RequiredManifestHash(run.ArtifactManifestJson, rule.FileName);
        if (ledgerHash is not null && manifestHash is not null &&
            !string.Equals(ledgerHash, manifestHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Backtest ledger ve manifest hash bilgileri uyuşmuyor.");
        var expectedHash = ledgerHash ?? manifestHash;
        if (rule.RequiresLedgerHash && string.IsNullOrWhiteSpace(ledgerHash))
            throw new InvalidDataException("Backtest artefaktı hash doğrulamasını geçemedi.");
        var content = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            var length = content.Length;
            if (length > rule.MaximumBytes)
                throw new InvalidDataException("Backtest artefaktı güvenli indirme boyutu sınırını aşıyor.");
            if (!string.IsNullOrWhiteSpace(expectedHash))
            {
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken));
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Backtest artefaktı hash doğrulamasını geçemedi.");
            }
            content.Position = 0;
            await audit.WriteAsync(workspaceId, userId, "backtest.artifact.downloaded", $"backtest:{runId:N}",
                new { file = rule.FileName, bytes = length }, cancellationToken);
            return new(content, $"alpheon-{runId:N}-{rule.FileName}", rule.ContentType, length);
        }
        catch
        {
            await content.DisposeAsync();
            throw;
        }
    }

    internal static bool ManifestContains(string? manifestJson, string fileName)
    {
        if (string.IsNullOrWhiteSpace(manifestJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array &&
                   files.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String &&
                       string.Equals(item.GetString(), fileName, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    internal static string? ManifestHash(string? manifestJson, string fileName)
    {
        if (string.IsNullOrWhiteSpace(manifestJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("hashes", out var hashes) || hashes.ValueKind != JsonValueKind.Object ||
                !hashes.TryGetProperty(fileName, out var value) || value.ValueKind != JsonValueKind.String) return null;
            var hash = value.GetString();
            return hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit) ? hash.ToLowerInvariant() : null;
        }
        catch (JsonException) { return null; }
    }

    internal static string? RequiredManifestHash(string? manifestJson, string fileName)
    {
        try
        {
            using var document = JsonDocument.Parse(manifestJson ?? "null");
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != root.EnumerateObject().Count())
                throw new InvalidDataException("Backtest manifest biçimi geçersiz.");
            var version = 1;
            if (root.TryGetProperty("version", out var versionElement) &&
                (versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out version) || version is not (1 or 2)))
                throw new InvalidDataException("Backtest manifest sürümü desteklenmiyor.");
            if (root.TryGetProperty("hashes", out var hashes) &&
                (hashes.ValueKind != JsonValueKind.Object ||
                 hashes.EnumerateObject().Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != hashes.EnumerateObject().Count()))
                throw new InvalidDataException("Backtest manifest hash alanları geçersiz.");
            var hash = ManifestHash(manifestJson, fileName);
            if (version == 2 && hash is null)
                throw new InvalidDataException("Backtest manifestinde geçerli dosya hash'i eksik.");
            return hash;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Backtest manifest JSON bilgisi geçersiz.");
        }
    }
}
