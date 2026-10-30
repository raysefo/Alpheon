using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;
using System.Text.Json;

namespace Alpheon.Tests;

public sealed class TestnetOrderResultPolicyTests
{
    [Theory]
    [InlineData("FILLED", 1, TestnetOrderState.Filled)]
    [InlineData("NEW", 0, TestnetOrderState.Acknowledged)]
    [InlineData("PARTIALLY_FILLED", 0.5, TestnetOrderState.Acknowledged)]
    [InlineData("FILLED", 0.5, TestnetOrderState.ReconciliationRequired)]
    [InlineData("NEW", 0.5, TestnetOrderState.ReconciliationRequired)]
    [InlineData("CANCELED", 0.5, TestnetOrderState.ReconciliationRequired)]
    [InlineData("EXPIRED", 0, TestnetOrderState.ReconciliationRequired)]
    [InlineData("EXPIRED_IN_MATCH", 0, TestnetOrderState.ReconciliationRequired)]
    [InlineData("REJECTED", 0, TestnetOrderState.ReconciliationRequired)]
    [InlineData("UNKNOWN", 0, TestnetOrderState.ReconciliationRequired)]
    [InlineData("FILLED", 2, TestnetOrderState.ReconciliationRequired)]
    [InlineData("FILLED", -1, TestnetOrderState.ReconciliationRequired)]
    public void ClassifiesStatusAndActualQuantity(string status, double quantity, TestnetOrderState expected)
    {
        var result = Observed(status, (decimal)quantity);
        var decision = TestnetOrderResultPolicy.Evaluate(result, "client1", 1);
        Assert.Equal(expected, decision.State);
        Assert.Equal(expected == TestnetOrderState.ReconciliationRequired, decision.ErrorCode is not null);
    }

    [Fact]
    public void WrongClientOrMissingPriceCannotProveFill()
    {
        var result = Observed("FILLED", 1, clientOrderId: "wrong");
        Assert.Equal(TestnetOrderState.ReconciliationRequired, TestnetOrderResultPolicy.Evaluate(result, "client1", 1).State);
        Assert.Equal(TestnetOrderState.ReconciliationRequired, TestnetOrderResultPolicy.Evaluate(result with { ClientOrderId = "client1", AveragePrice = null }, "client1", 1).State);
    }

    [Theory]
    [InlineData("{\"orderId\":1,\"status\":\"FILLED\",\"origQty\":\"2\"}")]
    [InlineData("{\"orderId\":1,\"executedQty\":\"invalid\",\"origQty\":\"2\"}")]
    public void MissingExecutionNeverFallsBackToRequestedQuantity(string json) =>
        Assert.Throws<JsonException>(() => BinanceTestnetExchangeGateway.ParseResult(json, "client1"));

    [Theory]
    [InlineData("other-order", "client1", 0.75)]
    [InlineData("exchange1", "other-client", 0.75)]
    [InlineData("exchange1", "client1", 0.25)]
    [InlineData("exchange1", "client1", 2)]
    public void InvalidObservationCannotOverwriteKnownExecution(string orderId, string clientId, double quantity)
    {
        var result = Observed("PARTIALLY_FILLED", (decimal)quantity, orderId: orderId, clientOrderId: clientId);
        var decision = TestnetOrderResultPolicy.Evaluate(result, "client1", 1, "exchange1", 0.5m);
        Assert.False(decision.ApplyObservation);
        Assert.Equal(TestnetOrderState.ReconciliationRequired, decision.State);
    }

