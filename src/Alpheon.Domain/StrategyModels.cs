namespace Alpheon.Domain;

public enum StrategyStatus { Active, Archived }
public enum ParameterExposureTier { Current, Simple, Expert, Automatic, Locked }
public enum ParameterDataType { Boolean, Integer, Decimal, String, Enum, Duration, InstrumentSet }
public enum BacktestState { Queued, Running, Succeeded, Failed, Cancelled }
public enum DeploymentMode { Paper, Testnet, Live }
public enum DeploymentState
{
    Draft,
    AwaitingEvidence,
    Ready,
    Starting,
    Running,
    Paused,
    Stopping,
    Stopped,
    Blocked,
    Failed,
    Archived
}
public enum ExchangeEnvironment { Testnet, Live }
public enum ExchangeHealthState { Pending, Healthy, Degraded, InvalidPermissions, Revoked, Error }
public enum MarketType { Spot, Perpetual }
public enum InstrumentStatus { Active, Suspended, Delisted }
public enum TestnetOrderState { Pending, Submitting, Acknowledged, Filled, RetryScheduled, Rejected, ReconciliationRequired, Cancelled }
public enum TestnetReconciliationState { Running, Matched, DifferencesFound, Failed }
public enum TestnetAccountCheckpointState { Captured, Matched, DifferencesFound, Failed }

public sealed class StrategyDefinition : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public StrategyStatus Status { get; set; } = StrategyStatus.Active;
    public required string OwnerUserId { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public ICollection<StrategyVersion> Versions { get; set; } = [];
}

public sealed class StrategyVersion : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid StrategyDefinitionId { get; set; }
    public int VersionNumber { get; set; }
    public int SchemaVersion { get; set; }
    public required string EngineVersion { get; set; }
    public required string CanonicalConfigJson { get; set; }
    public required string ConfigHash { get; set; }
    public Guid? InstrumentSnapshotId { get; set; }
    public required string CreatedByUserId { get; set; }
    public Guid? SupersedesVersionId { get; set; }
    public string? ChangeNote { get; set; }
    public StrategyDefinition? StrategyDefinition { get; set; }
    public StrategyVersion? SupersedesVersion { get; set; }
}

public sealed class ParameterDefinition : Entity
{
    public required string Key { get; set; }
    public int SchemaVersion { get; set; }
    public required string Label { get; set; }
    public required string Description { get; set; }
    public required string Category { get; set; }
    public int DisplayOrder { get; set; }
    public ParameterDataType DataType { get; set; }
    public string? Unit { get; set; }
    public int? Precision { get; set; }
    public required string DefaultValueJson { get; set; }
    public string? AllowedValuesJson { get; set; }
    public string? MinimumValueJson { get; set; }
    public string? MaximumValueJson { get; set; }
    public string? StepValueJson { get; set; }
    public string? ServerValidatorKey { get; set; }
    public ParameterExposureTier ExposureTier { get; set; }
    public PlanFeature RequiredPlanFeature { get; set; }
    public string? VisibleWhenJson { get; set; }
    public string? RequiresJson { get; set; }
    public string? ConflictsWithJson { get; set; }
    public bool RequiresBacktest { get; set; } = true;
    public bool RequiresPaperRestart { get; set; }
    public DateTimeOffset? DeprecatedAt { get; set; }
    public string? ReplacementKey { get; set; }
}

public sealed class BacktestRun : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid StrategyVersionId { get; set; }
    public required string RequestedByUserId { get; set; }
    public required string ConfigHash { get; set; }
    public required string EngineVersion { get; set; }
    public required string DataSetId { get; set; }
    public required string DataHash { get; set; }
    public DateTimeOffset StartAt { get; set; }
    public DateTimeOffset EndAt { get; set; }
    public Guid? InstrumentSnapshotId { get; set; }
    public required string CostModelSnapshotJson { get; set; }
    public int RandomSeed { get; set; }
    public BacktestState State { get; set; } = BacktestState.Queued;
    public DateTimeOffset QueuedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? WorkerId { get; set; }
    public string? FailureCode { get; set; }
    public string? MetricsJson { get; set; }
    public string? GateResultsJson { get; set; }
    public string? ArtifactManifestJson { get; set; }
    public string? TradeLedgerHash { get; set; }
    public string? SignalLedgerHash { get; set; }
    public DateTimeOffset? ArtifactRetainUntil { get; set; }
    public DateTimeOffset? ArtifactsDeletedAt { get; set; }
    public Guid? ComparisonGroupId { get; set; }
    public string? HoldoutCohortHash { get; set; }
    public string? HoldoutFamilyHash { get; set; }
    public string? HoldoutScopeHash { get; set; }
    public string? HoldoutBoundaryKey { get; set; }
    public string? HoldoutInstrumentSet { get; set; }
    public int HoldoutPolicyVersion { get; set; }
    public StrategyVersion? StrategyVersion { get; set; }
}

