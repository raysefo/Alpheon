using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record QueueBacktestCommand(Guid WorkspaceId, string UserId, Guid StrategyVersionId, DateTimeOffset StartAt, DateTimeOffset EndAt, Guid? ComparisonGroupId = null);
public sealed record QueueBacktestComparisonCommand(Guid WorkspaceId, string UserId, IReadOnlyList<Guid> StrategyVersionIds, DateTimeOffset StartAt, DateTimeOffset EndAt);
public sealed record BacktestSummary(Guid Id, Guid StrategyVersionId, BacktestState State, DateTimeOffset StartAt, DateTimeOffset EndAt, DateTimeOffset QueuedAt, DateTimeOffset? CompletedAt, string? FailureCode, string? MetricsJson, string? GateResultsJson, string SettlementAsset, Guid? ComparisonGroupId, string DataHash, string? TradeLedgerHash, string? SignalLedgerHash, DateTimeOffset? ArtifactRetainUntil, DateTimeOffset? ArtifactsDeletedAt);
public sealed record CreateDeploymentCommand(
    Guid WorkspaceId,
    string UserId,
    string Name,
    Guid StrategyVersionId,
    Guid BacktestRunId,
    DeploymentMode Mode,
    Guid? ExchangeConnectionId = null,
    Guid? PriorDeploymentId = null);
public sealed record DeploymentSummary(
    Guid Id,
    string Name,
    DeploymentMode Mode,
    DeploymentState State,
    string SettlementAsset,
    DateTimeOffset? StartedAt,
    string? StopReason,
    Guid StrategyVersionId,
    Guid? BacktestRunId,
    Guid? ExchangeConnectionId,
    Guid? PriorDeploymentId,
    DateTimeOffset? LastReconciliationAt,
    int ClosedTradeCount);

public interface IStrategyOperationsService
{
    Task<BacktestSummary> QueueBacktestAsync(QueueBacktestCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BacktestSummary>> QueueComparisonAsync(QueueBacktestComparisonCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BacktestSummary>> ListBacktestsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<DeploymentSummary> CreateDeploymentAsync(CreateDeploymentCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DeploymentSummary>> ListDeploymentsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<int> EmergencyStopAsync(Guid workspaceId, string userId, string reason, CancellationToken cancellationToken = default);
}
