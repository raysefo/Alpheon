using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Alpheon.Infrastructure.Services;

public sealed partial class MarketFlowService
{
    public const string DepthStreamSource = "wss://fstream.binance.com/public/ws";
    public const int DepthStreamInterval = 500;
    private readonly SemaphoreSlim journalWrites = new(1,1);
    private DateTimeOffset quotaUntil;
    private int depthSeeds, depthUpdates, depthInterval = 3000;
    private bool recordLimit;

    private async Task WriteJournalAsync(StreamWriter writer,string line,CancellationToken token,bool flush=true,bool footer=false)
    {
        await journalWrites.WaitAsync(token);
        try
        {
            if(!footer && writer.BaseStream.Length + Encoding.UTF8.GetByteCount(line)+2 > MaxBytes) throw new RecordingLimitException();
            await writer.WriteLineAsync(line.AsMemory(),token);
            if(flush) await writer.FlushAsync(token);
        }
        finally { journalWrites.Release(); }
    }
    private async Task FlushJournalAsync(StreamWriter writer,CancellationToken token)
    {
        await journalWrites.WaitAsync(token);
        try { await writer.FlushAsync(token); } finally { journalWrites.Release(); }
    }
    private async Task WaitForQuotaAsync(CancellationToken token)
    {
        DateTimeOffset until; lock(sync) until=quotaUntil;
        var remaining=until-DateTimeOffset.UtcNow;
        if(remaining>TimeSpan.Zero) await Task.Delay(remaining,token);
    }
    private void SetQuota(HttpResponseMessage response)
    {
        if((int)response.StatusCode is not (429 or 418)) return;
        var delay=response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date-DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(30);
        lock(sync) quotaUntil=DateTimeOffset.UtcNow.Add(delay<TimeSpan.FromSeconds(3)?TimeSpan.FromSeconds(3):delay);
    }
    private void ReachedRecordingLimit()
    {
        lock(sync) { recordLimit=true; message="64 MB kayıt sınırına ulaşıldı."; }
        captureCancellation?.Cancel();
    }

