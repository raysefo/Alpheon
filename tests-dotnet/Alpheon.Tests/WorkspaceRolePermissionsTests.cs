using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class WorkspaceRolePermissionsTests
{
    [Theory]
    [InlineData(WorkspaceRole.Owner, true, true)]
    [InlineData(WorkspaceRole.Admin, true, true)]
    [InlineData(WorkspaceRole.Analyst, true, false)]
    [InlineData(WorkspaceRole.Viewer, false, false)]
    public void WriteAndManagePermissionsMatchProductRoles(WorkspaceRole role, bool canWrite, bool canManage)
    {
        Assert.True(WorkspaceRolePermissions.CanRead(role));
        Assert.Equal(canWrite, WorkspaceRolePermissions.CanWrite(role));
        Assert.Equal(canManage, WorkspaceRolePermissions.CanManage(role));
    }

    [Fact]
    public void MissingMembershipHasNoPermission()
    {
        Assert.False(WorkspaceRolePermissions.CanRead(null));
        Assert.False(WorkspaceRolePermissions.CanWrite(null));
        Assert.False(WorkspaceRolePermissions.CanManage(null));
    }
}
