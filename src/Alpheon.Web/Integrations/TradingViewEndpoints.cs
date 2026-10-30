using System.Security.Claims;
using System.Text;
using Alpheon.Application;
using Microsoft.AspNetCore.Antiforgery;

namespace Alpheon.Web.Integrations;

public static class TradingViewEndpoints
{
    public static IEndpointRouteBuilder MapAlpheonTradingViewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/integrations/tradingview")
            .RequireAuthorization().RequireRateLimiting("integrations");

        group.MapGet("/connections", async (ClaimsPrincipal user, IWorkspaceService workspaces,
            ITradingViewIntegrationService integration, CancellationToken ct) =>
        {
            var context = await ResolveAsync(user, workspaces, ct);
            return context is null ? Results.Unauthorized() : Results.Ok(await integration.ListConnectionsAsync(context.Id, context.UserId, ct));
        });
        group.MapGet("/signals", async (int? limit, ClaimsPrincipal user, IWorkspaceService workspaces,
            ITradingViewIntegrationService integration, CancellationToken ct) =>
        {
            var context = await ResolveAsync(user, workspaces, ct);
            return context is null ? Results.Unauthorized() : Results.Ok(await integration.ListSignalsAsync(context.Id, context.UserId, limit ?? 50, ct));
        });
        group.MapPost("/connections", async (TradingViewCreateRequest request, ClaimsPrincipal user,
            HttpContext http, IAntiforgery antiforgery, IWorkspaceService workspaces,
            ITradingViewIntegrationService integration, CancellationToken ct) =>
        {
            await antiforgery.ValidateRequestAsync(http);
            var context = await ResolveAsync(user, workspaces, ct);
            if (context is null) return Results.Unauthorized();
            var setup = await integration.CreateAsync(context.Id, context.UserId, request.StrategyVersionId, request.Name, ct);
            return Results.Created(setup.RelativeWebhookPath, setup);
        });
        group.MapDelete("/connections/{connectionId:guid}", async (Guid connectionId, ClaimsPrincipal user,
            HttpContext http, IAntiforgery antiforgery, IWorkspaceService workspaces,
            ITradingViewIntegrationService integration, CancellationToken ct) =>
        {
            await antiforgery.ValidateRequestAsync(http);
            var context = await ResolveAsync(user, workspaces, ct);
            if (context is null) return Results.Unauthorized();
            await integration.RevokeAsync(context.Id, context.UserId, connectionId, ct);
            return Results.NoContent();
        });

        endpoints.MapPost("/api/webhooks/tradingview/{connectionId:guid}", async (Guid connectionId,
            HttpRequest request, HttpContext http, ITradingViewWebhookAuthenticator authenticator,
            ITradingViewIntegrationService integration, ILoggerFactory loggerFactory, CancellationToken ct) =>
        {
            var certificate = await http.Connection.GetClientCertificateAsync(ct);
            if (!authenticator.IsValid(certificate)) return Results.Unauthorized();
            if (request.ContentLength is > TradingViewAlertParser.MaximumPayloadBytes)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            string payload;
            try { payload = await ReadBoundedAsync(request.Body, ct); }
            catch (InvalidDataException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            try
            {
                var result = await integration.IngestAsync(connectionId, payload, ct);
                return result.Code == "connection_not_found"
                    ? Results.NotFound(new { result.Code })
                    : Results.Accepted(value: new { result.Accepted, result.Duplicate, result.Code });
            }
            catch (InvalidDataException exception)
            {
                loggerFactory.CreateLogger("Alpheon.TradingViewWebhook")
                    .LogWarning("TradingView uyarısı doğrulanamadı. ConnectionId: {ConnectionId}, Hata: {ErrorType}",
                        connectionId, exception.GetType().Name);
                return Results.UnprocessableEntity(new { code = "invalid_alert", message = "TradingView uyarısı doğrulanamadı." });
            }
        }).AllowAnonymous().RequireRateLimiting("tradingview-webhook");
        return endpoints;
    }

    private static async Task<string> ReadBoundedAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var block = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(block, ct)) > 0)
        {
            if (buffer.Length + read > TradingViewAlertParser.MaximumPayloadBytes)
                throw new InvalidDataException("TradingView yükü çok büyük.");
            await buffer.WriteAsync(block.AsMemory(0, read), ct);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static async Task<ResolvedWorkspace?> ResolveAsync(ClaimsPrincipal principal, IWorkspaceService workspaces, CancellationToken ct)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return null;
        var workspace = await workspaces.GetPrimaryAsync(userId, ct);
        return workspace is null ? null : new(workspace.Id, userId);
    }

    public sealed record TradingViewCreateRequest(Guid StrategyVersionId, string Name);
    private sealed record ResolvedWorkspace(Guid Id, string UserId);
}
