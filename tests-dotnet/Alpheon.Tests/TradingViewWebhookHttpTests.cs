using System.Net;
using System.Reflection;
using System.Collections.Concurrent;
using Alpheon.Application;
using Alpheon.Web.Integrations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Alpheon.Tests;

public sealed class TradingViewWebhookHttpTests
{
    [Fact]
    public async Task WebhookFailsClosedBoundsChunkedBodyAndReturnsAcceptedWithoutOrderSideEffect()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var logs = new ConcurrentQueue<string>();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new ListLoggerProvider(logs));
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication().AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery();
        builder.Services.AddRateLimiter(options =>
        {
            options.AddConcurrencyLimiter("integrations", policy => policy.PermitLimit = 10);
            options.AddConcurrencyLimiter("tradingview-webhook", policy => policy.PermitLimit = 10);
        });
        var receiver = DispatchProxy.Create<ITradingViewIntegrationService, Receiver>();
        var authenticator = new ToggleAuthenticator();
        builder.Services.AddSingleton(receiver);
        builder.Services.AddSingleton<ITradingViewWebhookAuthenticator>(authenticator);
        builder.Services.AddScoped<IWorkspaceService>(_ => throw new InvalidOperationException("Not used."));
        await using var app = builder.Build();
        app.UseRateLimiter();
        app.MapAlpheonTradingViewEndpoints();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await app.StartAsync(timeout.Token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var path = $"/api/webhooks/tradingview/{Guid.NewGuid():D}";
            authenticator.Accept = false;
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(path, new StringContent("{}"), timeout.Token)).StatusCode);
            authenticator.Accept = true;
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync(path, new StringContent("{}"), timeout.Token)).StatusCode);
            ((Receiver)(object)receiver).Reject = true;
            var invalid = await client.PostAsync(path, new StringContent("{}"), timeout.Token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            var invalidBody = await invalid.Content.ReadAsStringAsync(timeout.Token);
            Assert.Contains("TradingView uyarısı doğrulanamadı.", invalidBody, StringComparison.Ordinal);
            Assert.DoesNotContain("sensitive-payload-detail", invalidBody, StringComparison.Ordinal);
            Assert.DoesNotContain("sensitive-payload-detail", string.Join('\n', logs), StringComparison.Ordinal);
            ((Receiver)(object)receiver).Reject = false;
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
                (await client.PostAsync(path, new ByteArrayContent(new byte[TradingViewAlertParser.MaximumPayloadBytes + 1]), timeout.Token)).StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
                (await client.PostAsync(path, new ChunkedContent(new byte[TradingViewAlertParser.MaximumPayloadBytes + 1]), timeout.Token)).StatusCode);
            Assert.Equal(2, ((Receiver)(object)receiver).Calls);
        }
        finally { await app.StopAsync(CancellationToken.None); }
    }

    public class Receiver : DispatchProxy
    {
        public int Calls { get; private set; }
        public bool Reject { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(ITradingViewIntegrationService.IngestAsync))
                throw new InvalidOperationException("Unexpected method.");
            Calls++;
            if (Reject) throw new InvalidDataException("sensitive-payload-detail");
            return Task.FromResult(new TradingViewIngestResult(true, false, "accepted"));
        }
    }

    private sealed class ToggleAuthenticator : ITradingViewWebhookAuthenticator
    {
        public bool Accept { get; set; }
        public bool IsValid(System.Security.Cryptography.X509Certificates.X509Certificate2? certificate) => Accept;
    }

    private sealed class ChunkedContent(byte[] body) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(body).AsTask();
    }

    private sealed class ListLoggerProvider(ConcurrentQueue<string> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(logs);
        public void Dispose() { }
    }

    private sealed class ListLogger(ConcurrentQueue<string> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            logs.Enqueue(formatter(state, exception));
            if (exception is not null) logs.Enqueue(exception.ToString());
        }
    }
}
