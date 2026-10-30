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
        var sandbox = Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == "https" && endpoint.Host == "sandbox-api.iyzipay.com";
        if (!sandbox && new[] { customer.GsmNumber, customer.IdentityNumber, customer.Address, customer.City, customer.Country }.Any(string.IsNullOrWhiteSpace))
            return new(false, "Canlı ödeme için müşteri telefon, kimlik ve fatura adresi bilgileri tamamlanmalıdır.", null, null);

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
                gsmNumber = customer.GsmNumber ?? "+905350000000",
                identityNumber = customer.IdentityNumber ?? "11111111111",
                billingAddress = new
                {
                    address = customer.Address ?? "Sandbox test adresi",
                    contactName = $"{customer.Name} {customer.Surname}",
                    city = customer.City ?? "İstanbul",
                    country = customer.Country ?? "Türkiye"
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
        var data = response.Data;
        if (!response.Success || data?.SubscriptionStatus != "ACTIVE" ||
            string.IsNullOrWhiteSpace(data.ReferenceCode) || string.IsNullOrWhiteSpace(data.PricingPlanReferenceCode))
            return new(false, "Abonelik sağlayıcıda etkin olarak doğrulanamadı.");
        var trialEnd = Timestamp(data.TrialEndDate);
        if (trialEnd > DateTimeOffset.UtcNow && Timestamp(data.TrialStartDate) is DateTimeOffset trialStart)
            return new(true, "Kart doğrulandı; deneme aboneliği etkinleştirildi.", data.ReferenceCode,
                data.PricingPlanReferenceCode, trialStart, trialEnd, trialEnd, 0);
        var detail = await RetrieveSubscriptionAsync(data.ReferenceCode, cancellationToken);
        var paidOrder = detail?.Orders?.Where(order => order.OrderStatus == "SUCCESS")
            .OrderByDescending(order => order.EndPeriod).FirstOrDefault();
        if (paidOrder is null || Timestamp(paidOrder.StartPeriod) is not DateTimeOffset start ||
            Timestamp(paidOrder.EndPeriod) is not DateTimeOffset end || end <= start || end <= DateTimeOffset.UtcNow ||
            detail!.PricingPlanReferenceCode != data.PricingPlanReferenceCode)
            return new(false, "Ödenmiş abonelik dönemi doğrulanamadı.");
        return new(true, "Ödeme doğrulandı; abonelik etkinleştirildi.", data.ReferenceCode,
            data.PricingPlanReferenceCode, start, end, null, paidOrder.Price, paidOrder.CurrencyCode);
    }

    public async Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(
        string providerSubscriptionReference,
        string providerPlanReference,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return new(false, "iyzico API anahtarları yapılandırılmadı.");
        if (!IsSafeProviderReference(providerSubscriptionReference) || !IsSafeProviderReference(providerPlanReference))
            return new(false, "Ödeme sağlayıcısı plan referansı geçersiz.");

        var path = $"/v2/subscription/subscriptions/{Uri.EscapeDataString(providerSubscriptionReference)}/upgrade";
        var payload = new
        {
            locale = "tr",
            conversationId = $"alp-plan-{Guid.NewGuid():N}",
            subscriptionReferenceCode = providerSubscriptionReference,
            newPricingPlanReferenceCode = providerPlanReference,
            upgradePeriod = "NEXT_PERIOD",
            useTrial = false,
            resetRecurrenceCount = false
        };
        var response = await SendAsync<IyzicoCheckoutResponse>(HttpMethod.Post, path, payload, cancellationToken);
        if (response.Success)
            return new(true, "Plan değişikliği iyzico tarafından dönem sonu için onaylandı.", response.Data?.ReferenceCode);

        logger.LogWarning("iyzico dönem sonu plan değişikliğini kabul etmedi: {Code} {Error}", response.ErrorCode, response.ErrorMessage);
        return new(false, "Plan değişikliği ödeme sağlayıcısı tarafından onaylanmadı. Lütfen daha sonra yeniden deneyin.");
    }

    public async Task<PlanChangeResult> CancelSubscriptionAsync(string providerSubscriptionReference, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured || !IsSafeProviderReference(providerSubscriptionReference))
            return new(false, "Abonelik sağlayıcı referansı doğrulanamadı.");
        var response = await SendAsync<IyzicoResponse>(HttpMethod.Post,
            $"/v2/subscription/subscriptions/{Uri.EscapeDataString(providerSubscriptionReference)}/cancel",
            new { locale = "tr", conversationId = $"alp-cancel-{Guid.NewGuid():N}" }, cancellationToken);
        return new(response.Success, response.Success
            ? "Otomatik yenileme durduruldu; ödenmiş döneminizin sonuna kadar erişiminiz devam eder."
            : "Ödeme sağlayıcısı yenilemeyi durdurmayı onaylamadı.");
    }

    public async Task<string?> GetSubscriptionStatusAsync(string providerSubscriptionReference, CancellationToken cancellationToken = default) =>
        (await RetrieveSubscriptionAsync(providerSubscriptionReference, cancellationToken))?.SubscriptionStatus;

    public async Task<ProviderSubscriptionOrder?> GetSubscriptionOrderAsync(string providerSubscriptionReference, string orderReference,
        CancellationToken cancellationToken = default)
    {
        var data = await RetrieveSubscriptionAsync(providerSubscriptionReference, cancellationToken);
        var orders = data?.Orders?.Where(order => order.ReferenceCode == orderReference).ToArray();
        if (data is null || data.ReferenceCode != providerSubscriptionReference ||
            string.IsNullOrWhiteSpace(data.PricingPlanReferenceCode) || orders?.Length != 1) return null;
        var order = orders[0];
        if (Timestamp(order.StartPeriod) is not DateTimeOffset start || Timestamp(order.EndPeriod) is not DateTimeOffset end || end <= start)
            return null;
        return new(data.ReferenceCode, data.PricingPlanReferenceCode, orderReference, order.OrderStatus ?? "",
            start, end, order.Price, order.CurrencyCode ?? "");
    }

    private async Task<IyzicoSubscriptionData?> RetrieveSubscriptionAsync(string reference, CancellationToken cancellationToken)
    {
        if (!IsConfigured || !IsSafeProviderReference(reference)) return null;
        var response = await SendAsync<IyzicoCheckoutResponse>(HttpMethod.Get,
            $"/v2/subscription/subscriptions/{Uri.EscapeDataString(reference)}", null, cancellationToken);
        return response.Success && response.Data?.ReferenceCode == reference ? response.Data : null;
    }

    private static DateTimeOffset? Timestamp(long? value)
    {
        if (value is null or <= 0) return null;
        try { return DateTimeOffset.FromUnixTimeMilliseconds(value.Value); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public bool VerifyWebhookSignature(string payload, string signature)
    {
        if (string.IsNullOrWhiteSpace(signature) || string.IsNullOrWhiteSpace(_options.MerchantId) ||
            string.IsNullOrWhiteSpace(_options.SecretKey)) return false;
        if (!IyzicoSubscriptionWebhook.TryParse(payload, out var webhook) || webhook is null) return false;

        // iyzico subscription X-IYZ-SIGNATURE-V3 contract:
        // merchantId + secretKey + eventType + subscription + order + customer.
        var signed = _options.MerchantId + _options.SecretKey + webhook.EventType +
            webhook.SubscriptionReferenceCode + webhook.OrderReferenceCode + webhook.CustomerReferenceCode;
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SecretKey));
        var expected = hmac.ComputeHash(Encoding.UTF8.GetBytes(signed));
        if (!TryDecodeHex(signature.Trim(), out var supplied) || supplied.Length != expected.Length) return false;
        return CryptographicOperations.FixedTimeEquals(expected, supplied);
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
    private static bool IsSafeProviderReference(string value) =>
        value.Length is > 0 and <= 256 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static bool TryDecodeHex(string value, out byte[] bytes)
    {
        bytes = [];
        if (value.Length != 64 || value.Any(character => !Uri.IsHexDigit(character))) return false;
        try
        {
            bytes = Convert.FromHexString(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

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
        public string? PricingPlanReferenceCode { get; set; }
        public long? TrialStartDate { get; set; }
        public long? TrialEndDate { get; set; }
        public IyzicoOrder[]? Orders { get; set; }
    }
    private sealed class IyzicoOrder
    {
        public string? ReferenceCode { get; set; }
        public string? OrderStatus { get; set; }
        public long? StartPeriod { get; set; }
        public long? EndPeriod { get; set; }
        public decimal Price { get; set; }
        public string? CurrencyCode { get; set; }
    }
}
