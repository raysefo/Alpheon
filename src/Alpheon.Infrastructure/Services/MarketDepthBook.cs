using System.Globalization;
using System.Text.Json;
using Alpheon.Contracts;

namespace Alpheon.Infrastructure.Services;

// A bounded local USD-M book. Only sequenced provider changes may alter quantities.
internal sealed class MarketDepthBook(string symbol, decimal tick)
{
    private readonly SortedDictionary<decimal, decimal> bids = new(), asks = new();
    private long id;
    private DateTimeOffset sourceTime, observed;
    private decimal bidBoundary, askBoundary;
    private bool seeded, bridged;
    private string? lastPayload;

    public void Seed(JsonElement row, DateTimeOffset at)
    {
        var nextId = row.GetProperty("lastUpdateId").GetInt64();
        var time = Time(row, at);
        var bid = Side(row.GetProperty("bids"), false, 1000);
        var ask = Side(row.GetProperty("asks"), false, 1000);
        if (nextId < 0 || bid.Count < 50 || ask.Count < 50) throw new InvalidDataException("Defter başlangıcı yetersiz.");
        if (!bid.Select(p=>p.Price).SequenceEqual(bid.Select(p=>p.Price).OrderDescending()) ||
            !ask.Select(p=>p.Price).SequenceEqual(ask.Select(p=>p.Price).Order())) throw new InvalidDataException("Defter başlangıç sırası geçersiz.");
        bids.Clear(); asks.Clear();
        foreach(var p in bid) bids.Add(p.Price,p.Quantity);
        foreach(var p in ask) asks.Add(p.Price,p.Quantity);
        bidBoundary=bids.First().Key; askBoundary=asks.Last().Key;
        id=nextId; sourceTime=time; observed=at; seeded=true; bridged=false; lastPayload=null;
        ValidateBook();
    }

    public bool Apply(JsonElement row, DateTimeOffset at)
    {
        if (!seeded || row.GetProperty("e").GetString()!="depthUpdate" || row.GetProperty("s").GetString()!=symbol ||
            row.TryGetProperty("st", out var st) && st.GetInt32()!=1 ||
            row.TryGetProperty("ps", out var ps) && ps.GetString()!=symbol)
            throw new InvalidDataException("Defter değişim kaynağı doğrulanamadı.");
        var end=row.GetProperty("u").GetInt64(); var start=row.GetProperty("U").GetInt64(); var prior=row.GetProperty("pu").GetInt64();
        var time=Time(row,at);
        var bid=Side(row.GetProperty("b"),true,5000); var ask=Side(row.GetProperty("a"),true,5000);
        if(start<0 || end<start || prior<0) throw new InvalidDataException("Defter değişim kimliği geçersiz.");
        if(end<id) return false;
        if(bridged && end==id)
        {
            if(lastPayload!=row.GetRawText()) throw new InvalidDataException("Aynı defter kimliğinde farklı değişim.");
            return false;
        }
        if(!bridged ? start>id || end<id : prior!=id)
            throw new InvalidDataException("Defter değişim sırası kesildi.");
        if(bridged && (time<sourceTime || at<=observed)) throw new InvalidDataException("Defter değişim zamanı geriledi.");
        foreach(var p in bid) { if(p.Quantity==0) bids.Remove(p.Price); else bids[p.Price]=p.Quantity; }
        foreach(var p in ask) { if(p.Quantity==0) asks.Remove(p.Price); else asks[p.Price]=p.Quantity; }
        ValidateBook();
        id=end; sourceTime=time; observed=at; bridged=true; lastPayload=row.GetRawText();
        return true;
    }

    public MarketDepthFrame Frame() => new(id,sourceTime,observed,bids.Reverse().Take(50).Select(p=>new MarketDepthLevel(p.Key,p.Value)).ToArray(),asks.Take(50).Select(p=>new MarketDepthLevel(p.Key,p.Value)).ToArray());

    private void ValidateBook()
    {
        if(bids.Count<50 || asks.Count<50 || bids.Count>10000 || asks.Count>10000 ||
            bids.Last().Key>=asks.First().Key || bids.Reverse().Skip(49).First().Key<bidBoundary || asks.Skip(49).First().Key>askBoundary)
            throw new InvalidDataException("İlk 50 kademe yeniden senkronizasyon gerektiriyor.");
        // Preserve exact provider tail prices while validating the visible 50 against the current tick.
        if(bids.Reverse().Take(50).Any(p=>p.Key%tick!=0) || asks.Take(50).Any(p=>p.Key%tick!=0))
            throw new InvalidDataException("Görünen defter fiyat adımı doğrulanamadı.");
    }
    private static DateTimeOffset Time(JsonElement row, DateTimeOffset at)
    {
        var time=DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("E").GetInt64());
        var transaction=row.GetProperty("T").GetInt64();
        if(time>at.AddSeconds(5) || time<at.AddSeconds(-30) || transaction<=0 || transaction>time.ToUnixTimeMilliseconds())
            throw new InvalidDataException("Defter kaynak zamanı doğrulanamadı.");
        return time;
    }
    private List<MarketDepthLevel> Side(JsonElement rows,bool zero,int maximum)
    {
        if(rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()>maximum) throw new InvalidDataException("Defter değişimi çok büyük.");
        var result=new List<MarketDepthLevel>(); var prices=new HashSet<decimal>();
        foreach(var row in rows.EnumerateArray())
        {
            if(row.ValueKind!=JsonValueKind.Array || row.GetArrayLength()!=2) throw new InvalidDataException("Defter kademesi geçersiz.");
            var p=decimal.Parse(row[0].GetString()!,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
            var q=decimal.Parse(row[1].GetString()!,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
            if(p<=0 || p>1_000_000_000 || p!=decimal.Round(p,8) || q<0 || q>1_000_000_000 || !zero && q==0 || !prices.Add(p))
                throw new InvalidDataException("Defter fiyatı veya miktarı geçersiz.");
            result.Add(new(p,q));
        }
        return result;
    }
}

