using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class BacktestEvidenceAttestationSqlTests
{
    [LocalSqlFact]
    public async Task AttestationIsReusableWorkspaceBoundImmutableAndValidAfterPlanDowngrade()
    {
        var databaseName = "AlpheonEvidenceTest_" + Guid.NewGuid().ToString("N");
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
            var workspace = new Workspace { Name = "Kanıt", Slug = "kanit" };
            var other = new Workspace { Name = "Başka", Slug = "baska" };
            var strategy = new StrategyDefinition { WorkspaceId = workspace.Id, Name = "ETH BTC", OwnerUserId = "owner" };
            var version = new StrategyVersion
            {
                WorkspaceId = workspace.Id, StrategyDefinitionId = strategy.Id, VersionNumber = 2, SchemaVersion = 1,
                EngineVersion = "engine-1", CanonicalConfigJson = """{"market_type":"SPOT","settlement_asset":"BTC","selected_instruments":["ETH/BTC"]}""",
                ConfigHash = new string('a', 64), CreatedByUserId = "owner", StrategyDefinition = strategy
            };
            var run = new BacktestRun
            {
                WorkspaceId = workspace.Id, StrategyVersionId = version.Id, RequestedByUserId = "owner",
                ConfigHash = new string('a', 64), EngineVersion = "engine-1", DataSetId = "snapshot-1", DataHash = new string('b', 64),
                StartAt = DateTimeOffset.UtcNow.AddDays(-90), EndAt = DateTimeOffset.UtcNow.AddDays(-1), CostModelSnapshotJson = "{}",
                State = BacktestState.Succeeded, CompletedAt = DateTimeOffset.UtcNow.AddDays(-1), MetricsJson = "{}", GateResultsJson = "{}",
                TradeLedgerHash = new string('c', 64), SignalLedgerHash = new string('d', 64), StrategyVersion = version
            };
            db.AddRange(workspace, other, strategy, version, run);
            db.WorkspaceMemberships.AddRange(
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "owner", Role = WorkspaceRole.Owner },
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "viewer", Role = WorkspaceRole.Viewer },
                new WorkspaceMembership { WorkspaceId = other.Id, UserId = "other", Role = WorkspaceRole.Owner });
            await db.SaveChangesAsync(ct);

            var entitlement = new ToggleEntitlement();
            var service = new BacktestEvidenceAttestationService(factory, entitlement, new EphemeralDataProtectionProvider());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.IssueAsync(workspace.Id, "other", run.Id, ct));
            var issued = await service.IssueAsync(workspace.Id, "viewer", run.Id, ct);
            var repeated = await service.IssueAsync(workspace.Id, "owner", run.Id, ct);
            Assert.Equal(issued.VerificationCode, repeated.VerificationCode);
            Assert.Equal("BTC", issued.Evidence.SettlementAsset);
            Assert.Equal("ETH/BTC", Assert.Single(issued.Evidence.Instruments));

            var stored = await db.BacktestEvidenceAttestations.IgnoreQueryFilters().AsNoTracking().SingleAsync(ct);
            Assert.DoesNotContain(issued.VerificationCode, stored.ProtectedVerificationCode);
            Assert.DoesNotContain(issued.VerificationCode, stored.SnapshotJson);
            Assert.Equal(64, stored.VerificationHash.Length);
            strategy.Name = "Sonradan değişen ad";
            await db.SaveChangesAsync(ct);
            entitlement.Allowed = false;
            var verified = await service.VerifyAsync(issued.VerificationCode, ct);
            Assert.NotNull(verified);
            Assert.Equal("ETH BTC", verified.StrategyName);
            Assert.Null(await service.VerifyAsync(issued.VerificationCode + "x", ct));
            Assert.DoesNotContain(issued.VerificationCode,
                string.Join(' ', await db.AuditLogs.IgnoreQueryFilters().Select(x => x.DetailJson).ToArrayAsync(ct)));

            await db.BacktestEvidenceAttestations.IgnoreQueryFilters()
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.ValidUntil, DateTimeOffset.UtcNow.AddMinutes(-1)), ct);
            Assert.Null(await service.VerifyAsync(issued.VerificationCode, ct));
        }
        finally
        {
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonEvidenceTest_", databaseName);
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
