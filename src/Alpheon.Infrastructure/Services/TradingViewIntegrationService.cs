using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class TradingViewIntegrationService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements) : ITradingViewIntegrationService
{
    private const int MaximumActiveConnections = 5;

    public async Task<IReadOnlyList<TradingViewConnectionSummary>> ListConnectionsAsync(
        Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireRoleAsync(db, workspaceId, userId, manage: false, cancellationToken);
        return await db.TradingViewConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.State != TradingViewConnectionState.Revoked)
            .OrderBy(x => x.Name)
            .Select(x => new TradingViewConnectionSummary(x.Id, x.Name, x.StrategyVersionId,
                x.StrategyVersion!.StrategyDefinition!.Name, x.StrategyVersion.VersionNumber,
                x.State, x.CreatedAt, x.LastReceivedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<TradingViewSetup> CreateAsync(
        Guid workspaceId, string userId, Guid strategyVersionId, string name,
        CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.TradingView, cancellationToken);
        var cleanName = CleanName(name);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireRoleAsync(db, workspaceId, userId, manage: true, cancellationToken);
        var version = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Id == strategyVersionId)
            .Select(x => new { x.Id, x.VersionNumber, StrategyName = x.StrategyDefinition!.Name })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Strateji sürümü bu çalışma alanında bulunamadı.");
        var activeCount = await db.TradingViewConnections.IgnoreQueryFilters()
            .CountAsync(x => x.WorkspaceId == workspaceId && x.State != TradingViewConnectionState.Revoked, cancellationToken);
        if (activeCount >= MaximumActiveConnections)
            throw new InvalidOperationException($"Bir çalışma alanında en fazla {MaximumActiveConnections} etkin TradingView bağlantısı olabilir.");

        var connection = new TradingViewConnection
        {
            WorkspaceId = workspaceId,
            StrategyVersionId = version.Id,
            Name = cleanName,
            CreatedByUserId = userId
        };
        db.TradingViewConnections.Add(connection);
        db.AuditLogs.Add(Audit(workspaceId, userId, "tradingview.connection.created", $"tradingview:{connection.Id:N}", "SUCCEEDED"));
        await db.SaveChangesAsync(cancellationToken);
        var summary = new TradingViewConnectionSummary(connection.Id, connection.Name, version.Id,
            version.StrategyName, version.VersionNumber, connection.State, connection.CreatedAt, null);
        return new(summary, $"/api/webhooks/tradingview/{connection.Id:D}", TradingViewAlertTemplate.Json);
    }

    public async Task RevokeAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireRoleAsync(db, workspaceId, userId, manage: true, cancellationToken);
        var connection = await db.TradingViewConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == connectionId, cancellationToken)
            ?? throw new KeyNotFoundException("TradingView bağlantısı bulunamadı.");
        connection.State = TradingViewConnectionState.Revoked;
        connection.RevokedAt = connection.UpdatedAt = DateTimeOffset.UtcNow;
        db.AuditLogs.Add(Audit(workspaceId, userId, "tradingview.connection.revoked", $"tradingview:{connection.Id:N}", "SUCCEEDED"));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TradingViewIngestResult> IngestAsync(Guid connectionId, string payload, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var alert = TradingViewAlertParser.Parse(payload, now);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.TradingViewConnections.IgnoreQueryFilters()
            .Include(x => x.StrategyVersion)
            .SingleOrDefaultAsync(x => x.Id == connectionId, cancellationToken);
        if (connection is null || connection.State == TradingViewConnectionState.Revoked)
            return new(false, false, "connection_not_found");

        var entitled = await entitlements.HasFeatureAsync(connection.WorkspaceId, PlanFeature.TradingView, cancellationToken);
        if (!entitled)
        {
            connection.State = TradingViewConnectionState.MutedByPlan;
            connection.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            return new(true, false, "muted_by_plan");
        }
        var reactivated = connection.State == TradingViewConnectionState.MutedByPlan;
        if (reactivated)
            connection.State = TradingViewConnectionState.Active;

        var instruments = ReadInstruments(connection.StrategyVersion?.CanonicalConfigJson);
        if (!TradingViewAlertParser.MatchesInstrument(alert.Symbol, instruments))
            throw new InvalidDataException("TradingView sembolü bağlı stratejinin seçili coin/pariteleri arasında değil.");
        var eventHash = TradingViewAlertParser.EventKeyHash(alert.EventId);
        if (await db.ExternalSignalObservations.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.TradingViewConnectionId == connection.Id && x.EventKeyHash == eventHash, cancellationToken))
        {
            if (reactivated) await db.SaveChangesAsync(cancellationToken);
            return new(true, true, "duplicate");
        }

        db.ExternalSignalObservations.Add(new ExternalSignalObservation
        {
            WorkspaceId = connection.WorkspaceId,
            TradingViewConnectionId = connection.Id,
            EventKeyHash = eventHash,
            Symbol = alert.Symbol,
            Action = alert.Action,
            Price = alert.Price,
            SourceTimestamp = alert.Timestamp,
            Timeframe = alert.Timeframe,
            Note = alert.Note
        });
        connection.LastReceivedAt = connection.UpdatedAt = now;
        db.AuditLogs.Add(Audit(connection.WorkspaceId, null, "tradingview.signal.received",
            $"tradingview:{connection.Id:N}", "ACCEPTED", new { alert.Symbol, action = alert.Action.ToString(), alert.Timeframe, eventHash }));
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return new(true, true, "duplicate");
        }
        return new(true, false, "accepted");
    }

    public async Task<IReadOnlyList<ExternalSignalSummary>> ListSignalsAsync(
        Guid workspaceId, string userId, int limit = 50, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireRoleAsync(db, workspaceId, userId, manage: false, cancellationToken);
        var safeLimit = Math.Clamp(limit, 1, 100);
        return await db.ExternalSignalObservations.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(safeLimit)
            .Select(x => new ExternalSignalSummary(x.Id, x.TradingViewConnectionId,
                x.TradingViewConnection!.Name, x.Symbol, x.Action, x.Price, x.SourceTimestamp,
                x.Timeframe, x.Note, x.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    private static IReadOnlyCollection<string> ReadInstruments(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson)) throw new InvalidDataException("Bağlı strateji ayarı bulunamadı.");
        using var document = JsonDocument.Parse(configJson);
        if (!document.RootElement.TryGetProperty("selected_instruments", out var value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Bağlı stratejide seçili coin/parite bulunamadı.");
        var result = value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return result.Length > 0 ? result : throw new InvalidDataException("Bağlı stratejide seçili coin/parite bulunamadı.");
    }

    private static async Task RequireRoleAsync(ApplicationDbContext db, Guid workspaceId, string userId, bool manage, CancellationToken ct)
    {
        if (workspaceId == Guid.Empty || string.IsNullOrWhiteSpace(userId)) throw new UnauthorizedAccessException("Çalışma alanı üyeliği doğrulanamadı.");
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(ct);
        if (manage ? !WorkspaceRolePermissions.CanManage(role) : !WorkspaceRolePermissions.CanRead(role))
            throw new UnauthorizedAccessException(manage ? "Bu işlem için çalışma alanı yöneticisi olmalısınız." : "Çalışma alanına erişiminiz yok.");
    }

    private static string CleanName(string name)
    {
        var value = Regex.Replace(name ?? string.Empty, @"[\p{C}\r\n\t]+", " ").Trim();
        return value.Length is >= 3 and <= 96 ? value : throw new ArgumentOutOfRangeException(nameof(name), "Bağlantı adı 3 ile 96 karakter arasında olmalıdır.");
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };

    private static AuditLog Audit(Guid workspaceId, string? userId, string action, string subject, string result, object? detail = null) => new()
    {
        WorkspaceId = workspaceId,
        UserId = userId,
        Action = action,
        Subject = subject,
        CorrelationId = AuditWriter.ResolveCorrelationId(System.Diagnostics.Activity.Current),
        ResultCode = result,
        DetailJson = detail is null ? null : JsonSerializer.Serialize(detail)
    };
}

public sealed class TradingViewWebhookAuthenticator : ITradingViewWebhookAuthenticator
{
    public bool IsValid(X509Certificate2? certificate)
    {
        if (certificate is null) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.2"));
        var chainValid = chain.Build(certificate);
        return TradingViewCertificateIdentityPolicy.IsAccepted(
            chainValid, certificate.Subject, certificate.GetNameInfo(X509NameType.EmailName, false));
    }
}
