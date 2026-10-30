using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class BacktestHoldoutTrialPolicyTests
{
    private static readonly Guid WorkspaceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly DateTimeOffset StartAt = new(2026, 1, 1, 13, 30, 0, TimeSpan.FromHours(3));
    private static readonly DateTimeOffset EndAt = new(2026, 6, 30, 23, 0, 0, TimeSpan.Zero);

    [Fact]
    public void CohortHash_IsStableAcrossCaseOrderDuplicatesAndTimeWithinUtcDay()
    {
        var first = Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["ETH/TRY", "btc/try", "BTC/TRY"], "BTCTRY", StartAt, EndAt);
        var second = Hash(WorkspaceId, "SPOT", "try", "try", "1H", "4H", ["BTC/TRY", "ETH/TRY"], "btctry",
            StartAt.AddHours(2), EndAt.AddMinutes(-1));

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
    }

    [Fact]
    public void CohortHash_ChangesWhenADataBoundaryChanges()
    {
        var baseline = Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt);
        var alternatives = new[]
        {
            Hash(Guid.NewGuid(), "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt),
            Hash(WorkspaceId, "perpetual", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt),
            Hash(WorkspaceId, "spot", "USDC", "USDC", "1h", "4h", ["BTC/USDC", "ETH/USDC"], "BTCUSDC", StartAt, EndAt),
            Hash(WorkspaceId, "spot", "TRY", "TRY", "15m", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt),
            Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "1d", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt),
            Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY"], "BTCTRY", StartAt, EndAt),
            Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "ETHTRY", StartAt, EndAt),
            Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt.AddDays(1), EndAt),
            Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt.AddDays(1))
        };

        Assert.All(alternatives, candidate => Assert.NotEqual(baseline, candidate));
    }

    [Fact]
    public void FamilyHash_IgnoresDatesButChangesForARealDataScopeChange()
    {
        var baseline = Family(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["ETH/TRY", "BTC/TRY"], "BTCTRY");
        var reordered = Family(WorkspaceId, "SPOT", "try", "try", "1H", "4H", ["BTC/TRY", "ETH/TRY"], "btctry");
        var differentUniverse = Family(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY"], "BTCTRY");

        Assert.Equal(baseline, reordered);
        Assert.NotEqual(baseline, differentUniverse);
        Assert.Equal(64, baseline.Length);
    }

    [Fact]
    public void VersionThreeKeepsStableVersionTwoHashesAndLegacyV1TransitionCounting()
    {
        var current = Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY", "ETH/TRY"], "BTCTRY", StartAt, EndAt);
        var legacy = BacktestHoldoutTrialPolicy.CalculateLegacyV1CohortHash(
            WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["ETH/TRY", "BTC/TRY"], "BTCTRY", StartAt, EndAt);

        Assert.Equal(3, BacktestHoldoutTrialPolicy.Version);
        Assert.Equal("95c3008c3aec91f0238c9d28a1bb361ef34ff5d313922235cd45239cd39a63df", current);
        Assert.Equal(64, legacy.Length);
        Assert.NotEqual(current, legacy);
        Assert.Equal(legacy, BacktestHoldoutTrialPolicy.CalculateLegacyV1CohortHash(
            WorkspaceId, "SPOT", "try", "try", "1H", "4H", ["BTC/TRY", "ETH/TRY"], "btctry", StartAt, EndAt));
    }

    [Fact]
    public void EquivalentWindows_BlockSmallDateShiftsButAllowMateriallyNewPeriods()
    {
        Assert.True(BacktestHoldoutTrialPolicy.AreEquivalentWindows(StartAt, EndAt, StartAt.AddDays(1), EndAt.AddDays(1)));
        Assert.True(BacktestHoldoutTrialPolicy.AreEquivalentWindows(StartAt, EndAt, StartAt.AddDays(20), EndAt.AddDays(20)));
        Assert.False(BacktestHoldoutTrialPolicy.AreEquivalentWindows(StartAt, EndAt, StartAt.AddDays(21), EndAt.AddDays(21)));
        Assert.False(BacktestHoldoutTrialPolicy.AreEquivalentWindows(StartAt, EndAt, EndAt.AddDays(1), EndAt.AddDays(30)));
        Assert.False(BacktestHoldoutTrialPolicy.AreEquivalentWindows(EndAt, StartAt, StartAt, EndAt));
    }

    [Fact]
    public void InstrumentSimilarity_BlocksOneChangeInLargeUniverseButAllowsMaterialChange()
    {
        var original = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(
            Enumerable.Range(1, 20).Select(index => $"COIN{index}TRY"));
        var oneChanged = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(
            Enumerable.Range(1, 19).Select(index => $"coin{index}try").Append("NEWTRY"));
        var threeChanged = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(
            Enumerable.Range(1, 17).Select(index => $"COIN{index}TRY").Concat(["NEW1TRY", "NEW2TRY", "NEW3TRY"]));

        Assert.True(BacktestHoldoutTrialPolicy.AreEquivalentInstrumentSets(original, oneChanged));
        Assert.False(BacktestHoldoutTrialPolicy.AreEquivalentInstrumentSets(original, threeChanged));
        Assert.True(BacktestHoldoutTrialPolicy.AreEquivalentInstrumentSets("A,B,C,D,E", "e,d,c,b"));
        Assert.False(BacktestHoldoutTrialPolicy.AreEquivalentInstrumentSets(original, null));
    }

    [Fact]
    public void ScopeHash_IgnoresCoinSetButChangesWithMarketDataScope()
    {
        var baseline = BacktestHoldoutTrialPolicy.CalculateScopeHash(
            WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", "BTCTRY");
        var same = BacktestHoldoutTrialPolicy.CalculateScopeHash(
            WorkspaceId, "SPOT", "try", "try", "1H", "4H", "btctry");
        var otherBenchmark = BacktestHoldoutTrialPolicy.CalculateScopeHash(
            WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", "ETHTRY");

        Assert.Equal(baseline, same);
        Assert.NotEqual(baseline, otherBenchmark);
    }

    [Fact]
    public void BoundaryKey_IgnoresTimeframeAndBenchmarkButSeparatesProviderMarketAndAccountingAsset()
    {
        var baseline = BacktestHoldoutTrialPolicy.CalculateBoundaryKey("binance", "spot", "try", "try");

        Assert.Equal("BINANCE|SPOT|TRY|TRY", baseline);
        Assert.Equal(baseline, BacktestHoldoutTrialPolicy.CalculateBoundaryKey(" BINANCE ", "SPOT", "TRY", "TRY"));
        Assert.NotEqual(baseline, BacktestHoldoutTrialPolicy.CalculateBoundaryKey("OTHER", "spot", "TRY", "TRY"));
        Assert.NotEqual(baseline, BacktestHoldoutTrialPolicy.CalculateBoundaryKey("BINANCE", "perpetual", "TRY", "TRY"));
        Assert.NotEqual(baseline, BacktestHoldoutTrialPolicy.CalculateBoundaryKey("BINANCE", "spot", "USDC", "USDC"));
    }

    [Fact]
    public void CandidateCounting_IncludesLegacyExactAndCurrentEquivalentButNotNewWindow()
    {
        var current = Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY"], "BTCTRY", StartAt, EndAt);
        var legacy = BacktestHoldoutTrialPolicy.CalculateLegacyV1CohortHash(
            WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY"], "BTCTRY", StartAt, EndAt);
        var family = Family(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", ["BTC/TRY"], "BTCTRY");
        var scope = BacktestHoldoutTrialPolicy.CalculateScopeHash(
            WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", "BTCTRY");
        var boundary = BacktestHoldoutTrialPolicy.CalculateBoundaryKey("BINANCE", "spot", "TRY", "TRY");
        const string instruments = "BTC/TRY";

        Assert.True(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            legacy, null, null, null, null, StartAt, EndAt,
            current, legacy, family, scope, boundary, instruments, StartAt, EndAt));
        Assert.True(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            "different", family, scope, boundary, instruments, StartAt.AddDays(1), EndAt.AddDays(1),
            current, legacy, family, scope, boundary, instruments, StartAt, EndAt));
        Assert.False(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            "different", family, scope, boundary, instruments, StartAt.AddDays(21), EndAt.AddDays(21),
            current, legacy, family, scope, boundary, instruments, StartAt, EndAt));
        Assert.False(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            "different", "other-family", "other-scope", "other-boundary", instruments, StartAt, EndAt,
            current, legacy, family, scope, boundary, instruments, StartAt, EndAt));
    }

    [Fact]
    public void CandidateCounting_BlocksNearCoinUniverseOnlyWhenDateWindowIsAlsoEquivalent()
    {
        var currentUniverse = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(
            Enumerable.Range(1, 20).Select(index => $"COIN{index}/TRY"));
        var nearUniverse = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(
            Enumerable.Range(1, 19).Select(index => $"COIN{index}/TRY").Append("NEW/TRY"));
        var differentUniverse = BacktestHoldoutTrialPolicy.CanonicalInstrumentSet(
            Enumerable.Range(1, 17).Select(index => $"COIN{index}/TRY")
                .Concat(["NEW1/TRY", "NEW2/TRY", "NEW3/TRY"]));

        Assert.True(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            "prior", "prior-family", "prior-scope", "same-boundary", nearUniverse, StartAt.AddDays(1), EndAt.AddDays(1),
            "current", "legacy", "current-family", "current-scope", "same-boundary", currentUniverse, StartAt, EndAt));
        Assert.False(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            "prior", "prior-family", "prior-scope", "same-boundary", differentUniverse, StartAt, EndAt,
            "current", "legacy", "current-family", "current-scope", "same-boundary", currentUniverse, StartAt, EndAt));
        Assert.False(BacktestHoldoutTrialPolicy.CountsAgainstCandidate(
            "prior", "prior-family", "prior-scope", "same-boundary", nearUniverse, StartAt.AddDays(21), EndAt.AddDays(21),
            "current", "legacy", "current-family", "current-scope", "same-boundary", currentUniverse, StartAt, EndAt));
    }

    [Fact]
    public void CohortHash_FailsClosedForMissingUniverse()
    {
        Assert.Throws<InvalidOperationException>(() => Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", [], "BTCTRY", StartAt, EndAt));
        Assert.Throws<InvalidOperationException>(() => Hash(WorkspaceId, "spot", "TRY", "TRY", "1h", "4h", [" "], "BTCTRY", StartAt, EndAt));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void Capacity_AllowsExactlyThree(int existing, int requested) =>
        BacktestHoldoutTrialPolicy.RequireCapacity(existing, requested);

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    public void Capacity_RejectsFourthAttempt(int existing, int requested)
    {
        var error = Assert.Throws<InvalidOperationException>(() => BacktestHoldoutTrialPolicy.RequireCapacity(existing, requested));
        Assert.Contains("3 görüntüleme hakkı doldu", error.Message);
    }

    private static string Hash(Guid workspaceId, string market, string quote, string settlement,
        string signalTimeframe, string regimeTimeframe, IEnumerable<string> instruments, string benchmark,
        DateTimeOffset startAt, DateTimeOffset endAt) =>
        BacktestHoldoutTrialPolicy.CalculateCohortHash(workspaceId, market, quote, settlement,
            signalTimeframe, regimeTimeframe, instruments, benchmark, startAt, endAt);

    private static string Family(Guid workspaceId, string market, string quote, string settlement,
        string signalTimeframe, string regimeTimeframe, IEnumerable<string> instruments, string benchmark) =>
        BacktestHoldoutTrialPolicy.CalculateFamilyHash(workspaceId, market, quote, settlement,
            signalTimeframe, regimeTimeframe, instruments, benchmark);
}
