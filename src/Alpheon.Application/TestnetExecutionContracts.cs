using Alpheon.Domain;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alpheon.Application;

public sealed record TestnetOrderRequest(
    Guid WorkspaceId,
    Guid ExchangeConnectionId,
    MarketType MarketType,
    string ClientOrderId,
    string Symbol,
    string Side,
    decimal Quantity,
    bool ReduceOnly);

public sealed record TestnetOrderResult(
    string ExchangeOrderId,
    string ClientOrderId,
    string Status,
    decimal ExecutedQuantity,
    decimal? AveragePrice,
    DateTimeOffset ObservedAt,
    IReadOnlyList<TestnetFillEvidence>? Fills = null);

public sealed record TestnetFillEvidence(
    string ProviderTradeId,
    decimal Quantity,
    decimal Price,
    decimal QuoteQuantity,
    decimal Commission,
    string CommissionAsset,
    decimal? RealizedPnl);

public sealed record TestnetAccountRequest(
    Guid WorkspaceId,
    Guid ExchangeConnectionId,
    MarketType MarketType,
    DateTimeOffset? FundingIncomeSince = null);

public sealed record TestnetAssetBalance(
    string Asset,
    decimal WalletBalance,
    decimal AvailableBalance);

public sealed record TestnetPositionBalance(
    string Symbol,
    decimal PositionAmount);

public sealed record TestnetIncomeEvidence(
    string TransactionId,
    decimal Income,
    string Asset,
    DateTimeOffset Time);

public sealed record TestnetAccountSnapshot(
    IReadOnlyList<TestnetAssetBalance> Assets,
    IReadOnlyList<TestnetPositionBalance> Positions,
    DateTimeOffset ObservedAt,
    bool MultiAssetsMargin = false,
    IReadOnlyList<TestnetIncomeEvidence>? FundingIncome = null);

public interface ITestnetExchangeGateway
{
    Task<TestnetOrderResult> SubmitMarketOrderAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default);
    Task<TestnetOrderResult?> FindByClientOrderIdAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default);
    Task<TestnetAccountSnapshot> GetAccountSnapshotAsync(TestnetAccountRequest request, CancellationToken cancellationToken = default);
}

public sealed record TestnetAccountCheckpointSummary(
    Guid DeploymentId,
    TestnetAccountCheckpointState State,
    DateTimeOffset CapturedAt,
    DateTimeOffset? LastCheckedAt,
    int DifferenceCount);

public interface ITestnetAccountCheckpointService
{
    Task<TestnetAccountCheckpointSummary> CaptureBaselineAsync(
        Guid workspaceId,
        string userId,
        Guid deploymentId,
        CancellationToken cancellationToken = default);
    Task<TestnetAccountCheckpointSummary> RecheckAsync(
        Guid workspaceId,
        string userId,
        Guid deploymentId,
        CancellationToken cancellationToken = default);
}

public sealed record TestnetAccountMovement(
    string Symbol,
    string BaseAsset,
    string QuoteAsset,
    string Side,
    IReadOnlyList<TestnetFillEvidence> Fills,
    string? SettlementAsset = null);

public sealed record TestnetAccountReconciliationDecision(
    bool Valid,
    int DifferenceCount,
    IReadOnlyList<string> DifferenceAssets);

public static class TestnetAccountSnapshotPolicy
{
    public static (string Json, string Hash) Canonicalize(TestnetAccountSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.ObservedAt == default) throw new ArgumentException("Hesap gözlem zamanı zorunludur.", nameof(snapshot));

        var assets = snapshot.Assets.Select(x => new TestnetAssetBalance(
                NormalizeCode(x.Asset, "varlık"), x.WalletBalance, x.AvailableBalance))
            .Where(x => x.WalletBalance != 0 || x.AvailableBalance != 0)
            .OrderBy(x => x.Asset, StringComparer.Ordinal).ToArray();
        if (assets.GroupBy(x => x.Asset, StringComparer.Ordinal).Any(x => x.Count() != 1) ||
            assets.Any(x => x.WalletBalance < 0 || x.AvailableBalance < 0))
            throw new ArgumentException("Testnet varlık bakiyeleri geçersiz veya tekrarlı.", nameof(snapshot));

