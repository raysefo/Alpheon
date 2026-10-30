using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Alpheon.Web.Integrations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class BacktestArtifactHttpSqlTests
{
    [LocalSqlFact]
    public async Task RealFileDownloadEnforcesIdentityWorkspacePlanAndManifestIntegrity()
    {
        var databaseName = "AlpheonExportTest_" + Guid.NewGuid().ToString("N");
        var root = Directory.CreateTempSubdirectory("AlpheonExportTest_").FullName;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing", ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(options => options.AddConcurrencyLimiter("exports", limit => limit.PermitLimit = 10));
        builder.Services.Configure<IdentityOptions>(x => x.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        builder.Services.Configure<PythonEngineOptions>(x => x.BacktestArtifactsPath = "artifacts");
        builder.Services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        builder.Services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = databaseName, IntegratedSecurity = true, TrustServerCertificate = true
        }.ConnectionString, sql => sql.EnableRetryOnFailure()));
        builder.Services.AddScoped<IWorkspaceService, WorkspaceService>();
        builder.Services.AddScoped<IEntitlementService, EntitlementService>();
        builder.Services.AddScoped<IAuditWriter, AuditWriter>();
        builder.Services.AddScoped<IBacktestArtifactService, BacktestArtifactService>();
        builder.Services.AddScoped<IBacktestPdfReportService, BacktestPdfReportService>();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapAlpheonBacktestArtifactEndpoints();
        var factory = app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        try
        {
            await db.Database.EnsureCreatedAsync(ct);
            var workspace = new Workspace { Name = "Export fixture", Slug = "export" };
            var other = new Workspace { Name = "Other fixture", Slug = "other" };
            var plan = new SubscriptionPlan { Code = "EXPORT_TEST", Name = "Fixture", Description = "Test only", Features = PlanFeature.PriorityReports };
            db.AddRange(workspace, other, plan);
            foreach (var (userId, space) in new[] { ("owner", workspace), ("other", other) })
            {
                db.Users.Add(new ApplicationUser { Id = userId, UserName = userId, ActiveWorkspaceId = space.Id });
                db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = space.Id, UserId = userId, Role = WorkspaceRole.Owner });
                db.WorkspaceSubscriptions.Add(new WorkspaceSubscription
                {
                    WorkspaceId = space.Id, SubscriptionPlanId = plan.Id, State = SubscriptionState.Active,
                    PeriodStart = DateTimeOffset.UtcNow.AddDays(-1), PeriodEnd = DateTimeOffset.UtcNow.AddDays(30)
                });
            }
            var strategy = new StrategyDefinition { WorkspaceId = workspace.Id, Name = "Fixture", OwnerUserId = "owner" };
            var version = new StrategyVersion
            {
                WorkspaceId = workspace.Id, StrategyDefinitionId = strategy.Id, CreatedByUserId = "owner",
                CanonicalConfigJson = "{}", ConfigHash = "fixture", EngineVersion = "fixture"
            };
            const string body = "symbol,settlement,net_pnl\nETHBTC,BTC,0.00042\n";
            var bytes = Encoding.UTF8.GetBytes(body);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string Manifest(string? value) => JsonSerializer.Serialize(new
            {
                version = 2, files = new[] { "trades.csv", "result.json" },
                hashes = new Dictionary<string, string?> { ["trades.csv"] = value, ["result.json"] = value }
            });
            var run = new BacktestRun
            {
                WorkspaceId = workspace.Id, StrategyVersionId = version.Id, RequestedByUserId = "owner", ConfigHash = "fixture",
                EngineVersion = "fixture", DataSetId = "fixture", DataHash = hash, CostModelSnapshotJson = "{}",
                State = BacktestState.Succeeded, TradeLedgerHash = hash, ArtifactManifestJson = Manifest(hash),
                ArtifactRetainUntil = DateTimeOffset.UtcNow.AddDays(1)
            };
            db.AddRange(strategy, version, run);
            await db.SaveChangesAsync(ct);
            var directory = BacktestArtifactRetentionPolicy.ResolveJobDirectory(Path.Combine(root, "artifacts"), workspace.Id, run.Id);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "trades.csv");
            await File.WriteAllBytesAsync(path, bytes, ct);
            await File.WriteAllTextAsync(Path.Combine(directory, "result.json"), "{}", ct);
            await app.StartAsync(ct);
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            async Task<HttpResponseMessage> Download(string? identity = "owner", string file = "trades.csv")
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/backtests/{run.Id}/artifacts/{file}");
                if (identity is not null) request.Headers.Add("X-Fixture-User", identity);
                return await client.SendAsync(request, ct);
            }
            async Task<HttpResponseMessage> DownloadPdf(string? identity = "owner")
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/backtests/{run.Id}/report.pdf");
                if (identity is not null) request.Headers.Add("X-Fixture-User", identity);
                return await client.SendAsync(request, ct);
            }
            async Task Expect(HttpStatusCode status, string? identity = "owner", string file = "trades.csv")
            {
                using var response = await Download(identity, file);
                Assert.Equal(status, response.StatusCode);
                if (identity is not null)
                {
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    Assert.True(response.Headers.CacheControl?.Private);
                }
                Assert.DoesNotContain(root, await response.Content.ReadAsStringAsync(ct));
            }
            await Expect(HttpStatusCode.Unauthorized, null);
            await Expect(HttpStatusCode.NotFound, "unknown");
            await Expect(HttpStatusCode.NotFound, "other");
            Assert.Empty(await db.AuditLogs.IgnoreQueryFilters().ToListAsync(ct));
            using (var response = await Download())
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                Assert.True(response.Headers.CacheControl?.Private);
                Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
                Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(ct));
                Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
                Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
                Assert.Contains(run.Id.ToString("N"), response.Content.Headers.ContentDisposition.ToString());
            }
            var audit = Assert.Single(await db.AuditLogs.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct));
            Assert.Equal(workspace.Id, audit.WorkspaceId);
            Assert.Equal("owner", audit.UserId);
            Assert.Equal("backtest.artifact.downloaded", audit.Action);
            using (var response = await DownloadPdf())
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                Assert.True(response.Headers.CacheControl?.Private);
                Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
                var pdf = await response.Content.ReadAsByteArrayAsync(ct);
                Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
            }
            var pdfAudit = Assert.Single(
                await db.AuditLogs.IgnoreQueryFilters().AsNoTracking().ToListAsync(ct),
                item => item.Action == "backtest.pdf.generated");
            Assert.Equal(workspace.Id, pdfAudit.WorkspaceId);
            Assert.Equal("owner", pdfAudit.UserId);
            plan.Features = PlanFeature.None;
            await db.SaveChangesAsync(ct);
            await Expect(HttpStatusCode.Forbidden);
            using (var response = await DownloadPdf()) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            plan.Features = PlanFeature.PriorityReports;
            await db.SaveChangesAsync(ct);
            await Expect(HttpStatusCode.NotFound, file: "config.json");
            await File.WriteAllTextAsync(path, "tampered", ct);
            await Expect(HttpStatusCode.Conflict);
            await File.WriteAllBytesAsync(path, bytes, ct);
            run.ArtifactManifestJson = Manifest(null);
            await db.SaveChangesAsync(ct);
            await Expect(HttpStatusCode.Conflict, file: "result.json");
            run.ArtifactManifestJson = Manifest(new string('f', 64));
            await db.SaveChangesAsync(ct);
            await Expect(HttpStatusCode.Conflict);
            run.ArtifactManifestJson = Manifest(hash);
            run.ArtifactRetainUntil = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync(ct);
            await Expect(HttpStatusCode.NotFound);
            Assert.Equal(2, await db.AuditLogs.IgnoreQueryFilters().CountAsync(ct));
            run.ArtifactRetainUntil = DateTimeOffset.UtcNow.AddDays(1);
            await db.SaveChangesAsync(ct);
            await using var scope = app.Services.CreateAsyncScope();
            var resolved = await scope.ServiceProvider.GetRequiredService<IBacktestArtifactService>()
                .ResolveAsync(workspace.Id, "owner", run.Id, "trades.csv", ct);
            await using (resolved.Content)
            {
                Assert.Equal(0, resolved.Content.Position);
                Assert.Equal(bytes.Length, resolved.Length);
                if (OperatingSystem.IsWindows())
                    Assert.Throws<IOException>(() =>
                    {
                        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    });
                using var copy = new MemoryStream();
                await resolved.Content.CopyToAsync(copy, ct);
                Assert.Equal(bytes, copy.ToArray());
            }
            // Closing the returned stream releases the handle for retention/replacement.
            await File.WriteAllBytesAsync(path, bytes, ct);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonExportTest_", databaseName);
            await db.Database.EnsureDeletedAsync();
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("AlpheonExportTest_", Path.GetFileName(root));
            Directory.Delete(root, recursive: true);
        }
    }

    // Test-only identity injection. Does not test production login/cookies/2FA.
    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = Request.Headers["X-Fixture-User"].ToString();
            return Task.FromResult(string.IsNullOrEmpty(identity) ? AuthenticateResult.NoResult() :
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                    new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, identity) }, Scheme.Name)), Scheme.Name)));
        }
    }
}
