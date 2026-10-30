namespace Alpheon.Domain;

public static class PaymentPlanChangePolicy
{
    public static string? GetBlockCode(
        PlanPrice? currentPrice,
        PlanPrice targetPrice,
        string? providerSubscriptionReference,
        bool allowUnconfiguredSandbox)
    {
        if (currentPrice is null) return "current_price_missing";
        if (currentPrice.Interval != targetPrice.Interval) return "billing_interval_mismatch";
        if (allowUnconfiguredSandbox) return null;
        if (string.IsNullOrWhiteSpace(currentPrice.ProviderProductReference)) return "current_product_reference_missing";
        if (string.IsNullOrWhiteSpace(targetPrice.ProviderProductReference)) return "target_product_reference_missing";
        if (!string.Equals(currentPrice.ProviderProductReference, targetPrice.ProviderProductReference, StringComparison.Ordinal))
            return "provider_product_mismatch";
        if (string.IsNullOrWhiteSpace(providerSubscriptionReference)) return "subscription_reference_missing";
        if (string.IsNullOrWhiteSpace(targetPrice.ProviderPlanReference)) return "target_plan_reference_missing";
        return null;
    }
}
