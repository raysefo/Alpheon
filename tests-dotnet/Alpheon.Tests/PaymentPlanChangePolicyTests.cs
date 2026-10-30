using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class PaymentPlanChangePolicyTests
{
    [Fact]
    public void SameProductAndIntervalWithProviderReferences_IsEligible()
    {
        var current = Price(BillingInterval.Monthly, "product", "current-plan");
        var target = Price(BillingInterval.Monthly, "product", "target-plan");

        Assert.Null(PaymentPlanChangePolicy.GetBlockCode(current, target, "subscription", false));
    }

    [Theory]
    [InlineData(BillingInterval.Monthly, BillingInterval.Yearly, "product", "product", "subscription", "target", "billing_interval_mismatch")]
    [InlineData(BillingInterval.Monthly, BillingInterval.Monthly, null, "product", "subscription", "target", "current_product_reference_missing")]
    [InlineData(BillingInterval.Monthly, BillingInterval.Monthly, "product", null, "subscription", "target", "target_product_reference_missing")]
    [InlineData(BillingInterval.Monthly, BillingInterval.Monthly, "product-a", "product-b", "subscription", "target", "provider_product_mismatch")]
    [InlineData(BillingInterval.Monthly, BillingInterval.Monthly, "product", "product", null, "target", "subscription_reference_missing")]
    [InlineData(BillingInterval.Monthly, BillingInterval.Monthly, "product", "product", "subscription", null, "target_plan_reference_missing")]
    public void ProviderConstraint_IsFailClosed(
        BillingInterval currentInterval,
        BillingInterval targetInterval,
        string? currentProduct,
        string? targetProduct,
        string? subscriptionReference,
        string? targetPlan,
        string expected)
    {
        var current = Price(currentInterval, currentProduct, "current-plan");
        var target = Price(targetInterval, targetProduct, targetPlan);

        Assert.Equal(expected, PaymentPlanChangePolicy.GetBlockCode(current, target, subscriptionReference, false));
    }

    [Fact]
    public void SandboxMayOmitProviderReferencesButNotBillingIntervalRule()
    {
        var monthly = Price(BillingInterval.Monthly, null, null);
        var anotherMonthly = Price(BillingInterval.Monthly, null, null);
        var yearly = Price(BillingInterval.Yearly, null, null);

        Assert.Null(PaymentPlanChangePolicy.GetBlockCode(monthly, anotherMonthly, "sandbox", true));
        Assert.Equal("billing_interval_mismatch",
            PaymentPlanChangePolicy.GetBlockCode(monthly, yearly, "sandbox", true));
    }

    private static PlanPrice Price(BillingInterval interval, string? productReference, string? planReference) => new()
    {
        SubscriptionPlanId = Guid.NewGuid(),
        Interval = interval,
        Amount = 1,
        ProviderProductReference = productReference,
        ProviderPlanReference = planReference
    };
}
