using Alpheon.Infrastructure.Engine;

namespace Alpheon.Tests;

public sealed class WorkspaceEngineApiKeyTests
{
    private const string MasterKey = "master-key-used-only-for-contract-tests-123456";

    [Fact]
    public void Derive_IsStableAndDoesNotExposeMasterKey()
    {
        var workspaceId = Guid.Parse("c25016af-b84c-4bd6-910f-1d09eb80a5e7");
        var engineId = Guid.Parse("dcbb98e4-0c3a-4dbd-b2db-9a62b07cf142");

        var first = WorkspaceEngineApiKey.Derive(MasterKey, workspaceId, engineId);
        var second = WorkspaceEngineApiKey.Derive(MasterKey, workspaceId, engineId);

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
        Assert.DoesNotContain(MasterKey, first, StringComparison.Ordinal);
    }

    [Fact]
    public void Derive_BindsKeyToBothWorkspaceAndEngine()
    {
        var workspaceA = Guid.Parse("89f9706f-a1ac-42ea-82e2-bdc5514243c2");
        var workspaceB = Guid.Parse("b925debb-6c31-4f51-8cd0-290d77479123");
        var engineA = Guid.Parse("145d486e-b58f-46a3-a2c5-b8177339749f");
        var engineB = Guid.Parse("086fa9fd-f674-47cd-9ab4-179009f5834f");

        var baseline = WorkspaceEngineApiKey.Derive(MasterKey, workspaceA, engineA);

        Assert.NotEqual(baseline, WorkspaceEngineApiKey.Derive(MasterKey, workspaceB, engineA));
        Assert.NotEqual(baseline, WorkspaceEngineApiKey.Derive(MasterKey, workspaceA, engineB));
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short")]
    public void Derive_FailsClosedForWeakMasterKey(string key) =>
        Assert.Throws<InvalidOperationException>(() => WorkspaceEngineApiKey.Derive(key, Guid.NewGuid(), Guid.NewGuid()));
}
