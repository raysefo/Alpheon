using System.Security.Claims;
using System.Text;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Web.Payments;

public static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapAlpheonPaymentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/api/payments/iyzico/callback", ["GET", "POST"], async (HttpRequest request, HttpResponse response, ISubscriptionService subscriptions) =>
        {
            ApplyPrivateHtmlHeaders(response, "default-src 'none'; script-src 'unsafe-inline'; base-uri 'none'; frame-ancestors *");
            var token = request.Query["token"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(token) && request.HasFormContentType)
                token = (await request.ReadFormAsync()).TryGetValue("token", out var value) ? value.FirstOrDefault() : null;
            var result = string.IsNullOrWhiteSpace(token) ? new PaymentCompletionResult(false, "iyzico dönüşünde token alınamadı.") : await subscriptions.CompleteCheckoutAsync(token);
            var target = $"/uygulama/abonelik?payment={(result.Succeeded ? "success" : "failed")}";
            var html = $"""<!doctype html><html lang="tr"><head><meta charset="utf-8"><title>Ödeme sonucu</title></head><body><p>Ödeme sonucu işleniyor…</p><a href="{target}" target="_top">Devam et</a><script>window.top.location.href={System.Text.Json.JsonSerializer.Serialize(target)};</script></body></html>""";
            return Results.Content(html, "text/html; charset=utf-8");
        }).AllowAnonymous().RequireRateLimiting("payments");

        endpoints.MapPost("/api/payments/iyzico/webhook", async (HttpRequest request, IPaymentWebhookProcessor processor, IPaymentGateway gateway) =>
        {
            const int maximumPayloadBytes = 1_048_576;
            if (request.ContentLength > maximumPayloadBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var payload = await ReadUtf8BodyAsync(request.Body, maximumPayloadBytes, request.HttpContext.RequestAborted);
            if (payload is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var signature = request.Headers["X-IYZ-SIGNATURE-V3"].FirstOrDefault() ?? string.Empty;
            if (!gateway.VerifyWebhookSignature(payload, signature)) return Results.Unauthorized();
            return await processor.ProcessAsync(payload, signature, request.HttpContext.RequestAborted)
                ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous().RequireRateLimiting("payments");

        endpoints.MapGet("/api/payments/iyzico/form/{token}", async (string token, ClaimsPrincipal user, HttpResponse response, IDbContextFactory<ApplicationDbContext> dbFactory) =>
        {
            ApplyPrivateHtmlHeaders(response, "sandbox allow-forms allow-scripts allow-popups allow-top-navigation-by-user-activation; frame-ancestors 'self'");
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            await using var db = await dbFactory.CreateDbContextAsync();
            var form = await (from transaction in db.PaymentTransactions.IgnoreQueryFilters()
                              join membership in db.WorkspaceMemberships.IgnoreQueryFilters() on transaction.WorkspaceId equals membership.WorkspaceId
                              where transaction.ProviderToken == token && membership.UserId == userId && membership.IsActive &&
                                    (membership.Role == WorkspaceRole.Owner || membership.Role == WorkspaceRole.Admin)
                              select transaction.CheckoutFormContent).SingleOrDefaultAsync();
            return string.IsNullOrWhiteSpace(form)
                ? Results.NotFound()
                : Results.Content(DecodeForm(form), "text/html; charset=utf-8");
        }).RequireAuthorization().RequireRateLimiting("payments");

        endpoints.MapGet("/api/billing/checkout-status/{token}", async (string token, ClaimsPrincipal user, IDbContextFactory<ApplicationDbContext> dbFactory, ISubscriptionService subscriptions) =>
        {
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            await using var db = await dbFactory.CreateDbContextAsync();
            var workspaceId = await (from transaction in db.PaymentTransactions.IgnoreQueryFilters()
                                     join membership in db.WorkspaceMemberships.IgnoreQueryFilters() on transaction.WorkspaceId equals membership.WorkspaceId
                                     where transaction.ProviderToken == token && membership.UserId == userId && membership.IsActive &&
                                           (membership.Role == WorkspaceRole.Owner || membership.Role == WorkspaceRole.Admin)
                                     select (Guid?)transaction.WorkspaceId).SingleOrDefaultAsync();
            return workspaceId is null ? Results.NotFound() : Results.Ok(new { status = await subscriptions.GetCheckoutStatusAsync(workspaceId.Value, userId, token) });
        }).RequireAuthorization().RequireRateLimiting("payments");
        return endpoints;
    }

    private static string DecodeForm(string value)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return value; }
    }

    internal static async Task<string?> ReadUtf8BodyAsync(Stream body, int maximumBytes, CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream(Math.Min(maximumBytes, 16 * 1024));
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await body.ReadAsync(chunk, cancellationToken);
            if (read == 0) break;
            if (buffer.Length + read > maximumBytes) return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static void ApplyPrivateHtmlHeaders(HttpResponse response, string contentSecurityPolicy)
    {
        response.Headers.CacheControl = "private, no-store";
        response.Headers.Pragma = "no-cache";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = contentSecurityPolicy;
    }
}
