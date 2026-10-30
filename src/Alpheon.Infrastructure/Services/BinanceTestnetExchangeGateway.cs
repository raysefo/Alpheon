using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

internal sealed record ResolvedTestnetCredential(string ApiKey, string ApiSecret);

internal sealed class TestnetRateLimitException(HttpStatusCode statusCode, TimeSpan retryAfter)
    : HttpRequestException("Binance testnet istek sınırı uygulandı.", null, statusCode)
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

internal interface ITestnetCredentialResolver
{
    Task<ResolvedTestnetCredential> ResolveAsync(Guid workspaceId, Guid connectionId, MarketType marketType, CancellationToken cancellationToken);
    Task MarkSuccessfulAsync(Guid workspaceId, Guid connectionId, CancellationToken cancellationToken);
    Task MarkDegradedAsync(Guid workspaceId, Guid connectionId, CancellationToken cancellationToken);
}

internal sealed class TestnetCredentialResolver(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IDataProtectionProvider dataProtection) : ITestnetCredentialResolver
{
    public async Task<ResolvedTestnetCredential> ResolveAsync(Guid workspaceId, Guid connectionId, MarketType marketType, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == connectionId &&
                                       x.Environment == ExchangeEnvironment.Testnet && x.RevokedAt == null, cancellationToken)
            ?? throw new InvalidOperationException("Etkin testnet bağlantısı bulunamadı.");
        if (connection.HealthState is not (ExchangeHealthState.Healthy or ExchangeHealthState.Degraded))
            throw new InvalidOperationException("Testnet bağlantısı sağlıklı olarak doğrulanmadan emir gönderilemez.");
        ExchangeConnectionService.RequireTradingMarket(connection.GrantedCapabilitiesJson, marketType);
        var secretId = ParseSecretId(connection.VaultSecretReference);
        var secret = await db.WorkspaceSecrets.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == secretId && x.RevokedAt == null, cancellationToken)
            ?? throw new InvalidOperationException("Testnet kimlik bilgisi bulunamadı veya iptal edilmiş.");
        var protector = dataProtection.CreateProtector("Alpheon.ExchangeCredentials.v1", workspaceId.ToString("N"));
        var value = JsonSerializer.Deserialize<ResolvedTestnetCredential>(protector.Unprotect(secret.ProtectedValue));
        return value is { ApiKey.Length: > 0, ApiSecret.Length: > 0 }
            ? value
            : throw new InvalidOperationException("Testnet kimlik bilgisi çözülemedi.");
    }

    public Task MarkSuccessfulAsync(Guid workspaceId, Guid connectionId, CancellationToken cancellationToken) =>
        MarkAsync(workspaceId, connectionId, ExchangeHealthState.Healthy, successful: true, cancellationToken);

    public Task MarkDegradedAsync(Guid workspaceId, Guid connectionId, CancellationToken cancellationToken) =>
        MarkAsync(workspaceId, connectionId, ExchangeHealthState.Degraded, successful: false, cancellationToken);

    private async Task MarkAsync(Guid workspaceId, Guid connectionId, ExchangeHealthState state, bool successful, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.ExchangeConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == connectionId && x.RevokedAt == null, cancellationToken);
        if (connection is null) return;
        connection.HealthState = state;
        if (successful) connection.LastSuccessfulCallAt = DateTimeOffset.UtcNow;
        connection.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static Guid ParseSecretId(string reference) =>
        reference.StartsWith("db:", StringComparison.Ordinal) && Guid.TryParseExact(reference[3..], "N", out var id)
            ? id
            : throw new InvalidOperationException("Testnet secret referansı geçersiz.");
}

