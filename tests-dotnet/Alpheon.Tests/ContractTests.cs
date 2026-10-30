using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Contracts;
using Alpheon.Infrastructure.Payments;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class ContractTests
{
    [Fact]
    public void PythonSnakeCaseContractDeserializesWithoutBrowserTranslation()
    {
        const string json = """{"heartbeat":{"status":"HEALTHY","updated_at":"2026-08-30T10:00:00+00:00","age_seconds":12,"last_data_at":null,"connection_status":"CONNECTED","bot_version":"v2"},"wallet":{"initial_capital":1000,"cash":980,"equity":1012.5,"drawdown":0.025}}""";
        var result = JsonSerializer.Deserialize<BotHealthDto>(json);
        Assert.NotNull(result);
        Assert.Equal("HEALTHY", result.Heartbeat?.Status);
        Assert.Equal(1012.5m, result.Wallet?.Equity);
        Assert.Equal(0.025m, result.Wallet?.Drawdown);
    }

    [Fact]
    public void EngineContractsCaptureExtensionDataOutsideDeserializationConstructors()
    {
        const string positionJson = """{"symbol":"ETHUSDC","direction":"LONG","entry_price":3000,"initial_stop":2940,"current_stop":3040,"tp1_price":3090,"favorable_price":3125,"tp1_hit":true,"remaining_qty":0.25,"entry_time":"2026-08-30T10:00:00+00:00","unrealized_pnl":125.5}""";
        const string comparisonJson = """{"available":true,"status":"READY","winner":"baseline"}""";
        const string readinessJson = """{"ready":true,"engine_version":"v2"}""";

        var position = JsonSerializer.Deserialize<PositionDto>(positionJson);
        var comparison = JsonSerializer.Deserialize<StrategyComparisonDto>(comparisonJson);
        var readiness = JsonSerializer.Deserialize<ReadinessDto>(readinessJson);

        Assert.NotNull(position);
        Assert.Equal("ETHUSDC", position.Symbol);
        Assert.Equal(3090m, position.Tp1Price);
        Assert.True(position.Tp1Hit);
        Assert.Equal(3040m, position.CurrentStop);
        Assert.Equal(125.5m, position.Extra?["unrealized_pnl"].GetDecimal());
        Assert.Equal("baseline", comparison?.Data?["winner"].GetString());
        Assert.Equal("v2", readiness?.Data?["engine_version"].GetString());
    }

    [Fact]
    public void IyzicoWebhookSignatureRejectsTamperedPayload()
    {
        var options = new IyzicoOptions { ApiKey = "api", SecretKey = "secret", MerchantId = "merchant" };
        var gateway = new IyzicoSubscriptionGateway(new HttpClient(), Options.Create(options), NullLogger<IyzicoSubscriptionGateway>.Instance);
        const string payload = """{"orderReferenceCode":"order","customerReferenceCode":"customer","subscriptionReferenceCode":"sub","iyziReferenceCode":"event","iyziEventType":"subscription.order.success","iyziEventTime":1788566400000}""";
        var signed = options.MerchantId + options.SecretKey + "subscription.order.success" + "sub" + "order" + "customer";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(options.SecretKey));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
        Assert.True(gateway.VerifyWebhookSignature(payload, signature));
        Assert.False(gateway.VerifyWebhookSignature(payload.Replace("order", "changed"), signature));
        Assert.False(gateway.VerifyWebhookSignature(payload, "not-hex"));
        var missingSecret = new IyzicoSubscriptionGateway(new HttpClient(),
            Options.Create(new IyzicoOptions { MerchantId = "merchant" }),
            NullLogger<IyzicoSubscriptionGateway>.Instance);
        Assert.False(missingSecret.VerifyWebhookSignature(payload, signature));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("{\"eventType\":\"subscription.order.success\",\"subscriptionReferenceCode\":\"sub\",\"orderReferenceCode\":\"order\",\"customerReferenceCode\":\"customer\",\"iyziReferenceCode\":\"event\",\"iyziEventTime\":1788566400000}")]
    [InlineData("{\"iyziEventType\":\"subscription.order.successful\",\"subscriptionReferenceCode\":\"sub\",\"orderReferenceCode\":\"order\",\"customerReferenceCode\":\"customer\",\"iyziReferenceCode\":\"event\",\"iyziEventTime\":1788566400000}")]
    [InlineData("{\"iyziEventType\":\"subscription.order.failure\",\"subscriptionReferenceCode\":\"sub\",\"orderReferenceCode\":\"order\",\"customerReferenceCode\":\"customer\",\"iyziReferenceCode\":\"event\"}")]
    public void IyzicoSubscriptionWebhookRejectsMalformedOrAmbiguousContracts(string payload)
    {
        Assert.False(IyzicoSubscriptionWebhook.TryParse(payload, out _));
    }

    [Fact]
    public void IyzicoSubscriptionWebhookOrderingRejectsReplayAndConvergesEqualTimestamps()
    {
        var createdAt = DateTimeOffset.Parse("2026-09-05T10:00:00Z");
        var lastTime = createdAt.AddDays(1);

        Assert.False(IyzicoSubscriptionWebhookOrder.ShouldApply(
            createdAt, createdAt.AddHours(-2), "new", null, null));
        Assert.True(IyzicoSubscriptionWebhookOrder.ShouldApply(
            createdAt, lastTime, "b", null, null));
        Assert.False(IyzicoSubscriptionWebhookOrder.ShouldApply(
            createdAt, lastTime.AddMilliseconds(-1), "z", lastTime, "b"));
        Assert.False(IyzicoSubscriptionWebhookOrder.ShouldApply(
            createdAt, lastTime, "a", lastTime, "b"));
        Assert.True(IyzicoSubscriptionWebhookOrder.ShouldApply(
            createdAt, lastTime, "c", lastTime, "b"));
        Assert.True(IyzicoSubscriptionWebhookOrder.CanApplyTo(Alpheon.Domain.SubscriptionState.Active));
        Assert.True(IyzicoSubscriptionWebhookOrder.CanApplyTo(Alpheon.Domain.SubscriptionState.CancelAtPeriodEnd));
        Assert.False(IyzicoSubscriptionWebhookOrder.CanApplyTo(Alpheon.Domain.SubscriptionState.Cancelled));
        Assert.False(IyzicoSubscriptionWebhookOrder.CanApplyTo(Alpheon.Domain.SubscriptionState.Expired));
        Assert.Equal(Alpheon.Domain.SubscriptionState.Active,
            IyzicoSubscriptionWebhookOrder.NextState(Alpheon.Domain.SubscriptionState.PastDue, true));
        Assert.Equal(Alpheon.Domain.SubscriptionState.PastDue,
            IyzicoSubscriptionWebhookOrder.NextState(Alpheon.Domain.SubscriptionState.Active, false));
        Assert.Equal(Alpheon.Domain.SubscriptionState.CancelAtPeriodEnd,
            IyzicoSubscriptionWebhookOrder.NextState(Alpheon.Domain.SubscriptionState.CancelAtPeriodEnd, true));
    }
}
