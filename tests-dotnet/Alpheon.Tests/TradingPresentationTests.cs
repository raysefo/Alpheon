using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class TradingPresentationTests
{
    [Fact]
    public void EveryDeploymentStateHasExplicitCustomerLabel()
    {
        foreach (var state in Enum.GetValues<DeploymentState>())
        {
            var label = TradingPresentation.Deployment(state);
            Assert.NotEqual(state.ToString(), label);
            Assert.NotEqual("Durum doğrulanamadı", label);
        }
        Assert.Equal("Duraklatıldı", TradingPresentation.Deployment(DeploymentState.Paused));
        Assert.Equal("Başlatma engellendi", TradingPresentation.Deployment(DeploymentState.Blocked));
    }

    [Fact]
    public void ConnectionLabelsCoverAllKnownValues()
    {
        foreach (var state in Enum.GetValues<ExchangeHealthState>())
            Assert.DoesNotContain("doğrulanamadı", TradingPresentation.Health(state));
        foreach (var market in Enum.GetValues<MarketType>())
            Assert.DoesNotContain("doğrulanamadı", TradingPresentation.Market(market));
        foreach (var environment in Enum.GetValues<ExchangeEnvironment>())
            Assert.DoesNotContain("doğrulanamadı", TradingPresentation.Environment(environment));
        Assert.Equal("Bağlantı hatası", TradingPresentation.Health(ExchangeHealthState.Error));
        Assert.Equal("Süresiz vadeli", TradingPresentation.Market(MarketType.Perpetual));
        Assert.Equal("Canlı ortam", TradingPresentation.Environment(ExchangeEnvironment.Live));
    }

    [Fact]
    public void UnknownValuesAreNotRenderedAsRawEnumsOrHealthyStates()
    {
        Assert.Equal("Durum doğrulanamadı", TradingPresentation.Deployment((DeploymentState)999));
        Assert.Equal("Piyasa doğrulanamadı", TradingPresentation.Market((MarketType)999));
        Assert.Equal("Ortam doğrulanamadı", TradingPresentation.Environment((ExchangeEnvironment)999));
        Assert.Equal("Bağlantı durumu doğrulanamadı", TradingPresentation.Health((ExchangeHealthState)999));
    }
}
