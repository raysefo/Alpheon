using System.Net;

namespace Alpheon.Infrastructure.Email;

internal static class AlpheonEmailTemplates
{
    internal static EmailContent Confirmation(string firstName, string confirmationUrl) => CreateActionEmail(
        "Alpheon — E-posta adresinizi doğrulayın",
        "Paper çalışma alanınız hazır",
        firstName,
        "E-posta adresinizi doğrulayın",
        "Hesabınızı etkinleştirerek stratejilerinizi ölçmeye ve paper çalışma alanınızı güvenle kullanmaya başlayın.",
        "E-posta adresimi doğrula",
        confirmationUrl,
        "Bu bağlantı yalnızca hesabınızı doğrulamak için kullanılabilir.");

    internal static EmailContent PasswordReset(string firstName, string resetUrl) => CreateActionEmail(
        "Alpheon — Şifrenizi yenileyin",
        "Güvenli hesap erişimi",
        firstName,
        "Şifrenizi yenileyin",
        "Alpheon hesabınız için bir şifre yenileme talebi aldık. Yeni şifrenizi güvenli bağlantı üzerinden oluşturabilirsiniz.",
        "Şifremi yenile",
        resetUrl,
        "Bu talebi siz oluşturmadıysanız e-postayı yok sayın; şifreniz değişmez.");

    internal static EmailContent TeamInvitation(string workspaceName, string role, string invitationUrl, DateTimeOffset expiresAt) => CreateActionEmail(
        "Alpheon — Çalışma alanı davetiniz",
        "Güvenli ekip daveti",
        "Alpheon kullanıcısı",
        $"{workspaceName} çalışma alanına davet edildiniz",
        $"Size {role} rolüyle erişim verildi. Davet {expiresAt.ToLocalTime():dd.MM.yyyy HH:mm} tarihine kadar geçerlidir.",
        "Daveti görüntüle",
        invitationUrl,
        "Bağlantı tek kullanımlıktır ve yalnız bu e-postayla açılan Alpheon hesabı tarafından kabul edilebilir.");

    internal static EmailContent PasswordResetCode(string firstName, string resetCode)
    {
        var name = NormalizeName(firstName);
        var code = WebUtility.HtmlEncode(resetCode);
        var html = Wrap(name, "Güvenli hesap erişimi", "Doğrulama kodunuz", "Şifre yenileme işlemini tamamlamak için aşağıdaki tek kullanımlık kodu girin.",
            $"<div style=\"margin:26px 0;padding:18px;border-radius:12px;background:#eefaf6;color:#073b32;font-size:26px;font-weight:800;letter-spacing:5px;text-align:center\">{code}</div>",
            "Bu talebi siz oluşturmadıysanız e-postayı yok sayın; şifreniz değişmez.");
        var plain = $"Merhaba {name},\n\nAlpheon şifre yenileme kodunuz: {resetCode}\n\nBu talebi siz oluşturmadıysanız e-postayı yok sayın.\n\nAlpheon";
        return new("Alpheon — Şifre yenileme kodunuz", html, plain);
    }

    private static EmailContent CreateActionEmail(string subject, string eyebrow, string firstName, string title, string copy,
        string actionLabel, string actionUrl, string securityNote)
    {
        var name = NormalizeName(firstName);
        var decodedUrl = WebUtility.HtmlDecode(actionUrl);
        var url = WebUtility.HtmlEncode(decodedUrl);
        var action = $"""
            <table role="presentation" cellspacing="0" cellpadding="0" border="0" style="margin:28px 0 0"><tr><td bgcolor="#35c99a" style="border-radius:12px;box-shadow:0 10px 24px rgba(25,150,115,.22)"><a href="{url}" style="display:inline-block;padding:15px 25px;border-radius:12px;color:#06261f;font-size:15px;font-weight:800;text-decoration:none">{WebUtility.HtmlEncode(actionLabel)}&nbsp;&nbsp;→</a></td></tr></table>
            <div style="margin-top:30px;padding-top:22px;border-top:1px solid #e3e9e6;color:#65736f;font-size:12px;line-height:1.6">Buton çalışmazsa bu bağlantıyı tarayıcınıza kopyalayın:<div style="margin-top:8px;padding:12px;border-radius:9px;background:#f2f6f4;color:#1b5c4d;word-break:break-all">{url}</div></div>
            """;
        var html = Wrap(name, eyebrow, title, copy, action, securityNote);
        var plain = $"Merhaba {name},\n\n{copy}\n\n{actionLabel}: {decodedUrl}\n\n{securityNote}\n\nAlpheon";
        return new(subject, html, plain);
    }

    private static string Wrap(string name, string eyebrow, string title, string copy, string action, string securityNote) => $$"""
        <!doctype html><html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="color-scheme" content="light only"><title>{{WebUtility.HtmlEncode(title)}}</title><style>@media only screen and (max-width:620px){.shell{width:100%!important}.card{border-radius:0!important}.pad{padding-left:24px!important;padding-right:24px!important} }</style></head>
        <body style="margin:0;padding:0;background:#f1f5f3;color:#081c18;font-family:'Segoe UI',Arial,sans-serif;-webkit-text-size-adjust:100%"><div style="display:none;max-height:0;overflow:hidden;opacity:0;color:transparent">{{WebUtility.HtmlEncode(copy)}}</div><table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="width:100%;background:#f1f5f3"><tr><td align="center" style="padding:40px 12px"><table role="presentation" width="600" cellspacing="0" cellpadding="0" border="0" class="shell" style="width:600px;max-width:600px"><tr><td style="padding:0 0 18px 4px"><table role="presentation" cellspacing="0" cellpadding="0" border="0"><tr><td width="44" height="44" align="center" style="width:44px;height:44px;border-radius:50%;background:#35c99a;color:#06261f;font-size:19px;font-weight:900">A</td><td style="padding-left:12px;color:#081c18;font-size:20px;font-weight:800;letter-spacing:-.4px">Alpheon</td></tr></table></td></tr><tr><td class="card" style="overflow:hidden;border:1px solid #dbe5e1;border-radius:22px;background:#fff;box-shadow:0 18px 45px rgba(8,28,24,.11)"><table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0"><tr><td style="height:6px;background:#35c99a;font-size:0;line-height:0">&nbsp;</td></tr><tr><td class="pad" style="padding:42px 48px 38px"><div style="color:#168c6d;font-size:12px;font-weight:800;letter-spacing:1.4px;text-transform:uppercase">{{WebUtility.HtmlEncode(eyebrow)}}</div><h1 style="margin:15px 0 14px;color:#081c18;font-size:30px;line-height:1.18;letter-spacing:-.8px">{{WebUtility.HtmlEncode(title)}}</h1><p style="margin:0;color:#445650;font-size:16px;line-height:1.7">Merhaba {{WebUtility.HtmlEncode(name)}},</p><p style="margin:10px 0 0;color:#445650;font-size:16px;line-height:1.7">{{WebUtility.HtmlEncode(copy)}}</p>{{action}}</td></tr></table></td></tr><tr><td align="center" style="padding:22px 24px 0;color:#73817c;font-size:12px;line-height:1.6">{{WebUtility.HtmlEncode(securityNote)}}<br>© {{DateTime.UtcNow.Year}} Alpheon · Önce kuralı gör. Sonra sonucu ölç.</td></tr></table></td></tr></table></body></html>
        """;

    private static string NormalizeName(string? firstName) => string.IsNullOrWhiteSpace(firstName) ? "Alpheon kullanıcısı" : firstName.Trim();

    internal sealed record EmailContent(string Subject, string HtmlBody, string PlainTextBody);
}
