using Alpheon.Application;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class BacktestArtifactRetentionPolicyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeleteJobDirectory_RejectsLinkedAncestorOrNestedDirectory(bool linkedAncestor)
    {
        var root = Directory.CreateTempSubdirectory("alpheon-retention-link-").FullName;
        var workspaceId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var artifacts = Path.Combine(root, "artifacts");
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        var sentinel = Path.Combine(outside, "preserve.txt");
        File.WriteAllText(sentinel, "must survive");
        var job = BacktestArtifactRetentionPolicy.ResolveJobDirectory(artifacts, workspaceId, runId);
        Directory.CreateDirectory(linkedAncestor ? artifacts : job);
        var link = linkedAncestor ? Path.GetDirectoryName(job)! : Path.Combine(job, "linked");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
            Assert.Throws<UnauthorizedAccessException>(() =>
                BacktestArtifactRetentionWorker.DeleteJobDirectory(artifacts, workspaceId, runId));
            Assert.Equal("must survive", File.ReadAllText(sentinel));
        }
        finally
        {
            if (new DirectoryInfo(link).LinkTarget is not null) Directory.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RetainUntil_SnapshotsPlanDurationAtQueueTime()
    {
        var queuedAt = new DateTimeOffset(2026, 9, 2, 8, 0, 0, TimeSpan.Zero);

        Assert.Equal(queuedAt.AddDays(7), BacktestArtifactRetentionPolicy.RetainUntil(queuedAt, 7));
        Assert.Equal(queuedAt.AddDays(365), BacktestArtifactRetentionPolicy.RetainUntil(queuedAt, 365));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3651)]
    public void RetainUntil_RejectsUnsafeDurations(int days) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => BacktestArtifactRetentionPolicy.RetainUntil(DateTimeOffset.UtcNow, days));

    [Fact]
    public void IsAvailable_FailsClosedForMissingExpiredOrDeletedSnapshot()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.False(BacktestArtifactRetentionPolicy.IsAvailable(null, null, now));
        Assert.False(BacktestArtifactRetentionPolicy.IsAvailable(now, null, now));
        Assert.False(BacktestArtifactRetentionPolicy.IsAvailable(now.AddDays(1), now, now));
        Assert.True(BacktestArtifactRetentionPolicy.IsAvailable(now.AddDays(1), null, now));
    }

    [Fact]
    public void ResolveJobDirectory_IsExactlyWorkspaceAndRunScoped()
    {
        var root = Path.Combine(Path.GetTempPath(), "alpheon-retention-tests", Guid.NewGuid().ToString("N"));
        var workspaceId = Guid.NewGuid();
        var runId = Guid.NewGuid();

        var result = BacktestArtifactRetentionPolicy.ResolveJobDirectory(root, workspaceId, runId);

        Assert.Equal(Path.GetFullPath(Path.Combine(root, workspaceId.ToString("N"), runId.ToString("N"))), result);
    }

    [Fact]
    public void ResolveJobDirectory_RejectsVolumeRoot() =>
        Assert.Throws<InvalidOperationException>(() => BacktestArtifactRetentionPolicy.ResolveJobDirectory(
            Path.GetPathRoot(Path.GetTempPath())!, Guid.NewGuid(), Guid.NewGuid()));

    [Fact]
    public void DeleteJobDirectory_RemovesOnlyTheExactRunDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "alpheon-retention-tests", Guid.NewGuid().ToString("N"));
        var workspaceId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var siblingId = Guid.NewGuid();
        var job = BacktestArtifactRetentionPolicy.ResolveJobDirectory(root, workspaceId, runId);
        var sibling = BacktestArtifactRetentionPolicy.ResolveJobDirectory(root, workspaceId, siblingId);
        Directory.CreateDirectory(job);
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(job, "result.json"), "{}");
        File.WriteAllText(Path.Combine(sibling, "result.json"), "{}");

        try
        {
            Assert.True(BacktestArtifactRetentionWorker.DeleteJobDirectory(root, workspaceId, runId));
            Assert.False(Directory.Exists(job));
            Assert.True(Directory.Exists(sibling));
            Assert.False(BacktestArtifactRetentionWorker.DeleteJobDirectory(root, workspaceId, runId));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