public sealed class Deployment : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public Guid StrategyVersionId { get; set; }
    public required string CreatedByUserId { get; set; }
    public DeploymentMode Mode { get; set; }
    public DeploymentState State { get; set; } = DeploymentState.Draft;
    public Guid? EngineInstanceId { get; set; }
    public Guid? ExchangeConnectionId { get; set; }
    public Guid? InstrumentSnapshotId { get; set; }
    public required string SettlementAsset { get; set; }
    public Guid? BacktestRunId { get; set; }
    public Guid? PriorDeploymentId { get; set; }
    public string? GateEvaluationJson { get; set; }
    public string? ApprovedByUserId { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    public int ClosedTradeCount { get; set; }
    public long NotificationCursorSequence { get; set; }
    public string? StopReason { get; set; }
    public DateTimeOffset? LastReconciliationAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public StrategyVersion? StrategyVersion { get; set; }
    public Deployment? PriorDeployment { get; set; }
}

public sealed class ExchangeConnection : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Provider { get; set; }
    public required string AccountLabel { get; set; }
    public ExchangeEnvironment Environment { get; set; }
    public required string VaultSecretReference { get; set; }
    public required string GrantedCapabilitiesJson { get; set; }
    public ExchangeHealthState HealthState { get; set; } = ExchangeHealthState.Pending;
    public DateTimeOffset? LastValidatedAt { get; set; }
    public DateTimeOffset? LastSuccessfulCallAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class WorkspaceSecret : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Purpose { get; set; }
    public required string ProtectedValue { get; set; }
    public DateTimeOffset? RotatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class InstrumentCatalog : Entity
{
    public required string Provider { get; set; }
    public ExchangeEnvironment Environment { get; set; }
    public MarketType MarketType { get; set; }
    public required string Symbol { get; set; }
    public required string BaseAsset { get; set; }
    public required string QuoteAsset { get; set; }
    public required string SettlementAsset { get; set; }
    public string? ContractType { get; set; }
    public InstrumentStatus Status { get; set; } = InstrumentStatus.Active;
    public decimal TickSize { get; set; }
    public decimal StepSize { get; set; }
    public decimal MinimumQuantity { get; set; }
    public decimal MinimumNotional { get; set; }
    public long MetadataVersion { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
}

public sealed class InstrumentSnapshot : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public long CatalogVersion { get; set; }
    public required string InstrumentIdsJson { get; set; }
    public required string FilterConfigJson { get; set; }
    public required string SnapshotHash { get; set; }
    public DateTimeOffset AsOf { get; set; }
}

public sealed class TestnetOrderIntent : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid DeploymentId { get; set; }
    public Guid SourceDeploymentId { get; set; }
    public long SourceTradeId { get; set; }
    public required string IdempotencyKey { get; set; }
    public required string ClientOrderId { get; set; }
    public required string PositionId { get; set; }
    public required string Symbol { get; set; }
    public required string Side { get; set; }
    public required string Action { get; set; }
    public decimal SourceQuantity { get; set; }
    public decimal RequestedQuantity { get; set; }
    public decimal ReferencePrice { get; set; }
    public bool ReduceOnly { get; set; }
    public DateTimeOffset SourceTimestamp { get; set; }
    public TestnetOrderState State { get; set; } = TestnetOrderState.Pending;
    public int AttemptCount { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string? ExchangeOrderId { get; set; }
    public decimal? ExecutedQuantity { get; set; }
    public decimal? AveragePrice { get; set; }
    public string? FillEvidenceJson { get; set; }
    public string? FillEvidenceHash { get; set; }
    public string? CommissionSummaryJson { get; set; }
    public string? LastErrorCode { get; set; }
    // Submission dispatch reserved at (not proof of exchange acceptance); legacy rows may contain first acknowledgement time.
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? FilledAt { get; set; }
}

public sealed class TestnetReconciliationRun : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid DeploymentId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public TestnetReconciliationState State { get; set; } = TestnetReconciliationState.Running;
    public int IntentCount { get; set; }
    public int MatchedCount { get; set; }
    public int MissingCount { get; set; }
    public int QuantityMismatchCount { get; set; }
    public int EvidenceMismatchCount { get; set; }
    public decimal MaximumSlippageBps { get; set; }
    public required string ResultJson { get; set; }
    public string? FailureCode { get; set; }
}

public sealed class TestnetAccountCheckpoint : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid DeploymentId { get; set; }
    public Guid ExchangeConnectionId { get; set; }
    public MarketType MarketType { get; set; }
    public TestnetAccountCheckpointState State { get; set; } = TestnetAccountCheckpointState.Captured;
    public required string BaselineJson { get; set; }
    public required string BaselineHash { get; set; }
    public string? LatestJson { get; set; }
    public string? LatestHash { get; set; }
    public required string FundingEvidenceJson { get; set; }
    public required string FundingEvidenceHash { get; set; }
    public DateTimeOffset? FundingCursorAt { get; set; }
    public int DifferenceCount { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset? CleanEvidenceStartedAt { get; set; }
    public required string CapturedByUserId { get; set; }
}
