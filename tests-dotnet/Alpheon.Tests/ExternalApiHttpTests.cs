using System.Net;
using System.Reflection;
using System.Threading.RateLimiting;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Web.Integrations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Alpheon.Tests;

public sealed class ExternalApiHttpTests
{
    [Fact]
    public async Task ReadApiRequiresHeaderTokenSetsNoStoreAndExposesNoWriteRoute()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRateLimiter(options =>
        {
            options.AddConcurrencyLimiter("external-api", policy => policy.PermitLimit = 10);
            options.AddConcurrencyLimiter("external-api-report", policy => policy.PermitLimit = 10);
        });
        var tokens = new FakeTokens();
        builder.Services.AddSingleton<IWorkspaceApiTokenService>(tokens);
        builder.Services.AddSingleton<IStrategyCatalogService, FakeStrategies>();
        builder.Services.AddSingleton(DispatchProxy.Create<IStrategyOperationsService, UnusedProxy>());
        builder.Services.AddSingleton(DispatchProxy.Create<ITradingViewIntegrationService, UnusedProxy>());
        builder.Services.AddSingleton(DispatchProxy.Create<IBacktestPdfReportService, UnusedProxy>());
        await using var app = builder.Build();
        app.UseRateLimiter();
        app.MapAlpheonExternalApiEndpoints();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await app.StartAsync(timeout.Token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var missing = await client.GetAsync("/api/v1/strategies?access_token=valid", timeout.Token);
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
            Assert.Equal("Bearer realm=\"Alpheon API\"", missing.Headers.WwwAuthenticate.Single().ToString());
            Assert.Contains("no-store", missing.Headers.CacheControl!.ToString());

            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/strategies");
            request.Headers.Authorization = new("Bearer", "valid");
            using var response = await client.SendAsync(request, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Contains("Deneme", await response.Content.ReadAsStringAsync(timeout.Token));
            Assert.Equal(ApiAccessScope.StrategiesRead, tokens.LastScope);

            using var post = new HttpRequestMessage(HttpMethod.Post, "/api/v1/strategies") { Content = new StringContent("{}") };
            post.Headers.Authorization = new("Bearer", "valid");
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.SendAsync(post, timeout.Token)).StatusCode);
        }
        finally { await app.StopAsync(CancellationToken.None); }
    }

    private sealed class FakeTokens : IWorkspaceApiTokenService
    {
        public ApiAccessScope LastScope { get; private set; }
        public Task<WorkspaceApiIdentity?> AuthenticateAsync(string? authorizationHeader, ApiAccessScope requiredScope, CancellationToken cancellationToken = default)
        {
            LastScope = requiredScope;
            WorkspaceApiIdentity? result = authorizationHeader == "Bearer valid" ? new(Guid.NewGuid(), Guid.NewGuid(), "owner", ApiAccessScope.AllRead) : null;
            return Task.FromResult(result);
        }
        public Task<IReadOnlyList<WorkspaceApiTokenSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkspaceApiTokenIssued> CreateAsync(Guid workspaceId, string userId, string name, ApiAccessScope scopes, int lifetimeDays = 90, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RevokeAsync(Guid workspaceId, string userId, Guid tokenId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeStrategies : IStrategyCatalogService
    {
        public Task<IReadOnlyList<StrategySummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StrategySummary>>([new(Guid.NewGuid(), "Deneme", null, "Active", null)]);
        public Task<StrategySummary> CreateAsync(CreateStrategyCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StrategyVersionSummary> CreateVersionAsync(CreateStrategyVersionCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StrategyVersionOption>> ListVersionsAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    public class UnusedProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException();
    }
}
