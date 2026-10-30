using System.Text.Json;

namespace Alpheon.Domain;

/// <summary>Required gate contract emitted by strategy_job.acceptance_gates.</summary>
public static class BacktestGatePolicy
{
    private static readonly string[] Required =
    [
        "minimum_150_trades", "positive_net_pnl", "positive_expectancy",
        "profit_factor_at_least_1_20", "max_drawdown_at_most_10_percent",
        "accounting_error_at_most_0_01", "zero_risk_violations",
        "walk_forward_minimum_windows", "walk_forward_positive_window_ratio",
        "walk_forward_minimum_30_trades", "walk_forward_accounting_reconciled",
        "walk_forward_zero_risk_violations", "walk_forward_period_contribution_at_most_60_percent",
        "holdout_minimum_20_trades", "holdout_positive_net_pnl", "holdout_positive_expectancy",
        "holdout_profit_factor_at_least_1_10", "holdout_max_drawdown_at_most_10_percent",
        "holdout_accounting_error_at_most_0_01", "holdout_zero_risk_violations",
        "stress_required_4_scenarios", "stress_same_evaluation_data",
        "stress_all_accounting_reconciled", "stress_zero_risk_violations",
        "stress_worst_case_net_pnl_positive", "stress_worst_case_drawdown_at_most_15_percent"
    ];

    public static bool AllPassed(string? json)
    {
        return TryValidate(json, requirePassed: true);
    }

    public static bool HasCompleteContract(string? json)
    {
        return TryValidate(json, requirePassed: false);
    }

    private static bool TryValidate(string? json, bool requirePassed)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name) ||
                    property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    requirePassed && property.Value.ValueKind != JsonValueKind.True)
                    return false;
            return names.Count == Required.Length && Required.All(names.Contains);
        }
        catch (JsonException) { return false; }
    }
}
