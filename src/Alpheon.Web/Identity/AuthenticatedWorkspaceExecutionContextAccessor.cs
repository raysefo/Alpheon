using System.Security.Claims;
using Alpheon.Application;
using Microsoft.AspNetCore.Components.Authorization;

namespace Alpheon.Web.Identity;

public sealed class AuthenticatedWorkspaceExecutionContextAccessor(
    AuthenticationStateProvider authenticationStateProvider,
    IWorkspaceService workspaces,
    ICurrentWorkspace currentWorkspace) : IWorkspaceExecutionContextAccessor
{
    private readonly object _sync = new();
    private Task<WorkspaceExecutionContext>? _resolution;

    public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
            return _resolution ??= ResolveAsync(cancellationToken);
    }

    private async Task<WorkspaceExecutionContext> ResolveAsync(CancellationToken cancellationToken)
    {
        var authenticationState = await authenticationStateProvider.GetAuthenticationStateAsync();
        var principal = authenticationState.User;
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId) || principal.Identity?.IsAuthenticated != true)
            throw new UnauthorizedAccessException("Çalışma alanı için oturum açmanız gerekir.");

        var email = principal.FindFirstValue(ClaimTypes.Email) ?? principal.Identity.Name ?? "uye@alpheon.local";
        var workspace = await workspaces.GetPrimaryAsync(userId, cancellationToken)
            ?? await workspaces.ProvisionForUserAsync(userId, email, cancellationToken: cancellationToken);
        currentWorkspace.WorkspaceId = workspace.Id;
        return new(workspace.Id, workspace.Name, userId, workspace.Role);
    }
}
