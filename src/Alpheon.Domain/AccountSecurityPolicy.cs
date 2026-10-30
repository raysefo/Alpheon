namespace Alpheon.Domain;

public static class AccountSecurityPolicy
{
    public const string TwoFactorRequiredMessage =
        "Borsa kimlik bilgileriyle işlem yapmadan önce hesabınızda iki aşamalı doğrulamayı etkinleştirin.";

    public static void RequireTwoFactor(bool enabled)
    {
        if (!enabled)
            throw new UnauthorizedAccessException(TwoFactorRequiredMessage);
    }
}
