using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace Alpheon.Infrastructure.Email;

public sealed class SmtpIdentityEmailSender(SmtpEmailDispatcher dispatcher, ILogger<SmtpIdentityEmailSender> logger)
    : IEmailSender<ApplicationUser>
{
    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        SendAsync(email, AlpheonEmailTemplates.Confirmation(user.FirstName, confirmationLink));

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        SendAsync(email, AlpheonEmailTemplates.PasswordReset(user.FirstName, resetLink));

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        SendAsync(email, AlpheonEmailTemplates.PasswordResetCode(user.FirstName, resetCode));

    private async Task SendAsync(string recipient, AlpheonEmailTemplates.EmailContent content)
    {
        await dispatcher.SendAsync(recipient, content);
        logger.LogInformation("Alpheon hesap e-postası gönderildi. Subject={Subject}", content.Subject);
    }
}