    private async Task CaptureDepthStreamAsync(StreamWriter writer,CancellationToken token)
    {
        var failures=0;
        try
        {
            while(!token.IsCancellationRequested)
            {
                try
                {
                    await WaitForQuotaAsync(token);
                    using var socket=new ClientWebSocket();
                    socket.Options.KeepAliveInterval=TimeSpan.FromSeconds(30);
                    using var connection=CancellationTokenSource.CreateLinkedTokenSource(token);
                    using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
                    { timeout.CancelAfter(TimeSpan.FromSeconds(15)); await socket.ConnectAsync(depthStreamEndpoint ?? new Uri($"{DepthStreamSource}/{accumulator.Symbol.ToLowerInvariant()}@depth@500ms"),timeout.Token); }
                    var channel=Channel.CreateBounded<DepthPacket>(new BoundedChannelOptions(128){SingleReader=true,SingleWriter=true});
                    var receiver=ReceiveDepthAsync(socket,channel.Writer,connection.Token);
                    try
                    {
                        using var response=await client.GetAsync($"{MarketDepthHistory.Source}?symbol={accumulator.Symbol}&limit=1000",HttpCompletionOption.ResponseHeadersRead,token);
                        SetQuota(response); response.EnsureSuccessStatusCode();
                        var raw=await ReadDepthBodyAsync(response,token);
                        var book=new MarketDepthBook(accumulator.Symbol,accumulator.TickSize);
                        var seededAt=DateTimeOffset.UtcNow; book.Seed(raw,seededAt);
                        await WriteJournalAsync(writer,JsonSerializer.Serialize(new {kind="depth_seed",receivedAt=seededAt,data=raw},Json),token);
                        lock(sync) depthSeeds++;
                        await foreach(var packet in channel.Reader.ReadAllAsync(token))
                        {
                            var at=DateTimeOffset.UtcNow;
                            if(!book.Apply(packet.Data,at)) continue;
                            bool publish;
                            lock(sync) publish=depth!.LastObserved is null || at-depth.LastObserved.Value>=TimeSpan.FromMilliseconds(250);
                            var frame=publish?book.Frame():null;
                            if(frame is not null) lock(sync) frame=depth!.ValidateFrame(frame);
                            await WriteJournalAsync(writer,JsonSerializer.Serialize(new {kind="depth_delta",receivedAt=at,networkReceivedAt=packet.ReceivedAt,publish,data=packet.Data},Json),token);
                            lock(sync) { depthUpdates++; if(frame is not null) depth!.Add(frame); depthState="live"; }
                            failures=0;
                        }
                        throw new WebSocketException("Defter akışı kapandı.");
                    }
                    finally
                    {
                        await connection.CancelAsync(); socket.Abort();
                        try { await receiver; } catch(Exception ex) when(ex is OperationCanceledException or WebSocketException or ChannelClosedException or InvalidDataException or JsonException) { }
                    }
                }
                catch(Exception ex) when(!token.IsCancellationRequested && ex is WebSocketException or HttpRequestException or InvalidDataException or JsonException or ChannelClosedException or FormatException or OverflowException or ArgumentException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
                {
                    await WriteJournalAsync(writer,JsonSerializer.Serialize(new {kind="depth_interruption",at=DateTimeOffset.UtcNow,reason=ex.GetType().Name,message=ex.Message},Json),token);
                    lock(sync) { depth!.Interrupt(); depthState=++failures>=5?"error":"reconnecting"; }
                    if(failures>=5) break;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(30,Math.Pow(2,failures-1))),token);
                }
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(RecordingLimitException) { ReachedRecordingLimit(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            lock(sync) { healthy=false; state="error"; depthState="error"; message="Defter kaydı diske yazılamadı."; }
            captureCancellation?.Cancel();
        }
    }
    private static async Task<JsonElement> ReadDepthBodyAsync(HttpResponseMessage response,CancellationToken token)
    {
        if(response.Content.Headers.ContentLength>512000) throw new InvalidDataException("Defter yanıtı çok büyük.");
        await using var stream=await response.Content.ReadAsStreamAsync(token);
        using var memory=new MemoryStream();var bytes=new byte[8192];int n;
        while((n=await stream.ReadAsync(bytes,token))>0) { if(memory.Length+n>512000)throw new InvalidDataException("Defter yanıtı çok büyük.");await memory.WriteAsync(bytes.AsMemory(0,n),token); }
        using var doc=JsonDocument.Parse(memory.ToArray());return doc.RootElement.Clone();
    }
    private static async Task ReceiveDepthAsync(ClientWebSocket socket,ChannelWriter<DepthPacket> writer,CancellationToken token)
    {
        Exception? failure=null;
        try
        {
            var bytes=new byte[8192];
            while(!token.IsCancellationRequested)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var message=new MemoryStream();WebSocketReceiveResult result;
                do
                {
                    result=await socket.ReceiveAsync(new ArraySegment<byte>(bytes),timeout.Token);
                    if(result.MessageType!=WebSocketMessageType.Text)throw new WebSocketException("Defter metin mesajı bekleniyor.");
                    if(message.Length+result.Count>256000)throw new InvalidDataException("Defter değişim mesajı çok büyük.");
                    await message.WriteAsync(bytes.AsMemory(0,result.Count),token);
                }while(!result.EndOfMessage);
                using var doc=JsonDocument.Parse(message.ToArray());
                if(!writer.TryWrite(new DepthPacket(doc.RootElement.Clone(),DateTimeOffset.UtcNow)))throw new InvalidDataException("Defter değişim tamponu doldu.");
            }
        }
        catch(Exception ex) { failure=ex; }
        finally { writer.TryComplete(failure); }
    }
    private sealed record DepthPacket(JsonElement Data,DateTimeOffset ReceivedAt);
    private sealed class RecordingLimitException:Exception;
}

