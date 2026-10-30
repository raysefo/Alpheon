using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class StrategyTemplateCatalogTests
{
    [Fact]
    public void Catalog_has_one_safe_starting_point_for_each_goal()
    {
        Assert.Equal(Enum.GetValues<StrategyGoal>().Length, StrategyTemplateCatalog.All.Count);
        Assert.All(Enum.GetValues<StrategyGoal>(), goal =>
            Assert.Single(StrategyTemplateCatalog.All, template => template.Goal == goal));
        Assert.Equal(StrategyTemplateCatalog.All.Count,
            StrategyTemplateCatalog.All.Select(template => template.Code).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Templates_stay_inside_simple_mode_and_paper_safety_limits()
    {
        foreach (var template in StrategyTemplateCatalog.All)
        {
            Assert.InRange(template.RiskPercent, 0.50m, 2m);
            Assert.InRange(template.MaxPositions, 1, 4);
            Assert.Contains(template.TargetAllocationPercent, new[] { 15m, 30m, 45m });
            Assert.Contains(template.MaxDrawdownPercent, new[] { 5m, 7.5m, 10m });
            Assert.Contains(template.DailyLossPercent, new[] { 1m, 1.5m, 2.5m });
            Assert.Contains(template.MaxConsecutiveLosses, new[] { 3, 4, 5 });
            Assert.Contains(template.MaxHoldHours, new[] { 24, 48, 72, 120 });
            Assert.Contains(template.StopAtr, new[] { 1.2m, 1.5m, 2m });
            Assert.Contains(template.TakeProfitR, new[] { 1m, 1.5m, 2m, 3m });
            Assert.Contains(template.TakeProfitFractionPercent, new[] { 25m, 40m, 50m, 75m });
            Assert.Contains(template.TrailingAtr, new[] { 1.5m, 2m, 2.4m, 3m });
            Assert.Contains(template.SignalTimeframe, new[] { "15m", "1h", "4h", "1d" });
            Assert.Contains(template.RegimeTimeframe, new[] { "1h", "4h", "1d" });
        }
    }

    [Fact]
    public void Spot_templates_never_enable_short_by_construction()
    {
        Assert.All(StrategyTemplateCatalog.All.Where(template => template.MarketType == MarketType.Spot),
            template => Assert.False(template.AllowShort));
    }

    [Fact]
    public void Unknown_template_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StrategyTemplateCatalog.GetRequired("unknown"));
    }
}
