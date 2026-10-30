using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class AccountSecurityPolicyTests
{
    [Fact]
    public void Sensitive_exchange_action_allows_two_factor_account() =>
        AccountSecurityPolicy.RequireTwoFactor(true);

    [Fact]
    public void Sensitive_exchange_action_rejects_account_without_two_factor()
    {
        var exception = Assert.Throws<UnauthorizedAccessException>(() =>
            AccountSecurityPolicy.RequireTwoFactor(false));

        Assert.Equal(AccountSecurityPolicy.TwoFactorRequiredMessage, exception.Message);
    }
}