        var positions = snapshot.Positions.Select(x => new TestnetPositionBalance(
                NormalizeCode(x.Symbol, "pozisyon sembolü"), x.PositionAmount))
            .Where(x => x.PositionAmount != 0)
            .OrderBy(x => x.Symbol, StringComparer.Ordinal).ToArray();
        if (positions.GroupBy(x => x.Symbol, StringComparer.Ordinal).Any(x => x.Count() != 1))
            throw new ArgumentException("Testnet pozisyonları tekrarlı.", nameof(snapshot));

        var json = JsonSerializer.Serialize(new { assets, positions, snapshot.MultiAssetsMargin });
        return (json, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant());
    }

    public static bool IsStoredValid(string json, string hash)
    {
        if (string.IsNullOrWhiteSpace(json) || hash is not { Length: 64 }) return false;
        try
        {
            var calculated = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(calculated), Encoding.ASCII.GetBytes(hash.ToLowerInvariant()));
        }
        catch (Exception error) when (error is FormatException or EncoderFallbackException) { return false; }
    }

    public static TestnetAccountSnapshot ParseCanonical(string json)
    {
        try
        {
            var value = JsonSerializer.Deserialize<CanonicalSnapshot>(json,
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true });
            if (value?.Assets is null || value.Positions is null)
                throw new ArgumentException("Testnet hesap kanıtı geçersiz.", nameof(json));
            var snapshot = new TestnetAccountSnapshot(value.Assets, value.Positions, DateTimeOffset.UnixEpoch,
                value.MultiAssetsMargin);
            var canonical = Canonicalize(snapshot).Json;
            if (!string.Equals(canonical, json, StringComparison.Ordinal))
                throw new ArgumentException("Testnet hesap kanıtı kanonik değil.", nameof(json));
            return snapshot;
        }
        catch (JsonException error)
        {
            throw new ArgumentException("Testnet hesap kanıtı okunamadı.", nameof(json), error);
        }
    }

    public static TestnetAccountReconciliationDecision ReconcileSpot(
        TestnetAccountSnapshot baseline,
        TestnetAccountSnapshot current,
        IReadOnlyList<TestnetAccountMovement> movements)
    {
        var normalizedBaseline = ParseCanonical(Canonicalize(baseline).Json);
        var normalizedCurrent = ParseCanonical(Canonicalize(current).Json);
        if (normalizedBaseline.Positions.Count != 0 || normalizedCurrent.Positions.Count != 0)
            return new(false, 1, ["POSITION"]);

        var expected = normalizedBaseline.Assets.ToDictionary(x => x.Asset, x => x.WalletBalance, StringComparer.Ordinal);
        foreach (var movement in movements)
        {
            var symbol = NormalizeCode(movement.Symbol, "sembol");
            var baseAsset = NormalizeCode(movement.BaseAsset, "baz varlık");
            var quoteAsset = NormalizeCode(movement.QuoteAsset, "kotasyon varlığı");
            if (baseAsset == quoteAsset || movement.Side is not ("BUY" or "SELL") || movement.Fills.Count == 0)
                return new(false, 1, [symbol]);
            var filledQuantity = movement.Fills.Sum(x => x.Quantity);
            if (filledQuantity <= 0) return new(false, 1, [symbol]);
            var evidence = TestnetFillEvidencePolicy.Evaluate(new TestnetOrderResult("account", "account", "FILLED",
                filledQuantity,
                movement.Fills.Sum(x => x.QuoteQuantity) / filledQuantity,
                DateTimeOffset.UnixEpoch, movement.Fills));
            if (!evidence.Valid) return new(false, 1, [symbol]);

            var baseDelta = movement.Fills.Sum(x => x.Quantity) * (movement.Side == "BUY" ? 1 : -1);
            var quoteDelta = movement.Fills.Sum(x => x.QuoteQuantity) * (movement.Side == "BUY" ? -1 : 1);
            Add(expected, baseAsset, baseDelta);
            Add(expected, quoteAsset, quoteDelta);
            foreach (var commission in movement.Fills.GroupBy(x => NormalizeCode(x.CommissionAsset, "komisyon varlığı"), StringComparer.Ordinal))
                Add(expected, commission.Key, -commission.Sum(x => x.Commission));
        }

        var actual = normalizedCurrent.Assets.ToDictionary(x => x.Asset, x => x.WalletBalance, StringComparer.Ordinal);
        var differences = expected.Keys.Concat(actual.Keys).Distinct(StringComparer.Ordinal)
            .Where(asset =>
            {
                expected.TryGetValue(asset, out var expectedValue);
                actual.TryGetValue(asset, out var actualValue);
                var tolerance = Math.Max(0.00000001m, Math.Abs(expectedValue) * 0.00000001m);
                return expectedValue < 0 || Math.Abs(expectedValue - actualValue) > tolerance;
            })
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
        return new(true, differences.Length, differences);
    }

    public static TestnetAccountReconciliationDecision ReconcilePerpetual(
        TestnetAccountSnapshot baseline,
        TestnetAccountSnapshot current,
        IReadOnlyList<TestnetAccountMovement> movements,
        IReadOnlyList<TestnetIncomeEvidence> fundingIncome)
    {
        var normalizedBaseline = ParseCanonical(Canonicalize(baseline).Json);
        var normalizedCurrent = ParseCanonical(Canonicalize(current).Json);
        if (normalizedBaseline.MultiAssetsMargin || normalizedCurrent.MultiAssetsMargin)
            return new(false, 1, ["MULTI_ASSET_MODE"]);

        var expectedAssets = normalizedBaseline.Assets.ToDictionary(x => x.Asset, x => x.WalletBalance, StringComparer.Ordinal);
        var expectedPositions = normalizedBaseline.Positions.ToDictionary(x => x.Symbol, x => x.PositionAmount, StringComparer.Ordinal);
        foreach (var movement in movements)
        {
            var symbol = NormalizeCode(movement.Symbol, "sembol");
            var settlementAsset = NormalizeCode(movement.SettlementAsset ?? movement.QuoteAsset, "uzlaşma varlığı");
            if (movement.Side is not ("BUY" or "SELL") || movement.Fills.Count == 0)
                return new(false, 1, [symbol]);
            var filledQuantity = movement.Fills.Sum(x => x.Quantity);
            if (filledQuantity <= 0) return new(false, 1, [symbol]);
            var evidence = TestnetFillEvidencePolicy.Evaluate(new TestnetOrderResult("account", "account", "FILLED",
                filledQuantity, movement.Fills.Sum(x => x.QuoteQuantity) / filledQuantity,
                DateTimeOffset.UnixEpoch, movement.Fills));
            if (!evidence.Valid) return new(false, 1, [symbol]);
            Add(expectedPositions, symbol, filledQuantity * (movement.Side == "BUY" ? 1 : -1));
            Add(expectedAssets, settlementAsset, movement.Fills.Sum(x => x.RealizedPnl ?? 0));
            foreach (var commission in movement.Fills.GroupBy(x => NormalizeCode(x.CommissionAsset, "komisyon varlığı"), StringComparer.Ordinal))
                Add(expectedAssets, commission.Key, -commission.Sum(x => x.Commission));
        }
        foreach (var funding in CanonicalizeFunding(fundingIncome).Evidence)
            Add(expectedAssets, funding.Asset, funding.Income);

        var actualAssets = normalizedCurrent.Assets.ToDictionary(x => x.Asset, x => x.WalletBalance, StringComparer.Ordinal);
        var actualPositions = normalizedCurrent.Positions.ToDictionary(x => x.Symbol, x => x.PositionAmount, StringComparer.Ordinal);
        var differences = new HashSet<string>(StringComparer.Ordinal);
        Compare(expectedAssets, actualAssets, differences, "ASSET:");
        Compare(expectedPositions, actualPositions, differences, "POSITION:");
        return new(true, differences.Count, differences.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    public static (IReadOnlyList<TestnetIncomeEvidence> Evidence, string Json, string Hash) CanonicalizeFunding(
        IEnumerable<TestnetIncomeEvidence> fundingIncome)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var values = fundingIncome.Select(x =>
        {
            var id = x.TransactionId?.Trim() ?? string.Empty;
            if (id.Length is < 1 or > 64 || !id.All(char.IsAsciiLetterOrDigit) || !ids.Add(id) || x.Time == default)
                throw new ArgumentException("Testnet funding kanıtı geçersiz veya tekrarlı.", nameof(fundingIncome));
            return new TestnetIncomeEvidence(id, x.Income, NormalizeCode(x.Asset, "funding varlığı"), x.Time.ToUniversalTime());
        }).OrderBy(x => x.Time).ThenBy(x => x.TransactionId, StringComparer.Ordinal).ToArray();
        var json = JsonSerializer.Serialize(values);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        return (values, json, hash);
    }

    public static IReadOnlyList<TestnetIncomeEvidence> ParseFunding(string json, string hash)
    {
        try
        {
            var values = JsonSerializer.Deserialize<TestnetIncomeEvidence[]>(json) ?? [];
            var canonical = CanonicalizeFunding(values);
            if (!string.Equals(canonical.Json, json, StringComparison.Ordinal) ||
                !string.Equals(canonical.Hash, hash, StringComparison.Ordinal))
                throw new ArgumentException("Testnet funding kanıtı doğrulanamadı.", nameof(json));
            return canonical.Evidence;
        }
        catch (JsonException error) { throw new ArgumentException("Testnet funding kanıtı okunamadı.", nameof(json), error); }
    }

    private static void Compare(
        IReadOnlyDictionary<string, decimal> expected,
        IReadOnlyDictionary<string, decimal> actual,
        ISet<string> differences,
        string prefix)
    {
        foreach (var key in expected.Keys.Concat(actual.Keys).Distinct(StringComparer.Ordinal))
        {
            expected.TryGetValue(key, out var expectedValue);
            actual.TryGetValue(key, out var actualValue);
            var tolerance = Math.Max(0.00000001m, Math.Abs(expectedValue) * 0.00000001m);
            if (expectedValue < 0 || Math.Abs(expectedValue - actualValue) > tolerance)
                differences.Add(prefix + key);
        }
    }

    private static void Add(Dictionary<string, decimal> values, string asset, decimal amount)
    {
        values.TryGetValue(asset, out var current);
        values[asset] = checked(current + amount);
    }

    private static string NormalizeCode(string value, string label)
    {
        var normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalized.Length is < 2 or > 32 || !normalized.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException($"Testnet {label} geçersiz.");
        return normalized;
    }

    private sealed record CanonicalSnapshot(
        IReadOnlyList<TestnetAssetBalance> Assets,
        IReadOnlyList<TestnetPositionBalance> Positions,
        bool MultiAssetsMargin);
}

