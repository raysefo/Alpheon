using System.Data;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class ExchangeConnectionService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IHttpClientFactory httpClientFactory,
    IDataProtectionProvider dataProtection,
    IEntitlementService entitlements,
    IAuditWriter audit) : IExchangeConnectionService
{
    public const string HttpClientName = "BinanceTestnet";

    public async Task<ExchangeConnectionSummary> ConnectTestnetAsync(ConnectExchangeTestnetCommand command, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(command.Provider, "BINANCE", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Bu sürümde yalnız Binance testnet destekleniyor.", nameof(command.Provider));
        ValidateCredential(command.ApiKey, nameof(command.ApiKey), 256);
        ValidateCredential(command.ApiSecret, nameof(command.ApiSecret), 1024);
        await entitlements.RequireFeatureAsync(command.WorkspaceId, PlanFeature.ExchangeTestnet, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, ownerOrAdmin: true, cancellationToken);
        await RequireTwoFactorAsync(db, command.UserId, cancellationToken);
        var capabilities = await ValidateCredentialsAsync(command.MarketType, command.ApiKey, command.ApiSecret, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var executionStrategy = db.Database.CreateExecutionStrategy();
        var connection = await executionStrategy.ExecuteAsync(() =>
            PersistConnectionAsync(command, capabilities, now, cancellationToken));
        await audit.WriteAsync(command.WorkspaceId, command.UserId, "exchange.testnet.connected", $"exchange-connection:{connection.Id:N}", new { provider = "BINANCE", command.MarketType, capabilities }, cancellationToken);
        return Map(connection, command.MarketType);
    }

    private async Task<ExchangeConnection> PersistConnectionAsync(
        ConnectExchangeTestnetCommand command,
        string[] capabilities,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (!await EntitlementService.FeatureAccessQuery(db, command.WorkspaceId, PlanFeature.ExchangeTestnet, DateTimeOffset.UtcNow).AnyAsync(cancellationToken))
            throw new PlanFeatureRequiredException(PlanFeature.ExchangeTestnet);
        await RequireMembershipAsync(db, command.WorkspaceId, command.UserId, ownerOrAdmin: true, cancellationToken);
        await RequireTwoFactorAsync(db, command.UserId, cancellationToken);
        var existing = await db.ExchangeConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Provider == "BINANCE" && x.Environment == ExchangeEnvironment.Testnet && x.RevokedAt == null, cancellationToken);
        WorkspaceSecret secret;
        if (existing is not null)
        {
            var oldId = ParseSecretId(existing.VaultSecretReference);
            var old = await db.WorkspaceSecrets.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.WorkspaceId == command.WorkspaceId && x.Id == oldId, cancellationToken);
            if (old is not null) old.RevokedAt = now;
        }
        secret = new WorkspaceSecret
        {
            WorkspaceId = command.WorkspaceId,
            Purpose = $"exchange:binance:testnet:{command.MarketType}",
            ProtectedValue = Protector(command.WorkspaceId).Protect(JsonSerializer.Serialize(new Credential(command.ApiKey.Trim(), command.ApiSecret.Trim())))
        };
        db.WorkspaceSecrets.Add(secret);
        var connection = existing ?? new ExchangeConnection
        {
            WorkspaceId = command.WorkspaceId, Provider = "BINANCE", AccountLabel = ValidateLabel(command.AccountLabel),
            Environment = ExchangeEnvironment.Testnet, VaultSecretReference = string.Empty, GrantedCapabilitiesJson = "[]"
        };
        connection.AccountLabel = ValidateLabel(command.AccountLabel);
        connection.VaultSecretReference = $"db:{secret.Id:N}";
        connection.GrantedCapabilitiesJson = JsonSerializer.Serialize(capabilities);
        connection.HealthState = ExchangeHealthState.Healthy;
        connection.LastValidatedAt = connection.LastSuccessfulCallAt = now;
        connection.RevokedAt = null;
        connection.UpdatedAt = now;
        if (existing is null) db.ExchangeConnections.Add(connection);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return connection;
    }

    public async Task<IReadOnlyList<ExchangeConnectionSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: false, cancellationToken);
        var connections = await db.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.RevokedAt == null).OrderBy(x => x.Provider).ToListAsync(cancellationToken);
        return connections.Select(x => MarketFromCapabilities(x.GrantedCapabilitiesJson) is { } market
            ? Map(x, market)
            : new ExchangeConnectionSummary(x.Id, x.Provider, x.AccountLabel, x.Environment,
                (MarketType)(-1), ExchangeHealthState.Error, x.LastValidatedAt, x.LastSuccessfulCallAt, [])).ToList();
    }

    public async Task<ExchangeConnectionSummary> ValidateAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.ExchangeTestnet, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: true, cancellationToken);
        await RequireTwoFactorAsync(db, userId, cancellationToken);
        var connection = await db.ExchangeConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == connectionId && x.RevokedAt == null, cancellationToken)
            ?? throw new KeyNotFoundException("Borsa bağlantısı bulunamadı.");
        MarketType market;
        var expectedCapabilities = connection.GrantedCapabilitiesJson;
        var expectedSecret = connection.VaultSecretReference;
        var expectedValidation = connection.LastValidatedAt;
        IQueryable<ExchangeConnection> Unchanged()
        {
            var allowedWorkspaces = EntitlementService.FeatureAccessQuery(db, workspaceId, PlanFeature.ExchangeTestnet, DateTimeOffset.UtcNow);
            return db.ExchangeConnections.IgnoreQueryFilters().Where(x =>
            x.WorkspaceId == workspaceId && x.Id == connectionId && x.RevokedAt == null &&
            x.VaultSecretReference == expectedSecret && x.LastValidatedAt == expectedValidation &&
            x.GrantedCapabilitiesJson == expectedCapabilities &&
            db.WorkspaceMemberships.IgnoreQueryFilters().Any(m => m.WorkspaceId == workspaceId &&
                m.UserId == userId && m.IsActive && (m.Role == WorkspaceRole.Owner || m.Role == WorkspaceRole.Admin)) &&
            db.Users.IgnoreQueryFilters().Any(u => u.Id == userId && u.TwoFactorEnabled) &&
            allowedWorkspaces.Contains(x.WorkspaceId));
        }
        DateTimeOffset NextValidationTime()
        {
            var now = DateTimeOffset.UtcNow;
            return expectedValidation is { } previous && now <= previous ? previous.AddTicks(1) : now;
        }
        string[] capabilities;
        try
        {
            market = MarketFromCapabilities(expectedCapabilities)
                ?? throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.MarketUnverified);
            var secret = await ReadSecretAsync(db, workspaceId, connection.VaultSecretReference, cancellationToken);
            capabilities = await ValidateCredentialsAsync(market, secret.ApiKey, secret.ApiSecret, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            var health = ValidationFailureHealth(error);
            var failedAt = NextValidationTime();
            var changed = await Unchanged().ExecuteUpdateAsync(s => s
                .SetProperty(x => x.HealthState, health)
                .SetProperty(x => x.LastValidatedAt, failedAt), cancellationToken);
            if (changed != 1) throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.ConnectionChanged);
            throw;
        }
        var validatedAt = NextValidationTime();
        var capabilitiesJson = JsonSerializer.Serialize(capabilities);
        var updated = await Unchanged().ExecuteUpdateAsync(s => s
            .SetProperty(x => x.HealthState, ExchangeHealthState.Healthy)
            .SetProperty(x => x.LastValidatedAt, validatedAt)
            .SetProperty(x => x.LastSuccessfulCallAt, validatedAt)
            .SetProperty(x => x.GrantedCapabilitiesJson, capabilitiesJson), cancellationToken);
        if (updated != 1) throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.ConnectionChanged);
        connection.HealthState = ExchangeHealthState.Healthy;
        connection.LastValidatedAt = connection.LastSuccessfulCallAt = validatedAt;
        connection.GrantedCapabilitiesJson = capabilitiesJson;
        await audit.WriteAsync(workspaceId, userId, "exchange.testnet.validated", $"exchange-connection:{connection.Id:N}", cancellationToken: cancellationToken);
        return Map(connection, market);
    }

    public async Task RevokeAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: true, cancellationToken);
        var connection = await db.ExchangeConnections.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == connectionId && x.RevokedAt == null, cancellationToken);
        if (connection is null) return;
        var secretId = ParseSecretId(connection.VaultSecretReference);
        var secret = await db.WorkspaceSecrets.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == secretId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        if (secret is not null) secret.RevokedAt = now;
        connection.RevokedAt = now;
        connection.HealthState = ExchangeHealthState.Revoked;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "exchange.testnet.revoked", $"exchange-connection:{connection.Id:N}", cancellationToken: cancellationToken);
    }

    internal async Task<string[]> ValidateCredentialsAsync(MarketType market, string apiKey, string apiSecret, CancellationToken cancellationToken)
    {
        if (market is not (MarketType.Spot or MarketType.Perpetual))
            throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.MarketUnsupported);
        var client = httpClientFactory.CreateClient(HttpClientName);
        var root = market == MarketType.Spot ? "https://testnet.binance.vision" : "https://testnet.binancefuture.com";
        var timePath = market == MarketType.Spot ? "/api/v3/time" : "/fapi/v1/time";
        var accountPath = market == MarketType.Spot ? "/api/v3/account" : "/fapi/v1/accountConfig";
        using var timeResponse = await client.GetAsync(root + timePath, cancellationToken);
        timeResponse.EnsureSuccessStatusCode();
        using var timeJson = JsonDocument.Parse(await timeResponse.Content.ReadAsStreamAsync(cancellationToken));
        var timestamp = timeJson.RootElement.GetProperty("serverTime").GetInt64();
        var query = $"recvWindow=5000&timestamp={timestamp.ToString(CultureInfo.InvariantCulture)}";
        var signature = CreateSignature(apiSecret, query);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{root}{accountPath}?{query}&signature={signature}");
        request.Headers.TryAddWithoutValidation("X-MBX-APIKEY", apiKey.Trim());
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new ExchangeConnectionFailure(
            (int)response.StatusCode >= 500 || (int)response.StatusCode is 418 or 429
                ? ExchangeConnectionFailureCode.ProviderUnavailable : ExchangeConnectionFailureCode.CredentialsRejected);
        using var account = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken), new JsonDocumentOptions { MaxDepth = 64 });
        if (account.RootElement.ValueKind != JsonValueKind.Object ||
            !account.RootElement.TryGetProperty("canTrade", out var trade) ||
            trade.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !account.RootElement.TryGetProperty("canWithdraw", out var withdraw) ||
            withdraw.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.PermissionsUnverified);
        var canTrade = trade.ValueKind == JsonValueKind.True;
        if (!canTrade) throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.TradePermissionMissing);
        var canWithdraw = withdraw.ValueKind == JsonValueKind.True;
        // This is an account flag, not the API key's enableWithdrawals permission.
        // Spot Test Network has virtual assets only, no external transfers and no /sapi.
        // Its account flag may be true; do not infer real withdrawal access from it.
        // Both hosts above are fixed testnet endpoints; Futures retains its existing gate.
        if (canWithdraw && market == MarketType.Perpetual)
            throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.WithdrawalPermissionPresent);
        if (market == MarketType.Perpetual)
        {
            using var modeRequest = new HttpRequestMessage(HttpMethod.Get, $"{root}/fapi/v1/positionSide/dual?{query}&signature={signature}");
            modeRequest.Headers.TryAddWithoutValidation("X-MBX-APIKEY", apiKey.Trim());
            using var modeResponse = await client.SendAsync(modeRequest, cancellationToken);
            if (!modeResponse.IsSuccessStatusCode) throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.PositionModeUnverified);
            using var mode = JsonDocument.Parse(await modeResponse.Content.ReadAsStreamAsync(cancellationToken));
            if (mode.RootElement.ValueKind != JsonValueKind.Object ||
                !mode.RootElement.TryGetProperty("dualSidePosition", out var dual) ||
                dual.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.PositionModeUnverified);
            if (dual.ValueKind == JsonValueKind.True)
                throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.OneWayModeRequired);
        }
        return market == MarketType.Spot
            ? ["ACCOUNT_READ", "TESTNET_TRADE", canWithdraw ? "ACCOUNT_WITHDRAW_FLAG_TRUE" : "ACCOUNT_WITHDRAW_DISABLED", "TESTNET_EXTERNAL_TRANSFERS_UNSUPPORTED", "SPOT"]
            : ["ACCOUNT_READ", "TESTNET_TRADE", "ACCOUNT_TRANSFER_OUT_DISABLED", "PERPETUAL", "ONE_WAY_MODE"];
    }

    internal static string CreateSignature(string apiSecret, string query) =>
        Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(apiSecret.Trim()),
            Encoding.UTF8.GetBytes(query))).ToLowerInvariant();

    internal static ExchangeHealthState ValidationFailureHealth(Exception error) => error switch
    {
        ExchangeConnectionFailure { Code: ExchangeConnectionFailureCode.ProviderUnavailable } => ExchangeHealthState.Degraded,
        ExchangeConnectionFailure { Code: ExchangeConnectionFailureCode.CredentialsRejected or
            ExchangeConnectionFailureCode.TradePermissionMissing or ExchangeConnectionFailureCode.WithdrawalPermissionPresent or
            ExchangeConnectionFailureCode.OneWayModeRequired } => ExchangeHealthState.InvalidPermissions,
        HttpRequestException or OperationCanceledException or TimeoutException => ExchangeHealthState.Degraded,
        _ => ExchangeHealthState.Error
    };

    private IDataProtector Protector(Guid workspaceId) => dataProtection.CreateProtector("Alpheon.ExchangeCredentials.v1", workspaceId.ToString("N"));
    private async Task<Credential> ReadSecretAsync(ApplicationDbContext db, Guid workspaceId, string reference, CancellationToken cancellationToken)
    {
        var id = ParseSecretId(reference);
        var secret = await db.WorkspaceSecrets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == id && x.RevokedAt == null, cancellationToken)
            ?? throw new InvalidOperationException("Borsa secret kaydı bulunamadı veya iptal edilmiş.");
        return JsonSerializer.Deserialize<Credential>(Protector(workspaceId).Unprotect(secret.ProtectedValue))
            ?? throw new InvalidOperationException("Borsa secret kaydı çözülemedi.");
    }
    private static Guid ParseSecretId(string reference) => reference.StartsWith("db:", StringComparison.Ordinal) && Guid.TryParseExact(reference[3..], "N", out var id) ? id : throw new InvalidOperationException("Borsa secret referansı geçersiz.");
    private static void ValidateCredential(string value, string name, int max) { if (string.IsNullOrWhiteSpace(value) || value.Length > max || value.Any(char.IsWhiteSpace)) throw new ArgumentException("Testnet kimlik bilgisi geçersiz.", name); }
    private static string ValidateLabel(string value) { var label = value.Trim(); return label.Length is >= 3 and <= 96 ? label : throw new ArgumentOutOfRangeException(nameof(value), "Hesap etiketi 3 ile 96 karakter arasında olmalıdır."); }
    internal static void RequireTradingMarket(string capabilitiesJson, MarketType market)
    {
        if (market is not (MarketType.Spot or MarketType.Perpetual) ||
            MarketFromCapabilities(capabilitiesJson) != market)
            throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.MarketUnverified);
        var capabilities = JsonSerializer.Deserialize<string[]>(capabilitiesJson)!;
        if (!capabilities.Contains("TESTNET_TRADE", StringComparer.Ordinal))
            throw new ExchangeConnectionFailure(ExchangeConnectionFailureCode.TradePermissionMissing);
    }

    internal static MarketType? MarketFromCapabilities(string capabilitiesJson)
    {
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(capabilitiesJson);
            if (values is null || values.Any(string.IsNullOrWhiteSpace)) return null;
            var spot = values.Count(x => x == "SPOT");
            var perpetual = values.Count(x => x == "PERPETUAL");
            return (spot, perpetual) switch
            {
                (1, 0) => MarketType.Spot,
                (0, 1) => MarketType.Perpetual,
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }
    private static ExchangeConnectionSummary Map(ExchangeConnection item, MarketType market) => new(item.Id, item.Provider, item.AccountLabel, item.Environment, market, item.HealthState, item.LastValidatedAt, item.LastSuccessfulCallAt, JsonSerializer.Deserialize<string[]>(item.GrantedCapabilitiesJson) ?? []);
    private static async Task RequireMembershipAsync(ApplicationDbContext db, Guid workspaceId, string userId, bool ownerOrAdmin, CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive).Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (role is null || ownerOrAdmin && role is not (WorkspaceRole.Owner or WorkspaceRole.Admin)) throw new UnauthorizedAccessException("Borsa bağlantısı için yönetici yetkisi gerekli.");
    }
    private static async Task RequireTwoFactorAsync(ApplicationDbContext db, string userId, CancellationToken cancellationToken)
    {
        var enabled = await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId)
            .Select(user => (bool?)user.TwoFactorEnabled).SingleOrDefaultAsync(cancellationToken);
        if (enabled is null) throw new UnauthorizedAccessException("Kullanıcı hesabı bulunamadı.");
        AccountSecurityPolicy.RequireTwoFactor(enabled.Value);
    }
    private sealed record Credential(string ApiKey, string ApiSecret);
}
