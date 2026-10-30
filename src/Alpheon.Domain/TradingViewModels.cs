namespace Alpheon.Domain;

public enum TradingViewConnectionState { Active, MutedByPlan, Revoked }
public enum ExternalSignalAction { Buy, Sell, Exit }

public sealed class TradingViewConnection : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid StrategyVersionId { get; set; }
    public required string Name { get; set; }
    public required string CreatedByUserId { get; set; }
    public TradingViewConnectionState State { get; set; } = TradingViewConnectionState.Active;
    public DateTimeOffset? LastReceivedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public StrategyVersion? StrategyVersion { get; set; }
}

public sealed class ExternalSignalObservation : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid TradingViewConnectionId { get; set; }
    public required string EventKeyHash { get; set; }
    public required string Symbol { get; set; }
    public ExternalSignalAction Action { get; set; }
    public decimal Price { get; set; }
    public DateTimeOffset SourceTimestamp { get; set; }
    public required string Timeframe { get; set; }
    public string? Note { get; set; }
    public TradingViewConnection? TradingViewConnection { get; set; }
}
