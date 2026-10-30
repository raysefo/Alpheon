using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;
using Alpheon.UiPreview;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

internal static class StreamRunner
{
    public static async Task Main(string[] args)
    {
        var root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);
        var checks=new List<object>();string? failure=null;
        void Check(string name,bool passed,object? detail=null){checks.Add(new{name,passed,detail});if(!passed)throw new InvalidOperationException(name);}
        async Task Until(Func<bool> predicate,int seconds=20){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));while(!predicate())await Task.Delay(30,timeout.Token);}
        var context=new StreamContext();
        if(args.Contains("--public"))
        {
            try
            {
                foreach(var symbol in MarketFlowSymbols.Supported.Where(s=>!args.Contains("--sol")||s=="SOLUSDT"))
                {
                    await using var service=new MarketFlowService(new HttpClient(new PublicCaptureHandler(root)){Timeout=TimeSpan.FromSeconds(15)},context,Path.Combine(root,symbol),true,true);
                    for(var attempt=0;;attempt++)
                    { try { await service.StartAsync(symbol);break; } catch(HttpRequestException) when(attempt<2) { await Task.Delay(1500); } }
                    await Until(()=>service.Snapshot.Depth?.Frames.Count>=12,45);
                    var snapshot=service.Snapshot;var frames=snapshot.Depth!.Frames;var intervals=frames.Zip(frames.Skip(1),(a,b)=>(b.ObservedAt-a.ObservedAt).TotalMilliseconds).ToArray();
                    Check(symbol+"-actual-public-WebSocket-fifty-level-book",snapshot.Depth.State=="live"&&frames.All(f=>f.Bids.Count==50&&f.Asks.Count==50));
                    Check(symbol+"-updates-more-frequent-than-REST",intervals.Average()<1500,new{intervals,frames=frames.Count});
                    await service.StopAsync();var before=JsonSerializer.Serialize(service.Snapshot.Depth!.Frames);var id=service.Snapshot.RecordingId!;
                    await service.LoadAsync(id);Check(symbol+"-real-v4-journal-roundtrip",before==JsonSerializer.Serialize(service.Snapshot.Depth!.Frames)&&service.Snapshot.Depth.IntervalMilliseconds==500);
                }
            }
            catch(Exception ex){failure=ex.ToString();}
            await File.WriteAllTextAsync(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{passed=failure is null,checks,failure,boundary="Real public HTTP metadata/trades/snapshot and native WSS diff depth; no exchange account/orders."},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine(JsonSerializer.Serialize(new{passed=failure is null,checks=checks.Count,failure}));
            Environment.ExitCode=failure is null?0:1;
            return;
        }
        var source=new StreamSource();
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:5222");
        await using var app=builder.Build();app.UseWebSockets();
        app.Use(async(c,next)=>{source.Requests.Enqueue(new StreamRequest(DateTimeOffset.UtcNow,c.Request.Path));await next(c);});
        app.MapGet("/ws",source.Serve);
        app.MapGet("/fapi/v1/depth",source.Seed);
        using var fixture=new HttpClient(new DepthSourceFixtureHandler());
        app.MapGet("/fapi/v1/aggTrades",async(HttpContext c)=>{using var r=await fixture.GetAsync("https://fapi.binance.com"+c.Request.Path+c.Request.QueryString);return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
        app.MapGet("/fapi/v1/exchangeInfo",async()=>{using var r=await fixture.GetAsync(MarketFlowService.MetadataSource);return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
        await app.StartAsync();
        try
        {
            var http=new HttpClient(new LocalHandler()){Timeout=TimeSpan.FromSeconds(3)};
            await using var service=new MarketFlowService(http,context,Path.Combine(root,"recordings"),true,true,new Uri("ws://127.0.0.1:5222/ws"));
            await service.StartAsync("SOLUSDT");await Until(()=>service.Snapshot.Depth?.Frames.Count>=3);
            Check("actual-HTTP-and-native-WebSocket-build-fifty-levels",service.Snapshot.Depth!.Frames.All(f=>f.Bids.Count==50&&f.Asks.Count==50));
            Check("v4-target-cadence-and-trade-separation",service.Snapshot.Depth.IntervalMilliseconds==500&&service.Snapshot.Events>=1000&&service.Snapshot.Gaps==0);
            Check("finer-provider-tail-price-preserved-with-visible-tick-validation",service.Snapshot.Depth.Frames.All(f=>f.Bids.Concat(f.Asks).All(p=>p.Price%.01m==0)));
            source.Mode="fragmented";var count=service.Snapshot.Depth.Frames.Count;await Until(()=>service.Snapshot.Depth.Frames.Count>count);
            Check("fragmented-text-message-assembled-once",service.Snapshot.Depth.State=="live");
            source.Mode="unknown-zero";count=service.Snapshot.Depth.Frames.Count;await Until(()=>service.Snapshot.Depth.Frames.Count>count);
            Check("zero-unknown-price-removal-is-valid",service.Snapshot.Depth.State=="live");
            source.Mode="zero";count=service.Snapshot.Depth.Frames.Count;await Until(()=>service.Snapshot.Depth.Frames.Count>count);
            Check("zero-best-level-removes-price",service.Snapshot.Depth.Frames[^1].Bids[0].Price<100m);
            foreach(var mode in new[]{"gap","wrong-symbol","negative","offtick","crossed","duplicate-price","future","regression","malformed","binary","oversize","close","stall"})
            {
                source.Mode=mode;var before=service.Snapshot;await Until(()=>service.Snapshot.Depth!.Gaps>before.Depth!.Gaps,25);
                Check(mode+"-invalid-stream-interrupted",service.Snapshot.Depth!.State=="reconnecting"||service.Snapshot.Depth.State=="error");
                Check(mode+"-trade-ledger-remains-healthy",service.Snapshot.RecordingHealthy&&service.Snapshot.Gaps==0&&service.Snapshot.Events>=before.Events);
                source.Mode="normal";await Until(()=>service.Snapshot.Depth!.Frames.Count>before.Depth.Frames.Count&&service.Snapshot.Depth.State=="live");
                Check(mode+"-resync-uses-new-seed-and-discontinuous-frame",service.Snapshot.Depth!.Frames.Skip(before.Depth.Frames.Count).First().Discontinuous);
            }
            var rateBefore=service.Snapshot.Depth!.Frames.Count; source.Mode="rate"; await Until(()=>source.RateAt is not null);
            var rateAt=source.RateAt!.Value;source.Mode="normal";await Until(()=>service.Snapshot.Depth!.Frames.Count>rateBefore&&service.Snapshot.Depth.State=="live");
            Check("stream-snapshot-Retry-After-pauses-later-HTTP-and-WebSocket-connects",!source.Requests.Any(r=>r.At>rateAt.AddMilliseconds(100)&&r.At<rateAt.AddSeconds(3.8)),new{rateAt,next=source.Requests.First(r=>r.At>rateAt.AddMilliseconds(100))});
            Check("stream-rate-limit-preserves-trade-ledger",service.Snapshot.RecordingHealthy&&service.Snapshot.Gaps==0);
            await service.StopAsync();var saved=JsonSerializer.Serialize(service.Snapshot.Depth!.Frames);var recordingId=service.Snapshot.RecordingId!;var snap=service.Snapshot;
            await service.LoadAsync(recordingId);
            Check("full-v4-seed-delta-journal-reconstructs-identical-frames",saved==JsonSerializer.Serialize(service.Snapshot.Depth!.Frames));
            var path=Directory.GetFiles(Path.Combine(root,"recordings"),"*.jsonl",SearchOption.AllDirectories).Single();var lines=await File.ReadAllLinesAsync(path);
            var start=JsonNode.Parse(lines[0])!;var end=JsonNode.Parse(lines[^1])!;
            Check("v4-provenance-and-raw-delta-counters",(int)start["version"]! == 4 && (int)end["depthSeeds"]!>1 && (int)end["depthUpdates"]!>=(int)end["depthFrames"]!);
            Check("single-writer-keeps-every-line-valid-JSON",lines.All(l=>JsonNode.Parse(l) is not null));
            foreach(var mode in new[]{"footer","sequence","source","unfinished"})
            {
                var copy=lines.ToArray();
                if(mode=="footer"){var n=JsonNode.Parse(copy[^1])!;n["depthUpdates"]=999999;copy[^1]=n.ToJsonString();}
                if(mode=="sequence"){var i=Array.FindIndex(copy,l=>l.Contains("\"kind\":\"depth_delta\""));var n=JsonNode.Parse(copy[i])!;n["data"]!["U"]=9999999999L;copy[i]=n.ToJsonString();}
                if(mode=="source"){var n=JsonNode.Parse(copy[0])!;n["depthSource"]="ws://wrong-source";copy[0]=n.ToJsonString();}
                if(mode=="unfinished")copy=copy[..^1];
                var invalid=Guid.NewGuid().ToString("N");await File.WriteAllLinesAsync(Path.Combine(Path.GetDirectoryName(path)!,invalid+".jsonl"),copy);
                var rejected=false;try{await service.LoadAsync(invalid);}catch(InvalidDataException){rejected=true;}
                Check(mode+"-tampered-recording-rejected",rejected);
            }
            await Until(()=>source.Active==0,5);Check("stop-closes-native-WebSocket",source.Active==0);
        }
        catch(Exception ex){failure=ex.ToString();}
        finally{await app.StopAsync();}
        await File.WriteAllTextAsync(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{passed=failure is null,checks,failure,connections=source.Connections,sourceErrors=source.Errors.ToArray(),boundary="Production capture/replay service, real loopback HTTP and native WebSocket server, real filesystem. Only provider data is controlled; no unit tests."},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(new{passed=failure is null,checks=checks.Count,failure}));
        Environment.ExitCode=failure is null?0:1;
    }
}
internal sealed class LocalHandler:DelegatingHandler
{
    public LocalHandler():base(new HttpClientHandler()){}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){request.RequestUri=new Uri("http://127.0.0.1:5222"+request.RequestUri!.PathAndQuery);return base.SendAsync(request,token);}
}
internal sealed class PublicCaptureHandler(string root):DelegatingHandler(new HttpClientHandler{AllowAutoRedirect=false})
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var response=await base.SendAsync(request,token);
        if(response.IsSuccessStatusCode && request.RequestUri!.AbsolutePath=="/fapi/v1/depth")
        {
            var bytes=await response.Content.ReadAsByteArrayAsync(token);
            if(bytes.Length>512000)throw new InvalidDataException("Public diagnostic size exceeded.");
            await File.WriteAllBytesAsync(Path.Combine(root,"source-depth-"+Guid.NewGuid().ToString("N")+".json"),bytes,token);
        }
        return response;
    }
}
internal sealed class StreamContext:IWorkspaceExecutionContextAccessor
{
    public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken=default)=>Task.FromResult(new WorkspaceExecutionContext(Guid.Parse("33333333-3333-3333-3333-333333333333"),"Stream acceptance","stream-owner",WorkspaceRole.Owner));
}
internal sealed class StreamSource
{
    public volatile string Mode="normal";
    public int Connections,Active;
    public System.Collections.Concurrent.ConcurrentQueue<string> Errors=new();
    public System.Collections.Concurrent.ConcurrentQueue<StreamRequest> Requests=new();
    public DateTimeOffset? RateAt;
    private long id=1000;
    public IResult Seed(HttpContext context)
    {
        if(Mode=="rate"){RateAt=DateTimeOffset.UtcNow;context.Response.Headers.RetryAfter="4";return Results.StatusCode(429);}
        var at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string[][] Side(bool bid)
        {
            var levels=Enumerable.Range(0,1000).Select(i=>new[]{(bid?100m-i*.01m:100.01m+i*.01m).ToString(System.Globalization.CultureInfo.InvariantCulture),"10.0"}).ToList();
            if(!bid){levels.Add(["105.0020","1.00"]);levels=levels.OrderBy(p=>decimal.Parse(p[0],System.Globalization.CultureInfo.InvariantCulture)).Take(1000).ToList();}
            return levels.ToArray();
        }
        return Results.Json(new{lastUpdateId=Interlocked.Read(ref id),E=at,T=at,bids=Side(true),asks=Side(false)},new JsonSerializerOptions());
    }
    public async Task Serve(HttpContext context)
    {
        using var socket=await context.WebSockets.AcceptWebSocketAsync();Interlocked.Increment(ref Connections);Interlocked.Increment(ref Active);
        try
        {
            while(!context.RequestAborted.IsCancellationRequested&&socket.State==WebSocketState.Open)
            {
                var mode=Mode;
                if(mode=="stall"){await Task.Delay(12000,context.RequestAborted);continue;}
                if(mode is "close" or "rate"){await socket.CloseAsync(WebSocketCloseStatus.NormalClosure,"fixture",context.RequestAborted);break;}
                var previous=Interlocked.Read(ref id);var current=Interlocked.Increment(ref id);var at=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var bid=new[]{new[]{"100.00", mode=="zero"?"0":mode=="negative"?"-1":"12.5"}};
                var ask=new[]{new[]{mode=="crossed"?"99.00":"100.01","20.0"}};
                if(mode=="unknown-zero")bid=[["80.00","0"]];
                if(mode=="offtick")bid=[["100.001","3"]];
                if(mode=="duplicate-price")bid=[["100.00","3"],["100.00","4"]];
                var body=JsonSerializer.Serialize(new Dictionary<string,object>{{"e","depthUpdate"},{"s",mode=="wrong-symbol"?"ETHUSDT":"SOLUSDT"},{"E",mode=="future"?at+60000:at},{"T",at},{"U",mode=="regression"?current+2:current},{"u",current},{"pu",mode=="gap"?previous-5:previous},{"b",bid},{"a",ask}});
                if(mode=="malformed")body="{";
                if(mode=="oversize")body=new string('x',260000);
                var bytes=Encoding.UTF8.GetBytes(body);var type=mode=="binary"?WebSocketMessageType.Binary:WebSocketMessageType.Text;
                if(mode=="fragmented")
                {await socket.SendAsync(bytes.AsMemory(0,bytes.Length/2),type,false,context.RequestAborted);await socket.SendAsync(bytes.AsMemory(bytes.Length/2),type,true,context.RequestAborted);}
                else await socket.SendAsync(bytes,type,true,context.RequestAborted);
                await Task.Delay(500,context.RequestAborted);
            }
        }
        catch(Exception ex)when(ex is OperationCanceledException or WebSocketException){}
        catch(Exception ex){Errors.Enqueue(ex.ToString());}
        finally{Interlocked.Decrement(ref Active);}
    }
}
internal sealed record StreamRequest(DateTimeOffset At,string Path);

