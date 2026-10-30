using System.Text.Json;
using System.Text.Json.Serialization;

namespace Alpheon.Contracts;

public sealed record BotHealthDto(
    [property: JsonPropertyName("heartbeat")] HeartbeatDto? Heartbeat,
    [property: JsonPropertyName("wallet")] WalletDto? Wallet);

public sealed record HeartbeatDto(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("updated_at")] DateTimeOffset? UpdatedAt,
    [property: JsonPropertyName("age_seconds")] double AgeSeconds,
    [property: JsonPropertyName("last_data_at")] DateTimeOffset? LastDataAt,
    [property: JsonPropertyName("connection_status")] string? ConnectionStatus,
    [property: JsonPropertyName("bot_version")] string? BotVersion);

public sealed record WalletDto(
    [property: JsonPropertyName("initial_capital")] decimal InitialCapital,
    [property: JsonPropertyName("cash")] decimal Cash,
    [property: JsonPropertyName("equity")] decimal Equity,
    [property: JsonPropertyName("drawdown")] decimal Drawdown,
    [property: JsonPropertyName("settlement_asset")] string SettlementAsset = "—");

public sealed record UniverseSnapshotDto(
    [property: JsonPropertyName("as_of")] DateTimeOffset? AsOf,
    [property: JsonPropertyName("symbols")] IReadOnlyList<string> Symbols,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("settlement_asset")] string? SettlementAsset = null,
    [property: JsonPropertyName("benchmark_symbol")] string? BenchmarkSymbol = null);

public sealed record SignalEvaluationDto(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("reasons")] IReadOnlyList<string> Reasons,
    [property: JsonPropertyName("score")] decimal? Score,
    [property: JsonPropertyName("metrics")] JsonElement Metrics);

public sealed record PositionDto(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("entry_price")] decimal EntryPrice,
    [property: JsonPropertyName("current_stop")] decimal CurrentStop,
    [property: JsonPropertyName("remaining_qty")] decimal RemainingQuantity,
    [property: JsonPropertyName("entry_time")] DateTimeOffset? EntryTime,
    [property: JsonPropertyName("initial_stop")] decimal InitialStop = 0,
    [property: JsonPropertyName("tp1_price")] decimal Tp1Price = 0,
    [property: JsonPropertyName("favorable_price")] decimal FavorablePrice = 0,
    [property: JsonPropertyName("tp1_hit")] bool Tp1Hit = false)
{
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record TradeDto(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("net_pnl")] decimal NetPnl,
    [property: JsonPropertyName("price")] decimal Price,
    [property: JsonPropertyName("qty")] decimal Quantity,
    [property: JsonPropertyName("fees")] decimal Fees,
    [property: JsonPropertyName("funding")] decimal Funding,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record ExecutionIntentDto(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("position_id")] string PositionId,
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("price")] decimal ReferencePrice,
    [property: JsonPropertyName("qty")] decimal Quantity,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record EquityPointDto(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("equity_after")] decimal Equity);

public sealed record CandleDto(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("open")] decimal Open,
    [property: JsonPropertyName("high")] decimal High,
    [property: JsonPropertyName("low")] decimal Low,
    [property: JsonPropertyName("close")] decimal Close,
    [property: JsonPropertyName("volume")] decimal Volume);

public sealed record PerformanceDto(
    [property: JsonPropertyName("trades")] int Trades,
    [property: JsonPropertyName("closed_trades")] int ClosedTrades,
    [property: JsonPropertyName("net_pnl")] decimal NetPnl,
    [property: JsonPropertyName("fees")] decimal Fees,
    [property: JsonPropertyName("funding")] decimal Funding,
    [property: JsonPropertyName("latest_run")] JsonElement? LatestRun,
    [property: JsonPropertyName("settlement_asset")] string SettlementAsset = "—");

public sealed record SymbolPerformanceDto(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("net_pnl")] decimal NetPnl);

public sealed record PerformancePeriodDto(
    [property: JsonPropertyName("period_start")] DateTimeOffset PeriodStart,
    [property: JsonPropertyName("period_end")] DateTimeOffset PeriodEnd,
    [property: JsonPropertyName("trades")] int Trades,
    [property: JsonPropertyName("closed_trades")] int ClosedTrades,
    [property: JsonPropertyName("net_pnl")] decimal NetPnl,
    [property: JsonPropertyName("fees")] decimal Fees,
    [property: JsonPropertyName("funding")] decimal Funding,
    [property: JsonPropertyName("max_drawdown")] decimal MaxDrawdown,
    [property: JsonPropertyName("open_positions")] int OpenPositions,
    [property: JsonPropertyName("symbol_contributions")] IReadOnlyList<SymbolPerformanceDto> SymbolContributions,
    [property: JsonPropertyName("settlement_asset")] string SettlementAsset);

public sealed record StrategyComparisonDto(
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("status")] string? Status)
{
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Data { get; init; }
}

public sealed record ReadinessDto([property: JsonPropertyName("ready")] bool Ready)
{
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Data { get; init; }
}

public sealed record EngineCommandResultDto(bool Succeeded, string Message, string State);

public sealed record EngineSettingsDto(
    [property: JsonPropertyName("risk_per_trade")] decimal RiskPerTrade,
    [property: JsonPropertyName("telegram_enabled")] bool TelegramEnabled);
