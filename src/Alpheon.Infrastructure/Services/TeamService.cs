using System.Data;
using System.Security.Cryptography;
using System.Text;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class TeamService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    IAuditWriter audit) : ITeamService
{
    public async Task<TeamOverview> GetAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var actorRole = await RequireMemberAsync(db, workspaceId, userId, cancellationToken);
        var members = await (from membership in db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
            where membership.WorkspaceId == workspaceId && membership.IsActive
            orderby membership.Role, user.Email
            select new TeamMemberSummary(
                membership.Id,
                membership.UserId,
                user.Email ?? "—",
                ((user.FirstName ?? "") + " " + (user.LastName ?? "")).Trim(),
                membership.Role,
                membership.UserId == userId)).ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var invitations = await db.WorkspaceInvitations.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.AcceptedAt == null && x.ExpiresAt > now)
            .OrderBy(x => x.Email)
            .Select(x => new TeamInvitationSummary(x.Id, x.Email, x.Role, x.ExpiresAt))
            .ToListAsync(cancellationToken);
        return new(members, invitations, await MaximumMembersAsync(db, workspaceId, cancellationToken), actorRole,
            actorRole is WorkspaceRole.Owner or WorkspaceRole.Admin,
            await entitlements.HasFeatureAsync(workspaceId, PlanFeature.Team, cancellationToken));
    }

    public async Task<TeamInviteResult> InviteAsync(Guid workspaceId, string userId, string email, WorkspaceRole role, CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.Team, cancellationToken);
        var normalizedEmail = NormalizeEmail(email);
        if (role == WorkspaceRole.Owner) throw new ArgumentException("Owner rolü davetle devredilemez.", nameof(role));
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = strategyDb.Database.CreateExecutionStrategy();
        var result = await executionStrategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var actorRole = await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
            if (actorRole == WorkspaceRole.Admin && role == WorkspaceRole.Admin)
                throw new UnauthorizedAccessException("Admin yalnız Analyst veya Viewer davet edebilir.");
            var now = DateTimeOffset.UtcNow;
            var activeCount = await db.WorkspaceMemberships.IgnoreQueryFilters()
                .CountAsync(x => x.WorkspaceId == workspaceId && x.IsActive, cancellationToken);
            var pendingCount = await db.WorkspaceInvitations.IgnoreQueryFilters()
                .CountAsync(x => x.WorkspaceId == workspaceId && x.AcceptedAt == null && x.ExpiresAt > now, cancellationToken);
            var maximum = await MaximumMembersAsync(db, workspaceId, cancellationToken);
            if (activeCount + pendingCount >= maximum)
                throw new InvalidOperationException($"Planınız en fazla {maximum} ekip üyesine izin veriyor.");
            var alreadyMember = await (from membership in db.WorkspaceMemberships.IgnoreQueryFilters()
                join user in db.Users on membership.UserId equals user.Id
                where membership.WorkspaceId == workspaceId && membership.IsActive && user.NormalizedEmail == normalizedEmail
                select membership.Id).AnyAsync(cancellationToken);
            if (alreadyMember) throw new InvalidOperationException("Bu e-posta zaten aktif ekip üyesi.");
            var duplicate = await db.WorkspaceInvitations.IgnoreQueryFilters()
                .AnyAsync(x => x.WorkspaceId == workspaceId && x.Email == normalizedEmail && x.AcceptedAt == null && x.ExpiresAt > now, cancellationToken);
            if (duplicate) throw new InvalidOperationException("Bu e-posta için geçerli bir davet zaten var.");
            var token = CreateToken();
            var invitation = new WorkspaceInvitation
            {
                WorkspaceId = workspaceId,
                Email = normalizedEmail,
                Role = role,
                TokenHash = Hash(token),
                ExpiresAt = now.AddDays(7)
            };
            db.WorkspaceInvitations.Add(invitation);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TeamInviteResult(invitation.Id, token, invitation.ExpiresAt);
        });
        await audit.WriteAsync(workspaceId, userId, "team.invitation.created", $"team-invitation:{result.InvitationId:N}", new { role, result.ExpiresAt }, cancellationToken);
        return result;
    }

    public async Task AcceptAsync(string token, string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length is < 20 or > 100) throw new ArgumentException("Davet bağlantısı geçersiz.", nameof(token));
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = strategyDb.Database.CreateExecutionStrategy();
        var accepted = await executionStrategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var invitation = await db.WorkspaceInvitations.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.TokenHash == Hash(token), cancellationToken)
                ?? throw new InvalidOperationException("Davet bulunamadı.");
            var now = DateTimeOffset.UtcNow;
            if (invitation.AcceptedAt is not null || invitation.ExpiresAt <= now)
                throw new InvalidOperationException("Davet kullanılmış veya süresi dolmuş.");
            var user = await db.Users.SingleAsync(x => x.Id == userId, cancellationToken);
            if (!string.Equals(user.NormalizedEmail, invitation.Email, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Bu davet farklı bir e-posta adresine gönderilmiş.");
            await entitlements.RequireFeatureAsync(invitation.WorkspaceId, PlanFeature.Team, cancellationToken);
            var activeCount = await db.WorkspaceMemberships.IgnoreQueryFilters()
                .CountAsync(x => x.WorkspaceId == invitation.WorkspaceId && x.IsActive, cancellationToken);
            if (activeCount >= await MaximumMembersAsync(db, invitation.WorkspaceId, cancellationToken))
                throw new InvalidOperationException("Workspace ekip kotası dolu.");
            var membership = await db.WorkspaceMemberships.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.WorkspaceId == invitation.WorkspaceId && x.UserId == userId, cancellationToken);
            if (membership is null)
                db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = invitation.WorkspaceId, UserId = userId, Role = invitation.Role });
            else { membership.IsActive = true; membership.Role = invitation.Role; membership.UpdatedAt = now; }
            user.ActiveWorkspaceId = invitation.WorkspaceId;
            invitation.AcceptedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (invitation.WorkspaceId, invitation.Id);
        });
        await audit.WriteAsync(accepted.WorkspaceId, userId, "team.invitation.accepted", $"team-invitation:{accepted.Id:N}", cancellationToken: cancellationToken);
    }

    public async Task ChangeRoleAsync(Guid workspaceId, string userId, Guid membershipId, WorkspaceRole role, CancellationToken cancellationToken = default)
    {
        if (role == WorkspaceRole.Owner) throw new ArgumentException("Owner rolü bu ekrandan değiştirilemez.", nameof(role));
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.Team, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var actorRole = await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
        var member = await db.WorkspaceMemberships.IgnoreQueryFilters().SingleAsync(x => x.WorkspaceId == workspaceId && x.Id == membershipId, cancellationToken);
        if (member.Role == WorkspaceRole.Owner || actorRole == WorkspaceRole.Admin && (member.Role == WorkspaceRole.Admin || role == WorkspaceRole.Admin))
            throw new UnauthorizedAccessException("Bu rol değişikliği için Owner yetkisi gerekir.");
        var previousRole = member.Role;
        member.Role = role; member.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "team.member.role-changed", $"membership:{member.Id:N}", new { before = previousRole, after = role }, cancellationToken);
    }

    public async Task RemoveAsync(Guid workspaceId, string userId, Guid membershipId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var actorRole = await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
        var member = await db.WorkspaceMemberships.IgnoreQueryFilters().SingleAsync(x => x.WorkspaceId == workspaceId && x.Id == membershipId, cancellationToken);
        if (member.Role == WorkspaceRole.Owner || actorRole == WorkspaceRole.Admin && member.Role == WorkspaceRole.Admin)
            throw new UnauthorizedAccessException("Bu üyeyi kaldırmak için Owner yetkisi gerekir.");
        member.IsActive = false; member.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "team.member.removed", $"membership:{member.Id:N}", new { before = new { active = true, member.Role }, after = new { active = false, member.Role } }, cancellationToken);
    }

    public async Task CancelInvitationAsync(Guid workspaceId, string userId, Guid invitationId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireManagerAsync(db, workspaceId, userId, cancellationToken);
        var invitation = await db.WorkspaceInvitations.IgnoreQueryFilters()
            .SingleAsync(x => x.WorkspaceId == workspaceId && x.Id == invitationId && x.AcceptedAt == null, cancellationToken);
        invitation.ExpiresAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "team.invitation.cancelled", $"team-invitation:{invitation.Id:N}", cancellationToken: cancellationToken);
    }

    private static async Task<WorkspaceRole> RequireManagerAsync(ApplicationDbContext db, Guid workspaceId, string userId, CancellationToken cancellationToken)
    {
        var role = await RequireMemberAsync(db, workspaceId, userId, cancellationToken);
        return role is WorkspaceRole.Owner or WorkspaceRole.Admin ? role : throw new UnauthorizedAccessException("Ekip yönetimi için Owner veya Admin yetkisi gerekir.");
    }

    private static async Task<WorkspaceRole> RequireMemberAsync(ApplicationDbContext db, Guid workspaceId, string userId, CancellationToken cancellationToken) =>
        await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken)
        ?? throw new UnauthorizedAccessException("Workspace üyeliği bulunamadı.");

    private static async Task<int> MaximumMembersAsync(ApplicationDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(SubscriptionEntitlementPolicy.ActiveAt(now))
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderByEffectivePriority().Select(x => (int?)x.Plan!.MaxTeamMembers).FirstOrDefaultAsync(cancellationToken)
            ?? await db.SubscriptionPlans.Where(x => x.Code == "PAPER").Select(x => x.MaxTeamMembers).SingleAsync(cancellationToken);
    }

    private static string NormalizeEmail(string value)
    {
        var email = value.Trim();
        if (email.Length is < 5 or > 256 || !email.Contains('@')) throw new ArgumentException("Geçerli bir e-posta adresi girin.", nameof(value));
        return email.ToUpperInvariant();
    }
    private static string CreateToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
