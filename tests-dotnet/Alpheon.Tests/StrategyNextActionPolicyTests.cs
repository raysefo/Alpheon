using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class StrategyNextActionPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Empty_workspace_starts_at_strategy_form()
    {
        var result = StrategyNextActionPolicy.Decide([], [], []);
        Assert.Equal(StrategyNextActionKind.CreateStrategy, result.Kind);
        Assert.Equal("#strategy-form", result.Href);
    }

    [Fact]
    public void Newest_version_without_own_evidence_queues_backtest_even_when_old_version_passed()
    {
        var oldVersion = Version(1, Now.AddDays(-1));
        var newVersion = Version(2, Now);
        var oldRun = Run(oldVersion.VersionId, BacktestState.Succeeded, AllPassedGates(), Now.AddHours(-2));

        var result = StrategyNextActionPolicy.Decide([oldVersion, newVersion], [oldRun], []);

        Assert.Equal(StrategyNextActionKind.QueueBacktest, result.Kind);
        Assert.Equal(newVersion.VersionId, result.StrategyVersionId);
    }

    [Theory]
    [InlineData(BacktestState.Queued)]
    [InlineData(BacktestState.Running)]
    public void In_progress_backtest_only_offers_refresh(BacktestState state)
    {
        var version = Version(1, Now);
        var run = Run(version.VersionId, state, null, Now);
        Assert.Equal(StrategyNextActionKind.WaitForBacktest,
            StrategyNextActionPolicy.Decide([version], [run], []).Kind);
    }

    [Fact]
    public void Failed_or_gate_rejected_result_returns_to_review()
    {
        var version = Version(1, Now);
        Assert.Equal(StrategyNextActionKind.ReviewStrategy,
            StrategyNextActionPolicy.Decide([version], [Run(version.VersionId, BacktestState.Failed, null, Now)], []).Kind);
        Assert.Equal(StrategyNextActionKind.ReviewStrategy,
            StrategyNextActionPolicy.Decide([version], [Run(version.VersionId, BacktestState.Succeeded, "{}", Now)], []).Kind);
    }

    [Fact]
    public void Passed_evidence_without_matching_paper_offers_paper_creation()
    {
        var version = Version(1, Now);
        var run = Run(version.VersionId, BacktestState.Succeeded, AllPassedGates(), Now);

        var result = StrategyNextActionPolicy.Decide([version], [run], []);

        Assert.Equal(StrategyNextActionKind.CreatePaper, result.Kind);
        Assert.Equal(run.Id, result.BacktestRunId);
    }

    [Theory]
    [InlineData(DeploymentState.Draft)]
    [InlineData(DeploymentState.Running)]
    [InlineData(DeploymentState.Stopping)]
    public void Active_paper_is_monitored(DeploymentState state)
    {
        var version = Version(1, Now);
        var run = Run(version.VersionId, BacktestState.Succeeded, AllPassedGates(), Now);
        var deployment = Deployment(version.VersionId, run.Id, state);

        Assert.Equal(StrategyNextActionKind.MonitorPaper,
            StrategyNextActionPolicy.Decide([version], [run], [deployment]).Kind);
    }

    [Theory]
    [InlineData(DeploymentState.Paused)]
    [InlineData(DeploymentState.Blocked)]
    [InlineData(DeploymentState.Failed)]
    public void Unhealthy_paper_routes_to_health_without_new_side_effect(DeploymentState state)
    {
        var version = Version(1, Now);
        var run = Run(version.VersionId, BacktestState.Succeeded, AllPassedGates(), Now);
        var deployment = Deployment(version.VersionId, run.Id, state);

        var result = StrategyNextActionPolicy.Decide([version], [run], [deployment]);
        Assert.Equal(StrategyNextActionKind.ResolvePaper, result.Kind);
        Assert.Equal("/uygulama/sistem-sagligi", result.Href);
    }

    [Fact]
    public void Stopped_paper_can_be_recreated_from_same_passing_evidence()
    {
        var version = Version(1, Now);
        var run = Run(version.VersionId, BacktestState.Succeeded, AllPassedGates(), Now);
        Assert.Equal(StrategyNextActionKind.CreatePaper,
            StrategyNextActionPolicy.Decide([version], [run], [Deployment(version.VersionId, run.Id, DeploymentState.Stopped)]).Kind);
    }

    [Fact]
    public void Active_paper_wins_over_older_terminal_record_for_same_evidence()
    {
        var version = Version(1, Now);
        var run = Run(version.VersionId, BacktestState.Succeeded, AllPassedGates(), Now);

        var result = StrategyNextActionPolicy.Decide([version], [run],
            [Deployment(version.VersionId, run.Id, DeploymentState.Stopped), Deployment(version.VersionId, run.Id, DeploymentState.Draft)]);

        Assert.Equal(StrategyNextActionKind.MonitorPaper, result.Kind);
    }

    private static StrategyVersionOption Version(int number, DateTimeOffset createdAt) =>
        new(Guid.NewGuid(), "Trend", Guid.NewGuid(), number, new string('a', 64), createdAt, null, "{}");

    private static BacktestSummary Run(Guid versionId, BacktestState state, string? gates, DateTimeOffset queuedAt) =>
        new(Guid.NewGuid(), versionId, state, Now.AddDays(-180), Now, queuedAt, state == BacktestState.Succeeded ? Now : null,
            null, null, gates, "TRY", null, new string('b', 64), new string('c', 64), new string('d', 64), null, null);

    private static DeploymentSummary Deployment(Guid versionId, Guid runId, DeploymentState state) =>
        new(Guid.NewGuid(), "Paper", DeploymentMode.Paper, state, "TRY", Now, null, versionId, runId, null, null, null, 0);

    private static string AllPassedGates() => "{" + string.Join(',', new[]
    {
        "minimum_150_trades", "positive_net_pnl", "positive_expectancy", "profit_factor_at_least_1_20",
        "max_drawdown_at_most_10_percent", "accounting_error_at_most_0_01", "zero_risk_violations",
        "walk_forward_minimum_windows", "walk_forward_positive_window_ratio", "walk_forward_minimum_30_trades",
        "walk_forward_accounting_reconciled", "walk_forward_zero_risk_violations", "walk_forward_period_contribution_at_most_60_percent",
        "holdout_minimum_20_trades", "holdout_positive_net_pnl", "holdout_positive_expectancy", "holdout_profit_factor_at_least_1_10",
        "holdout_max_drawdown_at_most_10_percent", "holdout_accounting_error_at_most_0_01", "holdout_zero_risk_violations",
        "stress_required_4_scenarios", "stress_same_evaluation_data", "stress_all_accounting_reconciled",
        "stress_zero_risk_violations", "stress_worst_case_net_pnl_positive", "stress_worst_case_drawdown_at_most_15_percent"
    }.Select(name => $"\"{name}\":true")) + "}";
}
