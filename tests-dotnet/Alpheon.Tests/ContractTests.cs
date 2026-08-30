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
    public void IyzicoWebhookSignatureRejectsTamperedPayload()
    {
        var options = new IyzicoOptions { ApiKey = "api", SecretKey = "secret", MerchantId = "merchant" };
        var gateway = new IyzicoSubscriptionGateway(new HttpClient(), Options.Create(options), NullLogger<IyzicoSubscriptionGateway>.Instance);
        const string payload = """{"eventType":"SUBSCRIPTION_ORDER_SUCCESS","subscriptionReferenceCode":"sub","orderReferenceCode":"order","customerReferenceCode":"customer"}""";
        var signed = options.SecretKey + options.MerchantId + "SUBSCRIPTION_ORDER_SUCCESS" + "sub" + "order" + "customer";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(options.SecretKey));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
        Assert.True(gateway.VerifyWebhookSignature(payload, signature));
        Assert.False(gateway.VerifyWebhookSignature(payload.Replace("order", "changed"), signature));
    }
}
