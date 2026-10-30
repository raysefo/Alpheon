using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class InstrumentSearchGuidancePolicyTests
{
    [Fact]
    public void Create_OffersOnlyActiveExactBaseAlternatives()
    {
        var result = InstrumentSearchGuidancePolicy.Create("eth", "try", null, null,
        [
            Instrument("ETH", "USDC", InstrumentStatus.Active),
            Instrument("ETH", "BTC", InstrumentStatus.Active),
            Instrument("ETH", "FDUSD", InstrumentStatus.Suspended),
            Instrument("BETH", "USDT", InstrumentStatus.Active)
        ]);

        Assert.Equal("ETH için alternatif pariteler", result.Title);
        Assert.Equal(["BTC", "USDC"], result.Alternatives.Select(item => item.Instrument.QuoteAsset));
        Assert.All(result.Alternatives, item => Assert.True(item.CanUseInCurrentStrategy));
    }

    [Fact]
    public void Create_BlocksDifferentSettlementForExistingStrategy()
    {
        var result = InstrumentSearchGuidancePolicy.Create("SOL", "TRY", "TRY", "TRY",
        [
            Instrument("SOL", "USDC", InstrumentStatus.Active),
            Instrument("SOL", "USDT", InstrumentStatus.Active)
        ]);

        Assert.All(result.Alternatives, item => Assert.False(item.CanUseInCurrentStrategy));
        Assert.All(result.Alternatives, item => Assert.Contains("ayrı strateji", item.ActionLabel));
        Assert.Contains("TRY kotasyonu ve TRY settlement varlığı seçildiği", result.Description);
    }

    [Fact]
    public void Create_AllowsAlternativeThatMatchesExistingSettlement()
    {
        var result = InstrumentSearchGuidancePolicy.Create("SOL", "BTC", "USDC", "USDC",
        [
            Instrument("SOL", "USDC", InstrumentStatus.Active),
            Instrument("SOL", "USDT", InstrumentStatus.Active)
        ]);

        Assert.True(Assert.Single(result.Alternatives, item => item.Instrument.QuoteAsset == "USDC").CanUseInCurrentStrategy);
        Assert.False(Assert.Single(result.Alternatives, item => item.Instrument.QuoteAsset == "USDT").CanUseInCurrentStrategy);
    }

    [Fact]
    public void Create_BlocksSameQuoteWhenSettlementDiffers()
    {
        var result = InstrumentSearchGuidancePolicy.Create("ETH", "BTC", "USD", "BTC",
        [
            Instrument("ETH", "USD", InstrumentStatus.Active, settlementAsset: "ETH")
        ]);

        var suggestion = Assert.Single(result.Alternatives);
        Assert.False(suggestion.CanUseInCurrentStrategy);
        Assert.Contains("ayrı strateji", suggestion.ActionLabel);
    }

    [Fact]
    public void Create_UsesLatestObservationOncePerQuote()
    {
        var older = Instrument("ETH", "USDC", InstrumentStatus.Active, DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var latest = Instrument("ETH", "USDC", InstrumentStatus.Active, DateTimeOffset.Parse("2026-01-02T00:00:00Z"));

        var result = InstrumentSearchGuidancePolicy.Create("ETH", "TRY", null, null, [older, latest]);

        Assert.Equal(latest.Id, Assert.Single(result.Alternatives).Instrument.Id);
    }

    [Fact]
    public void Create_ReturnsUsefulEmptyStateWhenNoActiveAlternativeExists()
    {
        var result = InstrumentSearchGuidancePolicy.Create("ADA", "TRY", null, null,
        [
            Instrument("ADA", "USDT", InstrumentStatus.Delisted),
            Instrument("XRP", "USDC", InstrumentStatus.Active)
        ]);

        Assert.Empty(result.Alternatives);
        Assert.Equal("ADA/TRY bulunamadı", result.Title);
        Assert.Contains("başka aktif Binance paritesi de bulunamadı", result.Description);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public void Create_RejectsUnsafeAlternativeLimit(int limit) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            InstrumentSearchGuidancePolicy.Create("ETH", "TRY", null, null, [], limit));

    private static InstrumentCatalogItem Instrument(
        string baseAsset,
        string quoteAsset,
        InstrumentStatus status,
        DateTimeOffset? observedAt = null,
        string? settlementAsset = null) =>
        new(
            Guid.NewGuid(),
            "BINANCE",
            ExchangeEnvironment.Live,
            MarketType.Spot,
            baseAsset + quoteAsset,
            baseAsset,
            settlementAsset ?? quoteAsset,
            quoteAsset,
            status,
            0.01m,
            0.001m,
            0.001m,
            10m,
            observedAt ?? DateTimeOffset.UtcNow);
}
