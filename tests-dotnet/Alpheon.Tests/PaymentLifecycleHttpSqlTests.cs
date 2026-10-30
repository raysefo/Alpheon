using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Payments;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Alpheon.Web.Payments;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class PaymentLifecycleHttpSqlTests
{
    [LocalSqlFact]
    public async Task MonthlyAndYearly_CheckoutOrdersCancellationAndIntervalHandoff_AreVerifiedThroughHttpAndSql()
    {
        var database = "AlpheonLifecycle_" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuth>("Fixture", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(options => options.AddConcurrencyLimiter("payments", limiter => limiter.PermitLimit = 20));
        builder.Services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        builder.Services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        builder.Services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(
            new SqlConnectionStringBuilder { DataSource = "localhost", InitialCatalog = database, IntegratedSecurity = true,
                TrustServerCertificate = true }.ConnectionString, sql => sql.EnableRetryOnFailure()));
        builder.Services.Configure<IyzicoOptions>(options => { options.ApiKey = "sandbox-fixture-api"; options.SecretKey = "sandbox-fixture-secret"; options.MerchantId = "777"; });
        var fixture = new ProviderFixture();
        builder.Services.AddSingleton<IPaymentGateway>(provider => new IyzicoSubscriptionGateway(new HttpClient(fixture),
            provider.GetRequiredService<IOptions<IyzicoOptions>>(), provider.GetRequiredService<ILogger<IyzicoSubscriptionGateway>>()));
        builder.Services.AddScoped<ISubscriptionService, SubscriptionService>();
        builder.Services.AddScoped<IPaymentWebhookProcessor, PaymentWebhookProcessor>();
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
        app.MapAlpheonPaymentEndpoints();
        // Fixture routes call the same services as the authenticated Razor handlers.
        app.MapPost("/fixture/{workspace:guid}/checkout/{price:guid}", async (Guid workspace, Guid price, HttpContext context, ISubscriptionService service) =>
            await service.StartCheckoutAsync(workspace, context.User.FindFirstValue(ClaimTypes.NameIdentifier)!, price, "https://fixture.test/callback"));
        app.MapPost("/fixture/{workspace:guid}/stop", async (Guid workspace, StopRequest request, HttpContext context, ISubscriptionService service) =>
        {
            try { return Results.Json(await service.StopRenewalAsync(workspace, context.User.FindFirstValue(ClaimTypes.NameIdentifier)!, request.PriceId)); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });
        var factory = app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        try
        {
            // Exercise the migration chain, rather than only EnsureCreated's latest schema.
            await db.Database.MigrateAsync();
            var prices = await db.PlanPrices.Include(item => item.SubscriptionPlan).OrderBy(item => item.Id).ToListAsync();
            foreach (var price in prices) { price.ProviderProductReference = "product"; price.ProviderPlanReference = "plan-" + price.Id.ToString("N"); }
            db.Users.AddRange(new ApplicationUser { Id = "owner", UserName = "owner", Email = "test@example.com" }, new ApplicationUser { Id = "viewer", UserName = "viewer" });
            await db.SaveChangesAsync();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.Add("X-Test-User", "owner");
            var workspaces = new List<Workspace>();
            foreach (var price in prices)
            {
                var workspace = new Workspace { Name = "Lifecycle", Slug = "lifecycle-" + Guid.NewGuid().ToString("N") };
                workspaces.Add(workspace); db.Workspaces.Add(workspace);
                db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "owner", Role = WorkspaceRole.Owner });
                db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "viewer", Role = WorkspaceRole.Viewer });
                await db.SaveChangesAsync();
                fixture.Plan = price.ProviderPlanReference!; fixture.Amount = price.Amount; fixture.Interval = price.Interval;
                var checkout = await (await client.PostAsync($"/fixture/{workspace.Id}/checkout/{price.Id}", null)).Content.ReadFromJsonAsync<CheckoutStartResult>();
                Assert.True(checkout!.Ready, checkout.Message);
                var callback = await client.PostAsync("/api/payments/iyzico/callback", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = checkout.Token! }));
                Assert.Contains("payment=success", await callback.Content.ReadAsStringAsync());
                db.ChangeTracker.Clear();
                var active = await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(item => item.WorkspaceId == workspace.Id);
                Assert.Equal(price.Id, active.PlanPriceId); Assert.Equal(fixture.End, active.PeriodEnd);
                Assert.Equal(fixture.Start, active.PeriodStart); Assert.Equal(SubscriptionState.Active, active.State);
            }
            var main = workspaces[0]; var monthly = prices[0]; var yearly = prices[1];
            var notifications = new Dictionary<string, string>();
            fixture.Plan = monthly.ProviderPlanReference!; fixture.Amount = monthly.Amount; fixture.Interval = BillingInterval.Monthly;
            var subscription = await ReadMain(); fixture.Reference = subscription.ProviderSubscriptionReference!;
            var oldEnd = subscription.PeriodEnd;
            // Prevent a second subscription while a paid period is effective.
            var blocked = await (await client.PostAsync($"/fixture/{main.Id}/checkout/{yearly.Id}", null)).Content.ReadFromJsonAsync<CheckoutStartResult>();
            Assert.False(blocked!.Ready);

            fixture.Start = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
            fixture.End = fixture.Start.AddMonths(1);
            subscription.PeriodStart = fixture.Start.AddMonths(-1); subscription.PeriodEnd = fixture.Start; await db.SaveChangesAsync();
            fixture.OrderStatus = "SUCCESS";
            fixture.OrderReference = "renewal-order";
            Assert.Equal(HttpStatusCode.Unauthorized, await SendWebhook("bad", "unsigned"));
            fixture.Unavailable = true;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendWebhook("valid", "unavailable"));
            fixture.Unavailable = false;
            Assert.Equal(HttpStatusCode.OK, await SendWebhook("valid", "renewal"));
            db.ChangeTracker.Clear(); subscription = await ReadMain(); Assert.Equal(fixture.End, subscription.PeriodEnd);
            Assert.Equal(HttpStatusCode.OK, await SendWebhook("valid", "renewal"));
            Assert.Equal(HttpStatusCode.OK, await SendWebhook("valid", "same-order-new-event"));
            db.ChangeTracker.Clear(); Assert.Equal(fixture.End, (await ReadMain()).PeriodEnd);
            // A delayed initial-order notification proves its original dates and cannot add a month.
            var renewedEnd = fixture.End; fixture.Start = fixture.Start.AddMonths(-1); fixture.End = fixture.End.AddMonths(-1);
            fixture.OrderReference = "initial-order";
            Assert.Equal(HttpStatusCode.OK, await SendWebhook("valid", "late-initial"));
            db.ChangeTracker.Clear(); Assert.Equal(renewedEnd, (await ReadMain()).PeriodEnd);
            fixture.End = renewedEnd;

            client.DefaultRequestHeaders.Remove("X-Test-User"); client.DefaultRequestHeaders.Add("X-Test-User", "viewer");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/fixture/{main.Id}/stop", new StopRequest(yearly.Id))).StatusCode);
            Assert.Equal(0, fixture.CancelCalls);
            client.DefaultRequestHeaders.Remove("X-Test-User"); client.DefaultRequestHeaders.Add("X-Test-User", "owner");
            fixture.RejectCancellation = true;
            fixture.CancelEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.CancelRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstStop = Stop();
            await fixture.CancelEntered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False((await Stop()).Succeeded);
            Assert.Equal(1, fixture.CancelCalls);
            fixture.CancelRelease.SetResult();
            var rejected = await firstStop; Assert.False(rejected.Succeeded);
            fixture.CancelEntered = null; fixture.CancelRelease = null;
            db.ChangeTracker.Clear(); Assert.Null((await ReadMain()).RenewalStoppedAt);
            fixture.RejectCancellation = false; fixture.LoseCancellationResponse = true;
            Assert.False((await Stop()).Succeeded);
            db.ChangeTracker.Clear(); subscription = await ReadMain(); Assert.NotNull(subscription.CancellationRequestedAt); Assert.Null(subscription.RenewalStoppedAt);
            subscription.CancellationRequestedAt = DateTimeOffset.UtcNow.AddMinutes(-3); await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendWebhook("valid", "cancellation-pending"));
            var cancelCalls = fixture.CancelCalls;
            Assert.True((await Stop()).Succeeded); Assert.Equal(cancelCalls, fixture.CancelCalls);
            db.ChangeTracker.Clear(); subscription = await ReadMain(); Assert.NotNull(subscription.RenewalStoppedAt);
            Assert.Equal(yearly.Id, subscription.PendingPlanPriceId);
            Assert.True(SubscriptionEntitlementPolicy.IsEntitled(subscription, DateTimeOffset.UtcNow));
            Assert.True((await Stop()).Succeeded); Assert.Equal(cancelCalls, fixture.CancelCalls);
            fixture.Start = DateTimeOffset.UtcNow.AddMinutes(-1); fixture.End = fixture.Start.AddMonths(1);
            Assert.Equal(HttpStatusCode.OK, await SendWebhook("valid", "after-cancellation"));
            db.ChangeTracker.Clear(); Assert.Equal(renewedEnd, (await ReadMain()).PeriodEnd);
            subscription = await ReadMain(); subscription.PeriodEnd = DateTimeOffset.UtcNow.AddSeconds(-1); await db.SaveChangesAsync();
            await new PaymentReconciliationService(factory).ReconcileAsync();
            db.ChangeTracker.Clear(); Assert.Equal(SubscriptionState.Expired, (await ReadMain()).State);
            fixture.Plan = yearly.ProviderPlanReference!; fixture.Amount = yearly.Amount; fixture.Interval = BillingInterval.Yearly;
            fixture.SubscriptionStatus = "ACTIVE"; fixture.LoseCancellationResponse = false;
            var annual = await (await client.PostAsync($"/fixture/{main.Id}/checkout/{yearly.Id}", null)).Content.ReadFromJsonAsync<CheckoutStartResult>();
            Assert.True(annual!.Ready, annual.Message);
            var annualCallback = await client.PostAsync("/api/payments/iyzico/callback", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = annual.Token! }));
            Assert.Contains("payment=success", await annualCallback.Content.ReadAsStringAsync());
            db.ChangeTracker.Clear();
            Assert.Equal(yearly.Id, (await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(item => item.WorkspaceId == main.Id && item.State == SubscriptionState.Active)).PlanPriceId);
            await VerifyCheckoutMode("PENDING", false, false, false);
            await VerifyCheckoutMode("ACTIVE", false, true, false);
            await VerifyCheckoutMode("ACTIVE", false, false, false, true);
            await VerifyCheckoutMode("ACTIVE", true, false, true);
            Assert.True(fixture.SignaturesVerified > 0);

            async Task VerifyCheckoutMode(string status, bool trial, bool wrongPlan, bool expectedSuccess, bool wrongAmount = false)
            {
                var isolated = new Workspace { Name = "Checkout mode", Slug = "checkout-mode-" + Guid.NewGuid().ToString("N") };
                db.Workspaces.Add(isolated);
                db.WorkspaceMemberships.Add(new WorkspaceMembership { WorkspaceId = isolated.Id, UserId = "owner", Role = WorkspaceRole.Owner });
                await db.SaveChangesAsync();
                fixture.SubscriptionStatus = status; fixture.Trial = trial; fixture.WrongCheckoutPlan = wrongPlan;
                fixture.Plan = monthly.ProviderPlanReference!; fixture.Amount = wrongAmount ? monthly.Amount - 1 : monthly.Amount; fixture.Interval = BillingInterval.Monthly;
                var started = await (await client.PostAsync($"/fixture/{isolated.Id}/checkout/{monthly.Id}", null)).Content.ReadFromJsonAsync<CheckoutStartResult>();
                Assert.True(started!.Ready);
                var completed = await client.PostAsync("/api/payments/iyzico/callback", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = started.Token! }));
                Assert.Contains(expectedSuccess ? "payment=success" : "payment=failed", await completed.Content.ReadAsStringAsync());
                db.ChangeTracker.Clear();
                var activated = await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleOrDefaultAsync(item => item.WorkspaceId == isolated.Id);
                if (!expectedSuccess) Assert.Null(activated);
                else
                {
                    Assert.Equal(SubscriptionState.Trial, activated!.State);
                    Assert.Equal(fixture.Start.AddDays(14), activated.TrialEndsAt);
                    Assert.Equal(activated.TrialEndsAt, activated.PeriodEnd);
                    var transaction = await db.PaymentTransactions.IgnoreQueryFilters().SingleAsync(item => item.WorkspaceId == isolated.Id);
                    Assert.Equal(0, transaction.Amount); Assert.Null(transaction.PaidAt);
                }
            }

            async Task<WorkspaceSubscription> ReadMain() => await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(item => item.WorkspaceId == main.Id);
            async Task<PlanChangeResult> Stop() => (await (await client.PostAsJsonAsync($"/fixture/{main.Id}/stop", new StopRequest(yearly.Id))).Content.ReadFromJsonAsync<PlanChangeResult>())!;
            async Task<HttpStatusCode> SendWebhook(string signatureMode, string eventId)
            {
                if (!notifications.TryGetValue(eventId, out var json))
                    notifications[eventId] = json = JsonSerializer.Serialize(new { orderReferenceCode = fixture.OrderReference, customerReferenceCode = "customer", subscriptionReferenceCode = fixture.Reference,
                        iyziReferenceCode = eventId, iyziEventType = "subscription.order.success", iyziEventTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/iyzico/webhook") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("sandbox-fixture-secret"));
                request.Headers.Add("X-IYZ-SIGNATURE-V3", signatureMode == "valid" ? Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes("777sandbox-fixture-secretsubscription.order.success" + fixture.Reference + fixture.OrderReference + "customer"))).ToLowerInvariant() : "bad");
                return (await client.SendAsync(request)).StatusCode;
            }
        }
        finally { await app.StopAsync(); await db.Database.EnsureDeletedAsync(); }
    }

    public sealed record StopRequest(Guid? PriceId);
    private sealed class FixtureAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Request.Headers["X-Test-User"].FirstOrDefault() ?? "owner")], Scheme.Name)), Scheme.Name)));
    }

    private sealed class ProviderFixture : HttpMessageHandler
    {
        public string Plan = "", Reference = "", OrderStatus = "SUCCESS", SubscriptionStatus = "ACTIVE", OrderReference = "initial-order";
        public decimal Amount; public BillingInterval Interval; public DateTimeOffset Start, End;
        public int CancelCalls, SignaturesVerified; public bool RejectCancellation, LoseCancellationResponse, Unavailable, Trial, WrongCheckoutPlan;
        public TaskCompletionSource? CancelEntered, CancelRelease;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            var random = request.Headers.GetValues("x-iyzi-rnd").Single();
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("sandbox-fixture-secret"));
            var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(random + request.RequestUri!.AbsolutePath + body))).ToLowerInvariant();
            var auth = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!));
            Assert.Equal($"apiKey:sandbox-fixture-api&randomKey:{random}&signature:{signature}", auth); SignaturesVerified++;
            if (Unavailable) throw new HttpRequestException("fixture unavailable");
            if (request.RequestUri.AbsolutePath.EndsWith("/initialize"))
            {
                using var initialize = JsonDocument.Parse(body);
                var customer = initialize.RootElement.GetProperty("customer");
                Assert.StartsWith("+90", customer.GetProperty("gsmNumber").GetString());
                Assert.False(string.IsNullOrWhiteSpace(customer.GetProperty("identityNumber").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(customer.GetProperty("billingAddress").GetProperty("address").GetString()));
                Reference = "sub-" + Guid.NewGuid().ToString("N");
                OrderReference = "initial-order";
                Start = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                End = Interval == BillingInterval.Yearly ? Start.AddYears(1) : Start.AddMonths(1);
                return Json(new { status = "success", token = Reference, checkoutFormContent = "<form>fixture</form>" });
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/cancel"))
            {
                CancelCalls++;
                CancelEntered?.TrySetResult();
                if (CancelRelease is not null) await CancelRelease.Task.WaitAsync(token);
                if (RejectCancellation) return Json(new { status = "failure", errorCode = "fixture-rejected" });
                SubscriptionStatus = "CANCELED";
                if (LoseCancellationResponse) throw new HttpRequestException("fixture response lost");
                return Json(new { status = "success" });
            }
            var checkoutResult = request.RequestUri.AbsolutePath.Contains("/checkoutform/");
            return Json(new { status = "success", data = new { referenceCode = Reference, pricingPlanReferenceCode = checkoutResult && WrongCheckoutPlan ? "wrong-plan" : Plan, subscriptionStatus = SubscriptionStatus,
                trialStartDate = Trial ? Start.ToUnixTimeMilliseconds() : (long?)null,
                trialEndDate = Trial ? Start.AddDays(14).ToUnixTimeMilliseconds() : (long?)null,
                orders = new[] { new { referenceCode = OrderReference, orderStatus = OrderStatus, price = Amount, currencyCode = "TRY", startPeriod = Start.ToUnixTimeMilliseconds(), endPeriod = End.ToUnixTimeMilliseconds() } } } });
        }
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
