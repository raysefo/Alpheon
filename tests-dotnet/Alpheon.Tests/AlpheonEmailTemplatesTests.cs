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
}