internal sealed class BinanceTestnetExchangeGateway(
    IHttpClientFactory httpClientFactory,
    ITestnetCredentialResolver credentials) : ITestnetExchangeGateway
{
    public async Task<TestnetOrderResult> SubmitMarketOrderAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var credential = await credentials.ResolveAsync(request.WorkspaceId, request.ExchangeConnectionId, request.MarketType, cancellationToken);
        var client = httpClientFactory.CreateClient(ExchangeConnectionService.HttpClientName);
        var (root, path, timestamp) = await EndpointAsync(client, request, query: false, cancellationToken);
        var query = BuildOrderQuery(request, timestamp);
        var result = await SendAsync(client, credential, HttpMethod.Post, root + path, query, request, queryOnly: false, cancellationToken);
        result = await EnsureFillEvidenceAsync(client, credential, root, timestamp, request, result, cancellationToken);
        await credentials.MarkSuccessfulAsync(request.WorkspaceId, request.ExchangeConnectionId, cancellationToken);
        return result;
    }

    public async Task<TestnetOrderResult?> FindByClientOrderIdAsync(TestnetOrderRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var credential = await credentials.ResolveAsync(request.WorkspaceId, request.ExchangeConnectionId, request.MarketType, cancellationToken);
        var client = httpClientFactory.CreateClient(ExchangeConnectionService.HttpClientName);
        var (root, path, timestamp) = await EndpointAsync(client, request, query: true, cancellationToken);
        var query = BuildLookupQuery(request.Symbol, request.ClientOrderId, timestamp);
        try
        {
            var result = await SendAsync(client, credential, HttpMethod.Get, root + path, query, request, queryOnly: true, cancellationToken);
            result = await EnsureFillEvidenceAsync(client, credential, root, timestamp, request, result, cancellationToken);
            await credentials.MarkSuccessfulAsync(request.WorkspaceId, request.ExchangeConnectionId, cancellationToken);
            return result;
        }
        catch (TestnetOrderNotFoundException)
        {
            return null;
        }
    }

    public async Task<TestnetAccountSnapshot> GetAccountSnapshotAsync(
        TestnetAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.WorkspaceId == Guid.Empty || request.ExchangeConnectionId == Guid.Empty)
            throw new ArgumentException("Workspace ve testnet bağlantısı zorunludur.", nameof(request));
        var credential = await credentials.ResolveAsync(request.WorkspaceId, request.ExchangeConnectionId,
            request.MarketType, cancellationToken);
        var client = httpClientFactory.CreateClient(ExchangeConnectionService.HttpClientName);
        var root = request.MarketType == MarketType.Spot
            ? "https://testnet.binance.vision"
            : "https://testnet.binancefuture.com";
        var timePrefix = request.MarketType == MarketType.Spot ? "/api/v3" : "/fapi/v1";
        var timestamp = await ServerTimeAsync(client, root + timePrefix + "/time", request.WorkspaceId,
            request.ExchangeConnectionId, cancellationToken);
        var path = request.MarketType == MarketType.Spot ? "/api/v3/account" : "/fapi/v2/account";
        var query = request.MarketType == MarketType.Spot
            ? $"omitZeroBalances=true&recvWindow=5000&timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}"
            : $"recvWindow=5000&timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}";
        var signature = Sign(credential.ApiSecret, query);
        using var message = new HttpRequestMessage(HttpMethod.Get, $"{root}{path}?{query}&signature={signature}");
        message.Headers.TryAddWithoutValidation("X-MBX-APIKEY", credential.ApiKey);
        using var response = await client.SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                await credentials.MarkDegradedAsync(request.WorkspaceId, request.ExchangeConnectionId, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                throw new TestnetRateLimitException(response.StatusCode, RetryAfter(response, DateTimeOffset.UtcNow));
            throw new HttpRequestException("Binance testnet hesap bakiyesi sorgulanamadı.", null, response.StatusCode);
        }
        var observedAt = DateTimeOffset.UtcNow;
        var snapshot = ParseAccountSnapshot(payload, request.MarketType, observedAt);
        if (request.MarketType == MarketType.Perpetual && request.FundingIncomeSince is { } since)
            snapshot = snapshot with
            {
                FundingIncome = await FetchFundingIncomeAsync(client, credential, root, request,
                    since.ToUniversalTime(), observedAt, cancellationToken)
            };
        TestnetAccountSnapshotPolicy.Canonicalize(snapshot);
        await credentials.MarkSuccessfulAsync(request.WorkspaceId, request.ExchangeConnectionId, cancellationToken);
        return snapshot;
    }

    private async Task<TestnetOrderResult> SendAsync(
        HttpClient client,
        ResolvedTestnetCredential credential,
        HttpMethod method,
        string url,
        string query,
        TestnetOrderRequest request,
        bool queryOnly,
        CancellationToken cancellationToken)
    {
        var signature = Sign(credential.ApiSecret, query);
        using var message = new HttpRequestMessage(method, $"{url}?{query}&signature={signature}");
        message.Headers.TryAddWithoutValidation("X-MBX-APIKEY", credential.ApiKey);
        using var response = await client.SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (queryOnly && IsOrderMissing(response.StatusCode, payload)) throw new TestnetOrderNotFoundException();
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                await credentials.MarkDegradedAsync(request.WorkspaceId, request.ExchangeConnectionId, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                throw new TestnetRateLimitException(response.StatusCode, RetryAfter(response, DateTimeOffset.UtcNow));
            throw new HttpRequestException("Binance testnet emir isteği başarısız oldu.", null, response.StatusCode);
        }
        return ParseResult(payload, request.ClientOrderId);
    }

    internal static string BuildOrderQuery(TestnetOrderRequest request, long timestamp)
    {
        var fields = new List<string>
        {
            $"symbol={Uri.EscapeDataString(request.Symbol)}",
            $"side={request.Side}",
            "type=MARKET",
            $"quantity={request.Quantity.ToString("G29", CultureInfo.InvariantCulture)}",
            $"newClientOrderId={Uri.EscapeDataString(request.ClientOrderId)}"
        };
        if (request.MarketType == MarketType.Spot) fields.Add("newOrderRespType=FULL");
        else
        {
            fields.Add("newOrderRespType=RESULT");
            if (request.ReduceOnly) fields.Add("reduceOnly=true");
        }
        fields.Add("recvWindow=5000");
        fields.Add($"timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}");
        return string.Join('&', fields);
    }

    internal static string BuildLookupQuery(string symbol, string clientOrderId, long timestamp) =>
        $"symbol={Uri.EscapeDataString(symbol)}&origClientOrderId={Uri.EscapeDataString(clientOrderId)}&recvWindow=5000&timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}";

    internal static string Sign(string secret, string query) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(query))).ToLowerInvariant();

    internal static TestnetOrderResult ParseResult(string payload, string fallbackClientOrderId)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var orderId = root.TryGetProperty("orderId", out var id) ? id.ToString() : throw new JsonException("Testnet orderId eksik.");
        var clientOrderId = String(root, "clientOrderId") ?? fallbackClientOrderId;
        var status = String(root, "status") ?? "UNKNOWN";
        var executed = Decimal(root, "executedQty") ?? throw new JsonException("Testnet executedQty eksik veya geçersiz.");
        var average = Decimal(root, "avgPrice");
        if ((!average.HasValue || average == 0) && Decimal(root, "cummulativeQuoteQty") is { } quote && executed > 0)
            average = quote / executed;
        IReadOnlyList<TestnetFillEvidence>? fills = null;
        if (root.TryGetProperty("fills", out var fillArray) && fillArray.ValueKind == JsonValueKind.Array)
            fills = ParseFills(fillArray, orderId);
        return new(orderId, clientOrderId, status, executed, average is > 0 ? average : null, DateTimeOffset.UtcNow, fills);
    }

    internal static string BuildTradeQuery(TestnetOrderRequest request, string exchangeOrderId, long timestamp) =>
        $"symbol={Uri.EscapeDataString(request.Symbol)}&orderId={Uri.EscapeDataString(exchangeOrderId)}&recvWindow=5000&timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}";

    internal static IReadOnlyList<TestnetFillEvidence> ParseFills(
        JsonElement array,
        string expectedOrderId,
        string? expectedSymbol = null,
        string? expectedSide = null)
    {
        if (array.ValueKind != JsonValueKind.Array) throw new JsonException("Testnet fill listesi geçersiz.");
        var fills = new List<TestnetFillEvidence>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new JsonException("Testnet fill kaydı geçersiz.");
            if (item.TryGetProperty("orderId", out var orderId) && !string.Equals(orderId.ToString(), expectedOrderId, StringComparison.Ordinal))
                throw new JsonException("Testnet fill orderId eşleşmiyor.");
            if (expectedSymbol is not null && item.TryGetProperty("symbol", out var symbol) &&
                !string.Equals(symbol.GetString(), expectedSymbol, StringComparison.Ordinal))
                throw new JsonException("Testnet fill sembolü eşleşmiyor.");
            if (expectedSide is not null && item.TryGetProperty("side", out var side) &&
                !string.Equals(side.GetString(), expectedSide, StringComparison.Ordinal))
                throw new JsonException("Testnet fill yönü eşleşmiyor.");
            if (expectedSide is not null && item.TryGetProperty("isBuyer", out var buyer) &&
                buyer.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                buyer.GetBoolean() != string.Equals(expectedSide, "BUY", StringComparison.Ordinal))
                throw new JsonException("Testnet fill alış/satış yönü eşleşmiyor.");
            var tradeId = item.TryGetProperty("tradeId", out var spotTradeId) ? spotTradeId.ToString() :
                item.TryGetProperty("id", out var accountTradeId) ? accountTradeId.ToString() : string.Empty;
            var quantity = Decimal(item, "qty") ?? throw new JsonException("Testnet fill miktarı eksik.");
            var price = Decimal(item, "price") ?? throw new JsonException("Testnet fill fiyatı eksik.");
            var quote = Decimal(item, "quoteQty") ?? quantity * price;
            var commission = Decimal(item, "commission") ?? throw new JsonException("Testnet fill komisyonu eksik.");
            var commissionAsset = String(item, "commissionAsset") ?? throw new JsonException("Testnet fill komisyon varlığı eksik.");
            fills.Add(new TestnetFillEvidence(tradeId, quantity, price, quote, commission,
                commissionAsset.Trim().ToUpperInvariant(), Decimal(item, "realizedPnl")));
        }
        return fills;
    }

    internal static TestnetAccountSnapshot ParseAccountSnapshot(
        string payload,
        MarketType marketType,
        DateTimeOffset observedAt)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Testnet hesap yanıtı geçersiz.");
        var balancesName = marketType == MarketType.Spot ? "balances" : "assets";
        if (!root.TryGetProperty(balancesName, out var balances) || balances.ValueKind != JsonValueKind.Array)
            throw new JsonException("Testnet hesap bakiyeleri eksik.");
        var assets = new List<TestnetAssetBalance>();
        foreach (var item in balances.EnumerateArray())
        {
            var asset = String(item, "asset") ?? throw new JsonException("Testnet bakiye varlığı eksik.");
            decimal wallet;
            decimal available;
            if (marketType == MarketType.Spot)
            {
                var free = Decimal(item, "free") ?? throw new JsonException("Testnet serbest bakiye eksik.");
                var locked = Decimal(item, "locked") ?? throw new JsonException("Testnet kilitli bakiye eksik.");
                wallet = checked(free + locked);
                available = free;
            }
            else
            {
                wallet = Decimal(item, "walletBalance") ?? throw new JsonException("Testnet cüzdan bakiyesi eksik.");
                available = Decimal(item, "availableBalance") ?? throw new JsonException("Testnet kullanılabilir bakiye eksik.");
            }
            assets.Add(new(asset, wallet, available));
        }

        var positions = new List<TestnetPositionBalance>();
        if (marketType == MarketType.Perpetual)
        {
            if (!root.TryGetProperty("positions", out var values) || values.ValueKind != JsonValueKind.Array)
                throw new JsonException("Testnet futures pozisyonları eksik.");
            foreach (var item in values.EnumerateArray())
                positions.Add(new(
                    String(item, "symbol") ?? throw new JsonException("Testnet pozisyon sembolü eksik."),
                    Decimal(item, "positionAmt") ?? throw new JsonException("Testnet pozisyon miktarı eksik.")));
        }
        var multiAssetsMargin = marketType == MarketType.Perpetual &&
                                root.TryGetProperty("multiAssetsMargin", out var multi) &&
                                multi.ValueKind is JsonValueKind.True or JsonValueKind.False && multi.GetBoolean();
        return new(assets, positions, observedAt, multiAssetsMargin);
    }

    internal static IReadOnlyList<TestnetIncomeEvidence> ParseFundingIncome(
        string payload,
        DateTimeOffset minimum,
        DateTimeOffset maximum)
    {
        using var document = JsonDocument.Parse(payload);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Testnet funding gelir yanıtı geçersiz.");
        var values = new List<TestnetIncomeEvidence>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (!string.Equals(String(item, "incomeType"), "FUNDING_FEE", StringComparison.Ordinal))
                throw new JsonException("Testnet funding yanıtında beklenmeyen gelir türü var.");
            var id = item.TryGetProperty("tranId", out var transactionId)
                ? transactionId.ToString()
                : throw new JsonException("Testnet funding işlem kimliği eksik.");
            var income = Decimal(item, "income") ?? throw new JsonException("Testnet funding tutarı eksik.");
            var asset = String(item, "asset") ?? throw new JsonException("Testnet funding varlığı eksik.");
            if (!item.TryGetProperty("time", out var timeValue) || !timeValue.TryGetInt64(out var milliseconds))
                throw new JsonException("Testnet funding zamanı eksik.");
            var time = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            if (time < minimum || time > maximum)
                throw new JsonException("Testnet funding zamanı istek aralığı dışında.");
            values.Add(new(id, income, asset, time));
        }
        return TestnetAccountSnapshotPolicy.CanonicalizeFunding(values).Evidence;
    }

    private async Task<IReadOnlyList<TestnetIncomeEvidence>> FetchFundingIncomeAsync(
        HttpClient client,
        ResolvedTestnetCredential credential,
        string root,
        TestnetAccountRequest request,
        DateTimeOffset since,
        DateTimeOffset until,
        CancellationToken cancellationToken)
    {
        if (since > until) throw new ArgumentException("Funding başlangıç zamanı gözlem zamanından sonra olamaz.");
        if (since < until.AddMonths(-3))
            throw new InvalidOperationException("Binance futures funding kanıtı üç aylık saklama sınırının dışına taştı.");
        var values = new Dictionary<string, TestnetIncomeEvidence>(StringComparer.Ordinal);
        var windowStart = since;
        while (windowStart <= until)
        {
            var windowEnd = windowStart.AddDays(7) < until ? windowStart.AddDays(7).AddMilliseconds(-1) : until;
            for (var page = 1; page <= 100; page++)
            {
                var timestamp = await ServerTimeAsync(client, root + "/fapi/v1/time", request.WorkspaceId,
                    request.ExchangeConnectionId, cancellationToken);
                var query = $"incomeType=FUNDING_FEE&startTime={windowStart.ToUnixTimeMilliseconds()}&endTime={windowEnd.ToUnixTimeMilliseconds()}&page={page}&limit=1000&recvWindow=5000&timestamp={timestamp}";
                var signature = Sign(credential.ApiSecret, query);
                using var message = new HttpRequestMessage(HttpMethod.Get,
                    $"{root}/fapi/v1/income?{query}&signature={signature}");
                message.Headers.TryAddWithoutValidation("X-MBX-APIKEY", credential.ApiKey);
                using var response = await client.SendAsync(message, cancellationToken);
                var payload = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                        await credentials.MarkDegradedAsync(request.WorkspaceId, request.ExchangeConnectionId, CancellationToken.None);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                        throw new TestnetRateLimitException(response.StatusCode, RetryAfter(response, DateTimeOffset.UtcNow));
                    throw new HttpRequestException("Binance testnet funding geliri sorgulanamadı.", null, response.StatusCode);
                }
                var pageValues = ParseFundingIncome(payload, windowStart, windowEnd);
                foreach (var value in pageValues)
                {
                    if (values.TryGetValue(value.TransactionId, out var existing) && existing != value)
                        throw new JsonException("Testnet funding işlem kimliği çelişkili.");
                    values[value.TransactionId] = value;
                }
                if (pageValues.Count < 1000) break;
                if (page == 100) throw new JsonException("Testnet funding sayfalama sınırı aşıldı.");
            }
            if (windowEnd >= until) break;
            windowStart = windowEnd.AddMilliseconds(1);
        }
        return TestnetAccountSnapshotPolicy.CanonicalizeFunding(values.Values).Evidence;
    }

    private async Task<TestnetOrderResult> EnsureFillEvidenceAsync(
        HttpClient client,
        ResolvedTestnetCredential credential,
        string root,
        long timestamp,
        TestnetOrderRequest request,
        TestnetOrderResult result,
        CancellationToken cancellationToken)
    {
        if (result.ExecutedQuantity <= 0) return result with { Fills = [] };
        if (TestnetFillEvidencePolicy.Evaluate(result).Valid) return result;
        if (!long.TryParse(result.ExchangeOrderId, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new JsonException("Testnet orderId fill sorgusu için geçersiz.");

        var prefix = request.MarketType == MarketType.Spot ? "/api/v3" : "/fapi/v1";
        var path = request.MarketType == MarketType.Spot ? "/myTrades" : "/userTrades";
        var query = BuildTradeQuery(request, result.ExchangeOrderId, timestamp);
        var signature = Sign(credential.ApiSecret, query);
        using var message = new HttpRequestMessage(HttpMethod.Get, $"{root}{prefix}{path}?{query}&signature={signature}");
        message.Headers.TryAddWithoutValidation("X-MBX-APIKEY", credential.ApiKey);
        using var response = await client.SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                await credentials.MarkDegradedAsync(request.WorkspaceId, request.ExchangeConnectionId, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
                throw new TestnetRateLimitException(response.StatusCode, RetryAfter(response, DateTimeOffset.UtcNow));
            throw new HttpRequestException("Binance testnet fill kanıtı sorgusu başarısız oldu.", null, response.StatusCode);
        }
        using var document = JsonDocument.Parse(payload);
        return result with { Fills = ParseFills(document.RootElement, result.ExchangeOrderId, request.Symbol, request.Side) };
    }

    private async Task<(string Root, string Path, long Timestamp)> EndpointAsync(
        HttpClient client, TestnetOrderRequest request, bool query, CancellationToken cancellationToken)
    {
        var root = request.MarketType == MarketType.Spot ? "https://testnet.binance.vision" : "https://testnet.binancefuture.com";
        var prefix = request.MarketType == MarketType.Spot ? "/api/v3" : "/fapi/v1";
        var timestamp = await ServerTimeAsync(client, root + prefix + "/time", request.WorkspaceId,
            request.ExchangeConnectionId, cancellationToken);
        return (root, prefix + "/order", timestamp);
    }

    private async Task<long> ServerTimeAsync(
        HttpClient client,
        string url,
        Guid workspaceId,
        Guid connectionId,
        CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode == 418)
        {
            await credentials.MarkDegradedAsync(workspaceId, connectionId, CancellationToken.None);
            throw new TestnetRateLimitException(response.StatusCode, RetryAfter(response, DateTimeOffset.UtcNow));
        }
        response.EnsureSuccessStatusCode();
        using var time = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        return time.RootElement.GetProperty("serverTime").GetInt64();
    }

    private static void Validate(TestnetOrderRequest request)
    {
        if (request.WorkspaceId == Guid.Empty || request.ExchangeConnectionId == Guid.Empty) throw new ArgumentException("Workspace ve testnet bağlantısı zorunludur.");
        if (request.ClientOrderId.Length is < 3 or > 36 || !request.ClientOrderId.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Testnet client order kimliği geçersiz.");
        if (request.Symbol.Length is < 5 or > 32 || !request.Symbol.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Testnet sembolü geçersiz.");
        if (request.Side is not ("BUY" or "SELL")) throw new ArgumentException("Testnet emir yönü geçersiz.");
        if (request.Quantity <= 0) throw new ArgumentOutOfRangeException(nameof(request.Quantity));
        if (request.MarketType == MarketType.Spot && request.ReduceOnly) throw new InvalidOperationException("Spot emrinde reduce-only kullanılamaz.");
    }

    private static string? String(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static decimal? Decimal(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) ? number : null;
    }
    private static bool IsOrderMissing(HttpStatusCode statusCode, string payload)
    {
        if (statusCode != HttpStatusCode.BadRequest) return false;
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number &&
                code.TryGetInt32(out var number) && number == -2013;
        }
        catch (JsonException) { return false; }
    }

    internal static TimeSpan RetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        var value = response.Headers.RetryAfter;
        var delay = value?.Delta ?? (value?.Date is { } date ? date - now : TimeSpan.FromSeconds(60));
        return TimeSpan.FromSeconds(Math.Clamp(Math.Ceiling(delay.TotalSeconds), 1, 3600));
    }

    private sealed class TestnetOrderNotFoundException : Exception;
}
