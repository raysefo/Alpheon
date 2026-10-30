using System.Security.Claims;
using Alpheon.Application;

namespace Alpheon.Web.Integrations;

public static class BacktestArtifactEndpoints
{
    public static IEndpointRouteBuilder MapAlpheonBacktestArtifactEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/backtests/{runId:guid}/artifacts/{fileName}", async (
            Guid runId,
            string fileName,
            ClaimsPrincipal user,
            HttpResponse response,
            IWorkspaceService workspaces,
            IBacktestArtifactService artifacts,
            CancellationToken cancellationToken) =>
        {
            response.Headers.CacheControl = "private, no-store";
            response.Headers.Pragma = "no-cache";
            response.Headers.XContentTypeOptions = "nosniff";
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            var workspace = await workspaces.GetPrimaryAsync(userId, cancellationToken);
            if (workspace is null) return Results.NotFound();
            try
            {
                var artifact = await artifacts.ResolveAsync(workspace.Id, userId, runId, fileName, cancellationToken);
                return Results.File(artifact.Content, artifact.ContentType, artifact.DownloadName, enableRangeProcessing: true);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (FileNotFoundException) { return Results.NotFound(); }
            catch (InvalidDataException)
            {
                return Results.Problem("Dosyanın bütünlüğü doğrulanamadı. Raporu yeniden oluşturun; sorun sürerse destek alın.",
                    statusCode: StatusCodes.Status409Conflict, title: "Artefakt doğrulanamadı");
            }
        }).RequireAuthorization().RequireRateLimiting("exports");

        endpoints.MapGet("/api/backtests/{runId:guid}/report.pdf", async (
            Guid runId,
            ClaimsPrincipal user,
            HttpResponse response,
            IWorkspaceService workspaces,
            IBacktestPdfReportService reports,
            CancellationToken cancellationToken) =>
        {
            response.Headers.CacheControl = "private, no-store";
            response.Headers.Pragma = "no-cache";
            response.Headers.XContentTypeOptions = "nosniff";
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(userId)) return Results.Unauthorized();
            var workspace = await workspaces.GetPrimaryAsync(userId, cancellationToken);
            if (workspace is null) return Results.NotFound();
            try
            {
                var report = await reports.GenerateAsync(workspace.Id, userId, runId, cancellationToken);
                return Results.File(report.Content, report.ContentType, report.DownloadName);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (FileNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException)
            {
                return Results.Problem("PDF raporu şu anda üretilemedi. Sunucu PDF font yapılandırmasını kontrol edin.",
                    statusCode: StatusCodes.Status503ServiceUnavailable, title: "PDF raporu kullanılamıyor");
            }
        }).RequireAuthorization().RequireRateLimiting("exports");

        return endpoints;
    }
}
