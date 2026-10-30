using System.Text.Json.Nodes;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class BacktestGatePolicyTests
{
    // Synthetic gate flags, not real market evidence. Keep independent of the production required-name list.
    internal const string AllPassedFixture = """
        {"minimum_150_trades":true,"positive_net_pnl":true,"positive_expectancy":true,
         "profit_factor_at_least_1_20":true,"max_drawdown_at_most_10_percent":true,
         "accounting_error_at_most_0_01":true,"zero_risk_violations":true,
         "walk_forward_minimum_windows":true,"walk_forward_positive_window_ratio":true,
         "walk_forward_minimum_30_trades":true,"walk_forward_accounting_reconciled":true,
         "walk_forward_zero_risk_violations":true,"walk_forward_period_contribution_at_most_60_percent":true,
         "holdout_minimum_20_trades":true,"holdout_positive_net_pnl":true,
         "holdout_positive_expectancy":true,"holdout_profit_factor_at_least_1_10":true,
         "holdout_max_drawdown_at_most_10_percent":true,"holdout_accounting_error_at_most_0_01":true,
         "holdout_zero_risk_violations":true,
         "stress_required_4_scenarios":true,"stress_same_evaluation_data":true,
         "stress_all_accounting_reconciled":true,"stress_zero_risk_violations":true,
         "stress_worst_case_net_pnl_positive":true,"stress_worst_case_drawdown_at_most_15_percent":true}
        """;

    [Fact]
    public void EveryRequiredGateMustBePresentAndTrue()
    {
        Assert.True(BacktestGatePolicy.AllPassed(AllPassedFixture));
        var complete = JsonNode.Parse(AllPassedFixture)!.AsObject();
        foreach (var key in complete.Select(x => x.Key).ToArray())
        {
            var altered = JsonNode.Parse(AllPassedFixture)!.AsObject();
            altered.Remove(key);
            Assert.False(BacktestGatePolicy.AllPassed(altered.ToJsonString()));
            altered[key] = false;
            Assert.False(BacktestGatePolicy.AllPassed(altered.ToJsonString()));
            altered[key] = "true";
            Assert.False(BacktestGatePolicy.AllPassed(altered.ToJsonString()));
        }
        Assert.False(BacktestGatePolicy.AllPassed(AllPassedFixture.Replace("\"minimum_150_trades\":true", "\"minimum_150_trades\":true,\"minimum_150_trades\":true")));
        Assert.False(BacktestGatePolicy.AllPassed(AllPassedFixture.Replace("}", ",\"unknown_gate\":true}")));
    }

    [Fact]
    public void CompleteContractAllowsFailedGateButRejectsMissingOrUnknownNames()
    {
        var failed = AllPassedFixture.Replace("\"positive_net_pnl\":true", "\"positive_net_pnl\":false");

        Assert.True(BacktestGatePolicy.HasCompleteContract(failed));
        Assert.False(BacktestGatePolicy.AllPassed(failed));
        Assert.False(BacktestGatePolicy.HasCompleteContract("{\"positive_net_pnl\":false}"));
        Assert.False(BacktestGatePolicy.HasCompleteContract(AllPassedFixture.Replace("}", ",\"unknown_gate\":false}")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"fixture\":true}")]
    public void IncompleteEvidenceFailsClosed(string? json) => Assert.False(BacktestGatePolicy.AllPassed(json));
}
