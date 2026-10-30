using System.Net.Mail;
using Alpheon.Application;
using Alpheon.Domain;
using Microsoft.Extensions.Logging;

namespace Alpheon.Infrastructure.Email;

public sealed class SmtpTeamInvitationEmailSender(
    SmtpEmailDispatcher dispatcher,
    ILogger<SmtpTeamInvitationEmailSender> logger) : ITeamInvitationEmailSender
{
    public async Task<TeamInvitationDeliveryResult> SendAsync(
        TeamInvitationEmail invitation,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var content = AlpheonEmailTemplates.TeamInvitation(
                invitation.WorkspaceName,
                RoleLabel(invitation.Role),
                invitation.InvitationUrl,
                invitation.ExpiresAt);
            await dispatcher.SendAsync(invitation.Recipient, content, cancellationToken);
            logger.LogInformation("Alpheon ekip daveti e-postası gönderildi. WorkspaceIdKnown={WorkspaceIdKnown}", !string.IsNullOrWhiteSpace(invitation.WorkspaceName));
            return new(true, "Davet e-postası gönderildi.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or SmtpException or FormatException)
        {
            LogDeliveryFailure(logger, exception);
            return new(false, "Davet oluşturuldu ancak e-posta gönderilemedi. Aşağıdaki güvenli bağlantıyı hedef kullanıcıyla paylaşabilirsiniz.");
        }
    }

    internal static void LogDeliveryFailure(ILogger logger, Exception exception)
    {
        // SMTP exceptions can contain the recipient and provider response (also
        // in inner exceptions). Never pass the exception object to a log sink.
        var failureCode = exception switch
        {
            SmtpException => "smtp_failure",
            FormatException => "invalid_address",
            _ => "configuration_failure"
        };
        logger.LogWarning("Alpheon ekip daveti e-postası gönderilemedi. FailureCode={FailureCode}", failureCode);
    }

    private static string RoleLabel(WorkspaceRole role) => role switch
    {
        WorkspaceRole.Admin => "Yönetici",
        WorkspaceRole.Analyst => "Analist",
        WorkspaceRole.Viewer => "İzleyici",
        _ => "Ekip üyesi"
    };
}
