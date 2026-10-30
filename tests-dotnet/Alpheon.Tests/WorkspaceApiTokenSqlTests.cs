using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class WorkspaceApiTokenSqlTests
{
    [LocalSqlFact]
    public async Task TokenLifecycleEnforcesWorkspaceRoleScopePlanExpiryAndHashStorage()
    {
        var databaseName = "AlpheonApiTokenTest_" + Guid.NewGuid().ToString("N");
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
            var workspace = new Workspace { Name = "API A", Slug = "api-a" };
            var other = new Workspace { Name = "API B", Slug = "api-b" };
            db.AddRange(workspace, other);
            db.WorkspaceMemberships.AddRange(
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "owner", Role = WorkspaceRole.Owner },
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "viewer", Role = WorkspaceRole.Viewer },
                new WorkspaceMembership { WorkspaceId = other.Id, UserId = "other", Role = WorkspaceRole.Owner });
            await db.SaveChangesAsync(ct);
            var entitlement = new ToggleEntitlement();
            var service = new WorkspaceApiTokenService(factory, entitlement);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateAsync(workspace.Id, "viewer", "Viewer token", ApiAccessScope.AllRead, cancellationToken: ct));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateAsync(workspace.Id, "other", "Cross token", ApiAccessScope.AllRead, cancellationToken: ct));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.CreateAsync(workspace.Id, "owner", "Bad scope", ApiAccessScope.None, cancellationToken: ct));
            var issued = await service.CreateAsync(workspace.Id, "owner", "Rapor entegrasyonu", ApiAccessScope.ReportsRead | ApiAccessScope.SignalsRead, 30, ct);
            var header = "Bearer " + issued.PlainTextToken;
            var stored = await db.WorkspaceApiTokens.IgnoreQueryFilters().AsNoTracking().SingleAsync(ct);
            Assert.NotEqual(issued.PlainTextToken, stored.TokenHash);
            Assert.DoesNotContain(issued.PlainTextToken, stored.DisplayPrefix);
            Assert.Equal(64, stored.TokenHash.Length);
            Assert.Null(await service.AuthenticateAsync(header, ApiAccessScope.StrategiesRead, ct));
            var identity = await service.AuthenticateAsync(header, ApiAccessScope.ReportsRead, ct);
            Assert.NotNull(identity);
            Assert.Equal(workspace.Id, identity.WorkspaceId);
            var used = await db.WorkspaceApiTokens.IgnoreQueryFilters().AsNoTracking().SingleAsync(ct);
            Assert.Equal(1, used.AuthenticatedRequestCount);
            Assert.NotNull(used.LastUsedAt);
            Assert.Null(await service.AuthenticateAsync("Bearer " + issued.PlainTextToken + "x", ApiAccessScope.ReportsRead, ct));
            Assert.Empty(await service.ListAsync(other.Id, "other", ct));
            Assert.Single(await service.ListAsync(workspace.Id, "owner", ct));

            entitlement.Allowed = false;
            Assert.Null(await service.AuthenticateAsync(header, ApiAccessScope.ReportsRead, ct));
            entitlement.Allowed = true;
            await service.RevokeAsync(workspace.Id, "owner", issued.Token.Id, ct);
            Assert.Null(await service.AuthenticateAsync(header, ApiAccessScope.ReportsRead, ct));
            Assert.DoesNotContain(issued.PlainTextToken,
                string.Join(' ', await db.AuditLogs.IgnoreQueryFilters().Select(x => x.DetailJson).ToArrayAsync(ct)));

            var expired = await service.CreateAsync(workspace.Id, "owner", "Süresi dolan", ApiAccessScope.AllRead, 1, ct);
            await db.WorkspaceApiTokens.IgnoreQueryFilters().Where(x => x.Id == expired.Token.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), ct);
            Assert.Null(await service.AuthenticateAsync("Bearer " + expired.PlainTextToken, ApiAccessScope.SignalsRead, ct));
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonApiTokenTest_", databaseName);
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
