using System.Globalization;
using System.Text;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class WorkspaceService(IDbContextFactory<ApplicationDbContext> dbFactory) : IWorkspaceService
{
    public async Task<WorkspaceSummary> ProvisionForUserAsync(string userId, string email, string? preferredName = null, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var existing = await GetPrimaryQuery(db, userId).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null) return existing;
        var baseName = string.IsNullOrWhiteSpace(preferredName) ? email.Split('@')[0] : preferredName.Trim();
        var slugBase = Slugify(baseName);
        var slug = slugBase;
        for (var suffix = 2; await db.Workspaces.AnyAsync(x => x.Slug == slug, cancellationToken); suffix++) slug = $"{slugBase}-{suffix}";
        var workspace = new Workspace { Name = $"{baseName} çalışma alanı", Slug = slug, BillingEmail = email };
        db.Workspaces.Add(workspace);
        db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = userId, Role = WorkspaceRole.Owner });
        var user = await db.Users.SingleAsync(x => x.Id == userId, cancellationToken);
        user.ActiveWorkspaceId = workspace.Id;
        var paper = await db.SubscriptionPlans.SingleAsync(x => x.Code == "PAPER", cancellationToken);
        var now = DateTimeOffset.UtcNow;
        db.WorkspaceSubscriptions.Add(new WorkspaceSubscription { WorkspaceId = workspace.Id, SubscriptionPlanId = paper.Id, State = SubscriptionState.Active, PeriodStart = now, PeriodEnd = DateTimeOffset.MaxValue });
        await db.SaveChangesAsync(cancellationToken);
        return new(workspace.Id, workspace.Name, workspace.Slug, WorkspaceRole.Owner);
    }

    public async Task<WorkspaceSummary?> GetPrimaryAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await GetPrimaryQuery(db, userId).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<WorkspaceSummary>> ListAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await GetPrimaryQuery(db, userId).ToListAsync(cancellationToken);
    }

    public async Task SelectAsync(string userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var allowed = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .AnyAsync(x => x.UserId == userId && x.WorkspaceId == workspaceId && x.IsActive && x.Workspace!.IsActive, cancellationToken);
        if (!allowed) throw new UnauthorizedAccessException("Bu çalışma alanını seçme yetkiniz yok.");
        var user = await db.Users.SingleAsync(x => x.Id == userId, cancellationToken);
        user.ActiveWorkspaceId = workspaceId;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static IQueryable<WorkspaceSummary> GetPrimaryQuery(ApplicationDbContext db, string userId) =>
        from membership in db.WorkspaceMemberships.IgnoreQueryFilters()
        join workspace in db.Workspaces on membership.WorkspaceId equals workspace.Id
        join user in db.Users on membership.UserId equals user.Id
        where membership.UserId == userId && membership.IsActive && workspace.IsActive
        orderby user.ActiveWorkspaceId == workspace.Id descending, membership.Role, membership.CreatedAt
        select new WorkspaceSummary(workspace.Id, workspace.Name, workspace.Slug, membership.Role);

    private static string Slugify(string value)
    {
        var normalized = value.ToLower(new CultureInfo("tr-TR")).Normalize(NormalizationForm.FormD);
        var result = new StringBuilder();
        foreach (var character in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(character)) result.Append(character);
            else if (result.Length > 0 && result[^1] != '-') result.Append('-');
        }
        return result.ToString().Trim('-') is { Length: > 0 } slug ? slug : "calisma-alani";
    }
}
