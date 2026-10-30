using System.Net;
using System.Text.Json;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class InstrumentCatalogParsingTests
{
    [Theory]
    [InlineData(MarketType.Spot, "ETH", "BTC", "NOTIONAL", "minNotional", "0.00010000")]
    [InlineData(MarketType.Spot, "ETH", "USDC", "MIN_NOTIONAL", "minNotional", "5.00000000")]
    [InlineData(MarketType.Spot, "BTC", "TRY", "NOTIONAL", "minNotional", "10.00000000")]
    [InlineData(MarketType.Perpetual, "ETH", "USDC", "MIN_NOTIONAL", "notional", "5.00000000")]
    public async Task Parser_PreservesNonUsdtAssetsAndSpotFuturesNotionalVariants(
        MarketType market, string baseAsset, string quoteAsset, string filterType, string notionalField, string minimum)
    {
        var payload = JsonSerializer.Serialize(new
        {
            symbols = new[] { new
            {
                symbol = baseAsset + quoteAsset, baseAsset, quoteAsset, marginAsset = quoteAsset,
                contractType = "PERPETUAL", status = "TRADING",
                filters = new[]
                {
                    new Dictionary<string, string> { ["filterType"] = "PRICE_FILTER", ["tickSize"] = "0.00001000" },
                    new Dictionary<string, string> { ["filterType"] = "LOT_SIZE", ["stepSize"] = "0.00010000", ["minQty"] = "0.00010000" },
                    new Dictionary<string, string> { ["filterType"] = filterType, [notionalField] = minimum }
                }
            } }
        });
        using var client = new HttpClient(new CatalogHandler(payload));
        var rows = await InstrumentCatalogService.ReadAsync(client, new Uri("https://catalog.invalid/exchangeInfo"), market, CancellationToken.None);
        var item = Assert.Single(rows);
        Assert.Equal(baseAsset + quoteAsset, item.Symbol);
        Assert.Equal(baseAsset, item.BaseAsset);
        Assert.Equal(quoteAsset, item.QuoteAsset);
        Assert.Equal(quoteAsset, item.SettlementAsset);
        Assert.Equal(InstrumentStatus.Active, item.Status);
        Assert.Equal(0.00001m, item.TickSize);
        Assert.Equal(0.0001m, item.StepSize);
        Assert.Equal(decimal.Parse(minimum, System.Globalization.CultureInfo.InvariantCulture), item.MinimumNotional);
    }

    [Fact]
    public async Task CandleParser_KeepsOnlyClosedCandlesAndRequestedTail()
    {
        const string payload = """
            [
              [1600000000000,"10","12","9","11","100",1600000059999],
              [1600000060000,"11","13","10","12","110",1600000119999],
              [1600000120000,"12","14","11","13","120",9999999999999]
            ]
            """;
        using var client = new HttpClient(new CatalogHandler(payload));

        var candles = await InstrumentCatalogService.ReadClosedCandlesAsync(
            client, new Uri("https://catalog.invalid/klines"), "BTCTRY", 1, CancellationToken.None);

        var candle = Assert.Single(candles);
        Assert.Equal(12m, candle.Close);
        Assert.Equal("BTCTRY", candle.Symbol);
    }

    private sealed class CatalogHandler(string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
    }
}
