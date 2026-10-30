using System.Collections.Concurrent;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal static partial class AlertRunner
{
    internal static FlowStartFixture FlowStarts { get; private set; } = null!;
    public static async Task Main(string[] args)
    {
        if (args[0] == "--probe") { await StreamProbe.RunAsync(Path.GetFullPath(args[1])); return; }
        var root = Path.GetFullPath(args[0]); Directory.CreateDirectory(root);
        var repo = Path.GetFullPath(args[1]);
        FlowStarts = new FlowStartFixture(root);
        var database = "AlpheonAlerts_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder { DataSource = "localhost", InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true }.ConnectionString;
        var fixture = new MarketFixture();
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:5225");
        await using var control = builder.Build();
        control.UseWebSockets();
        AlertFactory? factory = null;
        try
        {
            var migrationServices = new ServiceCollection();
            migrationServices.AddLogging();
            migrationServices.Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
            migrationServices.AddScoped<ICurrentWorkspace, CurrentWorkspace>();
            migrationServices.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(connection));
            // This provider belongs only to the isolated migration database, before any web host exists.
#pragma warning disable ASP0000
            await using var migrationProvider = migrationServices.BuildServiceProvider();
#pragma warning restore ASP0000
            await using (var migrationScope = migrationProvider.CreateAsyncScope())
            {
                var db = migrationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var migrations = db.Database.GetMigrations().ToArray();
                await db.GetService<IMigrator>().MigrateAsync(migrations[^2]);
                var marker = new Workspace { Name = "Migration preservation marker", Slug = "migration-marker" };
                db.Workspaces.Add(marker); await db.SaveChangesAsync();
                var alarmMarker = Guid.NewGuid();
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO PriceAlerts (Id, WorkspaceId, UserId, Symbol, Price, TickSize, Direction, State, TelegramRequested, CreatedAt) VALUES ({alarmMarker}, {marker.Id}, {"migration-fixture"}, {"SOLUSDT"}, {123.45m}, {0.01m}, {0}, {2}, {false}, {DateTimeOffset.UtcNow})");
                await db.Database.MigrateAsync();
                await db.Database.MigrateAsync();
                var alarmPreserved = await db.PriceAlerts.IgnoreQueryFilters().AnyAsync(x => x.Id == alarmMarker && x.Price == 123.45m && x.State == PriceAlertState.Cancelled && x.RearmedFromId == null);
                await File.WriteAllTextAsync(Path.Combine(root, "migration.json"), JsonSerializer.Serialize(new
                { passed = alarmPreserved && await db.Workspaces.AnyAsync(x => x.Id == marker.Id) && !db.Database.HasPendingModelChanges(), applied = await db.Database.GetAppliedMigrationsAsync(), alarmPreserved, reapplied = true, markerPreserved = await db.Workspaces.AnyAsync(x => x.Id == marker.Id) }));
            }
            factory = new AlertFactory(repo, root, connection);
            var publicMarket = false;
            PriceAlertMonitor? racingMonitor = null;
            PriceAlertWorker? racingWorker = null;
            Task? frozenStream = null;
            CancellationTokenSource? frozenStop = null;
            void StartMain() { factory!.UseKestrel(5224); using var client = factory.CreateClient(); }
            async Task StopRace()
            {
                if (frozenStop is not null) { await frozenStop.CancelAsync(); if (frozenStream is not null) await frozenStream; frozenStop.Dispose(); frozenStop = null; frozenStream = null; }
                if (racingWorker is not null) { await racingWorker.StopAsync(CancellationToken.None); racingWorker.Dispose(); racingWorker = null; }
            }
            MapStreamFixture(control, fixture);
            // Start the real market/Telegram HTTP fixture before the main application's workers.
            foreach (var path in new[] { "/fapi/v1/exchangeInfo" })
            control.MapGet(path, () => Results.Json(new { symbols = MarketFlowSymbols.Supported.Select(s => new
            { symbol = s, status = "TRADING", contractType = "PERPETUAL", quoteAsset = "USDT", pricePrecision = 8,
                filters = new[] { new { filterType = "PRICE_FILTER", tickSize = s == "BTCUSDT" ? "0.10" : "0.01" } } }) }));
            control.MapGet("/fapi/v1/aggTrades", (string symbol) => fixture.Read(symbol));
            control.MapGet("/chart/fapi/v1/aggTrades", (string symbol, long? fromId) => fixture.Chart(symbol, fromId));
            control.MapGet("/chart/fapi/v1/exchangeInfo", (Func<HttpContext, Task<IResult>>)FlowStarts.MetadataAsync);
            control.MapPost("/flow/setup", (FlowSetup input) => FlowStarts.Configure(input.Mode, input.BlockStorage) ? Results.Ok() : Results.BadRequest());
            control.MapGet("/flow/state", () => Results.Json(new { source = FlowStarts.State, logs = FixtureLoggerProvider.FlowStartLogs.ToArray() }));
            control.MapPost("/recording-act", (RecordingFixture.Input input) => RecordingFixture.HandleAsync(factory!.Services, input));
            control.MapPost("/bot123456789:LocalFixtureToken0123456789_not_a_key/sendMessage", async (HttpRequest request) =>
            {
                var body = await JsonSerializer.DeserializeAsync<JsonElement>(request.Body);
                var text = body.GetProperty("text").GetString()!;
                if (body.GetProperty("chat_id").GetString() != "10001") return Results.BadRequest();
                fixture.Messages.Enqueue(new { at = DateTimeOffset.UtcNow, text, mode = fixture.TelegramMode });
                return fixture.TelegramMode switch
                {
                    "429" => Results.Json(new { ok = false, error_code = 429, parameters = new { retry_after = 30 } }, statusCode: 429),
                    "bad-retry" => Results.Json(new { ok = false, error_code = 429, parameters = new { retry_after = "later" } }, statusCode: 429),
                    "500" => Results.Json(new { ok = false, error_code = 500 }, statusCode: 500),
                    "403" => Results.Json(new { ok = false, error_code = 403 }, statusCode: 403),
                    "invalid" => Results.Json(new { ok = true, result = new { message_id = 0 } }),
                    _ => Results.Json(new { ok = true, result = new { message_id = Interlocked.Increment(ref fixture.MessageId) } })
                };
            });
            control.MapPost("/source", async (SourceInput input) => { fixture.Set(input); await fixture.PublishCurrentAsync(input.Symbol); return Results.Ok(); });
            control.MapPost("/telegram", (TelegramInput input) => { fixture.TelegramMode = input.Mode; return Results.Ok(); });
            control.MapPost("/poll", async () => { await factory!.Services.GetRequiredService<PriceAlertMonitor>().PollAsync(); return Results.Ok(); });
            control.MapPost("/deliver", async () => { await using var scope = factory!.Services.CreateAsyncScope(); return Results.Json(await scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>().ProcessPendingDeliveriesAsync()); });
            control.MapPost("/restart", async () => { await StopRace(); await factory!.DisposeAsync(); factory = new AlertFactory(repo, root, connection, publicMarket); StartMain(); return Results.Ok(); });
            control.MapPost("/public", async () => { publicMarket = true; await StopRace(); await factory!.DisposeAsync(); factory = new AlertFactory(repo, root, connection, true); StartMain(); return Results.Ok(); });
            control.MapPost("/race-init", async () =>
            {
                await StopRace();
                racingMonitor = new PriceAlertMonitor(factory!.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
                racingWorker = new PriceAlertWorker(racingMonitor, factory.Services.GetRequiredService<PriceAlertStream>(), factory.Services.GetRequiredService<ILogger<PriceAlertWorker>>());
                await racingWorker.StartAsync(control.Lifetime.ApplicationStopping);
                await factory.Services.GetRequiredService<PriceAlertMonitor>().PollAsync(); await racingMonitor.PollAsync(); return Results.Ok();
            });
            control.MapPost("/race", async () => { await Task.WhenAll(factory!.Services.GetRequiredService<PriceAlertMonitor>().PollAsync(), racingMonitor!.PollAsync()); return Results.Ok(); });
            control.MapPost("/race-stop", async () => { await StopRace(); return Results.Ok(); });
            control.MapPost("/frozen-init", async () =>
            {
                await StopRace();
                racingMonitor = new PriceAlertMonitor(factory!.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
                await racingMonitor.PollAsync();
                frozenStop = new CancellationTokenSource();
                // Deliberately freeze this second worker's SQL snapshot while its real WebSocket continues.
                // Reflection is confined to the acceptance tool; production does not expose a test endpoint.
                var run = typeof(PriceAlertStream).GetMethod("RunAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                frozenStream = (Task)run.Invoke(factory.Services.GetRequiredService<PriceAlertStream>(), ["SOLUSDT", racingMonitor, frozenStop.Token])!;
                return Results.Ok();
            });
            control.MapGet("/frozen-state", () => Results.Json(racingMonitor?.Sources()));
            control.MapPost("/provision", async (Provision input) =>
            {
                if (input.Tag is not ("A" or "B") || input.Password.Length < 32) return Results.BadRequest();
                await using var scope = factory!.Services.CreateAsyncScope(); var sp = scope.ServiceProvider;
                var users = sp.GetRequiredService<UserManager<ApplicationUser>>(); var email = "alarm-" + input.Tag.ToLowerInvariant() + "@example.invalid";
                var previous = await users.FindByEmailAsync(email);
                if (previous is not null)
                {
                    var reset = await users.ResetPasswordAsync(previous, await users.GeneratePasswordResetTokenAsync(previous), input.Password);
                    if (!reset.Succeeded) return Results.BadRequest(reset.Errors.Select(x => x.Code));
                    var existingDb = sp.GetRequiredService<ApplicationDbContext>();
                    var existingWorkspace = await existingDb.Workspaces.SingleAsync(x => x.Slug == "alarm-" + input.Tag.ToLowerInvariant());
                    return Results.Json(new { email, userId = previous.Id, workspaceId = existingWorkspace.Id });
                }
                var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
                var created = await users.CreateAsync(user, input.Password); if (!created.Succeeded) return Results.BadRequest(created.Errors.Select(x => x.Code));
                var space = await sp.GetRequiredService<IWorkspaceService>().ProvisionForUserAsync(user.Id, email, "Alarm " + input.Tag);
                var db = sp.GetRequiredService<ApplicationDbContext>();
                if (input.Tag == "A")
                {
                    var plan = await db.SubscriptionPlans.SingleAsync(x => x.Code == "ANALYSIS");
                    await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.WorkspaceId == space.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.SubscriptionPlanId, plan.Id));
                    var second = new Workspace { Name = "Alarm A ikinci alan", Slug = "alarm-a-ikinci" };
                    db.Workspaces.Add(second); db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = second.Id, UserId = user.Id, Role = WorkspaceRole.Owner });
                    db.WorkspaceSubscriptions.Add(new WorkspaceSubscription { WorkspaceId = second.Id, SubscriptionPlanId = plan.Id, State = SubscriptionState.Active, PeriodStart = DateTimeOffset.UtcNow, PeriodEnd = DateTimeOffset.MaxValue });
                    var protector = sp.GetRequiredService<IDataProtectionProvider>().CreateProtector("Alpheon.Telegram.Identity.v1");
                    db.TelegramConnections.Add(new TelegramConnection { WorkspaceId = space.Id, LinkedByUserId = user.Id,
                        TelegramChatIdProtected = protector.Protect("10001"), TelegramUserIdProtected = protector.Protect("90001"),
                        State = TelegramConnectionState.Active, LinkedAt = DateTimeOffset.UtcNow, ConfirmedAt = DateTimeOffset.UtcNow,
                        DisplayName = "Yerel kabul hedefi" });
                }
                else
                {
                    var a = await users.FindByEmailAsync("alarm-a@example.invalid");
                    db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = a!.ActiveWorkspaceId!.Value, UserId = user.Id, Role = WorkspaceRole.Analyst });
                }
                await db.SaveChangesAsync(); return Results.Json(new { email, userId = user.Id, workspaceId = space.Id });
            });
            control.MapPost("/act", async (ActionInput input) =>
            {
                await using var scope = factory!.Services.CreateAsyncScope(); var sp = scope.ServiceProvider;
                var db = sp.GetRequiredService<ApplicationDbContext>();
                var user = await db.Users.SingleAsync(x => x.Email == "alarm-" + input.Tag.ToLowerInvariant() + "@example.invalid");
                var workspace = (await db.Workspaces.SingleAsync(x => x.Slug == (input.Workspace == "shared" ? "alarm-a" :
                    input.Workspace == "second" ? "alarm-a-ikinci" : "alarm-" + input.Tag.ToLowerInvariant()))).Id;
                var context = new FixtureContext(new(workspace, "Fixture", user.Id, WorkspaceRole.Owner));
                var service = new PriceAlertService(sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(), context,
                    sp.GetRequiredService<PriceAlertMarketClient>(), sp.GetRequiredService<PriceAlertMonitor>(), sp.GetRequiredService<IEntitlementService>(), sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PythonEngineOptions>>());
                try
                {
                    switch (input.Action)
                    {
                        case "create": return Results.Json(new { id = await service.CreateAsync(input.Symbol, input.Price, (PriceAlertDirection)input.Direction, input.Telegram) });
                        case "update": await service.UpdateAsync(input.Id, input.Revision, input.Price, (PriceAlertDirection)input.Direction, input.Telegram); break;
                        case "rearm": return Results.Json(new { id = await service.RearmAsync(input.Id) });
                        case "cancel": await service.CancelAsync(input.Id); break;
                        case "read": await service.MarkReadAsync(input.Id); break;
                        case "list": return Results.Json(await service.GetAsync(null, input.Page));
                        case "chart": return Results.Json(await service.GetChartAsync(input.Symbol));
                    }
                    return Results.Ok();
                }
                catch (Exception error) when (error is PriceAlertValidationException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
                { return Results.Json(new { error = error.GetType().Name, message = error.Message }, statusCode: 400); }
            });
            control.MapPost("/mutate", async (Mutation input) =>
            {
                await using var scope = factory!.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var a = await db.Users.SingleAsync(x => x.Email == "alarm-a@example.invalid"); var w = (await db.Workspaces.SingleAsync(x => x.Slug == "alarm-a")).Id;
                if (input.Action == "clear") { await db.PriceAlerts.IgnoreQueryFilters().ExecuteDeleteAsync(); await db.TelegramDeliveries.IgnoreQueryFilters().ExecuteDeleteAsync(); fixture.Messages.Clear(); }
                if (input.Action == "cancel-all") await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.State == PriceAlertState.Active).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, PriceAlertState.Cancelled));
                if (input.Action is "relink" or "connection-reset" or "revoke")
                {
                    var c = await db.TelegramConnections.IgnoreQueryFilters().SingleAsync(x => x.WorkspaceId == w);
                    c.State = input.Action == "revoke" ? TelegramConnectionState.Revoked : TelegramConnectionState.Active;
                    if (input.Action == "relink") c.ConfirmedAt = DateTimeOffset.UtcNow;
                }
                if (input.Action == "plan") await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(x => x.WorkspaceId == w)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.SubscriptionPlanId, input.Value == "paper" ? PlanCatalog.Paper.Id : PlanCatalog.Analysis.Id));
                if (input.Action is "membership" or "role")
                {
                    var target = input.Value == "b" ? await db.Users.SingleAsync(x => x.Email == "alarm-b@example.invalid") : a;
                    var member = await db.WorkspaceMemberships.IgnoreQueryFilters().SingleAsync(x => x.WorkspaceId == w && x.UserId == target.Id);
                    if (input.Action == "membership") member.IsActive = !member.IsActive;
                    else member.Role = input.Value is "b" or "viewer" ? WorkspaceRole.Viewer : input.Value == "analyst" ? WorkspaceRole.Analyst : WorkspaceRole.Owner;
                }
                if (input.Action == "workspace-quota")
                    db.PriceAlerts.AddRange(Enumerable.Range(0, 200).Select(_ => new PriceAlert { WorkspaceId = w, UserId = "quota-fixture", Symbol = "SOLUSDT", Price = 999m, TickSize = .01m }));
                if (input.Action == "inactive-workspace") { var space = await db.Workspaces.SingleAsync(x => x.Id == w); space.IsActive = !space.IsActive; }
                if (input.Action == "preference")
                {
                    var p = await db.NotificationPreferences.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.WorkspaceId == w && x.Key == NotificationPreferenceKeys.PriceAlert);
                    if (p is null) { p = new NotificationPreference { WorkspaceId = w, Key = NotificationPreferenceKeys.PriceAlert }; db.Add(p); }
                    p.Enabled = input.Value != "disabled"; p.TimeZoneId = "Europe/Istanbul";
                    var local = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Europe/Istanbul");
                    p.QuietHoursStart = input.Value == "quiet" ? TimeOnly.FromDateTime(local.DateTime.AddHours(-1)) : null;
                    p.QuietHoursEnd = input.Value == "quiet" ? TimeOnly.FromDateTime(local.DateTime.AddHours(1)) : null;
                    p.DeliveryMode = input.Value == "digest" ? NotificationDeliveryMode.Digest : NotificationDeliveryMode.Instant;
                }
                if (input.Action == "due") await db.TelegramDeliveries.IgnoreQueryFilters().Where(x => x.State == TelegramDeliveryState.RetryScheduled).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
                if (input.Action == "repair-outbox") await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.Id == input.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.TelegramQueueCompletedAt, (DateTimeOffset?)null).SetProperty(x => x.TelegramDeliveryId, (Guid?)null));
                await db.SaveChangesAsync(); return Results.Ok();
            });
            control.MapGet("/state", async () =>
            {
                await using var scope = factory!.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                return Results.Json(new
                {
                    alerts = await db.PriceAlerts.IgnoreQueryFilters().AsNoTracking().Select(x => new { x.Id, x.WorkspaceId, x.UserId, x.Symbol, x.Price, x.Direction, x.TelegramRequested, x.State, x.CreatedAt, x.UpdatedAt, x.RearmedFromId, x.TriggeredAt, x.ObservedPrice, x.SourceTime, x.SourceTradeId, x.TelegramDeliveryId, x.TelegramQueueCompletedAt, x.TelegramErrorCode, x.ReadAt }).ToArrayAsync(),
                    deliveries = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking().Select(x => new { x.Id, x.EventKey, x.State, x.AttemptCount, x.NextAttemptAt, x.DeliveredAt, x.LastErrorCode, x.TelegramMessageId }).ToArrayAsync(),
                    messages = fixture.Messages.ToArray(), marketRequests = fixture.Requests.ToArray(), sources = factory.Services.GetRequiredService<PriceAlertMonitor>().Sources()
                });
            });
            control.MapGet("/diagnostics", () => Results.Json(new { disposalErrors = FixtureLoggerProvider.DisposalErrors.ToArray(), dbCommands = Interlocked.Read(ref FixtureLoggerProvider.DbCommands) }));
            control.MapPost("/stop", () => { control.Lifetime.StopApplication(); return Results.Ok(); });
            await control.StartAsync(); fixture.StartFeed(control.Lifetime.ApplicationStopping); StartMain();
            await File.WriteAllTextAsync(Path.Combine(root, "host.json"), JsonSerializer.Serialize(new { database, pid = Environment.ProcessId, main = "http://127.0.0.1:5224", control = "http://127.0.0.1:5225", workers = new[] { "PriceAlertWorker", "TelegramDeliveryWorker" }, fixture = "Loopback HTTP market and Telegram; actual production workers, SQL, Identity, encryption and UI" }));
            await control.WaitForShutdownAsync();
            await StopRace();
        }
        finally
        {
            if (factory is not null) await factory.DisposeAsync();
            await fixture.StopFeedAsync();
            await File.WriteAllTextAsync(Path.Combine(root, "lifecycle-log.json"), JsonSerializer.Serialize(new
                { passed = FixtureLoggerProvider.DisposalErrors.IsEmpty, disposalErrors = FixtureLoggerProvider.DisposalErrors.ToArray() }));
            await using var db = new SqlConnection(new SqlConnectionStringBuilder(connection) { InitialCatalog = "master" }.ConnectionString); await db.OpenAsync();
            if (!System.Text.RegularExpressions.Regex.IsMatch(database, "^AlpheonAlerts_[0-9a-f]{32}$")) throw new InvalidOperationException("Invalid cleanup target");
            await using var command = db.CreateCommand(); command.CommandText = $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END"; await command.ExecuteNonQueryAsync();
            command.CommandText = $"SELECT COUNT(*) FROM sys.databases WHERE name='{database}'";
            await File.WriteAllTextAsync(Path.Combine(root, "cleanup.json"), JsonSerializer.Serialize(new { passed = (int)(await command.ExecuteScalarAsync())! == 0, database, taskOwnedOnly = true }));
        }
    }
    internal sealed record Provision(string Tag, string Password);
    internal sealed record FlowSetup(string Mode, bool BlockStorage = false);
    internal sealed record ActionInput(string Action, string Tag = "A", string Workspace = "primary", string Symbol = "SOLUSDT", decimal Price = 151m, int Direction = 0, bool Telegram = false, Guid Id = default, int Page = 1, DateTimeOffset Revision = default);
    internal sealed record Mutation(string Action, string? Value, Guid Id = default);
    internal sealed record TelegramInput(string Mode);
    internal sealed record SourceInput(string Symbol, decimal Price, string Mode = "ok");
    private sealed class FixtureContext(WorkspaceExecutionContext context) : IWorkspaceExecutionContextAccessor { public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default) => Task.FromResult(context); }
    private sealed partial class MarketFixture
    {
        private readonly object sync = new();
        private readonly Dictionary<string, (decimal Price, string Mode)> data = new() { ["BTCUSDT"] = (60000m, "ok"), ["ETHUSDT"] = (3000m, "ok"), ["SOLUSDT"] = (150m, "ok") };
        private long id = 100;
        public ConcurrentQueue<object> Messages { get; } = new();
        public ConcurrentQueue<object> Requests { get; } = new();
        public string TelegramMode = "ok"; public long MessageId = 1000;
        public void Set(SourceInput input) { lock (sync) data[input.Symbol] = (input.Price, input.Mode); }
        public IResult Chart(string symbol, long? fromId)
        {
            lock (sync)
            {
                var price = data[symbol].Price; var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var first = fromId ?? 1; var count = fromId.HasValue ? 1 : 80;
                var rows = Enumerable.Range(0, count).Select(i => new
                {
                    a = first + i, s = symbol,
                    p = (fromId.HasValue ? price : price + (i % 7 - 3) * .1m).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    q = "1", m = i % 2 == 0, T = fromId.HasValue ? now : now - (80 - i) * 5000
                }).ToArray();
                return Results.Json(rows, new JsonSerializerOptions { PropertyNamingPolicy = null });
            }
        }
        public IResult Read(string symbol)
        {
            lock (sync)
            {
                var row = data[symbol]; var now = DateTimeOffset.UtcNow; var next = ++id;
                Requests.Enqueue(new { symbol, row.Price, row.Mode, at = now, id = next });
                return row.Mode switch
                {
                    "429" => new QuotaResult(),
                    "500" => Results.StatusCode(500),
                    "invalid" => Results.Text("bad-json", "application/json"),
                    "huge" => Results.Text(new string('x', 40000), "application/json"),
                    "empty" => Results.Json(Array.Empty<object>()),
                    _ => Results.Json(new[] { new { a = row.Mode == "regressed" ? 0 : next, s = row.Mode == "wrong-symbol" ? "WRONG" : symbol,
                        p = row.Price.ToString(System.Globalization.CultureInfo.InvariantCulture), q = "1", m = false,
                        T = (row.Mode == "old" ? now.AddMinutes(-1) : row.Mode == "future" ? now.AddMinutes(1) : now).ToUnixTimeMilliseconds() } }, new JsonSerializerOptions { PropertyNamingPolicy = null })
                };
            }
        }
        private sealed class QuotaResult : IResult { public Task ExecuteAsync(HttpContext context) { context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "3"; return Task.CompletedTask; } }
    }
}

