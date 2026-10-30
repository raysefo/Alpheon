using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class BacktestEvidenceCodeTests
{
    [Fact]
    public void IssuedCodeRoundTripsAndUsesIndependentSecret()
    {
        var id = Guid.NewGuid();
        var first = BacktestEvidenceCode.Issue(id);
        var second = BacktestEvidenceCode.Issue(id);
        var parsed = BacktestEvidenceCode.Parse(first);

        Assert.NotNull(parsed);
        Assert.Equal(id, parsed.Value.Id);
        Assert.NotEqual(first, second);
        Assert.True(BacktestEvidenceCode.FixedTimeHashEquals(BacktestEvidenceCode.Hash(first), first));
        Assert.False(BacktestEvidenceCode.FixedTimeHashEquals(BacktestEvidenceCode.Hash(first), first + "x"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("alpvr_bad.short")]
    [InlineData("alpvr_00000000000000000000000000000000.short")]
    [InlineData("alpvr_00000000000000000000000000000000.secret?invalidsecretinvalidsecretinvalidsecret")]
    public void MalformedCodesFailClosed(string? value) => Assert.Null(BacktestEvidenceCode.Parse(value));
}
