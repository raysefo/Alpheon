using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record TelegramRecipient(Guid ConnectionId, DateTimeOffset ConfirmedAt, string UserId);

public sealed record TelegramLinkResult(Uri DeepLink, DateTimeOffset ExpiresAt);

public sealed record TelegramConnectionStatus(
    string State,
    string? Username,
    string? DisplayName,
    DateTimeOffset? LinkedAt,
    DateTimeOffset? LastVerifiedAt,
    DateTimeOffset? LastSuccessfulDeliveryAt,
    DateTimeOffset? LastFailureAt,
    string? LastErrorCode,
    bool RequiresConfirmation,
    bool CanSend);

public sealed record TelegramWebhookResult(bool Accepted, string Code);
public sealed record TelegramTestDeliveryStatus(TelegramDeliveryState State, DateTimeOffset? DeliveredAt, string? LastErrorCode);

public interface ITelegramIntegrationService
{
    Task<TelegramLinkResult> CreateLinkIntentAsync(
        Guid workspaceId,
        string userId,
        string? returnPath = null,
        CancellationToken cancellationToken = default);
    Task<TelegramConnectionStatus> GetStatusAsync(
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken = default);
    Task ConfirmAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<Guid> QueueTestAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<TelegramTestDeliveryStatus?> GetTestDeliveryStatusAsync(
        Guid workspaceId, string userId, Guid deliveryId, CancellationToken cancellationToken = default);
    Task<bool> QueueEventAsync(Guid workspaceId, string eventKey, string notificationKind, string message, CancellationToken cancellationToken = default, TelegramRecipient? recipient = null);
    Task DisconnectAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<TelegramWebhookResult> ProcessWebhookAsync(string payload, CancellationToken cancellationToken = default);
    Task<int> ProcessPendingDeliveriesAsync(CancellationToken cancellationToken = default);
}

public interface ITelegramWebhookAuthenticator
{
    bool IsValid(string? suppliedSecret);
}
