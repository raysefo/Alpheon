using System.Diagnostics;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal static class AcceptanceRunner
{
    public static async Task Main(string[] args)
    {
        var root = Path.GetFullPath(args[0]); Directory.CreateDirectory(root);
        var repo = Path.GetFullPath(args[1]);
        var database = "AlpheonAcceptance_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder { DataSource = "localhost", InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true }.ConnectionString;
        await using var factory = new AcceptanceFactory(repo, root, connection);
        factory.UseKestrel(5220);
        var checks = new List<object>();
        try
        {
            using var client = factory.CreateClient();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Database.EnsureCreatedAsync();
            }
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:5221");
            await using var control = builder.Build();
            control.MapPost("/provision", async (Provision body) =>
            {
                if (body.Tag is not ("A" or "B") || body.Password.Length < 32) return Results.BadRequest();
                await using var scope = factory.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var email = "acceptance-" + body.Tag.ToLowerInvariant() + "@example.invalid";
                if (await users.FindByEmailAsync(email) is not null) return Results.Conflict();
                var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
                var result = await users.CreateAsync(user, body.Password);
                if (!result.Succeeded) return Results.BadRequest(result.Errors.Select(e=>e.Code));
                var workspaces = scope.ServiceProvider.GetRequiredService<IWorkspaceService>();
                var space = await workspaces.ProvisionForUserAsync(user.Id, email, "Kabul " + body.Tag);
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                if (body.Tag == "A")
                {
                    var other = new Workspace { Name = "Kabul A ikinci alan", Slug = "kabul-a-ikinci" };
                    db.Workspaces.Add(other);
                    db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = other.Id, UserId = user.Id, Role = WorkspaceRole.Owner });
                    var plan = await db.SubscriptionPlans.SingleAsync(p=>p.Code=="PAPER");
                    db.WorkspaceSubscriptions.Add(new WorkspaceSubscription { WorkspaceId = other.Id, SubscriptionPlanId = plan.Id, State = SubscriptionState.Active, PeriodStart = DateTimeOffset.UtcNow, PeriodEnd = DateTimeOffset.MaxValue });
                    await db.SaveChangesAsync();
                }
                else
                {
                    var a=await users.FindByEmailAsync("acceptance-a@example.invalid");
                    if(a?.ActiveWorkspaceId is Guid shared)
                    { db.WorkspaceMemberships.Add(new WorkspaceMembership{WorkspaceId=shared,UserId=user.Id,Role=WorkspaceRole.Analyst});await db.SaveChangesAsync(); }
                }
                return Results.Json(new { email, userId = user.Id, workspaceId = space.Id });
            });
            if (args.Contains("--beginner")) BeginnerEvidence.Map(control, factory);
            control.MapGet("/metrics", () =>
            {
                using var process = Process.GetCurrentProcess();
                return Results.Json(new { at = DateTimeOffset.UtcNow, process.Id, workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64, cpuMs = process.TotalProcessorTime.TotalMilliseconds, gcBytes = GC.GetTotalMemory(false), recordings = Directory.Exists(Path.Combine(root,"recordings")) ? Directory.GetFiles(Path.Combine(root,"recordings"), "*.jsonl", SearchOption.AllDirectories).Select(p=>new { name=Path.GetFileName(p), bytes=new FileInfo(p).Length }).ToArray() : [] });
            });
            control.MapGet("/info", () => Results.Json(new { database, mainUrl="http://127.0.0.1:5220", authentication="Actual application Identity SQL store and login form; no mock authentication handler", excludedWorkers=factory.ExcludedWorkers }));
            control.MapPost("/stop", () => { control.Lifetime.StopApplication(); return Results.Ok(); });
            await File.WriteAllTextAsync(Path.Combine(root, "host.json"), JsonSerializer.Serialize(new { database, pid=Environment.ProcessId, mainUrl="http://127.0.0.1:5220", controlUrl="http://127.0.0.1:5221", factory.ExcludedWorkers }));
            await control.RunAsync();
        }
        finally
        {
            await factory.DisposeAsync();
            await using var db = new SqlConnection(new SqlConnectionStringBuilder(connection) { InitialCatalog="master" }.ConnectionString);
            await db.OpenAsync();
            if (!System.Text.RegularExpressions.Regex.IsMatch(database, "^AlpheonAcceptance_[0-9a-f]{32}$")) throw new InvalidOperationException("Cleanup target invalid.");
            await using var command = db.CreateCommand();
            command.CommandText = $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END";
            await command.ExecuteNonQueryAsync();
            command.CommandText = $"SELECT COUNT(*) FROM sys.databases WHERE name='{database}'";
            var removed = (int)(await command.ExecuteScalarAsync())! == 0;
            await File.WriteAllTextAsync(Path.Combine(root,"cleanup.json"),JsonSerializer.Serialize(new { passed=removed, database, removed, taskOwnedOnly=true }));
        }
    }
    internal sealed record Provision(string Tag, string Password);
}
internal sealed class AcceptanceFactory(string repo, string root, string connection) : WebApplicationFactory<Program>
{
    public string[] ExcludedWorkers { get; private set; } = [];
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(Path.Combine(repo,"src/Alpheon.Web")).UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", connection);
        builder.UseSetting("PythonEngine:AutoStart", "false");
        builder.ConfigureAppConfiguration((_,config)=>config.AddInMemoryCollection(new Dictionary<string,string?> { ["ConnectionStrings:DefaultConnection"]=connection, ["PythonEngine:AutoStart"]="false", ["Logging:LogLevel:Default"]="Warning" }));
        builder.ConfigureServices(services =>
        {
            var workers = services.Where(d=>d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Namespace?.StartsWith("Alpheon") == true).ToArray();
            ExcludedWorkers=workers.Select(d=>d.ImplementationType!.Name).ToArray();
            foreach(var descriptor in workers) services.Remove(descriptor);
            services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root,"keys")));
            services.AddScoped<IMarketFlowService>(sp=>new Alpheon.Infrastructure.Services.MarketFlowService(sp.GetRequiredService<IHttpClientFactory>().CreateClient("MarketFlow"),sp.GetRequiredService<IWorkspaceExecutionContextAccessor>(),Path.Combine(root,"recordings"),captureDepth:true,streamDepth:true));
        });
    }
}

