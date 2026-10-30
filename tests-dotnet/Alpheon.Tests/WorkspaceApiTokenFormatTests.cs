using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class WorkspaceApiTokenFormatTests
{
    [Fact]
    public void SummaryWarnsDuringLastFourteenDaysAndMarksExpiry()
    {
        var now = new DateTimeOffset(2026, 9, 8, 12, 0, 0, TimeSpan.Zero);
        var token = new WorkspaceApiTokenSummary(Guid.NewGuid(), "Rapor", "alp_…", ApiAccessScope.ReportsRead,
            now.AddDays(-1), now.AddDays(14), null, 0);

        Assert.True(token.IsActiveAt(now));
        Assert.True(token.NeedsRotationAt(now));
        Assert.False(token.NeedsRotationAt(now.AddDays(14)));
        Assert.False(token.IsActiveAt(now.AddDays(14)));
        Assert.False((token with { ExpiresAt = now.AddDays(15) }).NeedsRotationAt(now));
    }

    [Fact]
    public void IssuedTokenRoundTripsThroughAuthorizationHeader()
    {
        var id = Guid.NewGuid();
        var token = WorkspaceApiTokenFormat.Issue(id);
        var parsed = WorkspaceApiTokenFormat.ParseAuthorization("Bearer " + token);

        Assert.NotNull(parsed);
        Assert.Equal(id, parsed.Value.Id);
        Assert.Equal(token, parsed.Value.Token);
        Assert.True(WorkspaceApiTokenFormat.FixedTimeHashEquals(WorkspaceApiTokenFormat.Hash(token), token));
        Assert.False(WorkspaceApiTokenFormat.FixedTimeHashEquals(WorkspaceApiTokenFormat.Hash(token), token + "x"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic abc")]
    [InlineData("Bearer secret-in-query")]
    [InlineData("Bearer alp_not-a-guid.secretsecretsecretsecretsecretsecretsecretsecret")]
    [InlineData("Bearer alp_00000000000000000000000000000000.short")]
    [InlineData("Bearer alp_00000000000000000000000000000000.secret?invalidsecretinvalidsecretinvalidsecret")]
    public void MalformedCredentialsFailClosed(string? header) =>
        Assert.Null(WorkspaceApiTokenFormat.ParseAuthorization(header));

    [Fact]
    public void IssuanceUsesIndependentHighEntropySecrets()
    {
        var id = Guid.NewGuid();
        var first = WorkspaceApiTokenFormat.Issue(id);
        var second = WorkspaceApiTokenFormat.Issue(id);
        Assert.NotEqual(first, second);
        Assert.Equal(64, WorkspaceApiTokenFormat.Hash(first).Length);
    }
}
