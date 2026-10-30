using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Web.Integrations;

public static class ExternalApiEndpoints
{
    public static IEndpointRouteBuilder MapAlpheonExternalApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1").AllowAnonymous().RequireRateLimiting("external-api");

        group.MapGet("/strategies", async (HttpContext http, IWorkspaceApiTokenService tokens,
            IStrategyCatalogService strategies, CancellationToken ct) =>
        {
            var identity = await AuthenticateAsync(http, tokens, ApiAccessScope.StrategiesRead, ct);
            if (identity is null) return Unauthorized(http);
            Secure(http);
            var result = await strategies.ListAsync(identity.WorkspaceId, identity.UserId, ct);
            return Results.Ok(new { items = result.Take(100), count = Math.Min(result.Count, 100), truncated = result.Count > 100 });
        });

        group.MapGet("/deployments", async (HttpContext http, IWorkspaceApiTokenService tokens,
            IStrategyOperationsService operations, CancellationToken ct) =>
        {
            var identity = await AuthenticateAsync(http, tokens, ApiAccessScope.DeploymentsRead, ct);
            if (identity is null) return Unauthorized(http);
            Secure(http);
            var result = await operations.ListDeploymentsAsync(identity.WorkspaceId, identity.UserId, ct);
            return Results.Ok(new { items = result, count = result.Count });
        });

        group.MapGet("/backtests", async (HttpContext http, IWorkspaceApiTokenService tokens,
            IStrategyOperationsService operations, CancellationToken ct) =>
        {
            var identity = await AuthenticateAsync(http, tokens, ApiAccessScope.ReportsRead, ct);
            if (identity is null) return Unauthorized(http);
            Secure(http);
            var result = await operations.ListBacktestsAsync(identity.WorkspaceId, identity.UserId, ct);
            return Results.Ok(new { items = result, count = result.Count });
        });

        group.MapGet("/external-signals", async (int? limit, HttpContext http, IWorkspaceApiTokenService tokens,
            ITradingViewIntegrationService tradingView, CancellationToken ct) =>
        {
            var identity = await AuthenticateAsync(http, tokens, ApiAccessScope.SignalsRead, ct);
            if (identity is null) return Unauthorized(http);
            Secure(http);
            var result = await tradingView.ListSignalsAsync(identity.WorkspaceId, identity.UserId, limit ?? 50, ct);
            return Results.Ok(new { items = result, count = result.Count });
        });

        endpoints.MapGet("/api/v1/backtests/{runId:guid}/report.pdf", async (Guid runId, HttpContext http,
            IWorkspaceApiTokenService tokens, IBacktestPdfReportService reports, CancellationToken ct) =>
        {
            var identity = await AuthenticateAsync(http, tokens, ApiAccessScope.ReportsRead, ct);
            if (identity is null) return Unauthorized(http);
            Secure(http);
            var file = await reports.GenerateAsync(identity.WorkspaceId, identity.UserId, runId, ct);
            return Results.File(file.Content, file.ContentType, file.DownloadName, enableRangeProcessing: false);
        }).AllowAnonymous().RequireRateLimiting("external-api-report");

        return endpoints;
    }

    private static Task<WorkspaceApiIdentity?> AuthenticateAsync(HttpContext http, IWorkspaceApiTokenService tokens,
        ApiAccessScope scope, CancellationToken ct) => tokens.AuthenticateAsync(http.Request.Headers.Authorization.ToString(), scope, ct);

    private static IResult Unauthorized(HttpContext http)
    {
        http.Response.Headers.WWWAuthenticate = "Bearer realm=\"Alpheon API\"";
        Secure(http);
        return Results.Json(new { code = "invalid_or_insufficient_token" }, statusCode: StatusCodes.Status401Unauthorized);
    }

    private static void Secure(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
        http.Response.Headers.XContentTypeOptions = "nosniff";
    }
}
