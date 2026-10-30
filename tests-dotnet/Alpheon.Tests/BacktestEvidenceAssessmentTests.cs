using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class BacktestEvidenceAssessmentTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Assess_RemainsMediumWithoutIndependentOutOfSampleEvidence()
    {
        var assessment = BacktestEvidenceAssessor.Assess([Run(Guid.NewGuid(), hasHoldout: true, hasStress: true), Run(Guid.NewGuid(), hasHoldout: true, hasStress: true)]);

        Assert.Equal(BacktestEvidenceRisk.Medium, assessment.Risk);
        Assert.False(assessment.IsDecisionReady);
        Assert.Single(assessment.Checks, check => !check.Passed);
        Assert.Contains("walk-forward", assessment.Checks.Single(check => !check.Passed).Label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Assess_IsLowOnlyWhenAllEvidenceIncludingOutOfSamplePasses()
    {
        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true),
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true)
        ]);

        Assert.Equal(BacktestEvidenceRisk.Low, assessment.Risk);
        Assert.True(assessment.IsDecisionReady);
        Assert.All(assessment.Checks, check => Assert.True(check.Passed));
    }

    [Fact]
    public void Assess_IsHighForShortOrLowTradeComparison()
    {
        var first = Run(Guid.NewGuid(), days: 20, trades: 25);
        var second = Run(Guid.NewGuid(), days: 20, trades: 25);

        var assessment = BacktestEvidenceAssessor.Assess([first, second]);

        Assert.Equal(BacktestEvidenceRisk.High, assessment.Risk);
        Assert.Contains(assessment.Checks, check => check.Label.Contains("90") && !check.Passed);
        Assert.Contains(assessment.Checks, check => check.Label.Contains("150") && !check.Passed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-json")]
    [InlineData("{}")]
    public void Assess_FailsClosedWhenMetricsCannotProveTradeCount(string? metrics)
    {
        var invalid = Run(Guid.NewGuid()) with { MetricsJson = metrics };
        var assessment = BacktestEvidenceAssessor.Assess([
            invalid,
            Run(Guid.NewGuid())
        ]);

        Assert.Equal(BacktestEvidenceRisk.High, assessment.Risk);
        Assert.False(assessment.Checks.Single(check => check.Label.Contains("150")).Passed);
    }

    [Fact]
    public void Assess_RejectsMismatchedOrPlaceholderDataHash()
    {
        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), dataHash: new string('a', 64)),
            Run(Guid.NewGuid(), dataHash: "pending")
        ]);

        Assert.Equal(BacktestEvidenceRisk.High, assessment.Risk);
        Assert.False(assessment.Checks[0].Passed);
    }

    [Fact]
    public void Assess_DoesNotAcceptUnknownWalkForwardGateNames()
    {
        var invalidMetrics = System.Text.Json.JsonSerializer.Serialize(new
        {
            trades = 180,
            walk_forward = new
            {
                available = true,
                passed = true,
                window_count = 4,
                gates = new { a = true, b = true, c = true, d = true, e = true, f = true }
            },
            holdout = Holdout(),
            stress = Stress()
        });

        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), metrics: invalidMetrics),
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true)
        ]);

        Assert.Equal(BacktestEvidenceRisk.Medium, assessment.Risk);
        Assert.False(assessment.IsDecisionReady);
        Assert.False(assessment.Checks.Single(check => check.Label.Contains("walk-forward")).Passed);
    }

    [Fact]
    public void Assess_RejectsHoldoutWithoutVerifiableHashes()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Metrics(180, hasWalkForward: true, hasHoldout: true, hasStress: true))!.AsObject();
        root["holdout"]!["evaluation_data_hash"] = "pending";

        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), metrics: root.ToJsonString()),
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true)
        ]);

        Assert.Equal(BacktestEvidenceRisk.Medium, assessment.Risk);
        Assert.False(assessment.Checks.Single(check => check.Label.Contains("holdout", StringComparison.OrdinalIgnoreCase)).Passed);
    }

    [Fact]
    public void Assess_RejectsStressEvidenceWithUnknownOrMissingRequiredGate()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Metrics(180, hasWalkForward: true, hasHoldout: true, hasStress: true))!.AsObject();
        root["stress"]!["gates"]!.AsObject().Remove("stress_same_evaluation_data");

        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), metrics: root.ToJsonString()),
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true)
        ]);

        Assert.Equal(BacktestEvidenceRisk.Medium, assessment.Risk);
        Assert.False(assessment.Checks.Single(check => check.Label.Contains("stres", StringComparison.OrdinalIgnoreCase)).Passed);
    }

    [Fact]
    public void Assess_RejectsDuplicateStressScenarioEvenWhenAllFlagsClaimSuccess()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Metrics(180, hasWalkForward: true, hasHoldout: true, hasStress: true))!.AsObject();
        root["stress"]!["scenarios"]![1]!["name"] = "seeded_execution_cost_shock";

        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), metrics: root.ToJsonString()),
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true)
        ]);

        Assert.False(assessment.IsDecisionReady);
        Assert.False(assessment.Checks.Single(check => check.Label.Contains("stres", StringComparison.OrdinalIgnoreCase)).Passed);
    }

    [Theory]
    [InlineData("entry_delay_bars", 0)]
    [InlineData("entry_delay_bars", 4)]
    [InlineData("entry_fill_ratio", 0.54)]
    [InlineData("entry_fill_ratio", 0.81)]
    public void Assess_RejectsLatencyStressOutsideServerOwnedBounds(string field, double value)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(Metrics(180, hasWalkForward: true, hasHoldout: true, hasStress: true))!.AsObject();
        var latency = root["stress"]!["scenarios"]!.AsArray()
            .Single(item => item!["name"]!.GetValue<string>() == "latency_partial_fill_stress")!;
        latency["overrides"]![field] = value;

        var assessment = BacktestEvidenceAssessor.Assess([
            Run(Guid.NewGuid(), metrics: root.ToJsonString()),
            Run(Guid.NewGuid(), hasWalkForward: true, hasHoldout: true, hasStress: true)
        ]);

        Assert.False(assessment.IsDecisionReady);
        Assert.False(assessment.Checks.Single(check => check.Label.Contains("stres", StringComparison.OrdinalIgnoreCase)).Passed);
    }

    private static BacktestSummary Run(Guid versionId, int days = 120, int trades = 180, string? metrics = null, string? dataHash = null, bool hasWalkForward = false, bool hasHoldout = false, bool hasStress = false) => new(
        Guid.NewGuid(), versionId, BacktestState.Succeeded, Start, Start.AddDays(days), Start.AddDays(days + 1), Start.AddDays(days + 1),
        null, metrics ?? Metrics(trades, hasWalkForward, hasHoldout, hasStress), "{\"all\":true}", "TRY", Guid.NewGuid(), dataHash ?? new string('a', 64), new string('b', 64), new string('c', 64), Start.AddDays(365), null);

    private static string Metrics(int trades, bool hasWalkForward, bool hasHoldout = false, bool hasStress = false) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            trades,
            walk_forward = hasWalkForward ? new
            {
                available = true,
                passed = true,
                window_count = 4,
                windows = new[] { new { window = 1 }, new { window = 2 }, new { window = 3 }, new { window = 4 } },
                gates = new
                {
                    walk_forward_minimum_windows = true,
                    walk_forward_positive_window_ratio = true,
                    walk_forward_minimum_30_trades = true,
                    walk_forward_accounting_reconciled = true,
                    walk_forward_zero_risk_violations = true,
                    walk_forward_period_contribution_at_most_60_percent = true
                }
            } : null,
            holdout = hasHoldout ? Holdout() : null,
            stress = hasStress ? Stress() : null
        });

    private static object Holdout() => new
    {
        available = true,
        passed = true,
        evaluation_bars = 40,
        context_data_hash = new string('d', 64),
        evaluation_data_hash = new string('e', 64),
        trade_ledger_hash = new string('f', 64),
        signal_ledger_hash = new string('a', 64),
        gates = new
        {
            holdout_minimum_20_trades = true,
            holdout_positive_net_pnl = true,
            holdout_positive_expectancy = true,
            holdout_profit_factor_at_least_1_10 = true,
            holdout_max_drawdown_at_most_10_percent = true,
            holdout_accounting_error_at_most_0_01 = true,
            holdout_zero_risk_violations = true
        }
    };

    private static object Stress() => new
    {
        available = true,
        passed = true,
        random_seed = 42,
        scenario_count = 4,
        expected_evaluation_data_hash = new string('e', 64),
        scenarios = new object[]
        {
            new { name = "seeded_execution_cost_shock", available = true, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } },
            new { name = "stricter_entry_thresholds", available = true, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } },
            new { name = "wider_stop_sensitivity", available = true, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } },
            new { name = "latency_partial_fill_stress", available = true, overrides = new { entry_delay_bars = 2, entry_fill_ratio = 0.65 }, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } }
        },
        gates = new
        {
            stress_required_4_scenarios = true,
            stress_same_evaluation_data = true,
            stress_all_accounting_reconciled = true,
            stress_zero_risk_violations = true,
            stress_worst_case_net_pnl_positive = true,
            stress_worst_case_drawdown_at_most_15_percent = true
        }
    };
}
