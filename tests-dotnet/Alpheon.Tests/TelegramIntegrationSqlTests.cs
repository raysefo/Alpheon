using System.Net;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class TelegramIntegrationSqlTests
{
    [LocalSqlFact]
    public async Task PairingDeliveryAndRevocation_EnforceWorkspaceConfirmationAndPlanBoundaries()
    {
        var databaseName = "AlpheonTelegramTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName,
            IntegratedSecurity = true, TrustServerCertificate = true
        };
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(identity => identity.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options => options
            .UseSqlServer(connection.ConnectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var a = new Workspace { Name = "A", Slug = "a" };
            var b = new Workspace { Name = "B", Slug = "b" };
            db.Workspaces.AddRange(a, b);
            db.WorkspaceMemberships.AddRange(
                new WorkspaceMembership { Workspace = a, UserId = "owner-a", Role = WorkspaceRole.Owner },
                new WorkspaceMembership { Workspace = a, UserId = "admin-a", Role = WorkspaceRole.Admin },
                new WorkspaceMembership { Workspace = a, UserId = "analyst-a", Role = WorkspaceRole.Analyst },
                new WorkspaceMembership { Workspace = a, UserId = "viewer-a", Role = WorkspaceRole.Viewer },
                new WorkspaceMembership { Workspace = b, UserId = "owner-b", Role = WorkspaceRole.Owner });
            await db.SaveChangesAsync(ct);
            var notificationPreferences = new NotificationPreferenceService(factory);
            await notificationPreferences.SetAsync(a.Id, "owner-a", NotificationPreferenceKeys.NewSignal, true, ct);
            Assert.Single(await notificationPreferences.GetAsync(a.Id, "viewer-a", ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => notificationPreferences.SetAsync(
                a.Id, "analyst-a", NotificationPreferenceKeys.NewSignal, false, ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => notificationPreferences.SetScheduleAsync(
                a.Id, "viewer-a", NotificationDeliveryMode.Digest, new TimeOnly(23, 0), new TimeOnly(8, 0), "Europe/Istanbul", ct));
            var entitlement = new ToggleEntitlement();
            using var http = new FakeTelegram();
            var service = new TelegramIntegrationService(factory, entitlement, new EphemeralDataProtectionProvider(), http,
                Options.Create(new PythonEngineOptions { Telegram = new() { BotUsername = "alpheon_test_bot", BotToken = "test-only" } }),
                new AuditWriter(factory));
            Assert.Equal("invalid_json", (await service.ProcessWebhookAsync("{broken", ct)).Code);
            Assert.Equal("missing_update_id", (await service.ProcessWebhookAsync("[]", ct)).Code);
            Assert.Equal("missing_update_id", (await service.ProcessWebhookAsync("{\"update_id\":\"wrong\"}", ct)).Code);
            static string Token(TelegramLinkResult link) => link.DeepLink.Query["?start=".Length..];
            static string Update(long id, string token) => JsonSerializer.Serialize(new
            {
                update_id = id,
                message = new { text = "/start " + token, chat = new { type = "private", id = 123456789L }, from = new { id = 123456789L, username = "test_user" } }
            });

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateLinkIntentAsync(a.Id, "owner-b", cancellationToken: ct));
            var expired = await service.CreateLinkIntentAsync(a.Id, "owner-a", cancellationToken: ct);
            await db.TelegramLinkIntents.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), ct);
            Assert.Equal("invalid_or_expired_intent", (await service.ProcessWebhookAsync(Update(1, Token(expired)), ct)).Code);
            var link = await service.CreateLinkIntentAsync(a.Id, "owner-a", cancellationToken: ct);
            var rawToken = Token(link);
            var webhook = Update(2, rawToken);
            Assert.Equal("pending_confirmation", (await service.ProcessWebhookAsync(webhook, ct)).Code);
            Assert.Equal("duplicate", (await service.ProcessWebhookAsync(webhook, ct)).Code);
            Assert.Equal("invalid_or_expired_intent", (await service.ProcessWebhookAsync(Update(3, rawToken), ct)).Code);
            Assert.False((await service.GetStatusAsync(a.Id, "owner-a", ct)).CanSend);
            Assert.Equal("NotConnected", (await service.GetStatusAsync(b.Id, "owner-b", ct)).State);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConfirmAsync(a.Id, "owner-b", ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConfirmAsync(a.Id, "admin-a", ct));
            await service.ConfirmAsync(a.Id, "owner-a", ct);
            var testDeliveryId = await service.QueueTestAsync(a.Id, "owner-a", ct);
            Assert.Equal(TelegramDeliveryState.Pending,
                (await service.GetTestDeliveryStatusAsync(a.Id, "owner-a", testDeliveryId, ct))?.State);
            Assert.Null(await service.GetTestDeliveryStatusAsync(b.Id, "owner-b", testDeliveryId, ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetTestDeliveryStatusAsync(
                a.Id, "owner-b", testDeliveryId, ct));
            Assert.Equal(1, await service.ProcessPendingDeliveriesAsync(ct));
            Assert.Equal(1, http.Sends);
            var testStatus = await service.GetTestDeliveryStatusAsync(a.Id, "viewer-a", testDeliveryId, ct);
            Assert.Equal(TelegramDeliveryState.Delivered, testStatus?.State);
            Assert.NotNull(testStatus?.DeliveredAt);
            Assert.True((await service.GetStatusAsync(a.Id, "owner-a", ct)).CanSend);

            var saved = await db.TelegramConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(ct);
            Assert.DoesNotContain("123456789", saved.TelegramChatIdProtected);
            Assert.DoesNotContain(rawToken, string.Join(' ', await db.TelegramLinkIntents.IgnoreQueryFilters().Select(x => x.TokenHash).ToArrayAsync(ct)));
            Assert.DoesNotContain(rawToken, string.Join(' ', await db.AuditLogs.IgnoreQueryFilters().Select(x => x.DetailJson).ToArrayAsync(ct)));

            Assert.True(await service.QueueEventAsync(a.Id, "event-delivered", NotificationPreferenceKeys.PositionLifecycle, "Pozisyon kapandı", ct));
            await service.ProcessPendingDeliveriesAsync(ct);
            Assert.Equal(2, http.Sends);
            Assert.Equal(TelegramDeliveryState.Delivered, (await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.EventKey == "event-delivered", ct)).State);
            // No saved preference: daily summary is disabled by the product default.
            await service.QueueEventAsync(a.Id, "default-disabled", NotificationPreferenceKeys.DailySummary, "Varsayılan olarak gönderilmemeli", ct);
            await service.ProcessPendingDeliveriesAsync(ct);
            Assert.Equal(2, http.Sends);
            Assert.Equal(TelegramDeliveryState.Cancelled, (await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.EventKey == "default-disabled", ct)).State);
            var now = DateTimeOffset.UtcNow;
            db.NotificationPreferences.AddRange(
                new NotificationPreference { WorkspaceId = a.Id, Key = NotificationPreferenceKeys.DailySummary, Enabled = false },
                new NotificationPreference
                {
                    WorkspaceId = a.Id, Key = NotificationPreferenceKeys.WeeklySummary, Enabled = true, TimeZoneId = "UTC",
                    QuietHoursStart = TimeOnly.FromDateTime(now.UtcDateTime.AddMinutes(-5)),
                    QuietHoursEnd = TimeOnly.FromDateTime(now.UtcDateTime.AddMinutes(10))
                });
            await db.SaveChangesAsync(ct);
            await service.QueueEventAsync(a.Id, "disabled", NotificationPreferenceKeys.DailySummary, "Gönderilmemeli", ct);
            await service.QueueEventAsync(a.Id, "quiet", NotificationPreferenceKeys.WeeklySummary, "Ertelenmeli", ct);
            await service.ProcessPendingDeliveriesAsync(ct);
            Assert.Equal(2, http.Sends);
            Assert.Equal(TelegramDeliveryState.Cancelled, (await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.EventKey == "disabled", ct)).State);
            var quiet = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.EventKey == "quiet", ct);
            Assert.True(quiet.NextAttemptAt > now);
            Assert.Equal("quiet_hours", quiet.LastErrorCode);

            var signalPreference = await db.NotificationPreferences.IgnoreQueryFilters()
                .SingleAsync(x => x.WorkspaceId == a.Id && x.Key == NotificationPreferenceKeys.NewSignal, ct);
            signalPreference.DeliveryMode = NotificationDeliveryMode.Digest;
            signalPreference.QuietHoursStart = TimeOnly.FromDateTime(DateTime.UtcNow.AddMinutes(-5));
            signalPreference.QuietHoursEnd = TimeOnly.FromDateTime(DateTime.UtcNow.AddMinutes(10));
            signalPreference.TimeZoneId = "UTC";
            await db.SaveChangesAsync(ct);
            await service.QueueEventAsync(a.Id, "digest-during-quiet", NotificationPreferenceKeys.NewSignal, "Sabah özetlenmeli", ct);
            await service.ProcessPendingDeliveriesAsync(ct);
            var digestDuringQuiet = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(x => x.EventKey == "digest-during-quiet", ct);
            Assert.True(digestDuringQuiet.IsDigest);
            Assert.True(digestDuringQuiet.NextAttemptAt > now);
            Assert.Equal("digest_scheduled", digestDuringQuiet.LastErrorCode);
            signalPreference.DeliveryMode = NotificationDeliveryMode.Instant;
            signalPreference.QuietHoursStart = signalPreference.QuietHoursEnd = null;
            await db.SaveChangesAsync(ct);

            Assert.True(await service.QueueEventAsync(a.Id, "signal-1", NotificationPreferenceKeys.NewSignal, "Test sinyali", ct));
            Assert.False(await service.QueueEventAsync(a.Id, "signal-1", NotificationPreferenceKeys.NewSignal, "Test sinyali", ct));
            entitlement.Allowed = false;
            Assert.Contains("çalışma alanı yetkiniz", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.CreateLinkIntentAsync(a.Id, "owner-b", cancellationToken: ct))).Message);
            Assert.Contains("çalışma alanı yetkiniz", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.ConfirmAsync(a.Id, "owner-b", ct))).Message);
            Assert.Contains("çalışma alanı yetkiniz", (await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                service.QueueTestAsync(a.Id, "owner-b", ct))).Message);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.QueueTestAsync(a.Id, "owner-a", ct));
            await service.ProcessPendingDeliveriesAsync(ct);
            Assert.Equal(2, http.Sends);
            Assert.Equal(TelegramDeliveryState.BlockedByPlan, (await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.EventKey == "signal-1", ct)).State);
            Assert.Equal("MutedByPlan", (await service.GetStatusAsync(a.Id, "owner-a", ct)).State);
            entitlement.Allowed = true;
            // The delivery path must reactivate the preserved connection without
            // requiring the user to visit Settings and call GetStatus first.
            Assert.True(await service.QueueEventAsync(
                a.Id, "after-plan-return", NotificationPreferenceKeys.NewSignal, "Plan dönüşü sinyali", ct));
            await service.ProcessPendingDeliveriesAsync(ct);
            Assert.Equal(3, http.Sends);
            Assert.True((await service.GetStatusAsync(a.Id, "owner-a", ct)).CanSend);
            var unused = await service.CreateLinkIntentAsync(a.Id, "owner-a", cancellationToken: ct);
            await service.DisconnectAsync(a.Id, "owner-a", ct);
            Assert.Equal("invalid_or_expired_intent", (await service.ProcessWebhookAsync(Update(4, Token(unused)), ct)).Code);
            await service.ProcessPendingDeliveriesAsync(ct);
            Assert.Equal(3, http.Sends);
            Assert.Equal("Revoked", (await service.GetStatusAsync(a.Id, "owner-a", ct)).State);
            Assert.False(await service.QueueEventAsync(a.Id, "signal-after-revoke", NotificationPreferenceKeys.NewSignal, "Gönderilmemeli", ct));
            Assert.Equal(0, await db.TelegramDeliveries.IgnoreQueryFilters().CountAsync(x => x.State == TelegramDeliveryState.Pending, ct));
            var neverLinked = await service.CreateLinkIntentAsync(b.Id, "owner-b", cancellationToken: ct);
            await service.DisconnectAsync(b.Id, "owner-b", ct);
            Assert.Equal("invalid_or_expired_intent", (await service.ProcessWebhookAsync(Update(5, Token(neverLinked)), ct)).Code);
            Assert.Equal("NotConnected", (await service.GetStatusAsync(b.Id, "owner-b", ct)).State);
            var reconnect = await service.CreateLinkIntentAsync(a.Id, "owner-a", cancellationToken: ct);
            Assert.Equal("pending_confirmation", (await service.ProcessWebhookAsync(Update(6, Token(reconnect)), ct)).Code);
            await service.ConfirmAsync(a.Id, "owner-a", ct);
            Assert.True((await service.GetStatusAsync(a.Id, "owner-a", ct)).CanSend);

            signalPreference.DeliveryMode = NotificationDeliveryMode.Digest;
            signalPreference.QuietHoursStart = signalPreference.QuietHoursEnd = null;
            await db.SaveChangesAsync(ct);
            var longMessages = new[] { new string('A', 2000), new string('B', 2000), new string('C', 3490) };
            for (var index = 0; index < longMessages.Length; index++)
                Assert.True(await service.QueueEventAsync(a.Id, $"digest-size-{index}",
                    NotificationPreferenceKeys.NewSignal, longMessages[index], ct));
            await service.ProcessPendingDeliveriesAsync(ct);
            await db.TelegramDeliveries.IgnoreQueryFilters()
                .Where(x => x.WorkspaceId == a.Id && x.EventKey.StartsWith("digest-size-"))
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)), ct);
            var sendsBeforeDigest = http.Sends;
            Assert.Equal(3, await service.ProcessPendingDeliveriesAsync(ct));
            Assert.Equal(sendsBeforeDigest + 3, http.Sends);
            var sentBatches = http.Texts.Skip(sendsBeforeDigest).ToArray();
            Assert.Equal(3, sentBatches.Length);
            for (var index = 0; index < longMessages.Length; index++)
            {
                Assert.Contains(longMessages[index], sentBatches[index]);
                Assert.InRange(sentBatches[index].Length, 1, 3500);
            }
            Assert.Equal(3, await db.TelegramDeliveries.IgnoreQueryFilters()
                .CountAsync(x => x.WorkspaceId == a.Id && x.EventKey.StartsWith("digest-size-") &&
                    x.State == TelegramDeliveryState.Delivered, ct));
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonTelegramTest_", databaseName);
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class ToggleEntitlement : IEntitlementService
    {
        public bool Allowed { get; set; } = true;
        public Task<bool> HasFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default) => Task.FromResult(Allowed);
        public Task RequireFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default) =>
            Allowed ? Task.CompletedTask : Task.FromException(new UnauthorizedAccessException("Plan hakkı yok."));
    }

    private sealed class FakeTelegram : HttpMessageHandler, IHttpClientFactory
    {
        public int Sends { get; private set; }
        public List<string> Texts { get; } = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://telegram.invalid/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sends++;
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Texts.Add(payload.RootElement.GetProperty("text").GetString()!);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true,\"result\":{\"message_id\":42}}")
            };
        }
    }
}
