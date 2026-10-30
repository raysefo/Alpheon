using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class TestnetAccountSnapshotPolicyTests
{
    [Fact]
    public void Canonicalize_IsOrderIndependentAndDropsZeroRows()
    {
        var observed = DateTimeOffset.Parse("2026-09-06T12:00:00Z");
        var first = new TestnetAccountSnapshot(
            [new("eth", 2m, 1m), new("TRY", 1000m, 1000m), new("ZERO", 0, 0)],
            [new("ethtry", -1m), new("btctry", 0)], observed);
        var second = new TestnetAccountSnapshot(
            [new("TRY", 1000m, 1000m), new("ETH", 2m, 1m)],
            [new("ETHTRY", -1m)], observed.AddMinutes(1));

        var left = TestnetAccountSnapshotPolicy.Canonicalize(first);
        var right = TestnetAccountSnapshotPolicy.Canonicalize(second);

        Assert.Equal(left, right);
        Assert.True(TestnetAccountSnapshotPolicy.IsStoredValid(left.Json, left.Hash));
        Assert.DoesNotContain("ZERO", left.Json);
    }

    [Fact]
    public void Canonicalize_RejectsDuplicateAssetAfterNormalization()
    {
        var snapshot = new TestnetAccountSnapshot(
            [new("try", 1m, 1m), new("TRY", 2m, 2m)], [], DateTimeOffset.UtcNow);

        Assert.Throws<ArgumentException>(() => TestnetAccountSnapshotPolicy.Canonicalize(snapshot));
    }

    [Fact]
    public void StoredValidation_RejectsTamperedJsonOrHash()
    {
        var evidence = TestnetAccountSnapshotPolicy.Canonicalize(new TestnetAccountSnapshot(
            [new("USDC", 100m, 100m)], [], DateTimeOffset.UtcNow));

        Assert.False(TestnetAccountSnapshotPolicy.IsStoredValid(evidence.Json.Replace("100", "101"), evidence.Hash));
        Assert.False(TestnetAccountSnapshotPolicy.IsStoredValid(evidence.Json, new string('0', 64)));
    }

    [Fact]
    public void ReconcileSpot_AppliesBuySellAndCommissionInAnyAsset()
    {
        var baseline = Snapshot(
            new TestnetAssetBalance("TRY", 1000m, 1000m), new TestnetAssetBalance("ETH", 1m, 1m),
            new TestnetAssetBalance("BNB", 1m, 1m));
        var movements = new[]
        {
            new TestnetAccountMovement("ETHTRY", "ETH", "TRY", "BUY",
                [new("11", 1m, 100m, 100m, 0.01m, "ETH", null)]),
            new TestnetAccountMovement("ETHTRY", "ETH", "TRY", "SELL",
                [new("12", 0.5m, 120m, 60m, 0.001m, "BNB", null)])
        };
        var actual = Snapshot(
            new TestnetAssetBalance("TRY", 960m, 960m), new TestnetAssetBalance("ETH", 1.49m, 1.49m),
            new TestnetAssetBalance("BNB", 0.999m, 0.999m));

        var result = TestnetAccountSnapshotPolicy.ReconcileSpot(baseline, actual, movements);

        Assert.True(result.Valid);
        Assert.Equal(0, result.DifferenceCount);
        Assert.Empty(result.DifferenceAssets);
    }

    [Fact]
    public void ReconcileSpot_FlagsExternalDepositWithoutCallingItTradingPnl()
    {
        var baseline = Snapshot(new TestnetAssetBalance("USDC", 1000m, 1000m), new TestnetAssetBalance("ETH", 0m, 0m));
        var movement = new TestnetAccountMovement("ETHUSDC", "ETH", "USDC", "BUY",
            [new("21", 1m, 100m, 100m, 0m, "USDC", null)]);
        var withDeposit = Snapshot(new TestnetAssetBalance("USDC", 950m, 950m), new TestnetAssetBalance("ETH", 1m, 1m));

        var result = TestnetAccountSnapshotPolicy.ReconcileSpot(baseline, withDeposit, [movement]);

        Assert.True(result.Valid);
        Assert.Equal(1, result.DifferenceCount);
        Assert.Equal("USDC", Assert.Single(result.DifferenceAssets));
    }

    [Fact]
    public void ReconcileSpot_UsesToleranceButRejectsNegativeExpectedBalance()
    {
        var baseline = Snapshot(new TestnetAssetBalance("BTC", 0.1m, 0.1m));
        var impossibleSell = new TestnetAccountMovement("BTCUSDC", "BTC", "USDC", "SELL",
            [new("31", 0.2m, 50_000m, 10_000m, 0m, "USDC", null)]);

        var result = TestnetAccountSnapshotPolicy.ReconcileSpot(baseline,
            Snapshot(new TestnetAssetBalance("USDC", 10_000m, 10_000m)), [impossibleSell]);

        Assert.Contains("BTC", result.DifferenceAssets);
    }

    [Fact]
    public void ReconcilePerpetual_AppliesPositionRealizedPnlCommissionAndFunding()
    {
        var baseline = new TestnetAccountSnapshot(
            [new TestnetAssetBalance("USDC", 1000m, 1000m)], [], DateTimeOffset.UtcNow);
        var movements = new[]
        {
            new TestnetAccountMovement("ETHUSDC", "ETH", "USDC", "BUY",
                [new("41", 2m, 100m, 200m, 1m, "USDC", 0m)], "USDC"),
            new TestnetAccountMovement("ETHUSDC", "ETH", "USDC", "SELL",
                [new("42", 1m, 110m, 110m, 0.5m, "USDC", 10m)], "USDC")
        };
        var funding = new[] { new TestnetIncomeEvidence("9001", -2m, "USDC", DateTimeOffset.UtcNow) };
        var current = new TestnetAccountSnapshot(
            [new TestnetAssetBalance("USDC", 1006.5m, 990m)],
            [new TestnetPositionBalance("ETHUSDC", 1m)], DateTimeOffset.UtcNow);

        var result = TestnetAccountSnapshotPolicy.ReconcilePerpetual(baseline, current, movements, funding);

        Assert.True(result.Valid);
        Assert.Equal(0, result.DifferenceCount);
    }

    [Fact]
    public void ReconcilePerpetual_RejectsMultiAssetsModeInsteadOfCombiningWallets()
    {
        var baseline = new TestnetAccountSnapshot(
            [new TestnetAssetBalance("USDT", 1000m, 1000m)], [], DateTimeOffset.UtcNow,
            MultiAssetsMargin: true);

        var result = TestnetAccountSnapshotPolicy.ReconcilePerpetual(baseline, baseline, [], []);

        Assert.False(result.Valid);
        Assert.Equal("MULTI_ASSET_MODE", Assert.Single(result.DifferenceAssets));
    }

    [Fact]
    public void FundingEvidence_IsCanonicalAndRejectsDuplicateTransactionIds()
    {
        var first = new TestnetIncomeEvidence("2", 1m, "usdc", DateTimeOffset.Parse("2026-09-07T02:00:00Z"));
        var second = new TestnetIncomeEvidence("1", -2m, "USDC", DateTimeOffset.Parse("2026-09-07T01:00:00Z"));

        var canonical = TestnetAccountSnapshotPolicy.CanonicalizeFunding([first, second]);

        Assert.Equal(["1", "2"], canonical.Evidence.Select(x => x.TransactionId));
        Assert.Equal(canonical.Evidence, TestnetAccountSnapshotPolicy.ParseFunding(canonical.Json, canonical.Hash));
        Assert.Throws<ArgumentException>(() => TestnetAccountSnapshotPolicy.CanonicalizeFunding([first, first]));
    }

    [Fact]
    public void SubmissionPolicy_AcceptsOnlyFreshMatchedAndUntamperedEvidenceForNormalOrders()
    {
        var now = DateTimeOffset.Parse("2026-09-07T12:00:00Z");
        var evidence = TestnetAccountSnapshotPolicy.Canonicalize(new TestnetAccountSnapshot(
            [new("USDC", 1000m, 1000m)], [], now));

        Assert.True(TestnetAccountSubmissionPolicy.CanSubmit(
            TestnetAccountCheckpointState.Matched, 0,
            evidence.Json, evidence.Hash, evidence.Json, evidence.Hash,
            now.AddMinutes(-1), now, recoveryOrder: false));
        Assert.False(TestnetAccountSubmissionPolicy.CanSubmit(
            TestnetAccountCheckpointState.DifferencesFound, 1,
            evidence.Json, evidence.Hash, evidence.Json, evidence.Hash,
            now, now, recoveryOrder: false));
        Assert.False(TestnetAccountSubmissionPolicy.CanSubmit(
            TestnetAccountCheckpointState.Matched, 0,
            evidence.Json, evidence.Hash, evidence.Json.Replace("1000", "1001"), evidence.Hash,
            now, now, recoveryOrder: false));
    }

    [Theory]
    [InlineData(-121, false)]
    [InlineData(-120, true)]
    [InlineData(30, true)]
    [InlineData(31, false)]
    public void SubmissionPolicy_EnforcesEvidenceAgeAndFutureClockSkew(int secondsFromNow, bool expected)
    {
        var now = DateTimeOffset.Parse("2026-09-07T12:00:00Z");
        var evidence = TestnetAccountSnapshotPolicy.Canonicalize(new TestnetAccountSnapshot(
            [new("USDC", 1000m, 1000m)], [], now));

        var actual = TestnetAccountSubmissionPolicy.CanSubmit(
            TestnetAccountCheckpointState.Matched, 0,
            evidence.Json, evidence.Hash, evidence.Json, evidence.Hash,
            now.AddSeconds(secondsFromNow), now, recoveryOrder: false);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SubmissionPolicy_AllowsFreshDifferenceEvidenceOnlyForExplicitRecoveryOrder()
    {
        var now = DateTimeOffset.Parse("2026-09-07T12:00:00Z");
        var evidence = TestnetAccountSnapshotPolicy.Canonicalize(new TestnetAccountSnapshot(
            [new("USDC", 1000m, 1000m)], [], now));

        Assert.True(TestnetAccountSubmissionPolicy.CanSubmit(
            TestnetAccountCheckpointState.DifferencesFound, 2,
            evidence.Json, evidence.Hash, evidence.Json, evidence.Hash,
            now, now, recoveryOrder: true));
        Assert.False(TestnetAccountSubmissionPolicy.CanSubmit(
            TestnetAccountCheckpointState.Failed, 2,
            evidence.Json, evidence.Hash, evidence.Json, evidence.Hash,
            now, now, recoveryOrder: true));
    }

    private static TestnetAccountSnapshot Snapshot(params TestnetAssetBalance[] assets) =>
        new(assets, [], DateTimeOffset.UtcNow);
}
