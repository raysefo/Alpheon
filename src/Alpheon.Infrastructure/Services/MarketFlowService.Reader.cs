using System.Text;
using System.Text.Json;
namespace Alpheon.Infrastructure.Services;
public sealed partial class MarketFlowService
{
    private sealed record ParsedRecording(FlowAccumulator Accumulator, MarketDepthHistory? Depth, int Version, int Seeds, int Updates, DateTimeOffset? LastReceived, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt);
    private static async Task<ParsedRecording> ReadRecordingAsync(Stream input, CancellationToken cancellationToken)
    {
            var loaded = new FlowAccumulator(); MarketDepthHistory? loadedDepth = null; MarketDepthBook? loadedBook=null; int version=0, seeds=0, updates=0; bool started = false, ended = false; DateTimeOffset? lastReceived = null;
            using var reader = new StreamReader(input, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            DateTimeOffset? startedAt = null, endedAt = null;
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (line.Length > 520000 || ended) throw new InvalidDataException("Kayıt bütünlüğü doğrulanamadı.");
                using var doc = JsonDocument.Parse(line); var row = doc.RootElement;
                var kind=row.GetProperty("kind").GetString();
                if (kind == "depth" ? line.Length>70000 : kind is "depth_seed" or "depth_delta" ? version!=4 : line.Length>8192) throw new InvalidDataException("Kayıt satırı çok büyük.");
                switch (row.GetProperty("kind").GetString())
                {
                    case "start":
                        if (started) throw new InvalidDataException("Kayıt kaynağı doğrulanamadı.");
                        var header = Header(row); loaded = new(header.Symbol, header.TickSize);
                        version=row.GetProperty("version").GetInt32(); loadedDepth = version>=3 ? new() : null;
                        if (row.TryGetProperty("at", out var startTime)) startedAt = startTime.GetDateTimeOffset();
                        started = true; break;
                    case "trade" when started: loaded.Add(FlowTrade.Parse(row.GetProperty("data"), loaded.Symbol)); lastReceived = row.GetProperty("receivedAt").GetDateTimeOffset(); break;
                    case "interruption" when started: loaded.MarkInterruption(); break;
                    case "depth" when started && loadedDepth is not null && version==3:
                        loadedDepth.Add(loadedDepth.Parse(row.GetProperty("data"), loaded.Symbol, loaded.TickSize, row.GetProperty("receivedAt").GetDateTimeOffset())); break;
                    case "depth_seed" when started && version==4 && loadedBook is null:
                        loadedBook=new(loaded.Symbol,loaded.TickSize); loadedBook.Seed(row.GetProperty("data"),row.GetProperty("receivedAt").GetDateTimeOffset()); seeds++; break;
                    case "depth_delta" when started && version==4 && loadedBook is not null:
                        var observedAt=row.GetProperty("receivedAt").GetDateTimeOffset();
                        var networkAt=row.GetProperty("networkReceivedAt").GetDateTimeOffset();
                        if(networkAt>observedAt || observedAt-networkAt>TimeSpan.FromSeconds(30) || !loadedBook.Apply(row.GetProperty("data"),observedAt)) throw new InvalidDataException("Defter değişim kaydı doğrulanamadı.");
                        if(row.GetProperty("publish").GetBoolean()) loadedDepth!.Add(loadedDepth.ValidateFrame(loadedBook.Frame())); updates++; break;
                    case "depth_interruption" when started && loadedDepth is not null: loadedDepth.Interrupt(); loadedBook=null; break;
                    case "end" when started:
                        if (!row.GetProperty("healthy").GetBoolean() || row.GetProperty("events").GetInt32() != loaded.Count || row.GetProperty("gaps").GetInt32() != loaded.Gaps) throw new InvalidDataException("Kayıt özeti doğrulanamadı.");
                        if (loadedDepth is not null && (row.GetProperty("depthFrames").GetInt32() != loadedDepth.Count || row.GetProperty("depthGaps").GetInt32() != loadedDepth.Gaps)) throw new InvalidDataException("Defter özeti doğrulanamadı.");
                        if(version==4 && (row.GetProperty("depthSeeds").GetInt32()!=seeds || row.GetProperty("depthUpdates").GetInt32()!=updates)) throw new InvalidDataException("Defter akış özeti doğrulanamadı.");
                        if (row.TryGetProperty("at", out var endTime)) endedAt = endTime.GetDateTimeOffset();
                        ended = true; break;
                    default: throw new InvalidDataException("Kayıt sırası doğrulanamadı.");
                }
            }
            if (!started || !ended) throw new InvalidDataException("Kayıt tamamlanmamış; güvenilir tekrar açma yapılamadı.");
            if (startedAt is not null && endedAt < startedAt) throw new InvalidDataException("Kayıt zamanı doğrulanamadı.");
            return new(loaded, loadedDepth, version, seeds, updates, lastReceived, startedAt, endedAt);
    }
}