internal sealed class AlertFactory(string repo, string root, string connection, bool publicMarket = false) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseContentRoot(Path.Combine(repo, "src/Alpheon.Web")).UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", connection);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        { ["ConnectionStrings:DefaultConnection"] = connection, ["PythonEngine:AutoStart"] = "false", ["Logging:LogLevel:Default"] = "Warning" }));
        builder.ConfigureServices(services =>
        {
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Namespace?.StartsWith("Alpheon") == true &&
                d.ImplementationType != typeof(PriceAlertWorker) && d.ImplementationType != typeof(TelegramDeliveryWorker)).ToArray()) services.Remove(descriptor);
            services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
            services.AddLogging(log => { log.AddFilter<FixtureLoggerProvider>("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Information); log.AddProvider(new FixtureLoggerProvider()); });
            services.PostConfigure<PythonEngineOptions>(o => { o.Telegram.BotToken = "123456789:LocalFixtureToken0123456789_not_a_key"; o.Telegram.ApiBaseUrl = "http://127.0.0.1:5225/"; o.Telegram.BotUsername = "AlpheonFixtureBot"; });
            services.PostConfigure<PriceAlertStreamOptions>(o => { o.StreamBaseUrl = publicMarket ? "wss://fstream.binance.com/market/ws" : "ws://127.0.0.1:5225/market/ws"; o.InactivityTimeoutSeconds = 3; o.ReconnectDelayMilliseconds = 100; });
            services.AddHttpClient(PriceAlertMarketClient.HttpClientName, c => c.BaseAddress = new Uri(publicMarket ? "https://fapi.binance.com/" : "http://127.0.0.1:5225/"));
            services.AddScoped<IMarketFlowService>(sp => new MarketFlowService(
                new HttpClient(new ChartHttpHandler()) { Timeout = TimeSpan.FromSeconds(8) },
                sp.GetRequiredService<IWorkspaceExecutionContextAccessor>(), AlertRunner.FlowStarts.RecordingRoot, logger: sp.GetRequiredService<ILogger<MarketFlowService>>(), workspaces: sp.GetRequiredService<IWorkspaceService>()));
        });
    }
}

