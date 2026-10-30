using Alpheon.Domain;

namespace Alpheon.Application;

public sealed class PriceAlertValidationException(string message) : Exception(message);

public sealed record PriceAlertItem(Guid Id, string Symbol, decimal Price, PriceAlertDirection Direction,
    PriceAlertState State, DateTimeOffset CreatedAt, DateTimeOffset? TriggeredAt, decimal? ObservedPrice,
    DateTimeOffset? SourceTime, bool Unread, bool TelegramRequested, TelegramDeliveryState? TelegramState,
    DateTimeOffset? DeliveredAt, string? TelegramErrorCode, DateTimeOffset Revision,
    Guid? RearmedFromId, Guid? RearmedAlertId);
public sealed record PriceAlertSource(string Symbol, decimal? Price, DateTimeOffset? SourceTime, string Message, bool Healthy);
public sealed record PriceAlertLevel(Guid Id, decimal Price, PriceAlertDirection Direction, bool TelegramRequested, DateTimeOffset Revision);
public sealed record PriceAlertChart(string Symbol, IReadOnlyList<PriceAlertLevel> ActiveAlerts,
    bool CanCreate, bool CanSendTelegram, string TelegramHint);
public sealed record PriceAlertPage(IReadOnlyList<PriceAlertItem> Items, int TotalCount, int Page, int ActiveCount,
    int UnreadCount, bool CanCreate, bool CanSendTelegram, string TelegramHint, IReadOnlyList<PriceAlertSource> Sources)
{
    public const int PageSize = 10;
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
}
public interface IPriceAlertService
{
    Task<PriceAlertChart> GetChartAsync(string symbol, CancellationToken cancellationToken = default);
    Task<PriceAlertPage> GetAsync(PriceAlertState? state, int page, CancellationToken cancellationToken = default);
    Task<Guid> CreateAsync(string symbol, decimal price, PriceAlertDirection direction, bool telegram, CancellationToken cancellationToken = default);
    Task UpdateAsync(Guid id, DateTimeOffset revision, decimal price, PriceAlertDirection direction, bool telegram, CancellationToken cancellationToken = default);
    Task<Guid> RearmAsync(Guid id, CancellationToken cancellationToken = default);
    Task CancelAsync(Guid id, CancellationToken cancellationToken = default);
    Task MarkReadAsync(Guid id, CancellationToken cancellationToken = default);
}
