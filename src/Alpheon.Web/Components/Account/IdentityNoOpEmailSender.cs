using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Alpheon.Web.Data;

namespace Alpheon.Web.Components.Account;

// Remove the "else if (EmailSender is IdentityNoOpEmailSender)" block from RegisterConfirmation.razor after updating with a real implementation.
internal sealed class IdentityNoOpEmailSender : IEmailSender<ApplicationUser>
{
    private readonly IEmailSender emailSender = new NoOpEmailSender();

    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        emailSender.SendEmailAsync(email, "E-posta adresinizi doğrulayın", $"Hesabınızı doğrulamak için <a href='{confirmationLink}'>buraya tıklayın</a>.");

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        emailSender.SendEmailAsync(email, "Şifrenizi sıfırlayın", $"Şifrenizi sıfırlamak için <a href='{resetLink}'>buraya tıklayın</a>.");

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        emailSender.SendEmailAsync(email, "Şifrenizi sıfırlayın", $"Şifrenizi şu kodla sıfırlayın: {resetCode}");
}