// HTTP fixture routing is confined to this acceptance host; production TLS settings are untouched.
internal sealed class ChartHttpHandler() : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "fapi.binance.com" || request.Method != HttpMethod.Get) throw new HttpRequestException("Unexpected chart acceptance request.");
        request.RequestUri = new Uri("http://127.0.0.1:5225/chart" + uri.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}

internal sealed class FixtureLoggerProvider : ILoggerProvider
{
    public static readonly ConcurrentQueue<string> DisposalErrors = new();
    public static readonly ConcurrentQueue<object> FlowStartLogs = new();
    public static long DbCommands;
    public ILogger CreateLogger(string categoryName) => new FixtureLogger(categoryName);
    public void Dispose() { }
    private sealed class FixtureLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => category == "Microsoft.EntityFrameworkCore.Database.Command" || category.Contains("MarketFlow") || logLevel >= LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is ObjectDisposedException) DisposalErrors.Enqueue(category + ":ObjectDisposedException");
            if (category.Contains("MarketFlow")) FlowStartLogs.Enqueue(new { category, level = logLevel.ToString(), message = formatter(state, exception) });
            if (category == "Microsoft.EntityFrameworkCore.Database.Command" && eventId.Id == 20101) Interlocked.Increment(ref DbCommands);
        }
    }
}
