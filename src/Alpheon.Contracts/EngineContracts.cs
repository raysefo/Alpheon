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
    [property: JsonPropertyName("drawdown")] decimal Drawdown);

public sealed record UniverseSnapshotDto(
    [property: JsonPropertyName("as_of")] DateTimeOffset? AsOf,
    [property: JsonPropertyName("symbols")] IReadOnlyList<string> Symbols,
    [property: JsonPropertyName("status")] string? Status);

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
    [property: JsonPropertyName("entry_time")] DateTimeOffset? EntryTime)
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
    [property: JsonPropertyName("fees")] decimal Fees,
    [property: JsonPropertyName("funding")] decimal Funding,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record PerformanceDto(
    [property: JsonPropertyName("trades")] int Trades,
    [property: JsonPropertyName("net_pnl")] decimal NetPnl,
    [property: JsonPropertyName("fees")] decimal Fees,
    [property: JsonPropertyName("funding")] decimal Funding,
    [property: JsonPropertyName("latest_run")] JsonElement? LatestRun);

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
