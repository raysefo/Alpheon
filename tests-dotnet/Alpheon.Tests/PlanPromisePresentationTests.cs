using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class PlanPromisePresentationTests
{
    [Fact]
    public void CatalogAndCheckoutProjectionProduceTheSameCustomerPromises()
    {
        foreach (var plan in PlanCatalog.All.Where(item => item.Prices.Count > 0))
        {
            var price = plan.Prices[0];
            var checkout = new BillingPlanOption(price.Id, plan.Code, plan.Name, plan.Description, price.Interval,
                price.Amount, price.Currency, price.TrialDays, plan.Features, plan.MaxWorkers, plan.MaxTeamMembers,
                plan.MaxUniverseSize, plan.ReportRetentionDays, plan.ArtifactRetentionDays);

            Assert.Equal(PlanPromisePresentation.Highlights(plan, includeTrial: true),
                PlanPromisePresentation.Highlights(checkout, includeTrial: true));
        }
    }

    [Fact]
    public void EveryPresentedFeatureMatchesTheAuthoritativePlanBitmask()
    {
        foreach (var plan in PlanCatalog.All)
        {
            var highlights = PlanPromisePresentation.Highlights(plan);
            foreach (var promise in PlanPromisePresentation.FeaturePromises)
                Assert.Equal(plan.Has(promise.Feature), highlights.Contains(promise.Label, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ProfessionalPromiseIncludesPdfAndCoinUniverseButNeverLiveTrading()
    {
        var highlights = PlanPromisePresentation.Highlights(PlanCatalog.Professional);

        Assert.Contains("50 coin/parite", highlights);
        Assert.Contains("Doğrulanmış PDF/CSV/JSON kanıt dışa aktarma", highlights);
        Assert.Contains("TradingView sinyal bağlantısı", highlights);
        Assert.Contains("Salt okunur dış API", highlights);
        Assert.DoesNotContain(highlights, text => text.Contains("canlı", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("—", PlanPromisePresentation.Availability(PlanCatalog.Professional.Features, PlanFeature.LiveTrading));
    }

    [Theory]
    [InlineData(30, "30 gün")]
    [InlineData(1095, "3 yıl")]
    [InlineData(1825, "5 yıl")]
    public void RetentionUsesOneTurkishVocabulary(int days, string expected) =>
        Assert.Equal(expected, PlanPromisePresentation.Retention(days));
}
