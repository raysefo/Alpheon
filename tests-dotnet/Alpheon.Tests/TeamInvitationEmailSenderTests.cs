using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Email;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using System.Net.Mail;

namespace Alpheon.Tests;

public sealed class TeamInvitationEmailSenderTests
{
    [Theory]
    [InlineData("smtp", "smtp_failure")]
    [InlineData("address", "invalid_address")]
    [InlineData("configuration", "configuration_failure")]
    public void FailureLogging_DoesNotExposeProviderRecipientOrInviteSecrets(string kind, string expectedCode)
    {
        const string sensitive = "private@example.com https://alpheon.app/ekip-katil?token=secret-provider-response";
        Exception exception = kind switch
        {
            "smtp" => new SmtpFailedRecipientException(sensitive, "private@example.com", new Exception(sensitive)),
            "address" => new FormatException(sensitive, new Exception(sensitive)),
            _ => new InvalidOperationException(sensitive, new Exception(sensitive))
        };
        var logger = new CapturingLogger();

        SmtpTeamInvitationEmailSender.LogDeliveryFailure(logger, exception);

        Assert.Null(logger.Exception);
        Assert.Contains(expectedCode, logger.Message);
        Assert.DoesNotContain("private", logger.Message);
        Assert.DoesNotContain("secret", logger.Message);
        Assert.DoesNotContain("https", logger.Message);
        Assert.Equal(LogLevel.Warning, logger.Level);
    }

    private sealed class CapturingLogger : ILogger
    {
        public string Message { get; private set; } = string.Empty;
        public Exception? Exception { get; private set; }
        public LogLevel Level { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Message = formatter(state, exception);
            Exception = exception;
            Level = logLevel;
        }
    }

    [Fact]
    public async Task SendAsync_PreservesInviteFlowWhenSmtpIsNotConfigured()
    {
        var dispatcher = new SmtpEmailDispatcher(Options.Create(new SmtpOptions
        {
            Host = string.Empty,
            Port = 587,
            FromAddress = "no-reply@alpheon.app"
        }));
        var sender = new SmtpTeamInvitationEmailSender(
            dispatcher,
            NullLogger<SmtpTeamInvitationEmailSender>.Instance);

        var result = await sender.SendAsync(new(
            "uye@example.com",
            "Araştırma",
            WorkspaceRole.Analyst,
            "https://localhost/ekip-katil?token=secret",
            DateTimeOffset.UtcNow.AddDays(7)));

        Assert.False(result.Delivered);
        Assert.Contains("bağlantıyı", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Smtp", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", result.Message, StringComparison.Ordinal);
    }
}
