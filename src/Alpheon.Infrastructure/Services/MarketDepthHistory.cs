using System.Globalization;
using System.Text.Json;
using Alpheon.Contracts;

namespace Alpheon.Infrastructure.Services;

// Bounded, validated depth observations. Never derived from executed trades.
internal sealed class MarketDepthHistory
{
    public const string Source = "https://fapi.binance.com/fapi/v1/depth";
    public const int Levels = 50, IntervalMilliseconds = 3000, MaxFrames = 7202;
    private readonly List<MarketDepthFrame> frames = [];
    private MarketDepthFrame[] snapshot = [];
    private bool interrupted;
    public int Count => frames.Count;
    public int Gaps { get; private set; }
    public DateTimeOffset? LastObserved => frames.Count == 0 ? null : frames[^1].ObservedAt;
    public IReadOnlyList<MarketDepthFrame> Frames => snapshot;

    public MarketDepthFrame Parse(JsonElement row, string symbol, decimal tick, DateTimeOffset received)
    {
        if (tick <= 0 || row.TryGetProperty("symbol", out var s) && s.GetString() != symbol)
            throw new InvalidDataException("Defter sembolü doğrulanamadı.");
        var id = row.GetProperty("lastUpdateId").GetInt64();
        var time = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("E").GetInt64());
        var transaction = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("T").GetInt64());
        if (id < 0 || time > received.AddSeconds(5) || time < received.AddSeconds(-30) || transaction > time || transaction.ToUnixTimeMilliseconds() <= 0)
            throw new InvalidDataException("Defter zamanı doğrulanamadı.");
        MarketDepthLevel[] Side(string key, bool bids)
        {
            var values = row.GetProperty(key);
            if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < 1 or > Levels)
                throw new InvalidDataException("Defter kademeleri doğrulanamadı.");
            var result = values.EnumerateArray().Select(value =>
            {
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
                    throw new InvalidDataException("Defter kademesi doğrulanamadı.");
                var price = decimal.Parse(value[0].GetString()!, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                var quantity = decimal.Parse(value[1].GetString()!, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                if (price is <= 0 or > 1_000_000_000 || quantity is <= 0 or > 1_000_000_000 || price % tick != 0)
                    throw new InvalidDataException("Defter fiyatı veya miktarı doğrulanamadı.");
                return new MarketDepthLevel(price, quantity);
            }).ToArray();
            for (var i = 1; i < result.Length; i++)
                if (bids ? result[i].Price >= result[i - 1].Price : result[i].Price <= result[i - 1].Price)
                    throw new InvalidDataException("Defter sırası doğrulanamadı.");
            return result;
        }
        var bid = Side("bids", true); var ask = Side("asks", false);
        if (bid[0].Price >= ask[0].Price) throw new InvalidDataException("Çapraz defter doğrulanamadı.");
        return ValidateFrame(new MarketDepthFrame(id, time, received, bid, ask));
    }

    public MarketDepthFrame ValidateFrame(MarketDepthFrame frame)
    {
        var id=frame.UpdateId; var received=frame.ObservedAt; var time=frame.SourceTime;
        var bid=frame.Bids; var ask=frame.Asks;
        frame=frame with { Discontinuous=interrupted };
        if (frames.Count > 0)
        {
            var last = frames[^1];
            if (id < last.UpdateId || received <= last.ObservedAt || time < last.SourceTime || id == last.UpdateId &&
                (!bid.SequenceEqual(last.Bids) || !ask.SequenceEqual(last.Asks)))
                throw new InvalidDataException("Defter kimliği veya içeriği doğrulanamadı.");
            frame = frame with { Discontinuous = interrupted || received - last.ObservedAt > TimeSpan.FromSeconds(10) };
        }
        if (frames.Count >= MaxFrames) throw new InvalidDataException("Defter kayıt sınırına ulaşıldı.");
        return frame;
    }

    public void Add(MarketDepthFrame frame) { if (frame.Discontinuous && !interrupted) Gaps++; frames.Add(frame); snapshot = frames.ToArray(); interrupted = false; }
    public void Interrupt() { Gaps++; interrupted = true; }
}
