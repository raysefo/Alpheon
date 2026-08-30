using System.Security.Claims;
using System.Text;
using Alpheon.Application;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Web.Payments;

public static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapAlpheonPaymentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods("/api/payments/iyzico/callback", ["GET", "POST"], async (HttpRequest request, ISubscriptionService subscriptions) =>
        {
            var token = request.Query["token"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(token) && request.HasFormContentType)
                token = (await request.ReadFormAsync()).TryGetValue("token", out var value) ? value.FirstOrDefault() : null;
            var result = string.IsNullOrWhiteSpace(token) ? new PaymentCompletionResult(false, "iyzico dönüşünde token alınamadı.") : await subscriptions.CompleteCheckoutAsync(token);
            var target = $"/uygulama/abonelik?payment={(result.Succeeded ? "success" : "failed")}";
            var html = $"""<!doctype html><html lang="tr"><head><meta charset="utf-8"><title>Ödeme sonucu</title></head><body><p>Ödeme sonucu işleniyor…</p><a href="{target}" target="_top">Devam et</a><script>window.top.location.href={System.Text.Json.JsonSerializer.Serialize(target)};</script></body></html>""";
            return Results.Content(html, "text/html; charset=utf-8");
        }).AllowAnonymous().RequireRateLimiting("payments");

        endpoints.MapPost("/api/payments/iyzico/webhook", async (HttpRequest request, IPaymentWebhookProcessor processor) =>
        {
            if (request.ContentLength > 1_048_576) return Results.BadRequest();
            using var reader = new StreamReader(request.Body, Encoding.UTF8);
            var payload = await reader.ReadToEndAsync();
            var signature = request.Headers["X-IYZ-SIGNATURE-V3"].FirstOrDefault() ?? string.Empty;
            return await processor.ProcessAsync(payload, signature) ? Results.Ok() : Results.Unauthorized();
        }).AllowAnonymous().RequireRateLimiting("payments");

        endpoints.MapGet("/api/payments/iyzico/form/{token}", async (string token, ClaimsPrincipal user, UserManager<ApplicationUser> users, IDbContextFactory<ApplicationDbContext> dbFactory) =>
        {
            var userId = users.GetUserId(user);
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            await using var db = await dbFactory.CreateDbContextAsync();
            var transaction = await db.PaymentTransactions.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.ProviderToken == token);
            if (transaction is null) return Results.NotFound();
            var allowed = await db.WorkspaceMemberships.IgnoreQueryFilters().AnyAsync(x => x.WorkspaceId == transaction.WorkspaceId && x.UserId == userId && x.IsActive);
            if (!allowed || string.IsNullOrWhiteSpace(transaction.CheckoutFormContent)) return Results.Forbid();
            return Results.Content(DecodeForm(transaction.CheckoutFormContent), "text/html; charset=utf-8");
        }).RequireAuthorization().RequireRateLimiting("payments");

        endpoints.MapGet("/api/billing/checkout-status/{token}", async (string token, ClaimsPrincipal user, UserManager<ApplicationUser> users, IDbContextFactory<ApplicationDbContext> dbFactory, ISubscriptionService subscriptions) =>
        {
            var userId = users.GetUserId(user);
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            await using var db = await dbFactory.CreateDbContextAsync();
            var workspaceId = await (from transaction in db.PaymentTransactions.IgnoreQueryFilters()
                                     join membership in db.WorkspaceMemberships.IgnoreQueryFilters() on transaction.WorkspaceId equals membership.WorkspaceId
                                     where transaction.ProviderToken == token && membership.UserId == userId && membership.IsActive
                                     select (Guid?)transaction.WorkspaceId).SingleOrDefaultAsync();
            return workspaceId is null ? Results.NotFound() : Results.Ok(new { status = await subscriptions.GetCheckoutStatusAsync(workspaceId.Value, token) });
        }).RequireAuthorization().RequireRateLimiting("payments");
        return endpoints;
    }

    private static string DecodeForm(string value)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return value; }
    }
}
