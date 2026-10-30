using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record TeamMemberSummary(Guid MembershipId, string UserId, string Email, string DisplayName, WorkspaceRole Role, bool IsCurrentUser);
public sealed record TeamInvitationSummary(Guid Id, string Email, WorkspaceRole Role, DateTimeOffset ExpiresAt);
public sealed record TeamOverview(IReadOnlyList<TeamMemberSummary> Members, IReadOnlyList<TeamInvitationSummary> PendingInvitations, int MaximumMembers, WorkspaceRole CurrentRole, bool CanManage, bool TeamEnabled);
public sealed record TeamInviteResult(Guid InvitationId, string Token, DateTimeOffset ExpiresAt);
public sealed record TeamInvitationEmail(
    string Recipient,
    string WorkspaceName,
    WorkspaceRole Role,
    string InvitationUrl,
    DateTimeOffset ExpiresAt);
public sealed record TeamInvitationDeliveryResult(bool Delivered, string Message);

public interface ITeamInvitationEmailSender
{
    Task<TeamInvitationDeliveryResult> SendAsync(TeamInvitationEmail invitation, CancellationToken cancellationToken = default);
}

public interface ITeamService
{
    Task<TeamOverview> GetAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<TeamInviteResult> InviteAsync(Guid workspaceId, string userId, string email, WorkspaceRole role, CancellationToken cancellationToken = default);
    Task AcceptAsync(string token, string userId, CancellationToken cancellationToken = default);
    Task ChangeRoleAsync(Guid workspaceId, string userId, Guid membershipId, WorkspaceRole role, CancellationToken cancellationToken = default);
    Task RemoveAsync(Guid workspaceId, string userId, Guid membershipId, CancellationToken cancellationToken = default);
    Task CancelInvitationAsync(Guid workspaceId, string userId, Guid invitationId, CancellationToken cancellationToken = default);
}
