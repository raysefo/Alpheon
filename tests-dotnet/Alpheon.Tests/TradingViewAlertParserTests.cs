using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class TradingViewAlertParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ParsesSupportedNonUsdtSignalWithoutCreatingAnOrderContract()
    {
        var alert = TradingViewAlertParser.Parse(
            """{"event_id":"BTCTRY|60|2026-09-08T11:59:00Z|buy","symbol":"BINANCE:BTCTRY","action":"BUY","price":"1842500.50","time":"2026-09-08T11:59:00Z","timeframe":"60","note":"Trend kırılımı"}""", Now);

        Assert.Equal("BINANCE:BTCTRY", alert.Symbol);
        Assert.Equal(ExternalSignalAction.Buy, alert.Action);
        Assert.Equal(1_842_500.50m, alert.Price);
        Assert.True(TradingViewAlertParser.MatchesInstrument(alert.Symbol, ["BTC/TRY", "ETH/TRY"]));
        Assert.False(TradingViewAlertParser.MatchesInstrument(alert.Symbol, ["BTC/USDT"]));
        Assert.Equal(64, TradingViewAlertParser.EventKeyHash(alert.EventId).Length);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not-json")]
    [InlineData("{\"event_id\":\"x\",\"event_id\":\"y\",\"symbol\":\"BTCTRY\",\"action\":\"BUY\",\"price\":1,\"time\":\"2026-09-08T12:00:00Z\",\"timeframe\":\"60\"}")]
    [InlineData("{\"event_id\":\"x\",\"symbol\":\"BTC/TRY\",\"action\":\"BUY\",\"price\":1,\"time\":\"2026-09-08T12:00:00Z\",\"timeframe\":\"60\"}")]
    [InlineData("{\"event_id\":\"x\",\"symbol\":\"BTCTRY\",\"action\":\"HOLD\",\"price\":1,\"time\":\"2026-09-08T12:00:00Z\",\"timeframe\":\"60\"}")]
    [InlineData("{\"event_id\":\"x\",\"symbol\":\"BTCTRY\",\"action\":\"BUY\",\"price\":0,\"time\":\"2026-09-08T12:00:00Z\",\"timeframe\":\"60\"}")]
    [InlineData("{\"event_id\":\"x\",\"symbol\":\"BTCTRY\",\"action\":\"BUY\",\"price\":1,\"time\":\"2026-09-08T12:00:00Z\",\"timeframe\":\"2H\"}")]
    public void RejectsMalformedUnknownOrUnsafeFields(string payload) =>
        Assert.Throws<InvalidDataException>(() => TradingViewAlertParser.Parse(payload, Now));

    [Theory]
    [InlineData("2026-09-08T12:05:01Z")]
    [InlineData("2026-09-01T11:59:59Z")]
    public void RejectsFutureOrStaleReplayWindow(string timestamp)
    {
        var payload = $$"""{"event_id":"x","symbol":"ETHBTC","action":"SELL","price":0.04,"time":"{{timestamp}}","timeframe":"1D"}""";
        Assert.Throws<InvalidDataException>(() => TradingViewAlertParser.Parse(payload, Now));
    }

    [Fact]
    public void InstrumentMatchFailsClosedWhenCompactSymbolsAreAmbiguous() =>
        Assert.False(TradingViewAlertParser.MatchesInstrument("ABCDEF", ["AB/CD/EF", "ABC/DEF"]));

    [Fact]
    public void PriceTextUsesStrictInvariantDecimalFormat()
    {
        const string payload = """{"event_id":"x","symbol":"BTCTRY","action":"BUY","price":"1,5","time":"2026-09-08T12:00:00Z","timeframe":"60"}""";
        Assert.Throws<InvalidDataException>(() => TradingViewAlertParser.Parse(payload, Now));
    }

    [Fact]
    public void ReadyTemplateContainsNoCustomerSecretAndSupportsTradingViewPlaceholders()
    {
        Assert.Contains("{{ticker}}", TradingViewAlertTemplate.Json);
        Assert.Contains("{{close}}", TradingViewAlertTemplate.Json);
        Assert.DoesNotContain("token", TradingViewAlertTemplate.Json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", TradingViewAlertTemplate.Json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, "C=US, O=TradingView, Inc., CN=webhook-server@tradingview.com", "webhook-server@tradingview.com", true)]
    [InlineData(true, "CN=webhook-server@tradingview.com, O=\"TradingView, Inc.\", C=US", "webhook-server@tradingview.com", true)]
    [InlineData(false, "C=US, O=TradingView, Inc., CN=webhook-server@tradingview.com", "webhook-server@tradingview.com", false)]
    [InlineData(true, "O=Impostor, CN=webhook-server@tradingview.com", "webhook-server@tradingview.com", false)]
    [InlineData(true, "C=US, O=TradingView, Inc., CN=webhook-server@tradingview.com", "other@example.com", false)]
    public void CertificatePolicyRequiresTrustedTradingViewIdentity(bool chain, string subject, string email, bool expected) =>
        Assert.Equal(expected, TradingViewCertificateIdentityPolicy.IsAccepted(chain, subject, email));
}
