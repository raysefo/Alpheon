using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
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

public sealed class PortfolioEvidenceHttpSqlTests
{
    [LocalSqlFact]
    public async Task WorkspacePortfolioAndRetainedScenarioEvidencePipeline()
    {
        var database = "AlpheonPortfolioE2E_" + Guid.NewGuid().ToString("N");
        var root = Directory.CreateTempSubdirectory("AlpheonPortfolioE2E_").FullName;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", ContentRootPath = root });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<IdentityOptions>(x => x.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        builder.Services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        builder.Services.AddDbContextFactory<ApplicationDbContext>(x => x.UseSqlServer(new SqlConnectionStringBuilder
        { DataSource = "localhost", InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true, ConnectTimeout = 5 }.ConnectionString));
        const string key = "portfolio-e2e-local-master-key-only";
        builder.Services.Configure<PythonEngineOptions>(x => { x.ApiKey = key; x.BacktestArtifactsPath = "artifacts"; });
        builder.Services.AddScoped<IEntitlementService, EntitlementService>();
        builder.Services.AddScoped<IAuditWriter, AuditWriter>();
        builder.Services.AddScoped<IBacktestArtifactService, BacktestArtifactService>();
        builder.Services.AddScoped<IUncertaintyService, UncertaintyService>();
        builder.Services.AddHttpClient<IWorkspaceRiskService, WorkspaceRiskService>(x => x.Timeout = TimeSpan.FromSeconds(3));
        await using var app = builder.Build();
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90)); var ct = timeout.Token;
        var outcomes = new List<object>(); var created = false;
        try
        {
            await db.Database.EnsureCreatedAsync(ct); created = true;
            var workspace = new Workspace { Name = "Portfolio fixture", Slug = "portfolio" };
            var other = new Workspace { Name = "Other", Slug = "other" };
            var plan = new SubscriptionPlan { Code = "PORTFOLIO_E2E", Name = "Fixture", Description = "Fixture", Features = PlanFeature.PriorityReports };
            db.AddRange(workspace, other, plan); db.Users.Add(new ApplicationUser { Id = "reader", UserName = "reader" });
            db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "reader", Role = WorkspaceRole.Viewer });
            db.WorkspaceSubscriptions.Add(new WorkspaceSubscription { WorkspaceId = workspace.Id, SubscriptionPlanId = plan.Id,
                State = SubscriptionState.Active, PeriodStart = DateTimeOffset.UtcNow.AddDays(-1), PeriodEnd = DateTimeOffset.UtcNow.AddDays(1) });
            var start = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero); var end = start.AddDays(30);
            var strategy = new StrategyDefinition { WorkspaceId = workspace.Id, Name = "Fixture", OwnerUserId = "reader" };
            var version = new StrategyVersion { WorkspaceId = workspace.Id, StrategyDefinitionId = strategy.Id, CreatedByUserId = "reader",
                CanonicalConfigJson = "{\"initial_capital\":10000,\"settlement_asset\":\"USDT\"}", ConfigHash = new string('a',64), EngineVersion = "alpheon-core-v1" };
            var nets = Enumerable.Range(0,120).Select(i => i % 17 < 10 ? -80m : 145m).ToArray();
            var trades = "position_id,symbol,entry_time,exit_time,net_pnl,fees,funding\n" + string.Join("\n", nets.Select((n,i) =>
                $"p{i},BTCUSDT,{start.AddHours(i * 2).ToString("O")},{start.AddHours(i * 2 + 1).ToString("O")},{n.ToString(CultureInfo.InvariantCulture)},2,-1")) + "\n";
            var equity = "timestamp,equity\n"; decimal balance = 10000;
            for (var i = 0; i < nets.Length; i++) { balance += nets[i]; equity += start.AddHours(i * 2 + 1).ToString("O") + "," + balance.ToString(CultureInfo.InvariantCulture) + "\n"; }
            string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
            var run = new BacktestRun { WorkspaceId = workspace.Id, StrategyVersionId = version.Id, RequestedByUserId = "reader",
                ConfigHash = version.ConfigHash, EngineVersion = version.EngineVersion, DataSetId = "fixture", DataHash = new string('d',64), CostModelSnapshotJson = "{}",
                StartAt = start, EndAt = end, State = BacktestState.Succeeded, TradeLedgerHash = Hash(trades), ArtifactRetainUntil = DateTimeOffset.UtcNow.AddDays(1),
                MetricsJson = JsonSerializer.Serialize(new { settlement_asset = "USDT", trades = 120, closed_net_pnl = nets.Sum(), portfolio_net_pnl = nets.Sum(), open_net_pnl = 0, accounting_error = 0, final_equity = balance }) };
            string Manifest(bool withEquity = true, string? equityHash = null) => JsonSerializer.Serialize(new { version = 2,
                files = withEquity ? new[] { "trades.csv", "equity.csv" } : new[] { "trades.csv" },
                hashes = withEquity ? new Dictionary<string,string> { ["trades.csv"] = Hash(trades), ["equity.csv"] = equityHash ?? Hash(equity) } : new Dictionary<string,string> { ["trades.csv"] = Hash(trades) } });
            run.ArtifactManifestJson = Manifest(); db.AddRange(strategy, version, run);
            var engines = Enumerable.Range(0,4).Select(i => new EngineInstance { WorkspaceId = workspace.Id,
                BaseUrl = "pending" + i, DatabasePath = Path.Combine(root, i == 2 ? "ledger0.db" : $"ledger{i}.db"), State = EngineState.Healthy }).ToArray();
            for (var i = 0; i < engines.Length; i++) db.Add(new Deployment { WorkspaceId = workspace.Id, Name = "Paper " + i,
                CreatedByUserId = "reader", StrategyVersionId = version.Id, EngineInstanceId = engines[i].Id,
                Mode = DeploymentMode.Paper, State = DeploymentState.Paused, StartedAt = start, SettlementAsset = "USDT" });
            db.AddRange(engines);
            // A second deployment points at the first engine: its wallet must still count once.
            db.Add(new Deployment { WorkspaceId = workspace.Id, Name = "Alias", CreatedByUserId = "reader", StrategyVersionId = version.Id,
                EngineInstanceId = engines[0].Id, Mode = DeploymentMode.Paper, State = DeploymentState.Paused, StartedAt = start, SettlementAsset = "USDT" });
            db.Add(new Deployment { WorkspaceId = workspace.Id, Name = "Testnet", CreatedByUserId = "reader", StrategyVersionId = version.Id,
                Mode = DeploymentMode.Testnet, State = DeploymentState.Paused, StartedAt = start, SettlementAsset = "USDT" });
            var dir = BacktestArtifactRetentionPolicy.ResolveJobDirectory(Path.Combine(root,"artifacts"),workspace.Id,run.Id);
            Directory.CreateDirectory(dir); var tradesPath = Path.Combine(dir,"trades.csv"); var equityPath = Path.Combine(dir,"equity.csv");
            await File.WriteAllTextAsync(tradesPath,trades,ct); await File.WriteAllTextAsync(equityPath,equity,ct);
            var stale = false; var wrongAsset = false; var rejectKey = false;
            for (var index = 0; index < engines.Length; index++)
            {
                var i = index;
                app.MapGet($"/engine{i}/internal/v1/risk-evidence", (HttpRequest request) =>
                {
                    if (rejectKey || request.Headers["X-Alpheon-Internal-Key"] != WorkspaceEngineApiKey.Derive(key,workspace.Id,engines[i].Id) || request.Headers["X-Alpheon-Workspace-Id"] != workspace.Id.ToString("D")) return Results.Unauthorized();
                    if (i == 3) return Results.StatusCode(503);
                    var now = DateTimeOffset.UtcNow; var at = now.AddMinutes(-1);
                    var positions = new List<RiskPosition> { new("long", "BTCUSDT", "LONG", .1m,62000,60000,60000,at) };
                    if (i == 1) positions.Add(new("short","ETHUSDT","SHORT",2,2600,2800,2500,at));
                    var markets = positions.Select(p => new RiskMarket(p.Symbol, Enumerable.Range(0,40).Select(n => new RiskPrice(at.AddHours(n-39),p.MarkPrice!.Value + n)).ToArray())).ToArray();
                    return Results.Json(new { ledger_id = new string(i == 1 ? 'b' : 'a',64), settlement_asset = wrongAsset ? "TRY" : "USDT",
                        observed_at = stale ? now.AddHours(-1) : now, equity = 10000, timeframe_seconds = 3600, positions, markets },
                        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
                });
            }
            app.MapGet("/fixture/risk/{space:guid}/{user}", async (Guid space,string user,IWorkspaceRiskService service) =>
            { try { return Results.Json(await service.ReadAsync(space,user,30,ct)); } catch (UnauthorizedAccessException) { return Results.StatusCode(403); } });
            app.MapGet("/fixture/scenarios/{space:guid}/{user}", async (Guid space,string user,HttpRequest http,IUncertaintyService service) =>
            {
                try { return Results.Json(await service.AnalyzeAsync(space,user,new(run.Id,1000,5,42,10,decimal.Parse(http.Query["cost"].FirstOrDefault() ?? "0", CultureInfo.InvariantCulture)),ct)); }
                catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or FileNotFoundException) { return Results.StatusCode(422); }
            });
            await app.StartAsync(ct); var baseUrl = app.Urls.Single();
            for (var i=0;i<engines.Length;i++) engines[i].BaseUrl = baseUrl + "/engine" + i;
            await db.SaveChangesAsync(ct); using var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
            string RiskUrl(Guid? space=null,string user="reader") => $"/fixture/risk/{space ?? workspace.Id}/{user}";
            string ScenarioUrl(Guid? space=null,string user="reader",int cost=0) => $"/fixture/scenarios/{space ?? workspace.Id}/{user}?cost={cost}";
            void Passed(string name,object? detail=null) => outcomes.Add(new { scenario=name,passed=true,detail });
            async Task Expect(string name,string url,HttpStatusCode status)
            { using var response=await client.GetAsync(url,ct); Assert.Equal(status,response.StatusCode); Passed(name,new {status=(int)status}); }
            var snapshot = (await client.GetFromJsonAsync<WorkspaceRiskSnapshot>(RiskUrl(),ct))!;
            var total = WorkspaceRiskCalculator.Aggregate(snapshot.Engines).Single();
            Assert.Equal(4,snapshot.Engines.Count); Assert.Equal(20000,total.Equity); Assert.Equal(17000,total.GrossNotional);
            Assert.Equal(7000,total.NetNotional); Assert.Equal(800,total.EntryStopRisk); Assert.Equal(600,total.MarkStopRisk);
            Assert.Equal(1,total.UnknownEngines); Assert.Equal(1,snapshot.ExcludedTestnetDeployments); Assert.True(total.Coins.Single(x=>x.Symbol=="BTCUSDT").SameDirectionOverlap);
            Passed("risk-deduplicated-wallet-position-deployment-and-long-short-stop",new {snapshot,total});
            var withoutFirst=WorkspaceRiskCalculator.Aggregate(snapshot.Engines.Where(x=>x.EngineId!=engines[0].Id)).Single();
            Assert.Equal(20000,withoutFirst.Equity); Passed("what-if-preserves-shared-ledger-on-selected-alias");
            await Expect("risk-foreign-workspace",RiskUrl(other.Id),HttpStatusCode.Forbidden);
            await Expect("risk-nonmember",RiskUrl(user:"outsider"),HttpStatusCode.Forbidden);
            stale=true; var old=(await client.GetFromJsonAsync<WorkspaceRiskSnapshot>(RiskUrl(),ct))!;
            Assert.Equal(0,WorkspaceRiskCalculator.Aggregate(old.Engines).Single().KnownEngines); Passed("stale-evidence-is-unknown-not-zero"); stale=false;
            wrongAsset=true; Assert.All((await client.GetFromJsonAsync<WorkspaceRiskSnapshot>(RiskUrl(),ct))!.Engines,x=>Assert.Equal("unavailable",x.Status)); Passed("risk-asset-mismatch"); wrongAsset=false;
            rejectKey=true; Assert.All((await client.GetFromJsonAsync<WorkspaceRiskSnapshot>(RiskUrl(),ct))!.Engines,x=>Assert.Equal("unavailable",x.Status)); Passed("per-engine-key-rejection"); rejectKey=false;
            var foreignEngine=new EngineInstance { WorkspaceId=other.Id, BaseUrl=engines[0].BaseUrl,DatabasePath=engines[0].DatabasePath,State=EngineState.Healthy };
            db.Add(foreignEngine); await db.SaveChangesAsync(ct);
            var isolated=(await client.GetFromJsonAsync<WorkspaceRiskSnapshot>(RiskUrl(),ct))!;
            Assert.Equal("unavailable",isolated.Engines.Single(x=>x.EngineId==engines[0].Id).Status); Assert.Equal("unavailable",isolated.Engines.Single(x=>x.EngineId==engines[2].Id).Status); Passed("foreign-shared-route-and-ledger-blocked");
            db.Remove(foreignEngine); await db.SaveChangesAsync(ct);
            var report=(await client.GetFromJsonAsync<UncertaintyReport>(ScenarioUrl(),ct))!;
            Assert.Equal("EquityMTM",report.Evidence.Source); Assert.Equal(120,report.Evidence.ClosedPositions); Assert.Equal(1000,report.Baseline!.Outcomes.Count);
            Assert.Equal(report.Baseline.Outcomes,report.Stressed!.Outcomes); Passed("verified-retained-equity-and-cost-complete-trade-pipeline",report);
            var repeat=(await client.GetFromJsonAsync<UncertaintyReport>(ScenarioUrl(),ct))!;
            Assert.Equal(JsonSerializer.Serialize(report),JsonSerializer.Serialize(repeat)); Passed("same-seed-exact-repeat");
            var stressed=(await client.GetFromJsonAsync<UncertaintyReport>(ScenarioUrl(cost:10),ct))!;
            Assert.Equal(report.Baseline.Outcomes,stressed.Baseline!.Outcomes); Assert.True(stressed.Stressed!.Return.P50 < stressed.Baseline.Return.P50); Passed("paired-extra-cost-without-double-subtracting-existing-fees");
            await Expect("scenario-foreign-workspace",ScenarioUrl(other.Id),HttpStatusCode.Forbidden);
            await Expect("scenario-nonmember",ScenarioUrl(user:"outsider"),HttpStatusCode.Forbidden);
            await Expect("invalid-negative-extra-cost",ScenarioUrl(cost:-1),HttpStatusCode.UnprocessableEntity);
            await File.WriteAllTextAsync(tradesPath,trades+"tampered",ct); await Expect("tampered-trade-hash",ScenarioUrl(),HttpStatusCode.UnprocessableEntity); await File.WriteAllTextAsync(tradesPath,trades,ct);
            await File.WriteAllTextAsync(equityPath,equity+"tampered",ct); await Expect("tampered-equity-does-not-fallback",ScenarioUrl(),HttpStatusCode.UnprocessableEntity); await File.WriteAllTextAsync(equityPath,equity,ct);
            // Hash-valid malformed series must still be rejected by semantic validation.
            var reversedEquity="timestamp,equity\n"+string.Join("\n",equity.TrimEnd().Split('\n').Skip(1).Reverse())+"\n";
            await File.WriteAllTextAsync(equityPath,reversedEquity,ct); run.ArtifactManifestJson=Manifest(equityHash:Hash(reversedEquity)); await db.SaveChangesAsync(ct);
            await Expect("hash-valid-unsorted-equity-rejected",ScenarioUrl(),HttpStatusCode.UnprocessableEntity);
            await File.WriteAllTextAsync(equityPath,equity,ct); run.ArtifactManifestJson=Manifest();
            var originalMetrics=run.MetricsJson; run.MetricsJson=JsonSerializer.Serialize(new { settlement_asset="USDT",trades=120,closed_net_pnl=nets.Sum(),portfolio_net_pnl=nets.Sum()+100,open_net_pnl=100,accounting_error=0,final_equity=balance });
            await db.SaveChangesAsync(ct); await Expect("capital-and-mtm-accounting-mismatch-rejected",ScenarioUrl(),HttpStatusCode.UnprocessableEntity);
            run.MetricsJson=originalMetrics;
            run.ArtifactManifestJson=Manifest(false); await db.SaveChangesAsync(ct);
            var closed=(await client.GetFromJsonAsync<UncertaintyReport>(ScenarioUrl(),ct))!; Assert.Equal("ClosedPositionNet",closed.Evidence.Source); Assert.Null(closed.Evidence.EquityHash); Passed("explicit-closed-net-source-for-manifest-without-equity");
            run.ArtifactManifestJson=Manifest(); version.EngineVersion="wrong-version"; await db.SaveChangesAsync(ct); await Expect("version-mismatch",ScenarioUrl(),HttpStatusCode.UnprocessableEntity);
            version.EngineVersion=run.EngineVersion; run.ArtifactRetainUntil=DateTimeOffset.UtcNow.AddDays(-1); await db.SaveChangesAsync(ct); await Expect("retention-expired",ScenarioUrl(),HttpStatusCode.UnprocessableEntity);
            run.ArtifactRetainUntil=DateTimeOffset.UtcNow.AddDays(1); plan.Features=PlanFeature.None; await db.SaveChangesAsync(ct); await Expect("report-entitlement-required",ScenarioUrl(),HttpStatusCode.Forbidden);
            var output=Environment.GetEnvironmentVariable("ALPHEON_PORTFOLIO_E2E_OUTPUT");
            if (!string.IsNullOrWhiteSpace(output)) { Directory.CreateDirectory(Path.GetDirectoryName(output)!); await File.WriteAllTextAsync(output,JsonSerializer.Serialize(outcomes,new JsonSerializerOptions {WriteIndented=true}),ct); }
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            Assert.StartsWith("AlpheonPortfolioE2E_",database); Assert.Equal(database,db.Database.GetDbConnection().Database);
            if (created) await db.Database.EnsureDeletedAsync();
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()),Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("AlpheonPortfolioE2E_",Path.GetFileName(root)); Directory.Delete(root,recursive:true);
        }
    }
}
