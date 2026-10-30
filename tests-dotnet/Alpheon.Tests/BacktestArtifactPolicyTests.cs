using Alpheon.Application;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class BacktestArtifactPolicyTests
{
    [Theory]
    [InlineData("result.json", "application/json; charset=utf-8")]
    [InlineData("trades.csv", "text/csv; charset=utf-8")]
    [InlineData("equity.csv", "text/csv; charset=utf-8")]
    [InlineData("signals.csv", "text/csv; charset=utf-8")]
    [InlineData("holdout-trades.csv", "text/csv; charset=utf-8")]
    [InlineData("holdout-equity.csv", "text/csv; charset=utf-8")]
    [InlineData("holdout-signals.csv", "text/csv; charset=utf-8")]
    public void TryResolve_AllowsOnlyPublishedArtifacts(string fileName, string contentType)
    {
        Assert.True(BacktestArtifactPolicy.TryResolve(fileName, out var rule));
        Assert.NotNull(rule);
        Assert.Equal(contentType, rule.ContentType);
    }

    [Theory]
    [InlineData("config.json")]
    [InlineData("../result.json")]
    [InlineData("..\\result.json")]
    [InlineData("result.json.exe")]
    [InlineData("")]
    public void TryResolve_RejectsUnpublishedOrTraversalNames(string fileName) =>
        Assert.False(BacktestArtifactPolicy.TryResolve(fileName, out _));

    [Fact]
    public void IsWithinJobDirectory_RejectsSiblingAndAcceptsDirectChild()
    {
        var root = Path.Combine(Path.GetTempPath(), "alpheon-artifacts", "workspace", "run");
        Assert.True(BacktestArtifactPolicy.IsWithinJobDirectory(root, Path.Combine(root, "trades.csv")));
        Assert.False(BacktestArtifactPolicy.IsWithinJobDirectory(root, Path.Combine(root, "..", "other", "trades.csv")));
    }

    [Theory]
    [InlineData("{\"files\":[\"result.json\",\"trades.csv\"]}", "trades.csv", true)]
    [InlineData("{\"files\":[\"result.json\"]}", "signals.csv", false)]
    [InlineData("{\"files\":[\"../trades.csv\"]}", "trades.csv", false)]
    [InlineData("not-json", "result.json", false)]
    [InlineData(null, "result.json", false)]
    [InlineData("null", "result.json", false)]
    [InlineData("[]", "result.json", false)]
    public void ManifestContains_FailsClosedForMissingOrMalformedEntries(string? manifest, string fileName, bool expected) =>
        Assert.Equal(expected, BacktestArtifactService.ManifestContains(manifest, fileName));

    [Fact]
    public void ManifestHash_AcceptsOnlySha256ForRequestedArtifact()
    {
        var expected = new string('a', 64);
        var manifest = $"{{\"hashes\":{{\"result.json\":\"{expected}\",\"equity.csv\":\"bad\"}}}}";

        Assert.Equal(expected, BacktestArtifactService.ManifestHash(manifest, "result.json"));
        Assert.Null(BacktestArtifactService.ManifestHash(manifest, "equity.csv"));
        Assert.Null(BacktestArtifactService.ManifestHash(manifest, "trades.csv"));
    }

    [Theory]
    [InlineData("{\"version\":2,\"files\":[\"result.json\"]}")]
    [InlineData("{\"version\":2,\"hashes\":{\"result.json\":\"bad\"}}")]
    [InlineData("{\"version\":2,\"hashes\":null}")]
    [InlineData("{\"version\":3}")]
    [InlineData("{\"version\":\"2\"}")]
    [InlineData("{\"version\":2,\"version\":1}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("invalid")]
    public void RequiredHashRejectsMalformedOrUnsupportedManifest(string manifest) =>
        Assert.Throws<InvalidDataException>(() => BacktestArtifactService.RequiredManifestHash(manifest, "result.json"));

    [Fact]
    public void VersionTwoRequiresEachRequestedHashWhileLegacyRemainsExplicitlyLimited()
    {
        var hash = new string('A', 64);
        var manifest = $"{{\"version\":2,\"hashes\":{{\"result.json\":\"{hash}\"}}}}";
        Assert.Equal(hash.ToLowerInvariant(), BacktestArtifactService.RequiredManifestHash(manifest, "result.json"));
        Assert.Throws<InvalidDataException>(() => BacktestArtifactService.RequiredManifestHash(manifest, "equity.csv"));
        Assert.Null(BacktestArtifactService.RequiredManifestHash("{\"files\":[\"result.json\"]}", "result.json"));
        Assert.Throws<InvalidDataException>(() => BacktestArtifactService.RequiredManifestHash(
            $"{{\"version\":2,\"hashes\":{{\"result.json\":\"{hash}\",\"result.json\":\"{hash}\"}}}}", "result.json"));
    }
}
