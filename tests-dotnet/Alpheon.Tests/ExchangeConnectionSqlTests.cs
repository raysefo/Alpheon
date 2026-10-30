using System.Net;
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

namespace Alpheon.Tests;

public sealed class ExchangeConnectionSqlTests
{
    [LocalSqlFact]
    public async Task ConnectionLifecycle_PersistsHealthAndProtectsWorkspaceSecrets()
    {
        var databaseName = "AlpheonExchangeTest_" + Guid.NewGuid().ToString("N");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName,
            IntegratedSecurity = true, TrustServerCertificate = true
        }.ConnectionString;
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "Exchange test", Slug = "exchange-test" };
            db.Workspaces.Add(workspace);
            var plan = new SubscriptionPlan { Code = "EXCHANGE_TEST", Name = "Test", Description = "SQL fixture", Features = PlanFeature.ExchangeTestnet };
            db.SubscriptionPlans.Add(plan);
            var subscription = new WorkspaceSubscription { WorkspaceId = workspace.Id, Plan = plan, SubscriptionPlanId = plan.Id,
                State = SubscriptionState.Active, PeriodStart = DateTimeOffset.UtcNow.AddDays(-1), PeriodEnd = DateTimeOffset.UtcNow.AddDays(30) };
            db.WorkspaceSubscriptions.Add(subscription);
            db.Users.Add(new ApplicationUser { Id = "owner", UserName = "owner", TwoFactorEnabled = false });
            db.WorkspaceMemberships.Add(new WorkspaceMembership { Workspace = workspace, UserId = "owner", Role = WorkspaceRole.Owner });
            await db.SaveChangesAsync(ct);
            using var gateway = new Gateway();
            var rights = new Rights();
            var actualRights = new EntitlementService(factory);
            Assert.True(await actualRights.HasFeatureAsync(workspace.Id, PlanFeature.ExchangeTestnet, ct));
            Assert.False(await actualRights.HasFeatureAsync(Guid.NewGuid(), PlanFeature.ExchangeTestnet, ct));
            var replacementPlan = new SubscriptionPlan
            {
                Code = "EQUAL_END_REPLACEMENT",
                Name = "Eşit dönem yeni plan",
                Description = "Deterministik etkin abonelik SQL fixture",
                Features = PlanFeature.None
            };
            var replacement = new WorkspaceSubscription
            {
                WorkspaceId = workspace.Id,
                Plan = replacementPlan,
                SubscriptionPlanId = replacementPlan.Id,
                State = SubscriptionState.Active,
                PeriodStart = subscription.PeriodStart,
                PeriodEnd = subscription.PeriodEnd,
                CreatedAt = subscription.CreatedAt.AddTicks(1)
            };
            db.WorkspaceSubscriptions.Add(replacement);
            await db.SaveChangesAsync(ct);
            Assert.False(await actualRights.HasFeatureAsync(workspace.Id, PlanFeature.ExchangeTestnet, ct));
            db.WorkspaceSubscriptions.Remove(replacement);
            await db.SaveChangesAsync(ct);
            Assert.True(await actualRights.HasFeatureAsync(workspace.Id, PlanFeature.ExchangeTestnet, ct));
            var boundary = DateTimeOffset.UtcNow;
            foreach (var state in new[] { SubscriptionState.Active, SubscriptionState.CancelAtPeriodEnd, SubscriptionState.Trial, SubscriptionState.PastDue })
            {
                await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.Id == subscription.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.State, state).SetProperty(x => x.PeriodStart, boundary.AddTicks(1))
                    .SetProperty(x => x.PeriodEnd, boundary.AddDays(30))
                    .SetProperty(x => x.TrialEndsAt, boundary.AddDays(7)).SetProperty(x => x.GraceEndsAt, boundary.AddDays(3)), ct);
                Assert.False(await EntitlementService.FeatureAccessQuery(db, workspace.Id, PlanFeature.ExchangeTestnet, boundary).AnyAsync(ct));
                await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.Id == subscription.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.PeriodStart, boundary), ct);
                Assert.True(await EntitlementService.FeatureAccessQuery(db, workspace.Id, PlanFeature.ExchangeTestnet, boundary).AnyAsync(ct));
                await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.Id == subscription.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.PeriodEnd, boundary), ct);
                Assert.False(await EntitlementService.FeatureAccessQuery(db, workspace.Id, PlanFeature.ExchangeTestnet, boundary).AnyAsync(ct));
            }
            await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.Id == subscription.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.State, SubscriptionState.Active).SetProperty(x => x.PeriodStart, subscription.PeriodStart)
                .SetProperty(x => x.PeriodEnd, subscription.PeriodEnd), ct);
            var service = new ExchangeConnectionService(factory, gateway, new EphemeralDataProtectionProvider(), rights, new AuditWriter(factory));
            var command = new ConnectExchangeTestnetCommand(workspace.Id, "owner", "BINANCE", "Test hesabı", MarketType.Spot, "fixture-key", "fixture-secret");

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConnectTestnetAsync(command, ct));
            Assert.Equal(0, gateway.Requests);
            await db.Users.Where(x => x.Id == "owner").ExecuteUpdateAsync(s => s.SetProperty(x => x.TwoFactorEnabled, true), ct);
            var connected = await service.ConnectTestnetAsync(command, ct);
            var initial = await ReadAsync();
            Assert.Equal(ExchangeHealthState.Healthy, initial.HealthState);
            Assert.Contains("ACCOUNT_WITHDRAW_DISABLED", initial.GrantedCapabilitiesJson);
            var secret = await db.WorkspaceSecrets.IgnoreQueryFilters().AsNoTracking().SingleAsync(ct);
            Assert.DoesNotContain("fixture-key", secret.ProtectedValue);
            Assert.DoesNotContain("fixture-secret", secret.ProtectedValue);
            Assert.Single(await service.ListAsync(workspace.Id, "owner", ct));

            var requestCount = gateway.Requests;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ValidateAsync(workspace.Id, "outsider", connected.Id, ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ValidateAsync(Guid.NewGuid(), "owner", connected.Id, ct));
            rights.Allowed = false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
            Assert.Equal(requestCount, gateway.Requests);
            rights.Allowed = true;

            foreach (var invalidCapabilities in new[] { "[]", "invalid", "[\"SPOT\",\"PERPETUAL\"]" })
            {
                await db.ExchangeConnections.IgnoreQueryFilters().Where(x => x.Id == connected.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.GrantedCapabilitiesJson, invalidCapabilities)
                        .SetProperty(x => x.HealthState, ExchangeHealthState.Healthy), ct);
                var resolver = new TestnetCredentialResolver(factory, new EphemeralDataProtectionProvider());
                foreach (var requestedMarket in new[] { MarketType.Spot, MarketType.Perpetual })
                {
                    var resolverFailure = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() =>
                        resolver.ResolveAsync(workspace.Id, connected.Id, requestedMarket, ct));
                    Assert.Equal(ExchangeConnectionFailureCode.MarketUnverified, resolverFailure.Code);
                }
                var invalidSummary = Assert.Single(await service.ListAsync(workspace.Id, "owner", ct));
                Assert.Equal(ExchangeHealthState.Error, invalidSummary.HealthState);
                Assert.False(Enum.IsDefined(invalidSummary.MarketType));
                var failure = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
                Assert.Equal(ExchangeConnectionFailureCode.MarketUnverified, failure.Code);
                Assert.Equal(requestCount, gateway.Requests);
                Assert.Equal(ExchangeHealthState.Error, (await ReadAsync()).HealthState);
                Assert.Equal(initial.LastSuccessfulCallAt, (await ReadAsync()).LastSuccessfulCallAt);
            }
            await db.ExchangeConnections.IgnoreQueryFilters().Where(x => x.Id == connected.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.GrantedCapabilitiesJson, initial.GrantedCapabilitiesJson), ct);

            gateway.Failure = new HttpRequestException("synthetic transport failure");
            await Assert.ThrowsAsync<HttpRequestException>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
            var degraded = await ReadAsync();
            Assert.Equal(ExchangeHealthState.Degraded, degraded.HealthState);
            Assert.Equal(initial.LastSuccessfulCallAt, degraded.LastSuccessfulCallAt);
            Assert.True(degraded.LastValidatedAt >= initial.LastValidatedAt);

            gateway.Failure = null;
            gateway.Account = "{\"canTrade\":false,\"canWithdraw\":false}";
            await Assert.ThrowsAsync<ExchangeConnectionFailure>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
            Assert.Equal(ExchangeHealthState.InvalidPermissions, (await ReadAsync()).HealthState);
            gateway.Account = "{\"canTrade\":true}";
            await Assert.ThrowsAsync<ExchangeConnectionFailure>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
            var unverified = await ReadAsync();
            Assert.Equal(ExchangeHealthState.Error, unverified.HealthState);

            using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                gateway.BeforeRequest = () => cancelled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, cancelled.Token));
            }
            var afterCancel = await ReadAsync();
            Assert.Equal(unverified.HealthState, afterCancel.HealthState);
            Assert.Equal(unverified.LastValidatedAt, afterCancel.LastValidatedAt);
            gateway.BeforeRequest = null;
            gateway.Account = "{\"canTrade\":true,\"canWithdraw\":false}";
            await service.ValidateAsync(workspace.Id, "owner", connected.Id, ct);
            Assert.Equal(ExchangeHealthState.Healthy, (await ReadAsync()).HealthState);

            // A late old-key failure must not overwrite a successfully rotated connection.
            await RejectStaleAsync(async () =>
            {
                var rotated = await service.ConnectTestnetAsync(command with { ApiKey = "rotated-key", ApiSecret = "rotated-secret" }, ct);
                Assert.Equal(connected.Id, rotated.Id);
            }, failOldRequest: true);
            Assert.Equal(ExchangeHealthState.Healthy, (await ReadAsync()).HealthState);

            // Two same-key validations: only the first completed observation may update this snapshot.
            await RejectStaleAsync(async () => { await service.ValidateAsync(workspace.Id, "owner", connected.Id, ct); });
            Assert.Equal(ExchangeHealthState.Healthy, (await ReadAsync()).HealthState);

            // Revocation wins even if an in-flight old verification later succeeds.
            await RejectStaleAsync(async () =>
            {
                await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.Id == subscription.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SubscriptionState.Cancelled), ct);
            });
            Assert.Equal(ExchangeHealthState.Healthy, (await ReadAsync()).HealthState);
            Assert.False(await actualRights.HasFeatureAsync(workspace.Id, PlanFeature.ExchangeTestnet, ct));
            var secretsBeforeDeniedConnect = await db.WorkspaceSecrets.IgnoreQueryFilters().CountAsync(ct);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConnectTestnetAsync(command, ct));
            Assert.Equal(secretsBeforeDeniedConnect, await db.WorkspaceSecrets.IgnoreQueryFilters().CountAsync(ct));
            await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.Id == subscription.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SubscriptionState.Active), ct);
            Assert.True(await actualRights.HasFeatureAsync(workspace.Id, PlanFeature.ExchangeTestnet, ct));

            var beforePermissionChange = await ReadAsync();
            await RejectStaleAsync(async () =>
            {
                await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspace.Id && x.UserId == "owner")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), ct);
            });
            Assert.Equal(beforePermissionChange.LastValidatedAt, (await ReadAsync()).LastValidatedAt);
            await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspace.Id && x.UserId == "owner")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true), ct);

            await RejectStaleAsync(async () =>
            {
                await db.Users.Where(x => x.Id == "owner").ExecuteUpdateAsync(s => s.SetProperty(x => x.TwoFactorEnabled, false), ct);
            }, failOldRequest: true);
            Assert.Equal(beforePermissionChange.LastValidatedAt, (await ReadAsync()).LastValidatedAt);
            Assert.Equal(beforePermissionChange.HealthState, (await ReadAsync()).HealthState);
            await db.Users.Where(x => x.Id == "owner").ExecuteUpdateAsync(s => s.SetProperty(x => x.TwoFactorEnabled, true), ct);

            await RejectStaleAsync(() => service.RevokeAsync(workspace.Id, "owner", connected.Id, ct));
            Assert.Equal(ExchangeHealthState.Revoked, (await ReadAsync()).HealthState);
            Assert.Empty(await service.ListAsync(workspace.Id, "owner", ct));
            connected = await service.ConnectTestnetAsync(command, ct);
            secret = await db.WorkspaceSecrets.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.RevokedAt == null, ct);

            // A secret can be revoked independently; this must not leave stale Healthy status.
            requestCount = gateway.Requests;
            await db.WorkspaceSecrets.IgnoreQueryFilters().Where(x => x.Id == secret.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow), ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
            Assert.Equal(ExchangeHealthState.Error, (await ReadAsync()).HealthState);
            Assert.Equal(requestCount, gateway.Requests);

            rights.Allowed = false; // Plan loss must not prevent safe credential removal.
            await service.RevokeAsync(workspace.Id, "owner", connected.Id, ct);
            Assert.Empty(await service.ListAsync(workspace.Id, "owner", ct));
            Assert.Equal(ExchangeHealthState.Revoked, (await ReadAsync()).HealthState);
            Assert.False(await db.WorkspaceSecrets.IgnoreQueryFilters().AnyAsync(x => x.RevokedAt == null, ct));
            rights.Allowed = true;
            requestCount = gateway.Requests;
            await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ValidateAsync(workspace.Id, "owner", connected.Id, ct));
            Assert.Equal(requestCount, gateway.Requests);
            var details = string.Join(" ", await db.AuditLogs.IgnoreQueryFilters().Select(x => x.DetailJson).ToArrayAsync(ct));
            Assert.DoesNotContain("fixture-key", details);
            Assert.DoesNotContain("fixture-secret", details);
            Assert.DoesNotContain("rotated-secret", details);

            async Task RejectStaleAsync(Func<Task> concurrent, bool failOldRequest = false)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                gateway.BeforeRequestAsync = async () =>
                {
                    entered.SetResult();
                    await release.Task.WaitAsync(ct);
                    if (failOldRequest) throw new HttpRequestException("stale synthetic failure");
                };
                var pending = service.ValidateAsync(workspace.Id, "owner", connected.Id, ct);
                await entered.Task.WaitAsync(ct);
                try { await concurrent(); }
                finally { release.TrySetResult(); }
                var error = await Assert.ThrowsAsync<ExchangeConnectionFailure>(() => pending);
                Assert.Equal(ExchangeConnectionFailureCode.ConnectionChanged, error.Code);
            }

            Task<ExchangeConnection> ReadAsync() => db.ExchangeConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == connected.Id, ct);
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonExchangeTest_", databaseName);
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class Rights : IEntitlementService
    {
        public bool Allowed { get; set; } = true;
        public Task<bool> HasFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default) => Task.FromResult(Allowed);
        public Task RequireFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default) =>
            Allowed ? Task.CompletedTask : Task.FromException(new UnauthorizedAccessException());
    }
    private sealed class Gateway : HttpMessageHandler, IHttpClientFactory
    {
        public int Requests { get; private set; }
        public Exception? Failure { get; set; }
        public Action? BeforeRequest { get; set; }
        public Func<Task>? BeforeRequestAsync { get; set; }
        public string Account { get; set; } = "{\"canTrade\":true,\"canWithdraw\":false}";
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("testnet.binance.vision", request.RequestUri!.Host);
            BeforeRequest?.Invoke();
            var pause = BeforeRequestAsync;
            BeforeRequestAsync = null;
            if (pause is not null) await pause();
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            var json = request.RequestUri.AbsolutePath.EndsWith("/time") ? "{\"serverTime\":123456789}" : Account;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
}