public static class TestnetAccountSubmissionPolicy
{
    public static readonly TimeSpan MaximumEvidenceAge = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaximumClockSkew = TimeSpan.FromSeconds(30);

    public static bool CanSubmit(
        TestnetAccountCheckpointState state,
        int differenceCount,
        string? baselineJson,
        string? baselineHash,
        string? latestJson,
        string? latestHash,
        DateTimeOffset? lastCheckedAt,
        DateTimeOffset now,
        bool recoveryOrder)
    {
        if (lastCheckedAt is null || lastCheckedAt < now - MaximumEvidenceAge ||
            lastCheckedAt > now + MaximumClockSkew)
            return false;

        var statePermitsSubmission = recoveryOrder
            ? state is TestnetAccountCheckpointState.Matched or TestnetAccountCheckpointState.DifferencesFound
            : state == TestnetAccountCheckpointState.Matched && differenceCount == 0;

        return statePermitsSubmission &&
               baselineJson is not null && baselineHash is not null &&
               latestJson is not null && latestHash is not null &&
               TestnetAccountSnapshotPolicy.IsStoredValid(baselineJson, baselineHash) &&
               TestnetAccountSnapshotPolicy.IsStoredValid(latestJson, latestHash);
    }
}

public sealed record TestnetExecutionSummary(
    Guid DeploymentId,
    DeploymentState DeploymentState,
    int TotalIntents,
    int FilledIntents,
    int PendingIntents,
    int DifferenceCount,
    int EvidenceDifferenceCount,
    decimal MaximumSlippageBps,
    DateTimeOffset? LastReconciledAt,
    DateTimeOffset? CleanEvidenceStartedAt,
    TestnetAccountCheckpointState? AccountCheckpointState = null,
    int AccountDifferenceCount = 0);

