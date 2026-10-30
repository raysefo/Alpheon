namespace Alpheon.Domain;

public enum TelegramConnectionState { PendingConfirmation, Active, MutedByPlan, Revoked, Error }
public enum TelegramDeliveryState { Pending, Sending, Delivered, RetryScheduled, BlockedByPlan, Failed, Cancelled }
public enum NotificationDeliveryMode { Instant, Digest }

public sealed class TelegramLinkIntent : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string RequestedByUserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public string? ReturnPath { get; set; }
}

public sealed class TelegramConnection : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string LinkedByUserId { get; set; }
    public required string TelegramChatIdProtected { get; set; }
    public required string TelegramUserIdProtected { get; set; }
    public string? Username { get; set; }
    public string? DisplayName { get; set; }
    public TelegramConnectionState State { get; set; } = TelegramConnectionState.PendingConfirmation;
    public DateTimeOffset LinkedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConfirmedAt { get; set; }
    public DateTimeOffset? LastVerifiedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastSuccessfulDeliveryAt { get; set; }
    public DateTimeOffset? LastFailureAt { get; set; }
    public string? LastErrorCode { get; set; }
}

public sealed class TelegramDelivery : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string EventKey { get; set; }
    public required string NotificationKind { get; set; }
    public int TemplateVersion { get; set; } = 1;
    public required string ProtectedPayload { get; set; }
    public TelegramDeliveryState State { get; set; } = TelegramDeliveryState.Pending;
    public int AttemptCount { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string? TelegramMessageId { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public Guid? ProcessingToken { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public bool IsDigest { get; set; }
    // Optional binding for explicit, per-alarm opt-in. A relink must not redirect an old alarm.
    public Guid? RecipientConnectionId { get; set; }
    public DateTimeOffset? RecipientConfirmedAt { get; set; }
    public string? RecipientUserId { get; set; }
}

public sealed class TelegramWebhookUpdate : Entity
{
    public long UpdateId { get; set; }
    public required string PayloadHash { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? ResultCode { get; set; }
}
