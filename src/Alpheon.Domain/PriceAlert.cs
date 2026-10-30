namespace Alpheon.Domain;

public enum PriceAlertDirection { Above, Below }
public enum PriceAlertState { Active, Triggered, Cancelled }

public sealed class PriceAlert : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string UserId { get; set; }
    public required string Symbol { get; set; }
    public decimal Price { get; set; }
    public decimal TickSize { get; set; }
    public PriceAlertDirection Direction { get; set; }
    public PriceAlertState State { get; set; }
    public bool TelegramRequested { get; set; }
    public Guid? TelegramConnectionId { get; set; }
    public DateTimeOffset? TelegramConfirmedAt { get; set; }
    public DateTimeOffset? TriggeredAt { get; set; }
    public decimal? ObservedPrice { get; set; }
    public long? SourceTradeId { get; set; }
    public DateTimeOffset? SourceTime { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public DateTimeOffset? TelegramQueueCompletedAt { get; set; }
    public Guid? TelegramDeliveryId { get; set; }
    public string? TelegramErrorCode { get; set; }
    public Guid? RearmedFromId { get; set; }
}
