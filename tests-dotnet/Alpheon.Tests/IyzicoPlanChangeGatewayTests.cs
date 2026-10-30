using System.Net;
using System.Text;
using System.Text.Json;
using Alpheon.Infrastructure.Payments;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class IyzicoPlanChangeGatewayTests
{
    [Fact]
    public async Task NextPeriodChange_UsesOfficialUpgradeContract()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"status":"success","systemTime":1788600000000}""");
        var gateway = Gateway(handler);

        var result = await gateway.ScheduleNextPeriodPlanChangeAsync("subscription-123", "plan-456");

        Assert.True(result.Succeeded);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("https://sandbox-api.iyzipay.com/v2/subscription/subscriptions/subscription-123/upgrade", handler.Uri?.ToString());
        Assert.StartsWith("IYZWSv2 ", handler.Authorization, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(handler.Body!);
        var root = document.RootElement;
        Assert.Equal("subscription-123", root.GetProperty("subscriptionReferenceCode").GetString());
        Assert.Equal("plan-456", root.GetProperty("newPricingPlanReferenceCode").GetString());
        Assert.Equal("NEXT_PERIOD", root.GetProperty("upgradePeriod").GetString());
        Assert.False(root.GetProperty("useTrial").GetBoolean());
        Assert.False(root.GetProperty("resetRecurrenceCount").GetBoolean());
        Assert.Equal("tr", root.GetProperty("locale").GetString());
    }

    [Fact]
    public async Task ProviderFailure_IsReturnedWithoutFalseSuccess()
    {
        var handler = new RecordingHandler(HttpStatusCode.BadRequest,
            """{"status":"failure","errorCode":"1001","errorMessage":"Plan değiştirilemedi."}""");

        var result = await Gateway(handler).ScheduleNextPeriodPlanChangeAsync("subscription-123", "plan-456");

        Assert.False(result.Succeeded);
        Assert.Equal("Plan değişikliği ödeme sağlayıcısı tarafından onaylanmadı. Lütfen daha sonra yeniden deneyin.", result.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("", "plan")]
    [InlineData("subscription", "")]
    [InlineData("subscription/escape", "plan")]
    [InlineData("subscription", "plan?query")]
    public async Task UnsafeProviderReference_IsRejectedBeforeHttp(string subscriptionReference, string planReference)
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"status":"success"}""");

        var result = await Gateway(handler).ScheduleNextPeriodPlanChangeAsync(subscriptionReference, planReference);

        Assert.False(result.Succeeded);
        Assert.Equal(0, handler.Calls);
    }

    private static IyzicoSubscriptionGateway Gateway(HttpMessageHandler handler) => new(
        new HttpClient(handler),
        Options.Create(new IyzicoOptions
        {
            BaseUrl = "https://sandbox-api.iyzipay.com",
            ApiKey = "api-key",
            SecretKey = "secret-key",
            MerchantId = "merchant-id"
        }),
        NullLogger<IyzicoSubscriptionGateway>.Instance);

    private sealed class RecordingHandler(HttpStatusCode statusCode, string responseBody) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Authorization { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Method = request.Method;
            Uri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}
