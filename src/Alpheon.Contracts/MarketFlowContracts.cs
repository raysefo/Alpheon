namespace Alpheon.Contracts;

public sealed record MarketFlowLevel(decimal Price, decimal BuyQuote, decimal SellQuote)
{
    public decimal Delta => BuyQuote - SellQuote;
}

public sealed record MarketFlowBar(DateTimeOffset Timestamp, decimal BuyQuote, decimal SellQuote, bool Partial,
    IReadOnlyList<MarketFlowLevel>? Levels = null, bool Discontinuous = false)
{
    public decimal Delta => BuyQuote - SellQuote;
}

public sealed record MarketFlowSnapshot(string State, string Message, string? RecordingId,
    DateTimeOffset? LastTradeAt, DateTimeOffset? LastReceivedAt, int Events, int Gaps, bool RecordingHealthy,
    IReadOnlyList<CandleDto> Candles, IReadOnlyList<MarketFlowBar> Flow, string Symbol = "SOLUSDT", decimal TickSize = .01m,
    MarketDepthData? Depth = null);

public sealed record MarketFlowRecording(string Id, DateTimeOffset CreatedAt, long Bytes, string Symbol = "SOLUSDT", decimal TickSize = .01m,
    string Name = "", string Note = "", string? Revision = null, TimeSpan? Duration = null, int? Events = null,
    int? Gaps = null, int? DepthGaps = null, string Integrity = "unverified", bool MetadataHealthy = true, int BookmarkCount = 0);

// Time is the exact five-second source candle opening time in UTC Unix seconds.
public sealed record MarketFlowBookmark(Guid Id, long Time, string Title, string Note);
public sealed record MarketFlowBookmarks(string RecordingId, string? Revision, IReadOnlyList<MarketFlowBookmark> Items);

public sealed record MarketDepthLevel(decimal Price, decimal Quantity);

public sealed record MarketDepthFrame(long UpdateId, DateTimeOffset SourceTime, DateTimeOffset ObservedAt,
    IReadOnlyList<MarketDepthLevel> Bids, IReadOnlyList<MarketDepthLevel> Asks, bool Discontinuous = false);

public sealed record MarketDepthData(string State, int Gaps, IReadOnlyList<MarketDepthFrame> Frames, int IntervalMilliseconds = 3000);
