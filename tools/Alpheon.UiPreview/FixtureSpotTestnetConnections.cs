using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

namespace Alpheon.UiPreview;

// Browser E2E adapter: real credential validation, synthetic HTTP, in-memory summaries only.
public sealed class FixtureSpotTestnetConnections : IExchangeConnectionService
{
    private readonly List<ExchangeConnectionSummary> connections = [];
    public ConcurrentQueue<string> Requests { get; } = new();
    public IReadOnlyList<string> Capabilities => connections.LastOrDefault()?.Capabilities ?? [];

    public Task<IReadOnlyList<ExchangeConnectionSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ExchangeConnectionSummary>>(connections.ToArray());

    public async Task<ExchangeConnectionSummary> ConnectTestnetAsync(ConnectExchangeTestnetCommand command, CancellationToken cancellationToken = default)
    {
        if (command.ApiSecret != "synthetic-secret" || !command.ApiKey.StartsWith("synthetic-", StringComparison.Ordinal))
            throw new ArgumentException("Only synthetic credentials are accepted by this isolated E2E adapter.");
        using var handler = new Provider(command.ApiKey, Requests);
        var service = new ExchangeConnectionService(null!, new Factory(handler), null!, null!, null!);
        var validate = typeof(ExchangeConnectionService).GetMethod("ValidateCredentialsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var capabilities = await (Task<string[]>)validate.Invoke(service, [command.MarketType, command.ApiKey, command.ApiSecret, cancellationToken])!;
        var now = DateTimeOffset.UtcNow;
        var result = new ExchangeConnectionSummary(Guid.NewGuid(), "BINANCE", command.AccountLabel,
            ExchangeEnvironment.Testnet, command.MarketType, ExchangeHealthState.Healthy, now, now, capabilities);
        connections.Clear();
        connections.Add(result);
        return result;
    }

    public Task<ExchangeConnectionSummary> ValidateAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Preview revalidation is not enabled.");

    public Task RevokeAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        connections.RemoveAll(x => x.Id == connectionId);
        return Task.CompletedTask;
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Provider(string scenario, ConcurrentQueue<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            requests.Enqueue($"{request.Method} {uri.Host}{uri.AbsolutePath}");
            if (request.Method != HttpMethod.Get || uri.Scheme != "https" ||
                uri.Host is not ("testnet.binance.vision" or "testnet.binancefuture.com"))
                throw new InvalidOperationException("Only GETs to fixed testnet hosts are allowed in the fixture.");
            if (uri.AbsolutePath is "/api/v3/time" or "/fapi/v1/time")
                return Reply(HttpStatusCode.OK, "{\"serverTime\":1792562400000}");
            if (uri.AbsolutePath == "/fapi/v1/positionSide/dual")
                return Reply(HttpStatusCode.OK, "{\"dualSidePosition\":false}");
            if (uri.AbsolutePath is not ("/api/v3/account" or "/fapi/v1/accountConfig"))
                throw new InvalidOperationException("Unexpected endpoint; orders and transfers are forbidden.");
            var json = scenario switch
            {
                "synthetic-withdraw-true" => "{\"canTrade\":true,\"canWithdraw\":true}",
                "synthetic-withdraw-false" => "{\"canTrade\":true,\"canWithdraw\":false}",
                "synthetic-no-trade" => "{\"canTrade\":false,\"canWithdraw\":true}",
                "synthetic-missing" => "{\"canTrade\":true}",
                "synthetic-null" => "{\"canTrade\":true,\"canWithdraw\":null}",
                "synthetic-string" => "{\"canTrade\":true,\"canWithdraw\":\"true\"}",
                "synthetic-rejected" => "{\"code\":-2015,\"msg\":\"synthetic-private-provider-body\"}",
                _ => throw new ArgumentException("Unknown synthetic scenario.")
            };
            return Reply(scenario == "synthetic-rejected" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK, json);
        }

        private static Task<HttpResponseMessage> Reply(HttpStatusCode code, string body) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }
}
