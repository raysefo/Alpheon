using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Web.Payments;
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

public sealed class PaymentHttpSqlTests
{
    [LocalSqlFact]
    public async Task PaymentFormAndStatus_HideTokensAndApplyBrowserIsolationHeaders()
    {
        var databaseName = "AlpheonPaymentHttpTest_" + Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("Fixture")
            .AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(options =>
            options.AddConcurrencyLimiter("payments", limiter => limiter.PermitLimit = 10));
        builder.Services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        builder.Services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        builder.Services.AddSingleton<PaymentServiceFixture>();
        builder.Services.AddSingleton<ISubscriptionService>(provider => provider.GetRequiredService<PaymentServiceFixture>());
        builder.Services.AddSingleton<IPaymentGateway>(new Alpheon.Infrastructure.Payments.IyzicoSubscriptionGateway(
            new HttpClient(), Options.Create(new Alpheon.Infrastructure.Payments.IyzicoOptions()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Alpheon.Infrastructure.Payments.IyzicoSubscriptionGateway>.Instance));
        builder.Services.AddSingleton<IPaymentWebhookProcessor, Alpheon.Infrastructure.Services.PaymentWebhookProcessor>();
        builder.Services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(
            new SqlConnectionStringBuilder
            {
                DataSource = "localhost",
                InitialCatalog = databaseName,
                IntegratedSecurity = true,
                TrustServerCertificate = true
            }.ConnectionString,
            sql => sql.EnableRetryOnFailure()));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapAlpheonPaymentEndpoints();
        var factory = app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var cancellationToken = timeout.Token;

        try
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
            var priceId = await db.PlanPrices.Select(price => price.Id).FirstAsync(cancellationToken);
            var workspace = new Workspace { Name = "Payment HTTP", Slug = "payment-http" };
            var otherWorkspace = new Workspace { Name = "Other", Slug = "payment-http-other" };
            db.AddRange(workspace, otherWorkspace);
            foreach (var (userId, target, role) in new[]
                     {
                         ("owner", workspace, WorkspaceRole.Owner),
                         ("viewer", workspace, WorkspaceRole.Viewer),
                         ("other", otherWorkspace, WorkspaceRole.Owner)
                     })
            {
                db.Users.Add(new ApplicationUser { Id = userId, UserName = userId });
                db.WorkspaceMemberships.Add(new WorkspaceMembership
                {
                    WorkspaceId = target.Id,
                    UserId = userId,
                    Role = role
                });
            }

            const string token = "fixture-payment-token";
            const string formHtml = "<!doctype html><html><body><form id=\"iyzico-fixture\"></form></body></html>";
            db.PaymentTransactions.Add(new PaymentTransaction
            {
                WorkspaceId = workspace.Id,
                PlanPriceId = priceId,
                State = PaymentState.Succeeded,
                Amount = 1,
                Currency = "TRY",
                IdempotencyKey = "payment-http-fixture",
                ProviderToken = token,
                ProviderSubscriptionReference = "provider-fixture",
                CheckoutFormContent = Convert.ToBase64String(Encoding.UTF8.GetBytes(formHtml))
            });
            await db.SaveChangesAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

            async Task<HttpResponseMessage> Get(string path, string? userId)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                if (userId is not null) request.Headers.Add("X-Fixture-User", userId);
                return await client.SendAsync(request, cancellationToken);
            }

            using (var anonymousForm = await Get($"/api/payments/iyzico/form/{token}", null))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousForm.StatusCode);
            foreach (var identity in new[] { "viewer", "other", "unknown" })
            {
                using var hiddenForm = await Get($"/api/payments/iyzico/form/{token}", identity);
                Assert.Equal(HttpStatusCode.NotFound, hiddenForm.StatusCode);
                Assert.DoesNotContain(token, await hiddenForm.Content.ReadAsStringAsync(cancellationToken));
            }

            using (var ownerForm = await Get($"/api/payments/iyzico/form/{token}", "owner"))
            {
                Assert.Equal(HttpStatusCode.OK, ownerForm.StatusCode);
                Assert.Equal(formHtml, await ownerForm.Content.ReadAsStringAsync(cancellationToken));
                Assert.True(ownerForm.Headers.CacheControl?.Private);
                Assert.True(ownerForm.Headers.CacheControl?.NoStore);
                Assert.Equal("no-cache", Assert.Single(ownerForm.Headers.GetValues("Pragma")));
                Assert.Equal("nosniff", Assert.Single(ownerForm.Headers.GetValues("X-Content-Type-Options")));
                var csp = Assert.Single(ownerForm.Headers.GetValues("Content-Security-Policy"));
                Assert.Contains("sandbox allow-forms allow-scripts", csp, StringComparison.Ordinal);
                Assert.DoesNotContain("allow-same-origin", csp, StringComparison.Ordinal);
                Assert.Contains("frame-ancestors 'self'", csp, StringComparison.Ordinal);
            }

            using (var anonymousStatus = await Get($"/api/billing/checkout-status/{token}", null))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymousStatus.StatusCode);
            foreach (var identity in new[] { "viewer", "other", "unknown" })
            {
                using var hiddenStatus = await Get($"/api/billing/checkout-status/{token}", identity);
                Assert.Equal(HttpStatusCode.NotFound, hiddenStatus.StatusCode);
            }

            using (var ownerStatus = await Get($"/api/billing/checkout-status/{token}", "owner"))
            {
                Assert.Equal(HttpStatusCode.OK, ownerStatus.StatusCode);
                Assert.Contains("success", await ownerStatus.Content.ReadAsStringAsync(cancellationToken));
            }

            var service = app.Services.GetRequiredService<PaymentServiceFixture>();
            Assert.Equal(workspace.Id, service.LastWorkspaceId);
            Assert.Equal("owner", service.LastUserId);
            Assert.Equal(token, service.LastToken);

            using var callback = await Get("/api/payments/iyzico/callback", null);
            Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
            Assert.True(callback.Headers.CacheControl?.NoStore);
            Assert.Equal("nosniff", Assert.Single(callback.Headers.GetValues("X-Content-Type-Options")));
            Assert.Contains("script-src 'unsafe-inline'", Assert.Single(callback.Headers.GetValues("Content-Security-Policy")));
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            Assert.Equal(databaseName, db.Database.GetDbConnection().Database);
            Assert.StartsWith("AlpheonPaymentHttpTest_", databaseName);
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private sealed class PaymentServiceFixture : ISubscriptionService
    {
        public Guid? LastWorkspaceId { get; private set; }
        public string? LastUserId { get; private set; }
        public string? LastToken { get; private set; }

        public Task<CheckoutStartResult> StartCheckoutAsync(Guid workspaceId, string userId, Guid planPriceId, string callbackUrl,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PaymentCompletionResult> CompleteCheckoutAsync(string token, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PaymentCompletionResult(false, "Token yok."));

        public Task<string> GetCheckoutStatusAsync(Guid workspaceId, string userId, string token,
            CancellationToken cancellationToken = default)
        {
            LastWorkspaceId = workspaceId;
            LastUserId = userId;
            LastToken = token;
            return Task.FromResult("success");
        }

        public Task<PlanChangeResult> SchedulePlanChangeAsync(Guid workspaceId, string userId, Guid planPriceId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FixtureAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var userId = Request.Headers["X-Fixture-User"].ToString();
            return Task.FromResult(string.IsNullOrEmpty(userId)
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId)], Scheme.Name)), Scheme.Name)));
        }
    }
}
