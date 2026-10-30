using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class BacktestCostBreakdownTests
{
    [Fact]
    public void TryParse_ReconcilesGrossCostsAndPortfolioNetPnl()
    {
        var parsed = BacktestCostBreakdownParser.TryParse(
            """{"gross_pnl_before_costs":150,"fees":10,"funding":5,"execution_costs":15,"portfolio_net_pnl":120,"net_pnl":110}""",
            out var breakdown);

        Assert.True(parsed);
        Assert.NotNull(breakdown);
        Assert.True(breakdown.IsReconciled);
        Assert.Equal(30m, breakdown.TotalFriction);
        Assert.Equal(20m, breakdown.FrictionToGrossPercent);
        Assert.Equal(120m, breakdown.CalculatedNetPnl);
    }

    [Fact]
    public void TryParse_LabelsNegativeFundingAsCreditAndDetectsMismatch()
    {
        Assert.True(BacktestCostBreakdownParser.TryParse(
            """{"gross_pnl_before_costs":100,"fees":4,"funding":-2,"execution_costs":3,"portfolio_net_pnl":80}""",
            out var breakdown));

        Assert.NotNull(breakdown);
        Assert.True(breakdown.FundingIsCredit);
        Assert.False(breakdown.IsReconciled);
        Assert.Equal(15m, breakdown.AccountingDifference);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-json")]
    [InlineData("{\"fees\":1}")]
    public void TryParse_FailsClosedForIncompleteMetrics(string? metrics)
    {
        Assert.False(BacktestCostBreakdownParser.TryParse(metrics, out var breakdown));
        Assert.Null(breakdown);
    }
}
