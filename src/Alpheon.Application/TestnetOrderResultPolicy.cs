using Alpheon.Domain;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alpheon.Application;

public sealed record TestnetResultDecision(TestnetOrderState State, string? ErrorCode, bool ApplyObservation = true);

public static class TestnetOrderResultPolicy
{
    public static TestnetResultDecision Evaluate(TestnetOrderResult result, string clientOrderId, decimal requestedQuantity,
        string? previousExchangeOrderId = null, decimal? previousExecutedQuantity = null)
    {
        if (result.ClientOrderId != clientOrderId || string.IsNullOrWhiteSpace(result.ExchangeOrderId) ||
            requestedQuantity <= 0 || result.ExecutedQuantity < 0 || result.ExecutedQuantity > requestedQuantity ||
            previousExchangeOrderId is not null && previousExchangeOrderId != result.ExchangeOrderId ||
            previousExecutedQuantity is not null && result.ExecutedQuantity < previousExecutedQuantity)
            return new(TestnetOrderState.ReconciliationRequired, "exchange_result_mismatch", false);
        var evidence = TestnetFillEvidencePolicy.Evaluate(result);
        if (!evidence.Valid)
            return new(TestnetOrderState.ReconciliationRequired, evidence.ErrorCode, true);
        return result.Status?.ToUpperInvariant() switch
        {
            "FILLED" when result.ExecutedQuantity == requestedQuantity && result.AveragePrice > 0 => new(TestnetOrderState.Filled, null),
            "FILLED" => new(TestnetOrderState.ReconciliationRequired, "filled_result_incomplete"),
            "NEW" when result.ExecutedQuantity == 0 => new(TestnetOrderState.Acknowledged, null),
            "PARTIALLY_FILLED" when result.ExecutedQuantity > 0 && result.ExecutedQuantity < requestedQuantity => new(TestnetOrderState.Acknowledged, null),
            "CANCELED" or "EXPIRED" or "EXPIRED_IN_MATCH" or "REJECTED" => new(TestnetOrderState.ReconciliationRequired, "exchange_order_terminal_unfilled"),
            _ => new(TestnetOrderState.ReconciliationRequired, "exchange_status_inconsistent", false)
        };
    }
}

public sealed record TestnetFillEvidenceDecision(
    bool Valid,
    string? ErrorCode,
    string? CanonicalJson,
    string? EvidenceHash,
    string? CommissionSummaryJson);

public static class TestnetFillEvidencePolicy
{
    public static TestnetFillEvidenceDecision Evaluate(TestnetOrderResult result)
    {
        if (result.ExecutedQuantity < 0)
            return Invalid("exchange_fill_evidence_mismatch");
        if (result.ExecutedQuantity == 0)
            return result.Fills is null or { Count: 0 }
                ? Valid([])
                : Invalid("exchange_fill_evidence_mismatch");
        if (result.Fills is null or { Count: 0 })
            return Invalid("exchange_fill_evidence_missing");
        if (result.Fills.Count > 1_000)
            return Invalid("exchange_fill_evidence_mismatch");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fill in result.Fills)
        {
            if (string.IsNullOrWhiteSpace(fill.ProviderTradeId) || fill.ProviderTradeId.Length > 64 ||
                !ids.Add(fill.ProviderTradeId) || fill.Quantity <= 0 || fill.Price <= 0 ||
                fill.QuoteQuantity <= 0 || fill.Commission < 0 ||
                string.IsNullOrWhiteSpace(fill.CommissionAsset) || fill.CommissionAsset.Length > 32 ||
                !fill.CommissionAsset.All(char.IsAsciiLetterOrDigit))
                return Invalid("exchange_fill_evidence_mismatch");
        }

        var ordered = result.Fills.OrderBy(x => x.ProviderTradeId, StringComparer.Ordinal).ToArray();
        var quantity = ordered.Sum(x => x.Quantity);
        var quote = ordered.Sum(x => x.QuoteQuantity);
        var quantityTolerance = Math.Max(0.000000000001m, result.ExecutedQuantity * 0.00000001m);
        if (Math.Abs(quantity - result.ExecutedQuantity) > quantityTolerance)
            return Invalid("exchange_fill_evidence_mismatch");
        var evidenceAverage = quote / quantity;
        var priceTolerance = Math.Max(0.00000001m, evidenceAverage * 0.000001m);
        if (result.AveragePrice is not > 0 || Math.Abs(result.AveragePrice.Value - evidenceAverage) > priceTolerance)
            return Invalid("exchange_fill_evidence_mismatch");

        return Valid(ordered);
    }

    public static bool IsStoredValid(
        decimal? executedQuantity,
        decimal? averagePrice,
        string? canonicalJson,
        string? evidenceHash,
        string? commissionSummaryJson)
    {
        if (executedQuantity is not > 0 || averagePrice is not > 0 ||
            string.IsNullOrWhiteSpace(canonicalJson) || string.IsNullOrWhiteSpace(evidenceHash) ||
            string.IsNullOrWhiteSpace(commissionSummaryJson)) return false;
        try
        {
            var fills = JsonSerializer.Deserialize<TestnetFillEvidence[]>(canonicalJson);
            if (fills is null) return false;
            var decision = Evaluate(new TestnetOrderResult("stored", "stored", "FILLED",
                executedQuantity.Value, averagePrice.Value, DateTimeOffset.UnixEpoch, fills));
            return decision.Valid &&
                string.Equals(canonicalJson, decision.CanonicalJson, StringComparison.Ordinal) &&
                string.Equals(evidenceHash, decision.EvidenceHash, StringComparison.Ordinal) &&
                string.Equals(commissionSummaryJson, decision.CommissionSummaryJson, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static TestnetFillEvidenceDecision Valid(IReadOnlyList<TestnetFillEvidence> fills)
    {
        var canonical = JsonSerializer.Serialize(fills);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        var commissions = fills.GroupBy(x => x.CommissionAsset, StringComparer.Ordinal)
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Sum(fill => fill.Commission), StringComparer.Ordinal);
        return new(true, null, canonical, hash, JsonSerializer.Serialize(commissions));
    }

    private static TestnetFillEvidenceDecision Invalid(string code) => new(false, code, null, null, null);
}
