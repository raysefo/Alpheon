using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed partial class TelegramIntegrationService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    IDataProtectionProvider dataProtection,
    IHttpClientFactory httpClientFactory,
    IOptions<PythonEngineOptions> engineOptions,
    IAuditWriter audit) : ITelegramIntegrationService
{
    public const string HttpClientName = "AlpheonTelegramBot";
    private readonly TelegramOptions _options = engineOptions.Value.Telegram;
    private readonly IDataProtector _identityProtector = dataProtection.CreateProtector("Alpheon.Telegram.Identity.v1");
    private readonly IDataProtector _payloadProtector = dataProtection.CreateProtector("Alpheon.Telegram.Payload.v1");

    public async Task<TelegramLinkResult> CreateLinkIntentAsync(
        Guid workspaceId,
        string userId,
        string? returnPath = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: true, cancellationToken);
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.Telegram, cancellationToken);
        ValidateBotUsername();

        var now = DateTimeOffset.UtcNow;
        var pending = await db.TelegramLinkIntents.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.ConsumedAt == null && x.CancelledAt == null && x.ExpiresAt > now)
            .ToListAsync(cancellationToken);
        foreach (var item in pending) item.CancelledAt = now;

        var rawToken = CreateToken();
        var intent = new TelegramLinkIntent
        {
            WorkspaceId = workspaceId,
            RequestedByUserId = userId,
            TokenHash = Hash(rawToken),
            ExpiresAt = now.AddMinutes(10),
            ReturnPath = NormalizeReturnPath(returnPath)
        };
        db.TelegramLinkIntents.Add(intent);
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "telegram.link-intent.created", $"telegram-link:{intent.Id:N}",
            new { intent.ExpiresAt }, cancellationToken);
        return new(new Uri($"https://t.me/{_options.BotUsername.TrimStart('@')}?start={rawToken}"), intent.ExpiresAt);
    }

    public async Task<TelegramConnectionStatus> GetStatusAsync(
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: false, cancellationToken);
        var connection = await db.TelegramConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, cancellationToken);
        if (connection is null) return EmptyStatus();

        var entitled = await entitlements.HasFeatureAsync(workspaceId, PlanFeature.Telegram, cancellationToken);
        if (ReconcilePlanState(connection, entitled))
            await db.SaveChangesAsync(cancellationToken);
        return Map(connection, userId, entitled);
    }

    public async Task ConfirmAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: true, cancellationToken);
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.Telegram, cancellationToken);
        var connection = await db.TelegramConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new InvalidOperationException("Onaylanacak Telegram bağlantısı bulunamadı.");
        if (connection.LinkedByUserId != userId)
            throw new UnauthorizedAccessException("Bağlantıyı yalnız eşleştirme kodunu oluşturan kullanıcı onaylayabilir.");
        if (connection.State != TelegramConnectionState.PendingConfirmation)
            throw new InvalidOperationException("Telegram bağlantısı onay beklemiyor.");
        connection.State = TelegramConnectionState.Active;
        connection.ConfirmedAt = connection.LastVerifiedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "telegram.connection.confirmed", $"telegram-connection:{connection.Id:N}",
            cancellationToken: cancellationToken);
    }

    public async Task<Guid> QueueTestAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: true, cancellationToken);
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.Telegram, cancellationToken);
        var connection = await db.TelegramConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new InvalidOperationException("Telegram bağlantısı bulunamadı.");
        ReconcilePlanState(connection, entitled: true);
        if (connection.State != TelegramConnectionState.Active)
            throw new InvalidOperationException("Test mesajı için Telegram bağlantısını önce onaylayın.");

        var delivery = new TelegramDelivery
        {
            WorkspaceId = workspaceId,
            EventKey = $"telegram-test:{Guid.NewGuid():N}",
            NotificationKind = "telegram_test",
            ProtectedPayload = _payloadProtector.Protect(JsonSerializer.Serialize(new
            {
                text = "Alpheon Telegram bağlantınız çalışıyor. Bu bir test bildirimidir."
            }))
        };
        db.TelegramDeliveries.Add(delivery);
        await db.SaveChangesAsync(cancellationToken);
        await audit.WriteAsync(workspaceId, userId, "telegram.test.queued", $"telegram-delivery:{delivery.Id:N}",
            cancellationToken: cancellationToken);
        return delivery.Id;
    }

    public async Task<TelegramTestDeliveryStatus?> GetTestDeliveryStatusAsync(
        Guid workspaceId, string userId, Guid deliveryId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: false, cancellationToken);
        var delivery = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Id == deliveryId && x.NotificationKind == "telegram_test")
            .Select(x => new TelegramTestDeliveryStatus(x.State, x.DeliveredAt, x.LastErrorCode))
            .SingleOrDefaultAsync(cancellationToken);
        return delivery;
    }

    public async Task<bool> QueueEventAsync(
        Guid workspaceId,
        string eventKey,
        string notificationKind,
        string message,
        CancellationToken cancellationToken = default,
        TelegramRecipient? recipient = null)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));
        if (string.IsNullOrWhiteSpace(eventKey) || eventKey.Length > 160)
            throw new ArgumentOutOfRangeException(nameof(eventKey), "Olay anahtarı 1 ile 160 karakter arasında olmalıdır.");
        if (!NotificationPreferenceKeys.Defaults.ContainsKey(notificationKind))
            throw new ArgumentOutOfRangeException(nameof(notificationKind), "Desteklenmeyen bildirim türü.");
        var safeMessage = message.Trim();
        if (safeMessage.Length is < 1 or > 3500)
            throw new ArgumentOutOfRangeException(nameof(message), "Bildirim metni 1 ile 3500 karakter arasında olmalıdır.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var connected = await db.TelegramConnections.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.WorkspaceId == workspaceId && x.State != TelegramConnectionState.Revoked, cancellationToken);
        if (!connected) return false;
        if (await db.TelegramDeliveries.IgnoreQueryFilters()
            .AnyAsync(x => x.WorkspaceId == workspaceId && x.EventKey == eventKey, cancellationToken)) return false;
        db.TelegramDeliveries.Add(new TelegramDelivery
        {
            WorkspaceId = workspaceId,
            EventKey = eventKey,
            NotificationKind = notificationKind,
            RecipientConnectionId = recipient?.ConnectionId,
            RecipientConfirmedAt = recipient?.ConfirmedAt,
            RecipientUserId = recipient?.UserId,
            ProtectedPayload = _payloadProtector.Protect(JsonSerializer.Serialize(new { text = safeMessage }))
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(x => x.WorkspaceId == workspaceId && x.EventKey == eventKey, cancellationToken))
                return false;
            throw;
        }
    }

    public async Task DisconnectAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = strategyDb.Database.CreateExecutionStrategy();
        var connectionId = await executionStrategy.ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await RequireMembershipAsync(db, workspaceId, userId, ownerOrAdmin: true, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            // Match webhook lock order: intents before connection. A code issued
            // before disconnection must not recreate a pending connection later.
            var intents = await db.TelegramLinkIntents.IgnoreQueryFilters()
                .Where(x => x.WorkspaceId == workspaceId && x.ConsumedAt == null && x.CancelledAt == null)
                .ToListAsync(cancellationToken);
            foreach (var intent in intents) intent.CancelledAt = now;
            var connection = await db.TelegramConnections.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId, cancellationToken);
            if (connection is not null)
            {
                connection.State = TelegramConnectionState.Revoked;
                connection.RevokedAt = now;
            }
            var deliveries = await db.TelegramDeliveries.IgnoreQueryFilters()
                .Where(x => x.WorkspaceId == workspaceId &&
                    (x.State == TelegramDeliveryState.Pending || x.State == TelegramDeliveryState.RetryScheduled))
                .ToListAsync(cancellationToken);
            foreach (var delivery in deliveries) delivery.State = TelegramDeliveryState.Cancelled;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return connection?.Id;
        });
        await audit.WriteAsync(workspaceId, userId, "telegram.connection.revoked",
            connectionId is { } id ? $"telegram-connection:{id:N}" : $"telegram-workspace:{workspaceId:N}",
            cancellationToken: cancellationToken);
    }

    public async Task<TelegramWebhookResult> ProcessWebhookAsync(string payload, CancellationToken cancellationToken = default)
    {
        if (Encoding.UTF8.GetByteCount(payload) > 64 * 1024) return new(false, "payload_too_large");
        JsonDocument parsedDocument;
        try { parsedDocument = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException) { return new(false, "invalid_json"); }
        using var document = parsedDocument;
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("update_id", out var updateElement) ||
            updateElement.ValueKind != JsonValueKind.Number || !updateElement.TryGetInt64(out var updateId))
            return new(false, "missing_update_id");
        var payloadHash = Hash(payload);
        var parsed = ParseStart(root);
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = strategyDb.Database.CreateExecutionStrategy();
        var processed = await executionStrategy.ExecuteAsync(() =>
            ProcessWebhookTransactionAsync(updateId, payloadHash, parsed, cancellationToken));
        if (processed.AuditWorkspaceId is { } workspaceId && processed.AuditUserId is { } auditUserId &&
            processed.ConnectionId is { } connectionId)
            await audit.WriteAsync(workspaceId, auditUserId, "telegram.connection.pending",
                $"telegram-connection:{connectionId:N}", cancellationToken: cancellationToken);
        return processed.Result;
    }

    private async Task<WebhookProcessingResult> ProcessWebhookTransactionAsync(
        long updateId,
        string payloadHash,
        StartCommand? parsed,
        CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        if (await db.TelegramWebhookUpdates.AnyAsync(x => x.UpdateId == updateId, cancellationToken))
            return new(new(true, "duplicate"), null, null, null);
        var receipt = new TelegramWebhookUpdate { UpdateId = updateId, PayloadHash = payloadHash };
        db.TelegramWebhookUpdates.Add(receipt);
        if (parsed is null)
        {
            receipt.ResultCode = "ignored_update";
            receipt.ProcessedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(new(true, receipt.ResultCode), null, null, null);
        }

        var now = DateTimeOffset.UtcNow;
        var intent = await db.TelegramLinkIntents.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TokenHash == Hash(parsed.Token), cancellationToken);
        if (intent is null || intent.ConsumedAt is not null || intent.CancelledAt is not null || intent.ExpiresAt <= now)
        {
            if (intent is not null)
            {
                intent.AttemptCount++;
                intent.LastAttemptAt = now;
            }
            receipt.ResultCode = "invalid_or_expired_intent";
            receipt.ProcessedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(new(false, receipt.ResultCode), null, null, null);
        }

        intent.AttemptCount++;
        intent.LastAttemptAt = intent.ConsumedAt = now;
        var connection = await db.TelegramConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == intent.WorkspaceId, cancellationToken);
        if (connection is null)
        {
            connection = new TelegramConnection
            {
                WorkspaceId = intent.WorkspaceId,
                LinkedByUserId = intent.RequestedByUserId,
                TelegramChatIdProtected = _identityProtector.Protect(parsed.ChatId),
                TelegramUserIdProtected = _identityProtector.Protect(parsed.UserId),
                Username = parsed.Username,
                DisplayName = parsed.DisplayName
            };
            db.TelegramConnections.Add(connection);
        }
        else
        {
            connection.LinkedByUserId = intent.RequestedByUserId;
            connection.TelegramChatIdProtected = _identityProtector.Protect(parsed.ChatId);
            connection.TelegramUserIdProtected = _identityProtector.Protect(parsed.UserId);
            connection.Username = parsed.Username;
            connection.DisplayName = parsed.DisplayName;
            connection.State = TelegramConnectionState.PendingConfirmation;
            connection.LinkedAt = now;
            connection.ConfirmedAt = connection.RevokedAt = null;
            connection.LastErrorCode = null;
        }
        receipt.ResultCode = "pending_confirmation";
        receipt.ProcessedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(new(true, receipt.ResultCode), intent.WorkspaceId, intent.RequestedByUserId, connection.Id);
    }

    public async Task<int> ProcessPendingDeliveriesAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.BotToken)) return 0;
        var now = DateTimeOffset.UtcNow;
        var claim = await ClaimDeliveriesAsync(now, cancellationToken);
        if (claim.Deliveries.Count == 0) return 0;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var deliveryIds = claim.Deliveries.ToArray();
        var deliveries = await db.TelegramDeliveries.IgnoreQueryFilters()
            .Where(x => deliveryIds.Contains(x.Id) && x.ProcessingToken == claim.Token)
            .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var processed = 0;
        foreach (var workspaceGroup in deliveries.GroupBy(x => x.WorkspaceId))
        {
            var connection = await db.TelegramConnections.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceGroup.Key, cancellationToken);
            if (connection is null || connection.State is TelegramConnectionState.Revoked or TelegramConnectionState.Error)
            {
                foreach (var delivery in workspaceGroup) { CancelClaim(delivery, TelegramDeliveryState.Cancelled, "connection_unavailable"); processed++; }
                continue;
            }
            var entitled = await entitlements.HasFeatureAsync(workspaceGroup.Key, PlanFeature.Telegram, cancellationToken);
            if (!entitled)
            {
                ReconcilePlanState(connection, entitled: false);
                foreach (var delivery in workspaceGroup) { CancelClaim(delivery, TelegramDeliveryState.BlockedByPlan, "blocked_by_plan"); processed++; }
                continue;
            }
            ReconcilePlanState(connection, entitled: true);
            if (connection.State != TelegramConnectionState.Active)
            {
                foreach (var delivery in workspaceGroup) ReleaseClaim(delivery, now.AddMinutes(5), "connection_not_active");
                continue;
            }

            var preferences = await db.NotificationPreferences.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == workspaceGroup.Key)
                .ToDictionaryAsync(x => x.Key, StringComparer.Ordinal, cancellationToken);
            var digest = new List<TelegramDelivery>();
            foreach (var delivery in workspaceGroup)
            {
                if (delivery.RecipientUserId is { } recipientUser &&
                    (!await db.Workspaces.AnyAsync(w => w.Id == delivery.WorkspaceId && w.IsActive, cancellationToken) ||
                    !await db.WorkspaceMemberships.IgnoreQueryFilters().AnyAsync(m => m.WorkspaceId == delivery.WorkspaceId && m.UserId == recipientUser && m.IsActive &&
                    (m.Role == WorkspaceRole.Owner || m.Role == WorkspaceRole.Admin), cancellationToken)))
                {
                    CancelClaim(delivery, TelegramDeliveryState.Cancelled, "membership_changed");
                    processed++;
                    continue;
                }
                if (delivery.RecipientConnectionId is not null &&
                    (delivery.RecipientConnectionId != connection.Id || delivery.RecipientConfirmedAt != connection.ConfirmedAt))
                {
                    CancelClaim(delivery, TelegramDeliveryState.Cancelled, "connection_changed");
                    processed++;
                    continue;
                }
                preferences.TryGetValue(delivery.NotificationKind, out var preference);
                var schedule = ResolveSchedulePreference(delivery.NotificationKind, preferences);
                if (!IsNotificationEnabled(delivery.NotificationKind, preference?.Enabled))
                {
                    CancelClaim(delivery, TelegramDeliveryState.Cancelled, "disabled_by_preference");
                    processed++;
                    continue;
                }
                var bundlesIntoDigest = schedule is not null &&
                    ShouldBundleIntoDigest(delivery.NotificationKind, schedule.DeliveryMode);
                var quietEnd = GetQuietHoursDelayUntil(delivery.NotificationKind, schedule, now);
                if (quietEnd is not null)
                {
                    if (bundlesIntoDigest) delivery.IsDigest = true;
                    ReleaseClaim(delivery, quietEnd.Value, bundlesIntoDigest ? "digest_scheduled" : "quiet_hours");
                    processed++;
                    continue;
                }
                if (bundlesIntoDigest && schedule is not null &&
                    !string.Equals(delivery.NotificationKind, "telegram_test", StringComparison.Ordinal))
                {
                    if (!delivery.IsDigest)
                    {
                        delivery.IsDigest = true;
                        ReleaseClaim(delivery, GetNextDigestUtc(schedule, now), "digest_scheduled");
                        processed++;
                    }
                    else digest.Add(delivery);
                    continue;
                }
                delivery.AttemptCount++;
                await db.SaveChangesAsync(cancellationToken);
                var result = await SendAsync(connection, delivery, cancellationToken);
                ApplySendResult(connection, delivery, result, now);
                ClearLease(delivery);
                processed++;
            }
            if (digest.Count > 0)
            {
                var texts = digest.Select(delivery =>
                {
                    var payload = JsonSerializer.Deserialize<JsonElement>(_payloadProtector.Unprotect(delivery.ProtectedPayload));
                    return payload.GetProperty("text").GetString()?.Trim() ?? string.Empty;
                }).ToArray();
                var offset = 0;
                foreach (var (message, count) in ComposeDigestMessages(texts, now))
                {
                    var batch = digest.GetRange(offset, count);
                    offset += count;
                    foreach (var delivery in batch) delivery.AttemptCount++;
                    await db.SaveChangesAsync(cancellationToken);
                    var digestDelivery = BuildDigestDelivery(workspaceGroup.Key, message, now);
                    var result = await SendAsync(connection, digestDelivery, cancellationToken);
                    foreach (var delivery in batch)
                    {
                        ApplySendResult(connection, delivery, result, now);
                        ClearLease(delivery);
                        processed++;
                    }
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return processed;
    }

    private async Task<DeliveryClaim> ClaimDeliveriesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = strategyDb.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var claimDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await claimDb.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var deliveries = await claimDb.TelegramDeliveries.IgnoreQueryFilters()
                .Where(x =>
                    ((x.State == TelegramDeliveryState.Pending || x.State == TelegramDeliveryState.RetryScheduled) &&
                     (x.NextAttemptAt == null || x.NextAttemptAt <= now)) ||
                    (x.State == TelegramDeliveryState.Sending && x.LeaseExpiresAt <= now))
                .OrderBy(x => x.CreatedAt).Take(25).ToListAsync(cancellationToken);
            var token = Guid.NewGuid();
            foreach (var delivery in deliveries)
            {
                delivery.State = TelegramDeliveryState.Sending;
                delivery.ProcessingToken = token;
                delivery.LeaseExpiresAt = now.AddMinutes(2);
            }
            await claimDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new DeliveryClaim(token, deliveries.Select(x => x.Id).ToArray());
        });
    }

    internal static IReadOnlyList<(string Message, int Count)> ComposeDigestMessages(
        IReadOnlyList<string> texts, DateTimeOffset now)
    {
        var header = $"Alpheon günlük bildirim özeti · {now:dd.MM.yyyy}\n";
        var batches = new List<(string Message, int Count)>();
        var message = header;
        var count = 0;
        foreach (var text in texts)
        {
            var line = $"\n• {text}";
            if (header.Length + line.Length > 3500)
            {
                if (count > 0) batches.Add((message, count));
                batches.Add((text, 1));
                message = header;
                count = 0;
                continue;
            }
            if (count > 0 && message.Length + line.Length > 3500)
            {
                batches.Add((message, count));
                message = header;
                count = 0;
            }
            message += line;
            count++;
        }
        if (count > 0) batches.Add((message, count));
        return batches;
    }

    private TelegramDelivery BuildDigestDelivery(Guid workspaceId, string message, DateTimeOffset now)
    {
        return new TelegramDelivery
        {
            WorkspaceId = workspaceId,
            EventKey = $"digest:{now:yyyyMMdd}:{Guid.NewGuid():N}",
            NotificationKind = "digest",
            ProtectedPayload = _payloadProtector.Protect(JsonSerializer.Serialize(new { text = message }))
        };
    }

    internal static bool IsNotificationEnabled(string kind, bool? savedPreference) =>
        kind == "telegram_test"
            ? savedPreference ?? true
            : NotificationPreferenceKeys.Defaults.TryGetValue(kind, out var defaultEnabled) && (savedPreference ?? defaultEnabled);

    internal static bool IsCritical(string kind) => kind is
        NotificationPreferenceKeys.RiskStop or NotificationPreferenceKeys.BotStopped or NotificationPreferenceKeys.DataConnectionIssue;

    internal static bool ShouldBundleIntoDigest(string kind, NotificationDeliveryMode? mode) =>
        mode == NotificationDeliveryMode.Digest &&
        !IsCritical(kind) &&
        kind is not NotificationPreferenceKeys.DailySummary and not NotificationPreferenceKeys.WeeklySummary;

    internal static NotificationPreference? ResolveSchedulePreference(
        string kind,
        IReadOnlyDictionary<string, NotificationPreference> preferences) =>
        string.Equals(kind, "telegram_test", StringComparison.Ordinal)
            ? null
            : preferences.TryGetValue(kind, out var exact)
            ? exact
            : preferences.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Value).FirstOrDefault();

    internal static DateTimeOffset? GetQuietHoursDelayUntil(
        string kind,
        NotificationPreference? preference,
        DateTimeOffset now) =>
        preference is null || IsCritical(kind) ? null : GetQuietHoursEndUtc(preference, now);

    internal static bool ReconcilePlanState(TelegramConnection connection, bool entitled)
    {
        var target = connection.State switch
        {
            TelegramConnectionState.Active when !entitled => TelegramConnectionState.MutedByPlan,
            TelegramConnectionState.MutedByPlan when entitled => TelegramConnectionState.Active,
            _ => connection.State
        };
        if (target == connection.State) return false;
        connection.State = target;
        return true;
    }

    internal static DateTimeOffset GetNextDigestUtc(NotificationPreference preference, DateTimeOffset now)
    {
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(preference.TimeZoneId); }
        catch (TimeZoneNotFoundException) { zone = TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { zone = TimeZoneInfo.Utc; }
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var digestTime = preference.QuietHoursEnd ?? new TimeOnly(9, 0);
        var localDigest = local.Date.Add(digestTime.ToTimeSpan());
        if (localDigest <= local.DateTime) localDigest = localDigest.AddDays(1);
        localDigest = DateTime.SpecifyKind(localDigest, DateTimeKind.Unspecified);
        return new DateTimeOffset(localDigest, zone.GetUtcOffset(localDigest)).ToUniversalTime();
    }

    private static void ReleaseClaim(TelegramDelivery delivery, DateTimeOffset nextAttempt, string code)
    {
        delivery.State = TelegramDeliveryState.RetryScheduled;
        delivery.NextAttemptAt = nextAttempt;
        delivery.LastErrorCode = code;
        ClearLease(delivery);
    }

    private static void CancelClaim(TelegramDelivery delivery, TelegramDeliveryState state, string code)
    {
        delivery.State = state;
        delivery.LastErrorCode = code;
        ClearLease(delivery);
    }

    private static void ClearLease(TelegramDelivery delivery)
    {
        delivery.ProcessingToken = null;
        delivery.LeaseExpiresAt = null;
    }

    private static DateTimeOffset? GetQuietHoursEndUtc(NotificationPreference preference, DateTimeOffset now)
    {
        if (preference.QuietHoursStart is not { } start || preference.QuietHoursEnd is not { } end || start == end)
            return null;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(preference.TimeZoneId); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }

        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var time = TimeOnly.FromDateTime(localNow.DateTime);
        var overnight = start > end;
        var isQuiet = overnight ? time >= start || time < end : time >= start && time < end;
        if (!isQuiet) return null;
        var endDate = overnight && time >= start ? localNow.Date.AddDays(1) : localNow.Date;
        var localEnd = DateTime.SpecifyKind(endDate.Add(end.ToTimeSpan()), DateTimeKind.Unspecified);
        return new DateTimeOffset(localEnd, zone.GetUtcOffset(localEnd)).ToUniversalTime();
    }

    private async Task<SendResult> SendAsync(
        TelegramConnection connection,
        TelegramDelivery delivery,
        CancellationToken cancellationToken)
    {
        try
        {
            var chatId = _identityProtector.Unprotect(connection.TelegramChatIdProtected);
            var payload = JsonSerializer.Deserialize<JsonElement>(_payloadProtector.Unprotect(delivery.ProtectedPayload));
            var text = payload.GetProperty("text").GetString() ?? string.Empty;
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.PostAsJsonAsync(
                $"./bot{_options.BotToken}/sendMessage",
                new { chat_id = chatId, text, disable_web_page_preview = true },
                cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseSendResponse(body, response.StatusCode);
            if (!response.IsSuccessStatusCode)
                return new(false, response.StatusCode, null, parsed.ErrorCode,
                    parsed.RetryAfter ?? response.Headers.RetryAfter?.Delta ??
                    (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow));
            return parsed;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or CryptographicException or JsonException)
        {
            return new(false, null, null, error.GetType().Name);
        }
    }

    internal static SendResult ParseSendResponse(string body, HttpStatusCode statusCode)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok))
                return new(false, null, null, "invalid_response");
            if (ok.ValueKind == JsonValueKind.False)
            {
                var failure = root.TryGetProperty("error_code", out var code) && code.ValueKind == JsonValueKind.Number &&
                    code.TryGetInt32(out var number) && number is >= 400 and <= 599 ? (HttpStatusCode)number : HttpStatusCode.BadGateway;
                TimeSpan? retryAfter = root.TryGetProperty("parameters", out var parameters) &&
                    parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("retry_after", out var retry) &&
                    retry.ValueKind == JsonValueKind.Number && retry.TryGetInt32(out var seconds) && seconds is > 0 and <= 86400 ? TimeSpan.FromSeconds(seconds) : null;
                return new(false, failure, null, $"telegram_{(int)failure}", retryAfter);
            }
            if (ok.ValueKind != JsonValueKind.True || !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("message_id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var value) || value <= 0)
                return new(false, null, null, "invalid_response");
            return new(true, statusCode, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (JsonException) { return new(false, null, null, "invalid_response"); }
    }

    private static void ApplySendResult(
        TelegramConnection connection,
        TelegramDelivery delivery,
        SendResult result,
        DateTimeOffset now)
    {
        if (result.Succeeded)
        {
            delivery.State = TelegramDeliveryState.Delivered;
            delivery.TelegramMessageId = result.MessageId;
            delivery.DeliveredAt = now;
            delivery.NextAttemptAt = null;
            delivery.LastErrorCode = null;
            connection.LastSuccessfulDeliveryAt = now;
            connection.LastVerifiedAt = now;
            connection.LastErrorCode = null;
            return;
        }

        var temporary = result.StatusCode is null || result.StatusCode == HttpStatusCode.TooManyRequests ||
            (int?)result.StatusCode >= 500;
        delivery.LastErrorCode = result.ErrorCode ?? (result.StatusCode is null ? "transport_error" : $"http_{(int)result.StatusCode}");
        connection.LastFailureAt = now;
        connection.LastErrorCode = delivery.LastErrorCode;
        if (temporary && delivery.AttemptCount < 6)
        {
            delivery.State = TelegramDeliveryState.RetryScheduled;
            var delay = Math.Min(300, 5 * Math.Pow(2, delivery.AttemptCount - 1));
            if (result.RetryAfter is { } retryAfter) delay = Math.Max(delay, Math.Min(86400, retryAfter.TotalSeconds));
            delivery.NextAttemptAt = now.AddSeconds(delay);
        }
        else
        {
            delivery.State = TelegramDeliveryState.Failed;
            connection.State = TelegramConnectionState.Error;
        }
    }

    private void ValidateBotUsername()
    {
        var value = _options.BotUsername.TrimStart('@');
        if (!BotUsernamePattern().IsMatch(value))
            throw new InvalidOperationException("Telegram bot kullanıcı adı sunucuda yapılandırılmamış.");
    }

    private static async Task RequireMembershipAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        string userId,
        bool ownerOrAdmin,
        CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (role is null || ownerOrAdmin && role is not (WorkspaceRole.Owner or WorkspaceRole.Admin))
            throw new UnauthorizedAccessException("Telegram bağlantısı için gerekli çalışma alanı yetkiniz yok.");
    }

    private static TelegramConnectionStatus EmptyStatus() => new(
        "NotConnected", null, null, null, null, null, null, null, false, false);

    private static TelegramConnectionStatus Map(TelegramConnection connection, string userId, bool entitled) => new(
        connection.State.ToString(), connection.Username, connection.DisplayName, connection.LinkedAt,
        connection.LastVerifiedAt, connection.LastSuccessfulDeliveryAt, connection.LastFailureAt,
        connection.LastErrorCode,
        connection.State == TelegramConnectionState.PendingConfirmation && connection.LinkedByUserId == userId,
        entitled && connection.State == TelegramConnectionState.Active);

    internal static StartCommand? ParseStart(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("chat", out var chat) || chat.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("from", out var from) || from.ValueKind != JsonValueKind.Object ||
            ReadString(chat, "type") != "private" ||
            !chat.TryGetProperty("id", out var chatIdElement) || chatIdElement.ValueKind != JsonValueKind.Number || !chatIdElement.TryGetInt64(out var chatId) ||
            !from.TryGetProperty("id", out var userIdElement) || userIdElement.ValueKind != JsonValueKind.Number || !userIdElement.TryGetInt64(out var userId)) return null;
        var text = ReadString(message, "text") ?? string.Empty;
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || parts[0] != "/start" || !TokenPattern().IsMatch(parts[1])) return null;
        var username = ReadString(from, "username");
        var firstName = ReadString(from, "first_name");
        var lastName = ReadString(from, "last_name");
        var displayName = string.Join(' ', new[] { firstName, lastName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return new(parts[1], chatId.ToString(System.Globalization.CultureInfo.InvariantCulture), userId.ToString(System.Globalization.CultureInfo.InvariantCulture), username, string.IsNullOrWhiteSpace(displayName) ? null : displayName);
    }

    private static string? ReadString(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static string? NormalizeReturnPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim();
        return path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) && path.Length <= 256 ? path : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_]{5,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex BotUsernamePattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{20,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    internal sealed record StartCommand(string Token, string ChatId, string UserId, string? Username, string? DisplayName);
    private sealed record WebhookProcessingResult(
        TelegramWebhookResult Result,
        Guid? AuditWorkspaceId,
        string? AuditUserId,
        Guid? ConnectionId);
    internal sealed record SendResult(bool Succeeded, HttpStatusCode? StatusCode, string? MessageId, string? ErrorCode = null, TimeSpan? RetryAfter = null);
    private sealed record DeliveryClaim(Guid Token, IReadOnlyList<Guid> Deliveries);
}

public sealed class TelegramWebhookAuthenticator(IOptions<PythonEngineOptions> engineOptions) : ITelegramWebhookAuthenticator
{
    private readonly string _secret = engineOptions.Value.Telegram.WebhookSecret;

    public bool IsValid(string? suppliedSecret)
    {
        if (string.IsNullOrWhiteSpace(_secret) || string.IsNullOrWhiteSpace(suppliedSecret)) return false;
        var expected = Encoding.UTF8.GetBytes(_secret);
        var supplied = Encoding.UTF8.GetBytes(suppliedSecret);
        return expected.Length == supplied.Length && CryptographicOperations.FixedTimeEquals(expected, supplied);
    }
}
