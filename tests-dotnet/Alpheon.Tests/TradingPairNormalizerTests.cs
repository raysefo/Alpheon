using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class TradingPairNormalizerTests
{
    [Theory]
    [InlineData("btc/try", "BTC/TRY")]
    [InlineData(" eth-usdc ", "ETH/USDC")]
    [InlineData("SOL_FDUSD", "SOL/FDUSD")]
    [InlineData("BTCUSDT", "BTCUSDT")]
    public void Normalize_SupportsDifferentQuoteAssetsAndLegacySymbols(string input, string expected) =>
        Assert.Equal(expected, TradingPairNormalizer.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("BTC/BTC")]
    [InlineData("BTC/TRY/USDT")]
    [InlineData("B/TRY")]
    public void Normalize_RejectsInvalidPairs(string input) =>
        Assert.Throws<ArgumentException>(() => TradingPairNormalizer.Normalize(input));

    [Fact]
    public void TrySplit_ReturnsExplicitBaseAndQuoteAssets()
    {
        Assert.True(TradingPairNormalizer.TrySplit("eth-usdc", out var baseAsset, out var quoteAsset));
        Assert.Equal("ETH", baseAsset);
        Assert.Equal("USDC", quoteAsset);
    }

    [Theory]
    [InlineData("ETHUSDC", "USDC", "ETH/USDC")]
    [InlineData("sol-try", "TRY", "SOL/TRY")]
    [InlineData("ETH/BTC", "BTC", "ETH/BTC")]
    public void ToExplicitPair_MigratesLegacyCompactSymbols(string symbol, string quote, string expected) =>
        Assert.Equal(expected, TradingPairNormalizer.ToExplicitPair(symbol, quote));

    [Fact]
    public void ToExplicitPair_RejectsSymbolThatDoesNotEndWithSelectedQuote() =>
        Assert.Throws<ArgumentException>(() => TradingPairNormalizer.ToExplicitPair("ETHUSDC", "TRY"));
}