public sealed record TestnetQuantityDecision(decimal Quantity, bool Executable, string? ErrorCode);

public sealed record TestnetOrderHistoryItem(Guid Id, string Symbol, string Action, string Side,
    decimal RequestedQuantity, decimal? ExecutedQuantity, decimal? AveragePrice, string SettlementAsset,
    TestnetOrderState State, string? ErrorCode, DateTimeOffset CreatedAt, DateTimeOffset? NextAttemptAt,
    string? CommissionSummaryJson, bool FillEvidenceVerified);
public sealed record TestnetOrderHistoryPage(IReadOnlyList<TestnetOrderHistoryItem> Items, int TotalCount, int Page, int PageSize);
public sealed record TestnetRecheckResult(Guid IntentId, TestnetOrderState State, bool Resolved, string Message);
public sealed record TestnetResidualCloseResult(Guid SourceIntentId, Guid RecoveryIntentId, decimal Quantity, string Message);

public interface ITestnetExecutionService
{
    Task<IReadOnlyList<TestnetExecutionSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<TestnetOrderHistoryPage> OrdersAsync(Guid workspaceId, string userId, Guid deploymentId, int page = 1, CancellationToken cancellationToken = default);
}

public interface ITestnetReconciliationService
{
    Task<TestnetRecheckResult> RecheckAsync(Guid workspaceId, string userId, Guid intentId, CancellationToken cancellationToken = default);
    Task<TestnetResidualCloseResult> QueueResidualCloseAsync(Guid workspaceId, string userId, Guid intentId, CancellationToken cancellationToken = default);
    Task ResumeAsync(Guid workspaceId, string userId, Guid deploymentId, CancellationToken cancellationToken = default);
}

