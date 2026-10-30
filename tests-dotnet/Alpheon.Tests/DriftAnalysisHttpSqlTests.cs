using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Alpheon.Tests;

public sealed class DriftAnalysisHttpSqlTests
{
    [LocalSqlFact]
    public async Task RealReportPipelineChecksWorkspaceVersionCurrencyPeriodAndArtifactIntegrity()
    {
        var databaseName = "AlpheonDriftE2E_" + Guid.NewGuid().ToString("N");
        var root = Directory.CreateTempSubdirectory("AlpheonDriftE2E_").FullName;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", ContentRootPath = root });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<IdentityOptions>(x => x.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        builder.Services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        builder.Services.AddDbContextFactory<ApplicationDbContext>(x => x.UseSqlServer(new SqlConnectionStringBuilder
        { DataSource = "localhost", InitialCatalog = databaseName, IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 5 }.ConnectionString));
        const string masterKey = "local-drift-fixture-master-key-only";
        builder.Services.Configure<PythonEngineOptions>(x => { x.BacktestArtifactsPath = "artifacts"; x.ApiKey = masterKey; });
        builder.Services.AddScoped<IEntitlementService, EntitlementService>();
        builder.Services.AddScoped<IAuditWriter, AuditWriter>();
        builder.Services.AddScoped<IBacktestArtifactService, BacktestArtifactService>();
        builder.Services.AddHttpClient<IDriftAnalysisService, DriftAnalysisService>();
        await using var app = builder.Build();
        var factory = app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var outcomes = new List<object>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var created = false;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            created = true;
            var workspace = new Workspace { Name = "Drift fixture", Slug = "drift" };
            var other = new Workspace { Name = "Other", Slug = "other" };
            var plan = new SubscriptionPlan { Code = "DRIFT_E2E", Name = "Fixture", Description = "Fixture", Features = PlanFeature.PriorityReports };
            db.AddRange(workspace, other, plan);
            db.Users.Add(new ApplicationUser { Id = "reader", UserName = "reader" });
            db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "reader", Role = WorkspaceRole.Viewer });
            db.WorkspaceSubscriptions.Add(new WorkspaceSubscription { WorkspaceId = workspace.Id, SubscriptionPlanId = plan.Id,
                State = SubscriptionState.Active, PeriodStart = DateTimeOffset.UtcNow.AddDays(-1), PeriodEnd = DateTimeOffset.UtcNow.AddDays(1) });
            var start = TrainingDemoData.Start; var end = TrainingDemoData.End;
            const string config = "{\"initial_capital\":100000,\"settlement_asset\":\"TRY\"}";
            var strategy = new StrategyDefinition { WorkspaceId = workspace.Id, Name = "Fixture", OwnerUserId = "reader" };
            var version = new StrategyVersion { WorkspaceId = workspace.Id, StrategyDefinitionId = strategy.Id, CreatedByUserId = "reader",
                CanonicalConfigJson = config, ConfigHash = new string('a', 64), EngineVersion = "alpheon-core-v1" };
            var differentVersion = new StrategyVersion { WorkspaceId = workspace.Id, StrategyDefinitionId = strategy.Id, CreatedByUserId = "reader",
                VersionNumber = 2, CanonicalConfigJson = config, ConfigHash = new string('b', 64), EngineVersion = "alpheon-core-v1" };
            const string csv = "position_id,symbol,entry_time,exit_time,net_pnl,fees,funding,reason\n" +
                "b1,BTCTRY,2026-09-02T00:00:00+00:00,2026-09-03T00:00:00+00:00,150,20,5,\"quoted, reason\"\n" +
                "b2,ETHTRY,2026-09-04T00:00:00+00:00,2026-09-05T00:00:00+00:00,-100,20,-5,stop\n" +
                "before,BTCTRY,2026-08-31T00:00:00+00:00,2026-09-03T00:00:00+00:00,999,20,5,before\n";
            var bytes = Encoding.UTF8.GetBytes(csv); var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var run = new BacktestRun { WorkspaceId = workspace.Id, StrategyVersionId = version.Id, RequestedByUserId = "reader",
                ConfigHash = version.ConfigHash, EngineVersion = version.EngineVersion, DataSetId = "fixture", DataHash = hash, CostModelSnapshotJson = "{}",
                StartAt = start, EndAt = end, State = BacktestState.Succeeded, TradeLedgerHash = hash, ArtifactRetainUntil = DateTimeOffset.UtcNow.AddDays(1),
                ArtifactManifestJson = JsonSerializer.Serialize(new { version = 2, files = new[] { "trades.csv" }, hashes = new Dictionary<string,string> { ["trades.csv"] = hash } }) };
            var engine = new EngineInstance { WorkspaceId = workspace.Id, BaseUrl = "pending", DatabasePath = "fixture-only", State = EngineState.Healthy };
            var deployment = new Deployment { WorkspaceId = workspace.Id, Name = "Paper fixture", CreatedByUserId = "reader",
                StrategyVersionId = version.Id, BacktestRunId = run.Id, EngineInstanceId = engine.Id, Mode = DeploymentMode.Paper,
                State = DeploymentState.Paused, SettlementAsset = "TRY", StartedAt = start };
            db.AddRange(strategy, version, differentVersion, run, engine, deployment);
            var directory = BacktestArtifactRetentionPolicy.ResolveJobDirectory(Path.Combine(root, "artifacts"), workspace.Id, run.Id);
            Directory.CreateDirectory(directory); var artifact = Path.Combine(directory, "trades.csv");
            await File.WriteAllBytesAsync(artifact, bytes, ct);
            var evidenceAsset = "TRY"; var evidenceCapital = 100000; var engineFails = false;
            app.MapGet("/internal/v1/status", (HttpRequest request) => Authorized(request) ? Results.Json(new BotHealthDto(new("HEALTHY", end, 0, end, "connected", "fixture"), null)) : Results.Unauthorized());
            app.MapGet("/internal/v1/drift-evidence", (HttpRequest request) =>
            {
                if (!Authorized(request)) return Results.Unauthorized();
                if (engineFails) return Results.StatusCode(503);
                return Results.Json(new { period_start = DateTimeOffset.Parse(request.Query["from"]!), period_end = DateTimeOffset.Parse(request.Query["to"]!),
                    settlement_asset = evidenceAsset, initial_capital = evidenceCapital, excluded_positions = 2,
                    trades = new[] { new { position_id = "p1", symbol = "BTCTRY", entry_at = start.AddDays(1), exit_at = start.AddDays(2), net_pnl = 110, fees = 25, funding = -5 } } });
            });
            bool Authorized(HttpRequest request) => request.Headers["X-Alpheon-Internal-Key"] == WorkspaceEngineApiKey.Derive(masterKey, workspace.Id, engine.Id)
                && request.Headers["X-Alpheon-Workspace-Id"] == workspace.Id.ToString("D");
            // Fixture-only HTTP boundary; authorization below is the real service membership check.
            app.MapGet("/fixture/report/{space:guid}/{user}", async (Guid space, string user, IDriftAnalysisService service) =>
            {
                try { return Results.Json(await service.AnalyzeAsync(space, user, run.Id, deployment.Id, ct)); }
                catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or FileNotFoundException) { return Results.StatusCode(422); }
            });
            await app.StartAsync(ct); engine.BaseUrl = app.Urls.Single(); await db.SaveChangesAsync(ct);
            using var client = new HttpClient { BaseAddress = new Uri(engine.BaseUrl) };
            string Url(Guid? space = null, string user = "reader") => $"/fixture/report/{space ?? workspace.Id}/{user}";
            var report = await client.GetFromJsonAsync<DriftAnalysisReport>(Url(), ct);
            Assert.NotNull(report); Assert.Equal(50, report.Backtest.NetPnl); Assert.Equal(110, report.Paper.NetPnl);
            Assert.Equal(60, report.NetDifference); Assert.Equal(-5, report.Paper.Funding); Assert.Equal(2, report.Backtest.ClosedPositions);
            outcomes.Add(new { scenario = "valid-lifecycle-common-cut", passed = true, report });
            async Task Expect(string name, HttpStatusCode code, string? url = null)
            { using var response = await client.GetAsync(url ?? Url(), ct); Assert.Equal(code, response.StatusCode); outcomes.Add(new { scenario = name, passed = true, status = (int)code }); }
            await Expect("foreign-workspace", HttpStatusCode.Forbidden, Url(other.Id));
            await Expect("non-member", HttpStatusCode.Forbidden, Url(user: "outsider"));
            deployment.StrategyVersionId = differentVersion.Id; await db.SaveChangesAsync(ct);
            await Expect("different-version", HttpStatusCode.UnprocessableEntity);
            deployment.StrategyVersionId = version.Id; deployment.Mode = DeploymentMode.Testnet; await db.SaveChangesAsync(ct);
            await Expect("testnet-cannot-claim-paper-pnl", HttpStatusCode.UnprocessableEntity);
            deployment.Mode = DeploymentMode.Paper; await db.SaveChangesAsync(ct);
            evidenceAsset = "USDT"; await Expect("currency-mismatch", HttpStatusCode.UnprocessableEntity); evidenceAsset = "TRY";
            evidenceCapital = 99999; await Expect("capital-mismatch", HttpStatusCode.UnprocessableEntity); evidenceCapital = 100000;
            deployment.StartedAt = end; await db.SaveChangesAsync(ct); await Expect("no-overlap", HttpStatusCode.UnprocessableEntity);
            deployment.StartedAt = start; await db.SaveChangesAsync(ct);
            engineFails = true; await Expect("incomplete-engine-evidence", HttpStatusCode.UnprocessableEntity); engineFails = false;
            await File.WriteAllTextAsync(artifact, csv + "tampered", ct); await Expect("tampered-ledger", HttpStatusCode.UnprocessableEntity);
            await File.WriteAllBytesAsync(artifact, bytes, ct);
            run.ArtifactRetainUntil = DateTimeOffset.UtcNow.AddDays(-1); await db.SaveChangesAsync(ct);
            await Expect("expired-artifact", HttpStatusCode.UnprocessableEntity);
            plan.Features = PlanFeature.None; await db.SaveChangesAsync(ct); await Expect("missing-report-entitlement", HttpStatusCode.Forbidden);
            var output = Environment.GetEnvironmentVariable("ALPHEON_DRIFT_E2E_OUTPUT");
            if (!string.IsNullOrWhiteSpace(output)) { Directory.CreateDirectory(Path.GetDirectoryName(output)!); await File.WriteAllTextAsync(output, JsonSerializer.Serialize(outcomes, new JsonSerializerOptions { WriteIndented = true }), ct); }
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            Assert.StartsWith("AlpheonDriftE2E_", databaseName); Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            if (created) await db.Database.EnsureDeletedAsync();
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("AlpheonDriftE2E_", Path.GetFileName(root)); Directory.Delete(root, recursive: true);
        }
    }
}
