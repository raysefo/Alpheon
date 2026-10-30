using Alpheon.Application;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class AuditTrailService(IDbContextFactory<ApplicationDbContext> dbFactory) : IAuditTrailService
{
    public async Task<AuditTrailPage> GetPageAsync(
        Guid workspaceId,
        string userId,
        AuditTrailPageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));
        if (string.IsNullOrWhiteSpace(userId)) throw new UnauthorizedAccessException("Oturum açmanız gerekir.");
        ArgumentNullException.ThrowIfNull(request);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var isMember = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive, cancellationToken);
        if (!isMember) throw new UnauthorizedAccessException("Bu çalışma alanının faaliyet geçmişini görüntüleme yetkiniz yok.");

        var query = db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId);
        if (request.Result is { } result)
        {
            var resultCode = AuditTrailPaging.ResultCode(result);
            query = query.Where(x => x.ResultCode == resultCode);
        }
        var totalCount = await query.CountAsync(cancellationToken);
        var paging = AuditTrailPaging.Normalize(request.Page, request.PageSize, totalCount);
        var logs = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip((paging.Page - 1) * paging.PageSize)
            .Take(paging.PageSize)
            .Select(x => new { x.Id, x.CreatedAt, x.Action, x.Subject, x.UserId, x.CorrelationId, x.ResultCode })
            .ToListAsync(cancellationToken);
        var actorIds = logs.Where(x => x.UserId is not null).Select(x => x.UserId!).Distinct().ToArray();
        var actors = await db.Users.AsNoTracking().Where(x => actorIds.Contains(x.Id))
            .Select(x => new { x.Id, x.FirstName, x.LastName, x.Email })
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var items = logs.Select(x => new AuditEntrySummary(
            x.Id,
            x.CreatedAt,
            x.Action,
            x.Subject,
            x.UserId is not null && actors.TryGetValue(x.UserId, out var actor)
                ? ActorLabel(actor.FirstName, actor.LastName, actor.Email)
                : "Sistem",
            x.CorrelationId,
            x.ResultCode)).ToList();
        return new(items, totalCount, paging.Page, paging.PageSize);
    }

    private static string ActorLabel(string firstName, string lastName, string? email)
    {
        var name = string.Join(' ', new[] { firstName, lastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return string.IsNullOrWhiteSpace(name) ? email ?? "Kullanıcı" : name;
    }
}
