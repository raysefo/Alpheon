using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Alpheon.UiPreview;

// Explicit opt-in for service + page E2E; never registered by the production host.
public sealed class FlowSourceFixtureHandler(string evidence) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        if (request.Method != HttpMethod.Get || uri.Host != "fapi.binance.com") throw new HttpRequestException("Unexpected fixture request.");
        string body;
        if (uri.AbsolutePath == "/fapi/v1/exchangeInfo") body = await File.ReadAllTextAsync(Path.Combine(evidence, "fixture-exchange-info.json"), token);
        else if (uri.AbsolutePath == "/fapi/v1/aggTrades")
        {
            var query = QueryHelpers.ParseQuery(uri.Query); var symbol = query["symbol"].ToString();
            var name = symbol switch { "BTCUSDT" => "btc", "ETHUSDT" => "eth", "SOLUSDT" => "sol", _ => throw new HttpRequestException("Unsupported fixture symbol.") };
            body = query.ContainsKey("fromId") ? "[]" : await File.ReadAllTextAsync(Path.Combine(evidence, name + "-source-aggtrades.json"), token);
        }
        else throw new HttpRequestException("Unexpected fixture path.");
        return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
