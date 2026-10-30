namespace Alpheon.Domain;

public static class WorkspaceRolePermissions
{
    public static bool CanRead(WorkspaceRole? role) => role is not null;
    public static bool CanWrite(WorkspaceRole? role) => role is WorkspaceRole.Owner or WorkspaceRole.Admin or WorkspaceRole.Analyst;
    public static bool CanManage(WorkspaceRole? role) => role is WorkspaceRole.Owner or WorkspaceRole.Admin;
}
