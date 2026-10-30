using System.Security.Claims;
using Alpheon.Application;
using Microsoft.AspNetCore.Antiforgery;

namespace Alpheon.Web.Integrations;

public static class TelegramEndpoints
{
    public static IEndpointRouteBuilder MapAlpheonTelegramEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/integrations/telegram")
            .RequireAuthorization()
            .RequireRateLimiting("telegram");

        group.MapPost("/link-intents", async (
            TelegramLinkRequest request,
            ClaimsPrincipal user,
            HttpContext httpContext,
            IAntiforgery antiforgery,
            IWorkspaceService workspaces,
            ITelegramIntegrationService telegram,
            CancellationToken cancellationToken) =>
        {
            await antiforgery.ValidateRequestAsync(httpContext);
            var context = await ResolveAsync(user, workspaces, cancellationToken);
            if (context is null) return Results.Unauthorized();
            var result = await telegram.CreateLinkIntentAsync(
                context.Id, context.UserId, request.ReturnPath, cancellationToken);
            return Results.Ok(new { deepLink = result.DeepLink.ToString(), result.ExpiresAt });
        });

        group.MapGet("/status", async (
            ClaimsPrincipal user,
            IWorkspaceService workspaces,
            ITelegramIntegrationService telegram,
            CancellationToken cancellationToken) =>
        {
            var context = await ResolveAsync(user, workspaces, cancellationToken);
            return context is null
                ? Results.Unauthorized()
                : Results.Ok(await telegram.GetStatusAsync(context.Id, context.UserId, cancellationToken));
        });

        group.MapPost("/confirm", async (
            ClaimsPrincipal user,
            HttpContext httpContext,
            IAntiforgery antiforgery,
            IWorkspaceService workspaces,
            ITelegramIntegrationService telegram,
            CancellationToken cancellationToken) =>
        {
            await antiforgery.ValidateRequestAsync(httpContext);
            var context = await ResolveAsync(user, workspaces, cancellationToken);
            if (context is null) return Results.Unauthorized();
            await telegram.ConfirmAsync(context.Id, context.UserId, cancellationToken);
            return Results.NoContent();
        });

        group.MapPost("/test", async (
            ClaimsPrincipal user,
            HttpContext httpContext,
            IAntiforgery antiforgery,
            IWorkspaceService workspaces,
            ITelegramIntegrationService telegram,
            CancellationToken cancellationToken) =>
        {
            await antiforgery.ValidateRequestAsync(httpContext);
            var context = await ResolveAsync(user, workspaces, cancellationToken);
            if (context is null) return Results.Unauthorized();
            await telegram.QueueTestAsync(context.Id, context.UserId, cancellationToken);
            return Results.Accepted();
        });

        group.MapDelete("/connection", async (
            ClaimsPrincipal user,
            HttpContext httpContext,
            IAntiforgery antiforgery,
            IWorkspaceService workspaces,
            ITelegramIntegrationService telegram,
            CancellationToken cancellationToken) =>
        {
            await antiforgery.ValidateRequestAsync(httpContext);
            var context = await ResolveAsync(user, workspaces, cancellationToken);
            if (context is null) return Results.Unauthorized();
            await telegram.DisconnectAsync(context.Id, context.UserId, cancellationToken);
            return Results.NoContent();
        });

        endpoints.MapPost("/api/webhooks/telegram", async (
            HttpRequest request,
            ITelegramWebhookAuthenticator authenticator,
            ITelegramIntegrationService telegram,
            CancellationToken cancellationToken) =>
        {
            var suppliedSecret = request.Headers["X-Telegram-Bot-Api-Secret-Token"].FirstOrDefault();
            if (!authenticator.IsValid(suppliedSecret)) return Results.Unauthorized();
            if (request.ContentLength is > 65_536) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            string payload;
            try { payload = await TelegramWebhookPayloadReader.ReadAsync(request.Body, cancellationToken); }
            catch (InvalidDataException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            var result = await telegram.ProcessWebhookAsync(payload, cancellationToken);
            return Results.Ok(new { result.Accepted, result.Code });
        }).AllowAnonymous().RequireRateLimiting("telegram-webhook");

        return endpoints;
    }

    private static async Task<ResolvedWorkspace?> ResolveAsync(
        ClaimsPrincipal principal,
        IWorkspaceService workspaces,
        CancellationToken cancellationToken)
    {
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return null;
        var workspace = await workspaces.GetPrimaryAsync(userId, cancellationToken);
        return workspace is null ? null : new(workspace.Id, userId);
    }

    public sealed record TelegramLinkRequest(string? ReturnPath);
    private sealed record ResolvedWorkspace(Guid Id, string UserId);
}
