using System.Net;
using System.Reflection;
using System.Threading.RateLimiting;
using Alpheon.Application;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Services;
using Alpheon.Web.Integrations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Alpheon.Tests;

public sealed class TelegramWebhookHttpTests
{
    [Fact]
    public async Task KestrelWebhook_AuthenticatesAndBoundsLengthAndChunkedBodies()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication().AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddAntiforgery();
        builder.Services.AddRateLimiter(options =>
        {
            options.AddConcurrencyLimiter("telegram", policy => policy.PermitLimit = 10);
            options.AddConcurrencyLimiter("telegram-webhook", policy => policy.PermitLimit = 10);
        });
        builder.Services.Configure<PythonEngineOptions>(options => options.Telegram.WebhookSecret = "test-secret-only");
        builder.Services.AddSingleton<ITelegramWebhookAuthenticator, TelegramWebhookAuthenticator>();
        var receiver = DispatchProxy.Create<ITelegramIntegrationService, WebhookReceiver>();
        builder.Services.AddSingleton(receiver);
        // Other mapped routes are not exercised; registering their service prevents
        // minimal API binding from incorrectly treating it as a request body.
        builder.Services.AddScoped<IWorkspaceService>(_ => throw new InvalidOperationException("Not used by webhook test."));
        await using var app = builder.Build();
        app.UseRateLimiter();
        app.MapAlpheonTelegramEndpoints();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await app.StartAsync(timeout.Token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            async Task<HttpStatusCode> Post(HttpContent content, bool authorize)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/telegram") { Content = content };
                if (authorize) request.Headers.Add("X-Telegram-Bot-Api-Secret-Token", "test-secret-only");
                using var response = await client.SendAsync(request, timeout.Token);
                return response.StatusCode;
            }
            var recording = (WebhookReceiver)(object)receiver;
            Assert.Equal(HttpStatusCode.Unauthorized, await Post(new StringContent("{}"), false));
            Assert.Equal(0, recording.Calls);
            Assert.Equal(HttpStatusCode.OK, await Post(new StringContent("{}"), true));
            Assert.Equal(1, recording.Calls);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Post(new ByteArrayContent(new byte[65_537]), true));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Post(new ChunkedContent(new byte[65_537]), true));
            Assert.Equal(1, recording.Calls);
            Assert.Equal(HttpStatusCode.OK, await Post(new ChunkedContent(new byte[65_536]), true));
            Assert.Equal(2, recording.Calls);
        }
        finally { await app.StopAsync(CancellationToken.None); }
    }

    public class WebhookReceiver : DispatchProxy
    {
        public int Calls { get; private set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(ITelegramIntegrationService.ProcessWebhookAsync))
                throw new InvalidOperationException("Unexpected service method.");
            Calls++;
            return Task.FromResult(new TelegramWebhookResult(true, "test_received"));
        }
    }

    private sealed class ChunkedContent(byte[] body) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(body).AsTask();
    }
}
