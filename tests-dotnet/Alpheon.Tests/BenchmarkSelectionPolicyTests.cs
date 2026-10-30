using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class BenchmarkSelectionPolicyTests
{
    [Fact]
    public void Resolve_PrefersActiveBtcPairWithSameQuote()
    {
        var selected = new[] { Instrument("ETHTRY", "ETH", "TRY") };
        var result = BenchmarkSelectionPolicy.Resolve(
            MarketType.Spot, "try", selected, [Instrument("BTCTRY", "BTC", "TRY")]);

        Assert.Equal("BTCTRY", result.Symbol);
    }

    [Fact]
    public void Resolve_UsesSelectedPairWhenQuoteIsBtcInsteadOfInventingBtcBtc()
    {
        var selected = new[] { Instrument("ETHBTC", "ETH", "BTC") };
        var result = BenchmarkSelectionPolicy.Resolve(MarketType.Spot, "BTC", selected, []);

        Assert.Equal("ETHBTC", result.Symbol);
        Assert.NotEqual("BTCBTC", result.Symbol);
    }

    [Fact]
    public void Resolve_IgnoresWrongMarketAndWrongQuoteCandidates()
    {
        var selected = new[] { Instrument("SOLUSDC", "SOL", "USDC") };
        var result = BenchmarkSelectionPolicy.Resolve(MarketType.Spot, "USDC", selected,
        [
            Instrument("BTCUSDT", "BTC", "USDT"),
            Instrument("BTCUSDC", "BTC", "USDC", MarketType.Perpetual)
        ]);

        Assert.Equal("SOLUSDC", result.Symbol);
    }

    private static InstrumentCatalogItem Instrument(
        string symbol,
        string baseAsset,
        string quoteAsset,
        MarketType marketType = MarketType.Spot) => new(
            Guid.NewGuid(), "BINANCE", ExchangeEnvironment.Live, marketType, symbol, baseAsset, quoteAsset,
            quoteAsset, InstrumentStatus.Active, 0.01m, 0.001m, 0.001m, 10m, DateTimeOffset.UtcNow);
}
