using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Alpheon.Tests;

public sealed class PlanCatalogContractTests
{
    [Fact]
    public void Catalog_HasUniqueCoherentLimitsPricesAndFailClosedLiveFeature()
    {
        Assert.Equal(3, PlanCatalog.All.Count);
        Assert.Equal(PlanCatalog.All.Count, PlanCatalog.All.Select(x => x.Id).Distinct().Count());
        Assert.Equal(PlanCatalog.All.Count, PlanCatalog.All.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(PlanCatalog.All, x => x.Has(PlanFeature.LiveTrading));

        foreach (var plan in PlanCatalog.All)
        {
            Assert.True(plan.Has(PlanFeature.PaperTrading));
            Assert.InRange(plan.MaxWorkers, 1, 2);
            Assert.InRange(plan.MaxUniverseSize, 5, 50);
            Assert.InRange(plan.ReportRetentionDays, 30, 1825);
            Assert.InRange(plan.ArtifactRetentionDays, 7, 365);
            Assert.Equal(plan.MaxTeamMembers > 1, plan.Has(PlanFeature.Team));
        }

        Assert.True(PlanCatalog.Analysis.Has(PlanFeature.Team));
        Assert.False(PlanCatalog.Analysis.Has(PlanFeature.ExchangeTestnet));
        Assert.True(PlanCatalog.Professional.Has(PlanFeature.ExchangeTestnet));
        Assert.True(PlanCatalog.Professional.Has(PlanFeature.TradingView));
        Assert.True(PlanCatalog.Professional.Has(PlanFeature.ExternalApi));
        Assert.False(PlanCatalog.Analysis.Has(PlanFeature.TradingView));
        Assert.False(PlanCatalog.Analysis.Has(PlanFeature.ExternalApi));
        Assert.Equal(50, PlanCatalog.Professional.MaxUniverseSize);
        Assert.True(PlanCatalog.Paper.ArtifactRetentionDays < PlanCatalog.Analysis.ArtifactRetentionDays);
        Assert.True(PlanCatalog.Analysis.ArtifactRetentionDays < PlanCatalog.Professional.ArtifactRetentionDays);

        var priceIds = PlanCatalog.All.SelectMany(x => x.Prices).Select(x => x.Id).ToList();
        Assert.Equal(priceIds.Count, priceIds.Distinct().Count());
        foreach (var paid in PlanCatalog.All.Where(x => x.Prices.Count > 0))
        {
            var monthly = Assert.Single(paid.Prices, x => x.Interval == BillingInterval.Monthly);
            var yearly = Assert.Single(paid.Prices, x => x.Interval == BillingInterval.Yearly);
            Assert.Equal(monthly.Amount * 10, yearly.Amount);
            Assert.Equal(14, monthly.TrialDays);
            Assert.Equal(14, yearly.TrialDays);
            Assert.Equal("TRY", monthly.Currency);
            Assert.Equal("TRY", yearly.Currency);
        }
    }

    [Fact]
    public void EfSeed_IsAnExactProjectionOfPublicPlanCatalog()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=AlpheonPlanContract;Trusted_Connection=True")
            .Options;
        using var db = new ApplicationDbContext(options, new CurrentWorkspace());
        var designTimeModel = db.GetService<IDesignTimeModel>().Model;
        var planSeeds = designTimeModel.FindEntityType(typeof(SubscriptionPlan))!.GetSeedData()
            .ToDictionary(x => Required<string>(x, nameof(SubscriptionPlan.Code)));
        var priceSeeds = designTimeModel.FindEntityType(typeof(PlanPrice))!.GetSeedData()
            .ToDictionary(x => Required<Guid>(x, nameof(PlanPrice.Id)));

        foreach (var plan in PlanCatalog.All)
        {
            var seed = planSeeds[plan.Code];
            Assert.Equal(plan.Id, seed[nameof(SubscriptionPlan.Id)]);
            Assert.Equal(plan.Name, seed[nameof(SubscriptionPlan.Name)]);
            Assert.Equal(plan.Features, seed[nameof(SubscriptionPlan.Features)]);
            Assert.Equal(plan.MaxWorkers, seed[nameof(SubscriptionPlan.MaxWorkers)]);
            Assert.Equal(plan.MaxTeamMembers, seed[nameof(SubscriptionPlan.MaxTeamMembers)]);
            Assert.Equal(plan.MaxUniverseSize, seed[nameof(SubscriptionPlan.MaxUniverseSize)]);
            Assert.Equal(plan.ReportRetentionDays, seed[nameof(SubscriptionPlan.ReportRetentionDays)]);

            foreach (var price in plan.Prices)
            {
                var priceSeed = priceSeeds[price.Id];
                Assert.Equal(plan.Id, priceSeed[nameof(PlanPrice.SubscriptionPlanId)]);
                Assert.Equal(price.Interval, priceSeed[nameof(PlanPrice.Interval)]);
                Assert.Equal(price.Amount, priceSeed[nameof(PlanPrice.Amount)]);
                Assert.Equal(price.Currency, priceSeed[nameof(PlanPrice.Currency)]);
                Assert.Equal(price.TrialDays, priceSeed[nameof(PlanPrice.TrialDays)]);
            }
        }
    }

    private static T Required<T>(IDictionary<string, object?> values, string key) where T : notnull =>
        values[key] is T value ? value : throw new InvalidOperationException($"Seed alanı eksik veya türü geçersiz: {key}");
}
