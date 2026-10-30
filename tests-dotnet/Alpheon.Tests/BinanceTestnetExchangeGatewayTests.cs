using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;
using System.Net;
using System.Text;

namespace Alpheon.Tests;

public sealed class BinanceTestnetExchangeGatewayTests
{
    [Fact]
    public void SpotOrderQuery_IsMarketFullResponseAndNeverReduceOnly()
    {
        var request = Request(MarketType.Spot, "BUY", reduceOnly: false);

        var query = BinanceTestnetExchangeGateway.BuildOrderQuery(request, 1234567890);

        Assert.Contains("symbol=BTCTRY", query);
        Assert.Contains("type=MARKET", query);
        Assert.Contains("quantity=0.125", query);
        Assert.Contains("newOrderRespType=FULL", query);
        Assert.DoesNotContain("reduceOnly", query);
        Assert.EndsWith("timestamp=1234567890", query);
    }

    [Fact]
    public void PerpetualExitQuery_UsesReduceOnly()
    {
        var query = BinanceTestnetExchangeGateway.BuildOrderQuery(
            Request(MarketType.Perpetual, "SELL", reduceOnly: true), 42);

        Assert.Contains("reduceOnly=true", query);
        Assert.Contains("newOrderRespType=RESULT", query);
    }

    [Fact]
    public void ParseResult_ComputesSpotAverageFromQuoteQuantity()
    {
        const string payload = """{"orderId":912,"clientOrderId":"ALP123","status":"FILLED","executedQty":"2.5","cummulativeQuoteQty":"250"}""";

        var result = BinanceTestnetExchangeGateway.ParseResult(payload, "fallback");

        Assert.Equal("912", result.ExchangeOrderId);
        Assert.Equal("ALP123", result.ClientOrderId);
        Assert.Equal(2.5m, result.ExecutedQuantity);
        Assert.Equal(100m, result.AveragePrice);
    }

    [Fact]
    public void Signature_IsStableForExactQuery()
    {
        Assert.Equal(
            "529760a2684af7ea9530e633ceedba2fbb63f4d9247b1507c3a89cbff9de3239",
            BinanceTestnetExchangeGateway.Sign("secret", "timestamp=123"));
    }