    [Fact]
    public void ManualRecheckResolvesOnlyExactFillOrProvenZeroFillEntry()
    {
        var now = DateTimeOffset.UtcNow;
        var filled = TestnetManualReconciliationPolicy.Evaluate("ENTRY",
            Observed("FILLED", 1, now: now), "client1", 1);
        var zeroFillEntry = TestnetManualReconciliationPolicy.Evaluate("ENTRY",
            new("exchange1", "client1", "CANCELED", 0, null, now), "client1", 1);
        var zeroFillExit = TestnetManualReconciliationPolicy.Evaluate("CLOSE",
            new("exchange1", "client1", "CANCELED", 0, null, now), "client1", 1);
        var partial = TestnetManualReconciliationPolicy.Evaluate("ENTRY",
            Observed("PARTIALLY_FILLED", 0.5m, now: now), "client1", 1);
        var missing = TestnetManualReconciliationPolicy.Evaluate("ENTRY", null, "client1", 1);

        Assert.Equal((TestnetOrderState.Filled, true), (filled.State, filled.Resolved));
        Assert.Equal((TestnetOrderState.Cancelled, true), (zeroFillEntry.State, zeroFillEntry.Resolved));
        Assert.Equal("manual_reconciliation_entry_not_filled", zeroFillEntry.ErrorCode);
        Assert.Equal((TestnetOrderState.ReconciliationRequired, false), (zeroFillExit.State, zeroFillExit.Resolved));
        Assert.Equal((TestnetOrderState.ReconciliationRequired, false), (partial.State, partial.Resolved));
        Assert.Equal("exchange_order_not_visible", missing.ErrorCode);
        Assert.False(missing.ApplyObservation);
    }

    [Fact]
    public void ManualRecheckCannotResolveConflictingObservation()
    {
        var decision = TestnetManualReconciliationPolicy.Evaluate("ENTRY",
            Observed("FILLED", 1, orderId: "other-order"),
            "client1", 1, "exchange1", 0.5m);

        Assert.False(decision.Resolved);
        Assert.False(decision.ApplyObservation);
        Assert.Equal(TestnetOrderState.ReconciliationRequired, decision.State);
    }

    [Theory]
    [InlineData("ENTRY", "BUY", false, MarketType.Spot, 0.4, 0.4, "SELL", false)]
    [InlineData("ENTRY", "SELL", false, MarketType.Perpetual, 0.4, 0.4, "BUY", true)]
    [InlineData("CLOSE", "SELL", false, MarketType.Spot, 0.4, 0.6, "SELL", false)]
    [InlineData("PARTIAL_TP1", "BUY", true, MarketType.Perpetual, 0.4, 0.6, "BUY", true)]
    [InlineData(TestnetResidualClosePolicy.RecoveryAction, "SELL", false, MarketType.Spot, 0.4, 0.6, "SELL", false)]
    public void ResidualCloseUsesActualEntryOrRemainingExitQuantity(
        string action, string side, bool reduceOnly, MarketType market, double executed,
        double expectedQuantity, string expectedSide, bool expectedReduceOnly)
    {
        var result = Observed("CANCELED", (decimal)executed);

        var decision = TestnetResidualClosePolicy.Evaluate(action, side, reduceOnly, market, result, "client1", 1);

        Assert.True(decision.Allowed);
        Assert.Equal((decimal)expectedQuantity, decision.Quantity);
        Assert.Equal(expectedSide, decision.Side);
        Assert.Equal(expectedReduceOnly, decision.ReduceOnly);
    }

    [Theory]
    [InlineData("NEW", 0.4)]
    [InlineData("PARTIALLY_FILLED", 0.4)]
    [InlineData("CANCELED", 0)]
    [InlineData("CANCELED", 1)]
    [InlineData("FILLED", 1)]
    public void ResidualCloseRequiresTerminalStrictPartialFill(string status, double executed)
    {
        var result = Observed(status, (decimal)executed);

        var decision = TestnetResidualClosePolicy.Evaluate("ENTRY", "BUY", false, MarketType.Spot, result, "client1", 1);

        Assert.False(decision.Allowed);
        Assert.Equal(0, decision.Quantity);
    }

    [Fact]
    public void ResidualCloseFailsClosedForMissingStatus()
    {
        var result = Observed(null!, 0.4m);

        var decision = TestnetResidualClosePolicy.Evaluate("ENTRY", "BUY", false, MarketType.Perpetual, result, "client1", 1);

        Assert.False(decision.Allowed);
        Assert.Equal("exchange_status_inconsistent", decision.ErrorCode);
    }