public static class TestnetOrderPolicy
{
    private static readonly HashSet<string> ExitActions = new(StringComparer.Ordinal)
    {
        // CLOSE and PARTIAL_TP1 are the canonical trade_history actions emitted by
        // the current Python ledger. The remaining values keep older paper ledgers
        // forward-compatible without admitting accounting-only events.
        "CLOSE", "PARTIAL_TP1", "EXIT", "TP1", "STOP", "TIME_EXIT", "FORCE_EXIT"
    };

    public static (string Side, bool ReduceOnly) Resolve(string direction, string action, MarketType marketType)
    {
        direction = direction.Trim().ToUpperInvariant();
        action = action.Trim().ToUpperInvariant();
        if (direction is not ("LONG" or "SHORT")) throw new ArgumentException("Testnet emir yönü LONG veya SHORT olmalıdır.", nameof(direction));
        var isEntry = action == "ENTRY";
        if (!isEntry && !ExitActions.Contains(action)) throw new ArgumentException("Testnet'e taşınamayacak paper işlem türü.", nameof(action));
        if (marketType == MarketType.Spot && direction == "SHORT") throw new InvalidOperationException("Spot testnet SHORT işlemi desteklemez.");

        var side = direction == "LONG"
            ? isEntry ? "BUY" : "SELL"
            : isEntry ? "SELL" : "BUY";
        return (side, marketType == MarketType.Perpetual && !isEntry);
    }

    public static string ClientOrderId(Guid deploymentId, long sourceTradeId)
    {
        if (sourceTradeId <= 0) throw new ArgumentOutOfRangeException(nameof(sourceTradeId));
        var input = Encoding.UTF8.GetBytes($"{deploymentId:N}:{sourceTradeId}");
        return "ALP" + Convert.ToHexString(SHA256.HashData(input))[..32];
    }