    [Fact]
    public async Task SubmitMarketOrder_UsesOnlyTestnetAndMarksConnectionSuccessful()
    {
        var handler = new FakeBinanceHandler((request, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":1234567890}""")
            : Json(HttpStatusCode.OK, """{"orderId":99,"clientOrderId":"ALP123456","status":"FILLED","executedQty":"0.125","cummulativeQuoteQty":"12.5","fills":[{"tradeId":7,"price":"100","qty":"0.125","commission":"0.0001","commissionAsset":"BTC"}]}"""));
        var credentials = new FakeCredentialResolver();
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), credentials);

        var result = await gateway.SubmitMarketOrderAsync(Request(MarketType.Spot, "BUY", false));

        Assert.Equal("99", result.ExchangeOrderId);
        Assert.Equal(100m, result.AveragePrice);
        Assert.Single(result.Fills!);
        Assert.Equal("BTC", result.Fills![0].CommissionAsset);
        Assert.True(credentials.MarkedSuccessful);
        Assert.All(handler.Requests, request => Assert.Equal("testnet.binance.vision", request.RequestUri!.Host));
        Assert.Contains(handler.Requests, request => request.Headers.Contains("X-MBX-APIKEY"));
    }

    [Fact]
    public async Task FindByClientOrderId_ReturnsNullForBinanceMissingOrderCode()
    {
        var handler = new FakeBinanceHandler((_, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":1234567890}""")
            : Json(HttpStatusCode.BadRequest, """{"code":-2013,"msg":"Order does not exist."}"""));
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), new FakeCredentialResolver());

        var result = await gateway.FindByClientOrderIdAsync(Request(MarketType.Perpetual, "SELL", true));

        Assert.Null(result);
        Assert.Contains("origClientOrderId=ALP123456", handler.Requests.Last().RequestUri!.Query);
        Assert.Contains("symbol=BTCTRY", handler.Requests.Last().RequestUri!.Query);
        Assert.All(handler.Requests, request => Assert.Equal("testnet.binancefuture.com", request.RequestUri!.Host));
    }

    [Theory]
    [InlineData(MarketType.Spot, "/api/v3/myTrades")]
    [InlineData(MarketType.Perpetual, "/fapi/v1/userTrades")]
    public async Task FilledLookupFetchesExactOrderTradeAndCommissionEvidence(MarketType market, string expectedPath)
    {
        var handler = new FakeBinanceHandler((_, call) => call switch
        {
            1 => Json(HttpStatusCode.OK, """{"serverTime":1234567890}"""),
            2 => Json(HttpStatusCode.OK, """{"orderId":99,"clientOrderId":"ALP123456","status":"FILLED","executedQty":"0.125","cummulativeQuoteQty":"12.5"}"""),
            _ => Json(HttpStatusCode.OK, """[{"id":701,"orderId":99,"symbol":"BTCTRY","side":"BUY","isBuyer":true,"price":"100","qty":"0.125","quoteQty":"12.5","commission":"0.025","commissionAsset":"TRY","realizedPnl":"0.5"}]""")
        });
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), new FakeCredentialResolver());

        var result = await gateway.FindByClientOrderIdAsync(Request(market, "BUY", false));

        Assert.NotNull(result);
        var fill = Assert.Single(result!.Fills!);
        Assert.Equal("701", fill.ProviderTradeId);
        Assert.Equal(0.025m, fill.Commission);
        Assert.Equal("TRY", fill.CommissionAsset);
        Assert.Equal(0.5m, fill.RealizedPnl);
        Assert.Equal(expectedPath, handler.Requests[2].RequestUri!.AbsolutePath);
        Assert.Contains("symbol=BTCTRY&orderId=99&recvWindow=5000&timestamp=1234567890&signature=", handler.Requests[2].RequestUri!.Query);
    }

    [Fact]
    public async Task MissingFillEvidenceIsReturnedForFailClosedReconciliation()
    {
        var handler = new FakeBinanceHandler((_, call) => call switch
        {
            1 => Json(HttpStatusCode.OK, """{"serverTime":123}"""),
            2 => Json(HttpStatusCode.OK, """{"orderId":99,"clientOrderId":"ALP123456","status":"FILLED","executedQty":"0.125","cummulativeQuoteQty":"12.5"}"""),
            _ => Json(HttpStatusCode.OK, "[]")
        });
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), new FakeCredentialResolver());

        var result = await gateway.FindByClientOrderIdAsync(Request(MarketType.Spot, "BUY", false));
        var decision = TestnetOrderResultPolicy.Evaluate(result!, "ALP123456", 0.125m);

        Assert.Empty(result!.Fills!);
        Assert.Equal("exchange_fill_evidence_missing", decision.ErrorCode);
        Assert.Equal(TestnetOrderState.ReconciliationRequired, decision.State);
    }

    [Fact]
    public async Task FillEvidenceRateLimitPreservesRetryAfterAndNeverMarksSuccess()
    {
        var handler = new FakeBinanceHandler((_, call) => call switch
        {
            1 => Json(HttpStatusCode.OK, """{"serverTime":123}"""),
            2 => Json(HttpStatusCode.OK, """{"orderId":99,"clientOrderId":"ALP123456","status":"FILLED","executedQty":"0.125","cummulativeQuoteQty":"12.5"}"""),
            _ => WithRetryAfter(Json(HttpStatusCode.TooManyRequests, "{}"), 45)
        });
        var credentials = new FakeCredentialResolver();
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), credentials);

        var exception = await Assert.ThrowsAsync<TestnetRateLimitException>(() =>
            gateway.SubmitMarketOrderAsync(Request(MarketType.Spot, "BUY", false)));

        Assert.Equal(TimeSpan.FromSeconds(45), exception.RetryAfter);
        Assert.True(credentials.MarkedDegraded);
        Assert.False(credentials.MarkedSuccessful);
        Assert.Equal("/api/v3/myTrades", handler.Requests[2].RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData("[{\"id\":1,\"orderId\":98,\"symbol\":\"BTCTRY\",\"side\":\"BUY\",\"price\":\"10\",\"qty\":\"1\",\"quoteQty\":\"10\",\"commission\":\"0\",\"commissionAsset\":\"TRY\"}]")]
    [InlineData("[{\"id\":1,\"orderId\":99,\"symbol\":\"ETHTRY\",\"side\":\"BUY\",\"price\":\"10\",\"qty\":\"1\",\"quoteQty\":\"10\",\"commission\":\"0\",\"commissionAsset\":\"TRY\"}]")]
    [InlineData("[{\"id\":1,\"orderId\":99,\"symbol\":\"BTCTRY\",\"side\":\"SELL\",\"price\":\"10\",\"qty\":\"1\",\"quoteQty\":\"10\",\"commission\":\"0\",\"commissionAsset\":\"TRY\"}]")]
    public void FillEvidenceRejectsAnotherOrderSymbolOrSide(string payload)
    {
        using var document = System.Text.Json.JsonDocument.Parse(payload);

        Assert.Throws<System.Text.Json.JsonException>(() =>
            BinanceTestnetExchangeGateway.ParseFills(document.RootElement, "99", "BTCTRY", "BUY"));
    }

    [Theory]
    [InlineData(MarketType.Spot, "ETHBTC", "testnet.binance.vision", "/api/v3/order")]
    [InlineData(MarketType.Perpetual, "BTCUSDT", "testnet.binancefuture.com", "/fapi/v1/order")]
    public async Task LookupSignsSymbolAndUsesCorrectTestnetEndpoint(MarketType market, string symbol, string host, string path)
    {
        var handler = new FakeBinanceHandler((_, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":123}""")
            : Json(HttpStatusCode.BadRequest, """{"code":-2013,"msg":"missing"}"""));
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), new FakeCredentialResolver());
        Assert.Null(await gateway.FindByClientOrderIdAsync(Request(market, "BUY", false) with { Symbol = symbol }));
        var uri = handler.Requests.Last().RequestUri!;
        Assert.Equal(host, uri.Host);
        Assert.Equal(path, uri.AbsolutePath);
        Assert.StartsWith($"?symbol={symbol}&origClientOrderId=ALP123456&recvWindow=5000&timestamp=123&signature=", uri.Query);
    }

    [Theory]
    [InlineData("{\"code\":-20130,\"msg\":\"Order does not exist\"}")]
    [InlineData("{\"code\":-1102,\"msg\":\"-2013 mentioned in unrelated message\"}")]
    [InlineData("{\"code\":\"-2013\"}")]
    [InlineData("Order does not exist -2013")]
    [InlineData("[]")]
    public async Task UnrelatedOrMalformedErrorIsNeverTreatedAsMissingOrder(string payload)
    {
        var handler = new FakeBinanceHandler((_, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":123}""") : Json(HttpStatusCode.BadRequest, payload));
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), new FakeCredentialResolver());
        await Assert.ThrowsAsync<HttpRequestException>(() => gateway.FindByClientOrderIdAsync(Request(MarketType.Spot, "BUY", false)));
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 37)]
    [InlineData((HttpStatusCode)418, 900)]
    public async Task OrderRateLimitPreservesProviderRetryAfterAndMarksConnectionDegraded(HttpStatusCode status, int seconds)
    {
        var handler = new FakeBinanceHandler((_, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":123}""")
            : WithRetryAfter(Json(status, """{"code":-1003,"msg":"rate limited"}"""), seconds));
        var credentials = new FakeCredentialResolver();
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), credentials);

        var exception = await Assert.ThrowsAsync<TestnetRateLimitException>(() =>
            gateway.SubmitMarketOrderAsync(Request(MarketType.Spot, "BUY", false)));

        Assert.Equal(status, exception.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(seconds), exception.RetryAfter);
        Assert.True(credentials.MarkedDegraded);
    }

    [Fact]
    public async Task TimeEndpointRateLimitStopsBeforeOrderSubmission()
    {
        var handler = new FakeBinanceHandler((_, _) => WithRetryAfter(Json(HttpStatusCode.TooManyRequests, "{}"), 12));
        var credentials = new FakeCredentialResolver();
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), credentials);

        var exception = await Assert.ThrowsAsync<TestnetRateLimitException>(() =>
            gateway.FindByClientOrderIdAsync(Request(MarketType.Perpetual, "SELL", true)));

        Assert.Equal(TimeSpan.FromSeconds(12), exception.RetryAfter);
        Assert.True(credentials.MarkedDegraded);
        Assert.Single(handler.Requests);
        Assert.EndsWith("/fapi/v1/time", handler.Requests[0].RequestUri!.AbsolutePath);
    }

    [Fact]
    public void RetryAfterUsesSafeDefaultAndClampsProviderValues()
    {
        using var missing = Json(HttpStatusCode.TooManyRequests, "{}");
        using var tooSmall = WithRetryAfter(Json(HttpStatusCode.TooManyRequests, "{}"), 0);
        using var tooLarge = WithRetryAfter(Json(HttpStatusCode.TooManyRequests, "{}"), 7200);

        Assert.Equal(TimeSpan.FromSeconds(60), BinanceTestnetExchangeGateway.RetryAfter(missing, DateTimeOffset.UtcNow));
        Assert.Equal(TimeSpan.FromSeconds(1), BinanceTestnetExchangeGateway.RetryAfter(tooSmall, DateTimeOffset.UtcNow));
        Assert.Equal(TimeSpan.FromHours(1), BinanceTestnetExchangeGateway.RetryAfter(tooLarge, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SpotAccountSnapshot_ParsesNonUsdtAssetsAndLockedBalance()
    {
        var observed = DateTimeOffset.Parse("2026-09-06T12:00:00Z");

        var snapshot = BinanceTestnetExchangeGateway.ParseAccountSnapshot(
            """{"balances":[{"asset":"TRY","free":"1000.25","locked":"2.75"},{"asset":"ETH","free":"1.5","locked":"0.25"}]}""",
            MarketType.Spot, observed);

        Assert.Equal(observed, snapshot.ObservedAt);
        Assert.Equal(2, snapshot.Assets.Count);
        Assert.Equal(new TestnetAssetBalance("TRY", 1003m, 1000.25m), snapshot.Assets[0]);
        Assert.Equal(new TestnetAssetBalance("ETH", 1.75m, 1.5m), snapshot.Assets[1]);
        Assert.Empty(snapshot.Positions);
    }

    [Fact]
    public void FuturesAccountSnapshot_ParsesSettlementAndSignedPositions()
    {
        var snapshot = BinanceTestnetExchangeGateway.ParseAccountSnapshot(
            """{"assets":[{"asset":"USDC","walletBalance":"2500","availableBalance":"2400"}],"positions":[{"symbol":"ETHUSDC","positionAmt":"-1.25"}]}""",
            MarketType.Perpetual, DateTimeOffset.UtcNow);

        Assert.Equal(new TestnetAssetBalance("USDC", 2500m, 2400m), Assert.Single(snapshot.Assets));
        Assert.Equal(new TestnetPositionBalance("ETHUSDC", -1.25m), Assert.Single(snapshot.Positions));
    }

    [Fact]
    public void FuturesAccountSnapshot_PreservesMultiAssetsModeForFailClosedPolicy()
    {
        var snapshot = BinanceTestnetExchangeGateway.ParseAccountSnapshot(
            """{"multiAssetsMargin":true,"assets":[{"asset":"USDT","walletBalance":"1","availableBalance":"1"}],"positions":[]}""",
            MarketType.Perpetual, DateTimeOffset.UtcNow);

        Assert.True(snapshot.MultiAssetsMargin);
    }

    [Fact]
    public void FundingIncomeParser_RequiresFundingTypeAndRequestedWindow()
    {
        var minimum = DateTimeOffset.Parse("2026-09-07T00:00:00Z");
        var maximum = minimum.AddHours(1);
        var payload = """[{"symbol":"ETHUSDC","incomeType":"FUNDING_FEE","income":"-0.25","asset":"USDC","time":1788739200000,"tranId":123,"tradeId":""}]""";

        var value = Assert.Single(BinanceTestnetExchangeGateway.ParseFundingIncome(payload, minimum, maximum));

        Assert.Equal("123", value.TransactionId);
        Assert.Equal(-0.25m, value.Income);
        Assert.Equal("USDC", value.Asset);
    }

    [Fact]
    public async Task FuturesAccountSnapshot_FetchesSignedFundingIncomeFromCursor()
    {
        var since = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
        var handler = new FakeBinanceHandler((request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/fapi/v1/time" => Json(HttpStatusCode.OK, """{"serverTime":1788739260000}"""),
            "/fapi/v2/account" => Json(HttpStatusCode.OK, """{"multiAssetsMargin":false,"assets":[{"asset":"USDC","walletBalance":"100","availableBalance":"100"}],"positions":[]}"""),
            _ => Json(HttpStatusCode.OK, $$"""[{"symbol":"ETHUSDC","incomeType":"FUNDING_FEE","income":"-0.25","asset":"USDC","time":{{since.ToUnixTimeMilliseconds()}},"tranId":123,"tradeId":""}]""")
        });
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), new FakeCredentialResolver());

        var snapshot = await gateway.GetAccountSnapshotAsync(new TestnetAccountRequest(
            Guid.NewGuid(), Guid.NewGuid(), MarketType.Perpetual, since));

        Assert.Single(snapshot.FundingIncome!);
        var incomeRequest = handler.Requests.Single(x => x.RequestUri!.AbsolutePath == "/fapi/v1/income");
        Assert.Contains("incomeType=FUNDING_FEE", incomeRequest.RequestUri!.Query);
        Assert.Contains($"startTime={since.ToUnixTimeMilliseconds()}", incomeRequest.RequestUri.Query);
        Assert.True(incomeRequest.Headers.Contains("X-MBX-APIKEY"));
    }

    [Theory]
    [InlineData(MarketType.Spot, "testnet.binance.vision", "/api/v3/account")]
    [InlineData(MarketType.Perpetual, "testnet.binancefuture.com", "/fapi/v2/account")]
    public async Task AccountSnapshot_UsesSignedTestnetEndpointAndMarksSuccess(
        MarketType market, string expectedHost, string expectedPath)
    {
        var accountPayload = market == MarketType.Spot
            ? """{"balances":[{"asset":"TRY","free":"1000","locked":"0"}]}"""
            : """{"assets":[{"asset":"USDC","walletBalance":"1000","availableBalance":"1000"}],"positions":[]}""";
        var handler = new FakeBinanceHandler((_, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":123}""")
            : Json(HttpStatusCode.OK, accountPayload));
        var credentials = new FakeCredentialResolver();
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), credentials);

        var result = await gateway.GetAccountSnapshotAsync(new TestnetAccountRequest(
            Guid.NewGuid(), Guid.NewGuid(), market));

        Assert.Single(result.Assets);
        Assert.True(credentials.MarkedSuccessful);
        var request = handler.Requests.Last();
        Assert.Equal(expectedHost, request.RequestUri!.Host);
        Assert.Equal(expectedPath, request.RequestUri.AbsolutePath);
        Assert.Contains("recvWindow=5000&timestamp=123&signature=", request.RequestUri.Query);
        Assert.True(request.Headers.Contains("X-MBX-APIKEY"));
    }

    [Fact]
    public async Task AccountSnapshotRateLimit_PreservesRetryAfterAndNeverMarksSuccess()
    {
        var handler = new FakeBinanceHandler((_, call) => call == 1
            ? Json(HttpStatusCode.OK, """{"serverTime":123}""")
            : WithRetryAfter(Json(HttpStatusCode.TooManyRequests, "{}"), 75));
        var credentials = new FakeCredentialResolver();
        var gateway = new BinanceTestnetExchangeGateway(new FakeHttpClientFactory(handler), credentials);

        var exception = await Assert.ThrowsAsync<TestnetRateLimitException>(() => gateway.GetAccountSnapshotAsync(
            new TestnetAccountRequest(Guid.NewGuid(), Guid.NewGuid(), MarketType.Spot)));

        Assert.Equal(TimeSpan.FromSeconds(75), exception.RetryAfter);
        Assert.True(credentials.MarkedDegraded);
        Assert.False(credentials.MarkedSuccessful);
    }

    private static TestnetOrderRequest Request(MarketType market, string side, bool reduceOnly) => new(
        Guid.Parse("11000000-0000-0000-0000-000000000001"),
        Guid.Parse("22000000-0000-0000-0000-000000000001"),
        market,
        "ALP123456",
        "BTCTRY",
        side,
        0.125m,
        reduceOnly);

    private static HttpResponseMessage Json(HttpStatusCode status, string payload) => new(status)
    {
        Content = new StringContent(payload, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage WithRetryAfter(HttpResponseMessage response, int seconds)
    {
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeCredentialResolver : ITestnetCredentialResolver
    {
        public bool MarkedSuccessful { get; private set; }
        public bool MarkedDegraded { get; private set; }
        public Task<ResolvedTestnetCredential> ResolveAsync(Guid workspaceId, Guid connectionId, MarketType marketType, CancellationToken cancellationToken) =>
            Task.FromResult(new ResolvedTestnetCredential("test-key", "secret"));
        public Task MarkSuccessfulAsync(Guid workspaceId, Guid connectionId, CancellationToken cancellationToken) { MarkedSuccessful = true; return Task.CompletedTask; }
        public Task MarkDegradedAsync(Guid workspaceId, Guid connectionId, CancellationToken cancellationToken) { MarkedDegraded = true; return Task.CompletedTask; }
    }

    private sealed class FakeBinanceHandler(Func<HttpRequestMessage, int, HttpResponseMessage> response) : HttpMessageHandler
    {
        private int calls;
        public List<HttpRequestMessage> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            calls++;
            Requests.Add(request);
            return Task.FromResult(response(request, calls));
        }
    }
}
