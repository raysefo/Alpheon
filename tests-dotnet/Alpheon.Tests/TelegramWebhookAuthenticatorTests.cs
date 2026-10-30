using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Services;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class TelegramWebhookAuthenticatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-secret")]
    [InlineData("correct-secret-extra")]
    public void IsValid_RejectsMissingOrIncorrectSecret(string? supplied)
    {
        var sut = Create("correct-secret");

        Assert.False(sut.IsValid(supplied));
    }

    [Fact]
    public void IsValid_AcceptsExactSecret()
    {
        var sut = Create("correct-secret");

        Assert.True(sut.IsValid("correct-secret"));
    }

    [Fact]
    public void IsValid_FailsClosedWhenServerSecretIsNotConfigured()
    {
        var sut = Create("");

        Assert.False(sut.IsValid("any-value"));
    }

    private static TelegramWebhookAuthenticator Create(string secret) => new(
        Options.Create(new PythonEngineOptions
        {
            Telegram = new TelegramOptions { WebhookSecret = secret }
        }));
}
