using Alpheon.Infrastructure.Email;

namespace Alpheon.Tests;

public sealed class AlpheonEmailTemplatesTests
{
    [Fact]
    public void ConfirmationIsBrandedResponsiveAndContainsTextAlternative()
    {
        var content = AlpheonEmailTemplates.Confirmation("Cenk <Yönetici>", "https://localhost/onay?code=a%2Bb&user=1");

        Assert.Contains("Alpheon", content.Subject);
        Assert.Contains("<table", content.HtmlBody);
        Assert.Contains("@media only screen", content.HtmlBody);
        Assert.Contains("Cenk &lt;", content.HtmlBody);
        Assert.Contains("netici&gt;", content.HtmlBody);
        Assert.Contains("E-posta adresimi doğrula", content.HtmlBody);
        Assert.Contains("Buton çalışmazsa", content.HtmlBody);
        Assert.Contains("https://localhost/onay?code=a%2Bb&amp;user=1", content.HtmlBody);
        Assert.Contains("https://localhost/onay?code=a%2Bb&user=1", content.PlainTextBody);
    }

    [Fact]
    public void ConfirmationNormalizesAlreadyEncodedIdentityUrl()
    {
        var content = AlpheonEmailTemplates.Confirmation("Deniz", "https://localhost/onay?code=abc&amp;user=1");

        Assert.DoesNotContain("&amp;amp;", content.HtmlBody);
        Assert.Contains("https://localhost/onay?code=abc&user=1", content.PlainTextBody);
    }

    [Fact]
    public void TeamInvitationExplainsRoleExpiryAndSingleUseProtection()
    {
        var expiresAt = new DateTimeOffset(2026, 9, 9, 12, 30, 0, TimeSpan.Zero);
        var content = AlpheonEmailTemplates.TeamInvitation(
            "Momentum & Risk <TR>",
            "Analist",
            "https://localhost/ekip-katil?token=a%2Bb&source=email",
            expiresAt);

        Assert.Equal("Alpheon — Çalışma alanı davetiniz", content.Subject);
        Assert.Contains("Momentum &amp; Risk &lt;TR&gt;", content.HtmlBody);
        Assert.Contains("Analist", content.HtmlBody);
        Assert.Contains("tek kullanımlıktır", content.HtmlBody);
        Assert.Contains("https://localhost/ekip-katil?token=a%2Bb&amp;source=email", content.HtmlBody);
        Assert.Contains("https://localhost/ekip-katil?token=a%2Bb&source=email", content.PlainTextBody);
    }
}
