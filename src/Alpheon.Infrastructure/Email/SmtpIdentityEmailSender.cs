using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Email;

public sealed class SmtpIdentityEmailSender(IOptions<SmtpOptions> options, ILogger<SmtpIdentityEmailSender> logger)
    : IEmailSender<ApplicationUser>
{
    private readonly SmtpOptions _options = options.Value;

    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        SendAsync(email, AlpheonEmailTemplates.Confirmation(user.FirstName, confirmationLink));

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        SendAsync(email, AlpheonEmailTemplates.PasswordReset(user.FirstName, resetLink));

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        SendAsync(email, AlpheonEmailTemplates.PasswordResetCode(user.FirstName, resetCode));

    private async Task SendAsync(string recipient, AlpheonEmailTemplates.EmailContent content)
    {
        ValidateConfiguration();
        using var message = new MailMessage
        {
            From = new MailAddress(_options.FromAddress, _options.FromName, Encoding.UTF8),
            Subject = content.Subject,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8
        };
        message.To.Add(new MailAddress(recipient));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(content.PlainTextBody, Encoding.UTF8, MediaTypeNames.Text.Plain));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(content.HtmlBody, Encoding.UTF8, MediaTypeNames.Text.Html));

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            EnableSsl = _options.UseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = string.IsNullOrWhiteSpace(_options.Username),
            Credentials = string.IsNullOrWhiteSpace(_options.Username)
                ? CredentialCache.DefaultNetworkCredentials
                : new NetworkCredential(_options.Username, _options.Password)
        };
        await client.SendMailAsync(message);
        logger.LogInformation("Alpheon hesap e-postası gönderildi. Recipient={Recipient} Subject={Subject}", recipient, content.Subject);
    }

    private void ValidateConfiguration()
    {
        if (string.IsNullOrWhiteSpace(_options.Host) || _options.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(_options.FromAddress))
            throw new InvalidOperationException("Email:Smtp yapılandırması eksik veya geçersiz.");
    }
}
