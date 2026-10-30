using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class BacktestFailureGuidanceTests
{
    [Theory]
    [InlineData("invalid_date_range", BacktestRecoveryAction.ReviewStrategy)]
    [InlineData("no_instruments", BacktestRecoveryAction.ReviewStrategy)]
    [InlineData("insufficient_market_data", BacktestRecoveryAction.ReviewStrategy)]
    [InlineData("DataQualityError", BacktestRecoveryAction.ReviewStrategy)]
    [InlineData("artifact_hash_mismatch", BacktestRecoveryAction.RetryBacktest)]
    [InlineData("timeout", BacktestRecoveryAction.RetryBacktest)]
    [InlineData("market_data_unavailable", BacktestRecoveryAction.ViewSystemHealth)]
    [InlineData("random_seed_mismatch", BacktestRecoveryAction.ViewSystemHealth)]
    [InlineData("engine_version_mismatch", BacktestRecoveryAction.ViewSystemHealth)]
    [InlineData("holdout_hash_mismatch", BacktestRecoveryAction.ViewSystemHealth)]
    [InlineData("invalid_result_contract", BacktestRecoveryAction.ViewSystemHealth)]
    [InlineData("backtest_internal_error", BacktestRecoveryAction.ViewSystemHealth)]
    [InlineData("unexpected-secret-code", BacktestRecoveryAction.ViewSystemHealth)]
    public void Resolve_ReturnsSafeActionableGuidance(string code, BacktestRecoveryAction expectedAction)
    {
        var guidance = BacktestFailureGuidanceCatalog.Resolve(code);

        Assert.Equal(expectedAction, guidance.Action);
        Assert.False(string.IsNullOrWhiteSpace(guidance.Title));
        Assert.False(string.IsNullOrWhiteSpace(guidance.Explanation));
        Assert.False(string.IsNullOrWhiteSpace(guidance.ActionLabel));
        Assert.DoesNotContain(code, guidance.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Resolve_NullOrRawExitCodeDoesNotExposeTechnicalValue()
    {
        var missing = BacktestFailureGuidanceCatalog.Resolve(null);
        var rawExit = BacktestFailureGuidanceCatalog.Resolve("exit_2");

        Assert.Equal("Backtest tamamlanamadı", missing.Title);
        Assert.Equal(missing, rawExit);
        Assert.DoesNotContain("exit", rawExit.Explanation, StringComparison.OrdinalIgnoreCase);
    }
}
