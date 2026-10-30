using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class ExchangeFeedbackTests
{
    public static IEnumerable<object[]> Errors()
    {
        const string secret = "sensitive-key sql-server https://provider/private";
        yield return [new Exception(secret)];
        yield return [new InvalidOperationException(secret, new Exception(secret))];
        yield return [new ArgumentException(secret, secret)];
        yield return [new ArgumentOutOfRangeException(secret, secret, secret)];
        yield return [new UnauthorizedAccessException(secret)];
        yield return [new KeyNotFoundException(secret)];
        yield return [new HttpRequestException(secret)];
        yield return [new TaskCanceledException(secret)];
        yield return [new TimeoutException(secret)];
    }

    [Theory]
    [MemberData(nameof(Errors))]
    public void FailureNeverExposesTechnicalOrSecretText(Exception error)
    {
        var text = ExchangeFeedback.Failure(error);
        Assert.DoesNotContain("sensitive-key", text);
        Assert.DoesNotContain("sql-server", text);
        Assert.DoesNotContain("https://", text);
        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    [Fact]
    public void AmbiguousFailureDoesNotEncourageBlindResubmission()
    {
        Assert.Contains("Yeniden denemeden önce", ExchangeFeedback.Failure(new HttpRequestException()));
        Assert.Contains("iki aşamalı", ExchangeFeedback.Failure(new UnauthorizedAccessException()));
    }
}
