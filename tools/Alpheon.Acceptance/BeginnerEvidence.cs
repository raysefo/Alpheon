using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

// Opt-in controls for the browser acceptance run. The host owns a fresh GUID-named SQL database,
// uses the real Identity, catalog and strategy services, and never registers execution workers.
internal static class BeginnerEvidence
{
    internal static void Map(WebApplication control, WebApplicationFactory<Program> factory)
    {
        control.MapPost("/beginner/setup", async () =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(x => x.Email == "acceptance-a@example.invalid");
            var workspaceId = user.ActiveWorkspaceId!.Value;
            var subscription = await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.WorkspaceId == workspaceId);
            subscription.SubscriptionPlanId = await db.SubscriptionPlans.Where(x => x.Code == "ANALYSIS").Select(x => x.Id).SingleAsync();
            subscription.State = SubscriptionState.Active;
            subscription.PeriodEnd = DateTimeOffset.UtcNow.AddDays(30);
            if (!await db.InstrumentCatalog.AnyAsync())
            {
                foreach (var (symbol, coin, quote, market, status) in new[]
                {
                    ("BTCTRY", "BTC", "TRY", MarketType.Spot, InstrumentStatus.Active),
                    ("ETHTRY", "ETH", "TRY", MarketType.Spot, InstrumentStatus.Active),
                    ("BTCUSDC", "BTC", "USDC", MarketType.Spot, InstrumentStatus.Active),
                    ("ETHUSDC", "ETH", "USDC", MarketType.Spot, InstrumentStatus.Active),
                    ("BTCUSDT", "BTC", "USDT", MarketType.Perpetual, InstrumentStatus.Active),
                    ("ETHUSDT", "ETH", "USDT", MarketType.Perpetual, InstrumentStatus.Active)
                })
                {
                    db.InstrumentCatalog.Add(new InstrumentCatalog
                    {
                        Provider = "BINANCE", Environment = ExchangeEnvironment.Live, MarketType = market,
                        Symbol = symbol, BaseAsset = coin, QuoteAsset = quote, SettlementAsset = quote,
                        Status = status, TickSize = .01m, StepSize = .00001m, MinimumQuantity = .00001m,
                        MinimumNotional = 10m, MetadataVersion = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        ObservedAt = DateTimeOffset.UtcNow
                    });
                }
            }
            await db.SaveChangesAsync();
            return Results.Json(new { workspaceId, catalog = "Synthetic catalog in isolated SQL; production catalog service is unchanged" });
        });

        control.MapGet("/beginner/state", async () =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return Results.Json(new
            {
                definitions = await db.StrategyDefinitions.IgnoreQueryFilters().Select(x => new { x.Id, x.Name }).ToArrayAsync(),
                versions = await db.StrategyVersions.IgnoreQueryFilters().OrderBy(x => x.CreatedAt).Select(x => new { x.Id, x.StrategyDefinitionId, x.VersionNumber, x.ConfigHash, x.CanonicalConfigJson }).ToArrayAsync(),
                runs = await db.BacktestRuns.IgnoreQueryFilters().OrderBy(x => x.QueuedAt).Select(x => new { x.Id, x.StrategyVersionId, x.State, x.StartAt, x.EndAt, x.GateResultsJson }).ToArrayAsync(),
                snapshots = await db.InstrumentSnapshots.IgnoreQueryFilters().CountAsync(),
                deployments = await db.Deployments.IgnoreQueryFilters().CountAsync(),
                orders = await db.TestnetOrderIntents.IgnoreQueryFilters().CountAsync()
            });
        });

        control.MapPost("/beginner/viewer", async () =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var owner = await db.Users.SingleAsync(x => x.Email == "acceptance-a@example.invalid");
            var viewer = await db.Users.SingleAsync(x => x.Email == "acceptance-b@example.invalid");
            var membership = await db.WorkspaceMemberships.IgnoreQueryFilters().SingleAsync(x => x.WorkspaceId == owner.ActiveWorkspaceId && x.UserId == viewer.Id);
            membership.Role = WorkspaceRole.Viewer;
            viewer.ActiveWorkspaceId = owner.ActiveWorkspaceId;
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        control.MapPost("/beginner/result/{result}", async (string result) =>
        {
            if (result is not ("failed" or "blocked")) return Results.BadRequest();
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var run = await db.BacktestRuns.IgnoreQueryFilters().OrderByDescending(x => x.QueuedAt).FirstAsync();
            run.State = result == "failed" ? BacktestState.Failed : BacktestState.Succeeded;
            run.FailureCode = result == "failed" ? "insufficient_history" : null;
            run.GateResultsJson = "{}";
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok();
        });
    }
}