    public static TestnetQuantityDecision NormalizeQuantity(
        decimal sourceQuantity,
        decimal stepSize,
        decimal minimumQuantity,
        decimal referencePrice,
        decimal minimumNotional)
    {
        if (sourceQuantity <= 0 || referencePrice <= 0 || stepSize <= 0)
            return new(0, false, "instrument_snapshot_mismatch");
        var quantity = Math.Floor(sourceQuantity / stepSize) * stepSize;
        if (quantity <= 0 || quantity < minimumQuantity || quantity * referencePrice < minimumNotional)
            return new(quantity, false, "below_exchange_minimum");
        return new(quantity, true, null);
    }
}

public static class TestnetPromotionPolicy
{
    public const int MinimumPaperEvidenceDays = 90;
    public const int MinimumClosedPaperTrades = 30;
    public const int MinimumTestnetEvidenceDays = 14;

    public static bool HasMinimumPaperEvidence(DateTimeOffset? startedAt, int closedTradeCount, DateTimeOffset now) =>
        startedAt is not null && closedTradeCount >= MinimumClosedPaperTrades &&
        now - startedAt.Value >= TimeSpan.FromDays(MinimumPaperEvidenceDays);

    public static bool HasMinimumCleanTestnetEvidence(
        DateTimeOffset? cleanEvidenceStartedAt,
        DateTimeOffset? lastReconciliationAt,
        int filledIntents,
        int currentDifferenceCount,
        DateTimeOffset now) =>
        cleanEvidenceStartedAt is not null && now - cleanEvidenceStartedAt.Value >= TimeSpan.FromDays(MinimumTestnetEvidenceDays) &&
        lastReconciliationAt >= now.AddMinutes(-10) && filledIntents > 0 && currentDifferenceCount == 0;
}

public static class TestnetRetryPolicy
{
    public static TimeSpan Delay(int attemptCount, TimeSpan? providerMinimum = null)
    {
        if (attemptCount <= 0) throw new ArgumentOutOfRangeException(nameof(attemptCount));
        var exponential = TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, attemptCount - 1)));
        var provider = providerMinimum is { } requested
            ? TimeSpan.FromSeconds(Math.Clamp(Math.Ceiling(requested.TotalSeconds), 1, 3600))
            : TimeSpan.Zero;
        return provider > exponential ? provider : exponential;
    }
}

public sealed record TestnetManualReconciliationDecision(
    TestnetOrderState State,
    string? ErrorCode,
    bool Resolved,
    bool ApplyObservation);

public static class TestnetManualReconciliationPolicy
{
    private static readonly HashSet<string> TerminalStatuses = new(StringComparer.Ordinal)
    {
        "CANCELED", "EXPIRED", "EXPIRED_IN_MATCH", "REJECTED"
    };

    public static TestnetManualReconciliationDecision Evaluate(
        string action,
        TestnetOrderResult? result,
        string clientOrderId,
        decimal requestedQuantity,
        string? existingExchangeOrderId = null,
        decimal? existingExecutedQuantity = null)
    {
        if (result is null)
            return new(TestnetOrderState.ReconciliationRequired, "exchange_order_not_visible", false, false);
        var decision = TestnetOrderResultPolicy.Evaluate(result, clientOrderId, requestedQuantity,
            existingExchangeOrderId, existingExecutedQuantity);
        if (decision.State == TestnetOrderState.Filled)
            return new(TestnetOrderState.Filled, null, true, decision.ApplyObservation);
        var status = result.Status?.Trim().ToUpperInvariant() ?? string.Empty;
        if (string.Equals(action.Trim(), "ENTRY", StringComparison.OrdinalIgnoreCase) &&
            TerminalStatuses.Contains(status) && result.ExecutedQuantity == 0 && decision.ApplyObservation)
            return new(TestnetOrderState.Cancelled, "manual_reconciliation_entry_not_filled", true, true);
        return new(TestnetOrderState.ReconciliationRequired,
            decision.ErrorCode ?? "exchange_order_still_active", false, decision.ApplyObservation);
    }
}

public sealed record TestnetResidualCloseDecision(
    bool Allowed,
    decimal Quantity,
    string Side,
    bool ReduceOnly,
    string? ErrorCode);

