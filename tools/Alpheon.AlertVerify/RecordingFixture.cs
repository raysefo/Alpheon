using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

// Only the temporary SQL acceptance host maps this route. Files are fixture-owned.
internal static class RecordingFixture
{
    internal sealed record Input(string Action, string Tag = "A", string Workspace = "primary", string Id = "", string? Revision = null, string Name = "", string Note = "", Guid? BookmarkId = null, long Time = 0);
    internal static async Task<IResult> HandleAsync(IServiceProvider services, Input input)
    {
        if (input.Tag is not ("A" or "B") || input.Workspace is not ("primary" or "second" or "shared")) return Results.BadRequest();
        await using var scope = services.CreateAsyncScope(); var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var user = await db.Users.SingleAsync(x => x.Email == "alarm-" + input.Tag.ToLowerInvariant() + "@example.invalid");
        var slug = input.Workspace == "second" ? "alarm-a-ikinci" : input.Workspace == "shared" ? "alarm-a" : "alarm-" + input.Tag.ToLowerInvariant();
        var workspace = await db.Workspaces.SingleAsync(x => x.Slug == slug);
        var context = new Context(new(workspace.Id, "Fixture", user.Id, WorkspaceRole.Owner));
        await using var service = new MarketFlowService(new HttpClient(new ChartHttpHandler()), context, AlertRunner.FlowStarts.RecordingRoot, workspaces: sp.GetRequiredService<IWorkspaceService>());
        var directory = Path.Combine(AlertRunner.FlowStarts.RecordingRoot, workspace.Id.ToString("N"), Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(user.Id))));
        try
        {
            if (input.Action is "revoke" or "restore") { var membership = await db.WorkspaceMemberships.IgnoreQueryFilters().SingleAsync(x => x.UserId == user.Id && x.WorkspaceId == workspace.Id); membership.IsActive = input.Action == "restore"; await db.SaveChangesAsync(); return Results.Ok(); }
            if (input.Action == "list") return Results.Json(await service.ListAsync());
            if (input.Action == "bookmarks") return Results.Json(await service.GetBookmarksAsync(input.Id));
            if (input.Action == "bookmark-save") return Results.Json(await service.SaveBookmarkAsync(input.Id, input.BookmarkId, input.Time, input.Name, input.Note, input.Revision));
            if (input.Action == "bookmark-delete") return Results.Json(await service.DeleteBookmarkAsync(input.Id, input.BookmarkId ?? Guid.Empty, input.Revision));
            if (input.Action == "update") { await service.UpdateRecordingAsync(input.Id, input.Name, input.Note, input.Revision); return Results.Ok(); }
            if (input.Action == "delete") { await service.DeleteRecordingAsync(input.Id, input.Revision); return Results.Ok(); }
            if (input.Action == "export") { var export = await service.ExportRecordingAsync(input.Id); await export.Content.DisposeAsync(); return Results.Ok(); }
            if (input.Action == "load") { await service.LoadAsync(input.Id); return Results.Json(service.Snapshot); }
            if (input.Action == "select") { await sp.GetRequiredService<IWorkspaceService>().SelectAsync(user.Id, workspace.Id); return Results.Ok(); }
            if (input.Action == "files") return Results.Json(Directory.Exists(directory) ? Directory.GetFiles(directory).Select(path => new { file = Path.GetFileName(path), bytes = new FileInfo(path).Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) }).ToArray() : []);
            if (!Guid.TryParseExact(input.Id, "N", out var id)) return Results.BadRequest();
            var source = Path.Combine(directory, id.ToString("N") + ".jsonl");
            if (!File.Exists(source)) return Results.NotFound();
            if (input.Action is "readonly" or "writable") { File.SetAttributes(source, input.Action == "readonly" ? FileAttributes.ReadOnly : FileAttributes.Normal); return Results.Ok(); }
            if (input.Action is "metadata-readonly" or "metadata-writable") { File.SetAttributes(Path.ChangeExtension(source, ".meta.json"), input.Action == "metadata-readonly" ? FileAttributes.ReadOnly : FileAttributes.Normal); return Results.Ok(); }
            var lines = await File.ReadAllLinesAsync(source);
            var newId = Guid.NewGuid().ToString("N");
            switch (input.Action)
            {
                case "copy-corrupt":
                    var tradeIndex = Array.FindIndex(lines, x => x.Contains("\"kind\":\"trade\""));
                    var trade = JsonNode.Parse(lines[tradeIndex])!; trade["data"]!["q"] = "invalid-private-fixture-value"; lines[tradeIndex] = trade.ToJsonString(); break;
                case "copy-partial": lines = lines[..^1]; break;
                case "copy-legacy": var header = JsonNode.Parse(lines[0])!; header["version"] = 1; lines[0] = header.ToJsonString(); break;
                case "copy-yesterday":
                    foreach (var index in new[] { 0, lines.Length - 1 }) { var row = JsonNode.Parse(lines[index])!; row["at"] = row["at"]!.GetValue<DateTimeOffset>().AddDays(-1); lines[index] = row.ToJsonString(); } break;
                case "copy-gap":
                    var end = JsonNode.Parse(lines[^1])!; end["gaps"] = end["gaps"]!.GetValue<int>() + 1; lines[^1] = end.ToJsonString();
                    lines = lines.Take(1).Concat(new[] { "{\"kind\":\"interruption\"}" }).Concat(lines.Skip(1)).ToArray(); break;
                default: return Results.BadRequest();
            }
            await File.WriteAllLinesAsync(Path.Combine(directory, newId + ".jsonl"), lines, new UTF8Encoding(false));
            return Results.Json(new { id = newId });
        }
        catch (MarketFlowRecordingException error) { return Results.Json(new { code = error.Code, message = error.Message }, statusCode: 400); }
        catch (UnauthorizedAccessException) { return Results.Json(new { code = "forbidden" }, statusCode: 403); }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        { return Results.Json(new { code = "fixture_failure", type = error.GetType().Name }, statusCode: 400); }
    }
    private sealed class Context(WorkspaceExecutionContext context) : IWorkspaceExecutionContextAccessor { public Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default) => Task.FromResult(context); }
}
