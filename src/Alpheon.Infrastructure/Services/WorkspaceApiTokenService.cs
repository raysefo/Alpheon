using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class WorkspaceApiTokenService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements) : IWorkspaceApiTokenService
{
    private const int MaximumActiveTokens = 5;

    public async Task<IReadOnlyList<WorkspaceApiTokenSummary>> ListAsync(
        Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
        return await db.WorkspaceApiTokens.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.RevokedAt == null)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new WorkspaceApiTokenSummary(x.Id, x.Name, x.DisplayPrefix, x.Scopes,
                x.CreatedAt, x.ExpiresAt, x.LastUsedAt, x.AuthenticatedRequestCount))
            .ToListAsync(cancellationToken);
    }

    public async Task<WorkspaceApiTokenIssued> CreateAsync(
        Guid workspaceId, string userId, string name, ApiAccessScope scopes, int lifetimeDays = 90,
        CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExternalApi, cancellationToken);
        var cleanName = CleanName(name);
        ValidateScopes(scopes);
        if (lifetimeDays is < 1 or > 365)
            throw new ArgumentOutOfRangeException(nameof(lifetimeDays), "API anahtarı süresi 1 ile 365 gün arasında olmalıdır.");

        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = strategyDb.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(() => CreateUnderLimitAsync(
            workspaceId, userId, cleanName, scopes, lifetimeDays, cancellationToken));
    }

    private async Task<WorkspaceApiTokenIssued> CreateUnderLimitAsync(
        Guid workspaceId, string userId, string cleanName, ApiAccessScope scopes, int lifetimeDays,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var activeCount = await db.WorkspaceApiTokens.IgnoreQueryFilters()
            .CountAsync(x => x.WorkspaceId == workspaceId && x.RevokedAt == null && x.ExpiresAt > now, cancellationToken);
        if (activeCount >= MaximumActiveTokens)
            throw new InvalidOperationException($"Bir çalışma alanında en fazla {MaximumActiveTokens} etkin API anahtarı olabilir.");

        var entity = new WorkspaceApiToken
        {
            WorkspaceId = workspaceId,
            Name = cleanName,
            TokenHash = string.Empty,
            DisplayPrefix = string.Empty,
            Scopes = scopes,
            CreatedByUserId = userId,
            ExpiresAt = now.AddDays(lifetimeDays)
        };
        var token = WorkspaceApiTokenFormat.Issue(entity.Id);
        entity.TokenHash = WorkspaceApiTokenFormat.Hash(token);
        entity.DisplayPrefix = token[..Math.Min(16, token.Length)] + "…";
        db.WorkspaceApiTokens.Add(entity);
        db.AuditLogs.Add(Audit(workspaceId, userId, "workspace_api.token.created", entity.Id, "SUCCEEDED",
            new { scopes = scopes.ToString(), lifetimeDays }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(Map(entity), token);
    }

    public async Task RevokeAsync(Guid workspaceId, string userId, Guid tokenId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
        var token = await db.WorkspaceApiTokens.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == tokenId, cancellationToken)
            ?? throw new KeyNotFoundException("API anahtarı bulunamadı.");
        if (token.RevokedAt is null)
        {
            token.RevokedAt = token.UpdatedAt = DateTimeOffset.UtcNow;
            db.AuditLogs.Add(Audit(workspaceId, userId, "workspace_api.token.revoked", token.Id, "SUCCEEDED"));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<WorkspaceApiIdentity?> AuthenticateAsync(
        string? authorizationHeader, ApiAccessScope requiredScope, CancellationToken cancellationToken = default)
    {
        ValidateRequiredScope(requiredScope);
        var parsed = WorkspaceApiTokenFormat.ParseAuthorization(authorizationHeader);
        if (parsed is null) return null;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var token = await db.WorkspaceApiTokens.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == parsed.Value.Id, cancellationToken);
        var expectedHash = token?.TokenHash ?? new string('0', 64);
        var hashMatches = WorkspaceApiTokenFormat.FixedTimeHashEquals(expectedHash, parsed.Value.Token);
        var now = DateTimeOffset.UtcNow;
        if (!hashMatches || token is null || token.RevokedAt is not null || token.ExpiresAt <= now ||
            (token.Scopes & requiredScope) != requiredScope)
            return null;
        var membershipActive = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.WorkspaceId == token.WorkspaceId && x.UserId == token.CreatedByUserId && x.IsActive, cancellationToken);
        var workspaceActive = await db.Workspaces.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.Id == token.WorkspaceId && x.IsActive, cancellationToken);
        if (!membershipActive || !workspaceActive ||
            !await entitlements.HasFeatureAsync(token.WorkspaceId, PlanFeature.ExternalApi, cancellationToken))
            return null;

        await db.WorkspaceApiTokens.IgnoreQueryFilters().Where(x => x.Id == token.Id && x.RevokedAt == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.AuthenticatedRequestCount, x => x.AuthenticatedRequestCount + 1)
                .SetProperty(x => x.LastUsedAt, now)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        return new(token.Id, token.WorkspaceId, token.CreatedByUserId, token.Scopes);
    }

    private static async Task RequireManagerAsync(ApplicationDbContext db, Guid workspaceId, string userId, CancellationToken ct)
    {
        if (workspaceId == Guid.Empty || string.IsNullOrWhiteSpace(userId)) throw new UnauthorizedAccessException("Çalışma alanı üyeliği doğrulanamadı.");
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(ct);
        if (!WorkspaceRolePermissions.CanManage(role))
            throw new UnauthorizedAccessException("API anahtarlarını yalnız çalışma alanı yöneticileri yönetebilir.");
    }

    private static string CleanName(string name)
    {
        var value = Regex.Replace(name ?? string.Empty, @"[\p{C}\r\n\t]+", " ").Trim();
        return value.Length is >= 3 and <= 96 ? value : throw new ArgumentOutOfRangeException(nameof(name), "API anahtarı adı 3 ile 96 karakter arasında olmalıdır.");
    }

    private static void ValidateScopes(ApiAccessScope scopes)
    {
        if (scopes == ApiAccessScope.None || (scopes & ~ApiAccessScope.AllRead) != 0)
            throw new ArgumentOutOfRangeException(nameof(scopes), "En az bir geçerli salt okunur API kapsamı seçilmelidir.");
    }

    private static void ValidateRequiredScope(ApiAccessScope scope)
    {
        if (scope is not (ApiAccessScope.StrategiesRead or ApiAccessScope.DeploymentsRead or ApiAccessScope.SignalsRead or ApiAccessScope.ReportsRead))
            throw new ArgumentOutOfRangeException(nameof(scope), "Tek bir API kapsamı zorunludur.");
    }

    private static WorkspaceApiTokenSummary Map(WorkspaceApiToken token) =>
        new(token.Id, token.Name, token.DisplayPrefix, token.Scopes, token.CreatedAt, token.ExpiresAt, token.LastUsedAt,
            token.AuthenticatedRequestCount);

    private static AuditLog Audit(Guid workspaceId, string userId, string action, Guid tokenId, string result, object? detail = null) => new()
    {
        WorkspaceId = workspaceId,
        UserId = userId,
        Action = action,
        Subject = $"workspace-api-token:{tokenId:N}",
        CorrelationId = AuditWriter.ResolveCorrelationId(System.Diagnostics.Activity.Current),
        ResultCode = result,
        DetailJson = detail is null ? null : JsonSerializer.Serialize(detail)
    };
}