    [Fact]
    public void ResidualCloseIdentifiersAreDeterministicAndSequenceBounded()
    {
        var root = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var firstSource = TestnetResidualClosePolicy.RecoverySourceTradeId(42, 1);
        var secondSource = TestnetResidualClosePolicy.RecoverySourceTradeId(42, 2);

        Assert.True(firstSource < 0);
        Assert.NotEqual(firstSource, secondSource);
        Assert.Equal(TestnetResidualClosePolicy.ClientOrderId(root, 1), TestnetResidualClosePolicy.ClientOrderId(root, 1));
        Assert.NotEqual(TestnetResidualClosePolicy.ClientOrderId(root, 1), TestnetResidualClosePolicy.ClientOrderId(root, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => TestnetResidualClosePolicy.RecoverySourceTradeId(42, 256));
        Assert.Throws<OverflowException>(() => TestnetResidualClosePolicy.RecoverySourceTradeId(long.MaxValue, 1));
    }

    [Theory]
    [InlineData(1, null, 5.0)]
    [InlineData(3, null, 20.0)]
    [InlineData(8, null, 300.0)]
    [InlineData(2, 90.0, 90.0)]
    [InlineData(8, 2.0, 300.0)]
    [InlineData(1, 7200.0, 3600.0)]
    public void RetryDelayHonorsProviderMinimumWithoutDroppingExponentialBackoff(
        int attempt, double? providerSeconds, double expectedSeconds)
    {
        var provider = providerSeconds is null ? (TimeSpan?)null : TimeSpan.FromSeconds(providerSeconds.Value);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), TestnetRetryPolicy.Delay(attempt, provider));
    }

    [Fact]
    public void FillEvidenceIsCanonicalMultiAssetAndTamperEvident()
    {
        var result = Observed("FILLED", 1) with
        {
            Fills =
            [
                new("2", 0.4m, 10m, 4m, 0.01m, "BNB", null),
                new("1", 0.6m, 10m, 6m, 0.02m, "TRY", 0.5m)
            ]
        };

        var first = TestnetFillEvidencePolicy.Evaluate(result);
        var reordered = TestnetFillEvidencePolicy.Evaluate(result with { Fills = result.Fills!.Reverse().ToArray() });

        Assert.True(first.Valid);
        Assert.Equal(first.CanonicalJson, reordered.CanonicalJson);
        Assert.Equal(first.EvidenceHash, reordered.EvidenceHash);
        Assert.Contains("BNB", first.CommissionSummaryJson);
        Assert.Contains("TRY", first.CommissionSummaryJson);
        Assert.Equal(64, first.EvidenceHash!.Length);
        Assert.True(TestnetFillEvidencePolicy.IsStoredValid(result.ExecutedQuantity, result.AveragePrice,
            first.CanonicalJson, first.EvidenceHash, first.CommissionSummaryJson));
        Assert.False(TestnetFillEvidencePolicy.IsStoredValid(result.ExecutedQuantity, result.AveragePrice,
            first.CanonicalJson, new string('0', 64), first.CommissionSummaryJson));
        Assert.False(TestnetFillEvidencePolicy.IsStoredValid(result.ExecutedQuantity, result.AveragePrice,
            first.CanonicalJson, first.EvidenceHash, "{\"TRY\":999}"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("quantity")]
    [InlineData("duplicate")]
    [InlineData("commission")]
    public void FilledOrderRequiresConsistentFillAndCommissionEvidence(string fault)
    {
        var fills = new List<TestnetFillEvidence> { new("1", 1m, 10m, 10m, 0.01m, "TRY", null) };
        if (fault == "quantity") fills[0] = fills[0] with { Quantity = 0.9m, QuoteQuantity = 9m };
        if (fault == "duplicate") fills.Add(fills[0]);
        if (fault == "commission") fills[0] = fills[0] with { Commission = -1m };
        var result = Observed("FILLED", 1) with { Fills = fault == "missing" ? [] : fills };

        var decision = TestnetOrderResultPolicy.Evaluate(result, "client1", 1);

        Assert.Equal(TestnetOrderState.ReconciliationRequired, decision.State);
        Assert.StartsWith("exchange_fill_evidence_", decision.ErrorCode);
    }

    private static TestnetOrderResult Observed(
        string status,
        decimal quantity,
        decimal? averagePrice = 10m,
        string orderId = "exchange1",
        string clientOrderId = "client1",
        DateTimeOffset? now = null)
    {
        IReadOnlyList<TestnetFillEvidence> fills = quantity > 0
            ? [new("1", quantity, 10m, quantity * 10m, 0.01m, "TRY", null)]
            : [];
        return new(orderId, clientOrderId, status, quantity, averagePrice, now ?? DateTimeOffset.UtcNow, fills);
    }
}
