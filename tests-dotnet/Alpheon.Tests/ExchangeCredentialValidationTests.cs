using System.Net;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class ExchangeCredentialValidationTests
{
    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("invalid")]
    [InlineData("[1]")]
    [InlineData("[null]")]
    [InlineData("[\"ACCOUNT_READ\"]")]
    [InlineData("[\"SPOT\",\"PERPETUAL\"]")]
    [InlineData("[\"SPOT\",\"SPOT\"]")]
    [InlineData("[\"PERPETUAL\",\"PERPETUAL\"]")]
    [InlineData("[\"spot\"]")]
    public void InvalidMarketMetadataNeverDefaultsToPerpetual(string json) =>
        Assert.Null(ExchangeConnectionService.MarketFromCapabilities(json));

    [Theory]
    [InlineData("[\"SPOT\",\"ACCOUNT_READ\"]", MarketType.Spot)]
    [InlineData("[\"PERPETUAL\",\"ONE_WAY_MODE\"]", MarketType.Perpetual)]
    public void ExplicitSingleMarketIsPreserved(string json, MarketType market) =>
        Assert.Equal(market, ExchangeConnectionService.MarketFromCapabilities(json));

    [Theory]
    [InlineData("[]", MarketType.Spot)]
    [InlineData("invalid", MarketType.Perpetual)]
    [InlineData("[\"SPOT\",\"PERPETUAL\",\"TESTNET_TRADE\"]", MarketType.Spot)]
    [InlineData("[\"SPOT\",\"PERPETUAL\",\"TESTNET_TRADE\"]", MarketType.Perpetual)]
    [InlineData("[\"SPOT\",\"TESTNET_TRADE\"]", MarketType.Perpetual)]
    [InlineData("[\"PERPETUAL\",\"TESTNET_TRADE\"]", MarketType.Spot)]
    [InlineData("[\"PERPETUAL\",\"TESTNET_TRADE\"]", (MarketType)99)]
    public void TradingGateRejectsMissingConflictingOrWrongMarket(string json, MarketType market) =>
        Assert.Equal(ExchangeConnectionFailureCode.MarketUnverified,
            Assert.Throws<ExchangeConnectionFailure>(() => ExchangeConnectionService.RequireTradingMarket(json, market)).Code);

    [Theory]
    [InlineData(MarketType.Spot, "SPOT")]
    [InlineData(MarketType.Perpetual, "PERPETUAL")]
    public void TradingGateRequiresTradeCapabilityAsWellAsMarket(MarketType market, string capability)
    {
        Assert.Equal(ExchangeConnectionFailureCode.TradePermissionMissing,
            Assert.Throws<ExchangeConnectionFailure>(() => ExchangeConnectionService.RequireTradingMarket($"[\"{capability}\"]", market)).Code);
        ExchangeConnectionService.RequireTradingMarket($"[\"{capability}\",\"TESTNET_TRADE\"]", market);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"canTrade\":true}")]
    [InlineData("{\"canWithdraw\":false}")]
    [InlineData("{\"canTrade\":true,\"canWithdraw\":null}")]
    [InlineData("{\"canTrade\":true,\"canWithdraw\":\"false\"}")]
    [InlineData("{\"canTrade\":true,\"canWithdraw\":0}")]
    [InlineData("{\"canTrade\":\"true\",\"canWithdraw\":false}")]
    [InlineData("{\"canTrade\":null,\"canWithdraw\":false}")]
    public async Task MissingOrWrongTypePermissionsNeverGrantCapabilities(string account)
    {
        foreach (var market in new[] { MarketType.Spot, MarketType.Perpetual })
        {
            using var gateway = new Gateway { Account = account };
            var failure = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() =>
                Service(gateway).ValidateCredentialsAsync(market, "fixture-key", "fixture-secret", default));
            Assert.Equal(ExchangeConnectionFailureCode.PermissionsUnverified, failure.Code);
            Assert.Equal(ExchangeHealthState.Error, ExchangeConnectionService.ValidationFailureHealth(failure));
            Assert.Equal(2, gateway.Requests);
        }
    }

    [Fact]
    public async Task SpotUsesAccountEndpointAndReportsOnlyObservedAccountFlag()
    {
        using var gateway = new Gateway();
        var result = await Service(gateway).ValidateCredentialsAsync(MarketType.Spot, "fixture-key", "fixture-secret", default);
        Assert.Equal(new[] { "/api/v3/time", "/api/v3/account" }, gateway.Paths);
        Assert.Contains("ACCOUNT_WITHDRAW_DISABLED", result);
        Assert.DoesNotContain("WITHDRAW_DENIED", result);
        Assert.DoesNotContain("ONE_WAY_MODE", result);
    }

    [Theory]
    [InlineData("{}", ExchangeConnectionFailureCode.PositionModeUnverified)]
    [InlineData("null", ExchangeConnectionFailureCode.PositionModeUnverified)]
    [InlineData("[]", ExchangeConnectionFailureCode.PositionModeUnverified)]
    [InlineData("{\"dualSidePosition\":null}", ExchangeConnectionFailureCode.PositionModeUnverified)]
    [InlineData("{\"dualSidePosition\":\"false\"}", ExchangeConnectionFailureCode.PositionModeUnverified)]
    [InlineData("{\"dualSidePosition\":true}", ExchangeConnectionFailureCode.OneWayModeRequired)]
    public async Task ModeMustBeExplicitlyFalse(string mode, ExchangeConnectionFailureCode expected)
    {
        using var gateway = new Gateway { Mode = mode };
        var service = Service(gateway);
        var error = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() =>
            service.ValidateCredentialsAsync(MarketType.Perpetual, "fixture-key", "fixture-secret", default));
        Assert.Equal(expected, error.Code);
        Assert.DoesNotContain("fixture", ExchangeFeedback.Failure(error));
    }

    [Theory]
    [InlineData(400, ExchangeConnectionFailureCode.CredentialsRejected)]
    [InlineData(401, ExchangeConnectionFailureCode.CredentialsRejected)]
    [InlineData(418, ExchangeConnectionFailureCode.ProviderUnavailable)]
    [InlineData(429, ExchangeConnectionFailureCode.ProviderUnavailable)]
    [InlineData(503, ExchangeConnectionFailureCode.ProviderUnavailable)]
    public async Task AccountFailureHasSafeSpecificCode(int status, ExchangeConnectionFailureCode expected)
    {
        using var gateway = new Gateway { AccountStatus = (HttpStatusCode)status };
        var error = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() =>
            Service(gateway).ValidateCredentialsAsync(MarketType.Spot, "fixture-key", "fixture-secret", default));
        Assert.Equal(expected, error.Code);
    }

    [Theory]
    [InlineData(false, false, ExchangeConnectionFailureCode.TradePermissionMissing)]
    [InlineData(true, true, ExchangeConnectionFailureCode.WithdrawalPermissionPresent)]
    public async Task UnsafeFuturesAccountFlagsAreRejected(bool trade, bool withdraw, ExchangeConnectionFailureCode expected)
    {
        using var gateway = new Gateway { Account = System.Text.Json.JsonSerializer.Serialize(new { canTrade = trade, canWithdraw = withdraw }) };
        var error = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() =>
            Service(gateway).ValidateCredentialsAsync(MarketType.Perpetual, "fixture-key", "fixture-secret", default));
        Assert.Equal(expected, error.Code);
    }

    [Fact]
    public async Task ExplicitOneWayModeReturnsCapabilities_UnknownMarketMakesNoRequests()
    {
        using var gateway = new Gateway();
        var service = Service(gateway);
        var result = await service.ValidateCredentialsAsync(MarketType.Perpetual, "fixture-key", "fixture-secret", default);
        Assert.Contains("ONE_WAY_MODE", result);
        Assert.Contains("/fapi/v1/accountConfig", gateway.Paths);
        Assert.DoesNotContain("WITHDRAW_DENIED", result);
        Assert.Contains("ACCOUNT_TRANSFER_OUT_DISABLED", result);
        Assert.Equal(3, gateway.Requests);
        var error = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() =>
            service.ValidateCredentialsAsync((MarketType)999, "fixture-key", "fixture-secret", default));
        Assert.Equal(ExchangeConnectionFailureCode.MarketUnsupported, error.Code);
        Assert.Equal(3, gateway.Requests);
    }

    [Fact]
    public void AllCodesHaveSpecificSafeFeedback()
    {
        var unknown = ExchangeFeedback.ConnectionFailure((ExchangeConnectionFailureCode)999);
        foreach (var code in Enum.GetValues<ExchangeConnectionFailureCode>())
            Assert.NotEqual(unknown, ExchangeFeedback.Failure(new ExchangeConnectionFailure(code)));
        Assert.DoesNotContain("999", unknown);
    }

    [Fact]
    public void TransientOrMalformedResponsesAreNotPermissionFailures()
    {
        Assert.Equal(ExchangeHealthState.Degraded, ExchangeConnectionService.ValidationFailureHealth(new HttpRequestException()));
        Assert.Equal(ExchangeHealthState.Degraded, ExchangeConnectionService.ValidationFailureHealth(new TaskCanceledException()));
        Assert.Equal(ExchangeHealthState.Degraded, ExchangeConnectionService.ValidationFailureHealth(new ExchangeConnectionFailure(ExchangeConnectionFailureCode.ProviderUnavailable)));
        Assert.Equal(ExchangeHealthState.Error, ExchangeConnectionService.ValidationFailureHealth(new System.Text.Json.JsonException()));
        Assert.Equal(ExchangeHealthState.Error, ExchangeConnectionService.ValidationFailureHealth(new ExchangeConnectionFailure(ExchangeConnectionFailureCode.PositionModeUnverified)));
        Assert.Equal(ExchangeHealthState.InvalidPermissions, ExchangeConnectionService.ValidationFailureHealth(new ExchangeConnectionFailure(ExchangeConnectionFailureCode.OneWayModeRequired)));
    }

    private static ExchangeConnectionService Service(Gateway gateway) => new(null!, new Factory(gateway), null!, null!, null!);
    private sealed class Factory(Gateway gateway) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(gateway, disposeHandler: false);
    }
    private sealed class Gateway : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public int Requests { get; private set; }
        public string Mode { get; init; } = "{\"dualSidePosition\":false}";
        public string Account { get; init; } = "{\"canTrade\":true,\"canWithdraw\":false}";
        public HttpStatusCode AccountStatus { get; init; } = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            Assert.Equal(HttpMethod.Get, request.Method);
            if (path.EndsWith("/time")) return Task.FromResult(Response(HttpStatusCode.OK, "{\"serverTime\":123456789}"));
            if (path is "/api/v3/account" or "/fapi/v1/accountConfig") return Task.FromResult(Response(AccountStatus, Account));
            Assert.EndsWith("/positionSide/dual", path);
            return Task.FromResult(Response(HttpStatusCode.OK, Mode));
        }
        private static HttpResponseMessage Response(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json) };
    }
}
