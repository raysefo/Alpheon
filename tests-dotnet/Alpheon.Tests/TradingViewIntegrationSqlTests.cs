using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class TradingViewIntegrationSqlTests
{
    [LocalSqlFact]
    public async Task WorkspaceRolePlanPairAndRetryBoundariesAreEnforced()
    {
        var databaseName = "AlpheonTradingViewTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder { DataSource = "localhost", InitialCatalog = databaseName, IntegratedSecurity = true, TrustServerCertificate = true };
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(identity => identity.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(connection.ConnectionString));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "A", Slug = "tv-a" };
            var other = new Workspace { Name = "B", Slug = "tv-b" };
            var strategy = new StrategyDefinition { WorkspaceId = workspace.Id, Name = "TRY stratejisi", OwnerUserId = "owner" };
            var version = new StrategyVersion
            {
                WorkspaceId = workspace.Id, StrategyDefinitionId = strategy.Id, VersionNumber = 1, SchemaVersion = 1,
                EngineVersion = "test", CanonicalConfigJson = "{\"selected_instruments\":[\"BTC/TRY\",\"ETH/TRY\"]}",
                ConfigHash = new string('a', 64), CreatedByUserId = "owner"
            };
            strategy.Versions.Add(version);
            db.AddRange(workspace, other, strategy);
            db.WorkspaceMemberships.AddRange(
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "owner", Role = WorkspaceRole.Owner },
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "viewer", Role = WorkspaceRole.Viewer },
                new WorkspaceMembership { WorkspaceId = other.Id, UserId = "other", Role = WorkspaceRole.Owner });
            await db.SaveChangesAsync(ct);

            var entitlement = new ToggleEntitlement();
            var integration = new TradingViewIntegrationService(factory, entitlement);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => integration.CreateAsync(workspace.Id, "viewer", version.Id, "TV ana", ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => integration.CreateAsync(workspace.Id, "other", version.Id, "TV ana", ct));
            var setup = await integration.CreateAsync(workspace.Id, "owner", version.Id, "TV ana", ct);
            Assert.DoesNotContain("secret", setup.JsonTemplate, StringComparison.OrdinalIgnoreCase);

            var now = DateTimeOffset.UtcNow;
            string Alert(string eventId, string symbol) => JsonSerializer.Serialize(new
            {
                event_id = eventId, symbol, action = "BUY", price = "1842500.50",
                time = now.ToString("O"), timeframe = "60", note = "TRY sinyali"
            });
            Assert.Equal("accepted", (await integration.IngestAsync(setup.Connection.Id, Alert("one", "BINANCE:BTCTRY"), ct)).Code);
            Assert.True((await integration.IngestAsync(setup.Connection.Id, Alert("one", "BINANCE:BTCTRY"), ct)).Duplicate);
            await Assert.ThrowsAsync<InvalidDataException>(() => integration.IngestAsync(setup.Connection.Id, Alert("wrong", "BTCUSDT"), ct));
            Assert.Single(await integration.ListSignalsAsync(workspace.Id, "viewer", cancellationToken: ct));
            Assert.Empty(await integration.ListSignalsAsync(other.Id, "other", cancellationToken: ct));

            entitlement.Allowed = false;
            Assert.Equal("muted_by_plan", (await integration.IngestAsync(setup.Connection.Id, Alert("two", "BTCTRY"), ct)).Code);
            Assert.Single(await integration.ListSignalsAsync(workspace.Id, "owner", cancellationToken: ct));
            entitlement.Allowed = true;
            Assert.Equal("accepted", (await integration.IngestAsync(setup.Connection.Id, Alert("two", "BTCTRY"), ct)).Code);
            await integration.RevokeAsync(workspace.Id, "owner", setup.Connection.Id, ct);
            Assert.Equal("connection_not_found", (await integration.IngestAsync(setup.Connection.Id, Alert("three", "BTCTRY"), ct)).Code);
            Assert.Empty(await integration.ListConnectionsAsync(workspace.Id, "owner", ct));
            var persisted = await db.ExternalSignalObservations.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
            Assert.Equal(2, persisted.Count);
            Assert.All(persisted, item => Assert.Equal(64, item.EventKeyHash.Length));
            Assert.DoesNotContain("one", string.Join(' ', await db.AuditLogs.IgnoreQueryFilters().Select(x => x.DetailJson).ToArrayAsync(ct)));
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonTradingViewTest_", databaseName);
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
}
