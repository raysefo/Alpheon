using Alpheon.Contracts;
using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record InstrumentCatalogItem(
    Guid Id,
    string Provider,
    ExchangeEnvironment Environment,
    MarketType MarketType,
    string Symbol,
    string BaseAsset,
    string QuoteAsset,
    string SettlementAsset,
    InstrumentStatus Status,
    decimal TickSize,
    decimal StepSize,
    decimal MinimumQuantity,
    decimal MinimumNotional,
    DateTimeOffset ObservedAt);

public sealed record InstrumentSnapshotResult(Guid Id, string Hash, DateTimeOffset AsOf, IReadOnlyList<InstrumentCatalogItem> Instruments);

public interface IInstrumentCatalogService
{
    Task<int> RefreshBinanceAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InstrumentCatalogItem>> SearchAsync(
        Guid workspaceId,
        string userId,
        MarketType marketType,
        string? quoteAsset,
        string? query,
        int limit = 50,
        bool includeUnavailable = false,
        CancellationToken cancellationToken = default);
    Task<InstrumentSnapshotResult> CreateSnapshotAsync(
        Guid workspaceId,
        string userId,
        IReadOnlyCollection<Guid> instrumentIds,
        string filterConfigJson,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CandleDto>> GetRecentClosedCandlesAsync(
        Guid workspaceId,
        string userId,
        MarketType marketType,
        string symbol,
        string timeframe,
        int limit = 50,
        CancellationToken cancellationToken = default);
}
