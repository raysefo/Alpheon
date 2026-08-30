using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alpheon.Application;
using Alpheon.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Payments;

public sealed class IyzicoOptions
{
    public const string SectionName = "Payments:Iyzico";
    public string BaseUrl { get; set; } = "https://sandbox-api.iyzipay.com";
    public string ApiKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string MerchantId { get; set; } = string.Empty;
    public bool SandboxAutoActivate { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

public sealed class IyzicoSubscriptionGateway(
    HttpClient httpClient,
    IOptions<IyzicoOptions> options,
    ILogger<IyzicoSubscriptionGateway> logger) : IPaymentGateway
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private readonly IyzicoOptions _options = options.Value;

    public bool IsConfigured => _options.IsConfigured;

    public async Task<CheckoutStartResult> StartSubscriptionAsync(
        Workspace workspace,
        PlanPrice price,
        BillingCustomer customer,
        string callbackUrl,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return new(false, "iyzico API anahtarları yapılandırılmadı.", null, null);
        if (string.IsNullOrWhiteSpace(price.ProviderPlanReference))
            return new(false, "Planın iyzico fiyat planı referansı tanımlı değil.", null, null);

        const string path = "/v2/subscription/checkoutform/initialize";
        var payload = new
        {
            locale = "tr",
            conversationId = $"alp-{workspace.Id:N}-{Guid.NewGuid():N}",
            callbackUrl,
            pricingPlanReferenceCode = price.ProviderPlanReference,
            subscriptionInitialStatus = "ACTIVE",
            customer = new
            {
                name = customer.Name,
                surname = customer.Surname,
                email = customer.Email,
                identityNumber = "11111111111",
                billingAddress = new
                {
                    address = "Dijital abonelik",
                    contactName = $"{customer.Name} {customer.Surname}",
                    city = "İstanbul",
                    country = "Türkiye"
                }
            }
        };
        var response = await SendAsync<IyzicoInitializeResponse>(HttpMethod.Post, path, payload, cancellationToken);
        if (!response.Success || string.IsNullOrWhiteSpace(response.Token))
        {
            logger.LogWarning("iyzico abonelik formu başlatılamadı: {Code} {Error}", response.ErrorCode, response.ErrorMessage);
            return new(false, response.ErrorMessage ?? "Güvenli ödeme formu başlatılamadı.", null, null);
        }

        var checkoutUrl = response.PaymentPageUrl;
        return new(true, "Güvenli ödeme formu hazır.", response.Token, checkoutUrl, response.CheckoutFormContent);
    }

    public async Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!IsSafeToken(token)) return new(false, "Ödeme token bilgisi geçersiz.");
        var path = $"/v2/subscription/checkoutform/{Uri.EscapeDataString(token)}";
        var response = await SendAsync<IyzicoCheckoutResponse>(HttpMethod.Get, path, null, cancellationToken);
        var status = response.Data?.SubscriptionStatus;
        var succeeded = response.Success && status is "ACTIVE" or "PENDING";
        return succeeded
            ? new(true, "Ödeme doğrulandı; abonelik etkinleştirildi.", response.Data?.ReferenceCode)
            : new(false, response.ErrorMessage ?? $"Abonelik henüz etkin değil ({status ?? "sonuç bekleniyor"}).");
    }

    public bool VerifyWebhookSignature(string payload, string signature)
    {
        if (string.IsNullOrWhiteSpace(signature) || string.IsNullOrWhiteSpace(_options.MerchantId)) return false;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var eventType = Value(root, "eventType");
            var subscription = Value(root, "subscriptionReferenceCode");
            var order = Value(root, "orderReferenceCode");
            var customer = Value(root, "customerReferenceCode");
            var signed = _options.SecretKey + _options.MerchantId + eventType + subscription + order + customer;
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SecretKey));
            var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(signed))).ToLowerInvariant();
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature.Trim().ToLowerInvariant()));
        }
        catch (JsonException) { return false; }
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? payload, CancellationToken cancellationToken)
        where T : IyzicoResponse, new()
    {
        var body = payload is null ? string.Empty : JsonSerializer.Serialize(payload, JsonOptions);
        var randomKey = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{RandomNumberGenerator.GetInt32(100000, 999999)}";
        using var request = new HttpRequestMessage(method, _options.BaseUrl.TrimEnd('/') + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("IYZWSv2", BuildAuthorization(randomKey, path, body));
        request.Headers.TryAddWithoutValidation("x-iyzi-rnd", randomKey);
        if (payload is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        var result = JsonSerializer.Deserialize<T>(responseBody, JsonOptions) ?? new T();
        if (!response.IsSuccessStatusCode && string.IsNullOrWhiteSpace(result.ErrorMessage))
            result.ErrorMessage = $"iyzico HTTP {(int)response.StatusCode}";
        return result;
    }

    private string BuildAuthorization(string randomKey, string path, string body)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SecretKey));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(randomKey + path + body))).ToLowerInvariant();
        var authorization = $"apiKey:{_options.ApiKey}&randomKey:{randomKey}&signature:{signature}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(authorization));
    }

    private static bool IsSafeToken(string token) => token.Length is > 0 and <= 256 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static string Value(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetString() ?? string.Empty : string.Empty;

    private class IyzicoResponse
    {
        public string? Status { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }
        public bool Success => string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);
    }
    private sealed class IyzicoInitializeResponse : IyzicoResponse
    {
        public string? Token { get; set; }
        public string? PaymentPageUrl { get; set; }
        public string? CheckoutFormContent { get; set; }
    }
    private sealed class IyzicoCheckoutResponse : IyzicoResponse { public IyzicoSubscriptionData? Data { get; set; } }
    private sealed class IyzicoSubscriptionData
    {
        public string? ReferenceCode { get; set; }
        public string? SubscriptionStatus { get; set; }
    }
}