public static class TestnetResidualClosePolicy
{
    public const string RecoveryAction = "RECONCILIATION_CLOSE";
    public const int MaximumRecoverySequence = 255;
    private static readonly HashSet<string> TerminalStatuses = new(StringComparer.Ordinal)
    {
        "CANCELED", "EXPIRED", "EXPIRED_IN_MATCH", "REJECTED"
    };

    public static TestnetResidualCloseDecision Evaluate(
        string action,
        string side,
        bool reduceOnly,
        MarketType marketType,
        TestnetOrderResult? result,
        string clientOrderId,
        decimal requestedQuantity,
        string? existingExchangeOrderId = null,
        decimal? existingExecutedQuantity = null)
    {
        if (result is null)
            return Denied("exchange_order_not_visible");
        var validation = TestnetOrderResultPolicy.Evaluate(result, clientOrderId, requestedQuantity,
            existingExchangeOrderId, existingExecutedQuantity);
        var status = result.Status?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!validation.ApplyObservation)
            return Denied(validation.ErrorCode ?? "exchange_result_mismatch");
        if (!TerminalStatuses.Contains(status) || result.ExecutedQuantity <= 0 || result.ExecutedQuantity >= requestedQuantity)
            return Denied("partial_fill_not_terminal");
        var normalizedSide = side.Trim().ToUpperInvariant();
        if (normalizedSide is not ("BUY" or "SELL"))
            return Denied("exchange_result_mismatch");
        var isEntry = string.Equals(action.Trim(), "ENTRY", StringComparison.OrdinalIgnoreCase);
        var quantity = isEntry ? result.ExecutedQuantity : requestedQuantity - result.ExecutedQuantity;
        var recoverySide = isEntry ? normalizedSide == "BUY" ? "SELL" : "BUY" : normalizedSide;
        return quantity > 0
            ? new(true, quantity, recoverySide, marketType == MarketType.Perpetual || reduceOnly, null)
            : Denied("partial_fill_not_terminal");
    }

    public static long RecoverySourceTradeId(long rootSourceTradeId, int sequence)
    {
        if (rootSourceTradeId <= 0) throw new ArgumentOutOfRangeException(nameof(rootSourceTradeId));
        if (sequence is <= 0 or > MaximumRecoverySequence) throw new ArgumentOutOfRangeException(nameof(sequence));
        var encoded = checked(rootSourceTradeId * (MaximumRecoverySequence + 1L) + sequence);
        return checked(long.MinValue + encoded);
    }

    public static string ClientOrderId(Guid rootIntentId, int sequence)
    {
        if (sequence is <= 0 or > MaximumRecoverySequence) throw new ArgumentOutOfRangeException(nameof(sequence));
        var input = Encoding.UTF8.GetBytes($"{rootIntentId:N}:reconciliation-close:{sequence}");
        return "ALR" + Convert.ToHexString(SHA256.HashData(input))[..32];
    }

    public static string IdempotencyPrefix(Guid rootIntentId) => $"reconciliation:{rootIntentId:N}:";
    public static string IdempotencyKey(Guid rootIntentId, int sequence) => $"{IdempotencyPrefix(rootIntentId)}{sequence}";

    public static bool TryReadRootIntentId(TestnetOrderIntent intent, out Guid rootIntentId)
        => TryReadRootIntentId(intent.Action, intent.IdempotencyKey, intent.Id, out rootIntentId);

    public static bool TryReadRootIntentId(string action, string idempotencyKey, Guid intentId, out Guid rootIntentId)
    {
        rootIntentId = intentId;
        if (!string.Equals(action, RecoveryAction, StringComparison.Ordinal)) return true;
        var prefix = "reconciliation:";
        if (!idempotencyKey.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var separator = idempotencyKey.IndexOf(':', prefix.Length);
        return separator > prefix.Length && Guid.TryParseExact(idempotencyKey[prefix.Length..separator], "N", out rootIntentId);
    }

    private static TestnetResidualCloseDecision Denied(string code) => new(false, 0, string.Empty, false, code);
}
