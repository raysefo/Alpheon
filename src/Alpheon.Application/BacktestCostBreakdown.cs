using System.Text.Json;

namespace Alpheon.Application;

public sealed record BacktestCostBreakdown(
    decimal GrossPnlBeforeCosts,
    decimal Fees,
    decimal Funding,
    decimal ExecutionCosts,
    decimal PortfolioNetPnl,
    decimal CalculatedNetPnl,
    decimal AccountingDifference,
    decimal TotalFriction,
    decimal? FrictionToGrossPercent,
    bool IsReconciled)
{
    public bool FundingIsCredit => Funding < 0;
}

public static class BacktestCostBreakdownParser
{
    public static bool TryParse(string? metricsJson, out BacktestCostBreakdown? breakdown)
    {
        breakdown = null;
        if (string.IsNullOrWhiteSpace(metricsJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(metricsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryDecimal(root, "gross_pnl_before_costs", out var gross) ||
                !TryDecimal(root, "fees", out var fees) ||
                !TryDecimal(root, "funding", out var funding) ||
                !TryDecimal(root, "execution_costs", out var execution)) return false;

            if (!TryDecimal(root, "portfolio_net_pnl", out var net) && !TryDecimal(root, "net_pnl", out net)) return false;
            var calculated = gross - fees - funding - execution;
            var difference = calculated - net;
            var tolerance = Math.Max(0.01m, Math.Abs(gross) * 0.000001m);
            var friction = fees + funding + execution;
            breakdown = new(
                gross,
                fees,
                funding,
                execution,
                net,
                calculated,
                difference,
                friction,
                gross == 0 ? null : friction / Math.Abs(gross) * 100m,
                Math.Abs(difference) <= tolerance);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryDecimal(JsonElement root, string key, out decimal value)
    {
        value = 0;
        return root.TryGetProperty(key, out var property) &&
               property.ValueKind == JsonValueKind.Number &&
               property.TryGetDecimal(out value);
    }
}
