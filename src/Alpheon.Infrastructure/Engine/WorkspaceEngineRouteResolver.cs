using System.Diagnostics;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Engine;

public sealed class WorkspaceEngineRouteResolver(IDbContextFactory<ApplicationDbContext> dbFactory) : IEngineRouteResolver
{
    public async Task<WorkspaceEngineRoute> ResolveAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty)
            throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var activeEngineId = await db.Workspaces.AsNoTracking()
            .Where(x => x.Id == workspaceId && x.IsActive)
            .Select(x => x.ActiveEngineInstanceId)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Bu çalışma alanında seçili bir paper deployment yok.");
        var engine = await db.EngineInstances.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == activeEngineId, cancellationToken)
            ?? throw new InvalidOperationException("Seçili motor bu çalışma alanına ait değil.");
        if (engine.State is EngineState.Stopped or EngineState.Offline or EngineState.Provisioning)
            throw new InvalidOperationException("Seçili paper motoru çalışmıyor.");
        if (!Uri.TryCreate(engine.BaseUrl.TrimEnd('/') + '/', UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") ||
            !baseUri.IsLoopback)
            throw new InvalidOperationException("Çalışma alanı motor adresi güvenli değil.");

        var normalized = baseUri.AbsoluteUri.TrimEnd('/');
        var otherRoutes = await db.EngineInstances.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId != workspaceId).Select(x => x.BaseUrl).ToListAsync(cancellationToken);
        var sharedRoute = otherRoutes.Any(x =>
            string.Equals(x.TrimEnd('/'), normalized, StringComparison.OrdinalIgnoreCase));
        if (sharedRoute)
            throw new InvalidOperationException("Motor adresi birden fazla çalışma alanına atanmış. İzolasyon sağlanana kadar erişim durduruldu.");

        return new(workspaceId, engine.Id, baseUri, engine.DatabasePath, engine.Version, engine.State);
    }
}

public sealed class AuditWriter(IDbContextFactory<ApplicationDbContext> dbFactory) : IAuditWriter
{
    public async Task WriteAsync(
        Guid workspaceId,
        string? userId,
        string action,
        string subject,
        object? detail = null,
        CancellationToken cancellationToken = default)
    {
        var entry = CreateEntry(workspaceId, userId, action, subject, detail);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.AuditLogs.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static AuditLog CreateEntry(Guid workspaceId, string? userId, string action, string subject, object? detail = null)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));
        if (string.IsNullOrWhiteSpace(action)) throw new ArgumentException("Audit aksiyonu zorunludur.", nameof(action));
        if (string.IsNullOrWhiteSpace(subject)) throw new ArgumentException("Audit konusu zorunludur.", nameof(subject));
        return new AuditLog
        {
            WorkspaceId = workspaceId,
            UserId = string.IsNullOrWhiteSpace(userId) ? null : userId,
            Action = action,
            Subject = subject,
            CorrelationId = ResolveCorrelationId(Activity.Current),
            ResultCode = ResultCodeFor(action),
            DetailJson = AuditDetail(detail)
        };
    }

    private static string AuditDetail(object? detail)
    {
        if (detail is null) return JsonSerializer.Serialize(new { result = "success" });
        var json = JsonSerializer.Serialize(detail);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("result", out _)
            ? json
            : JsonSerializer.Serialize(new { result = "success", detail });
    }

    internal static string ResolveCorrelationId(Activity? activity) =>
        activity is { TraceId: var traceId } && traceId != default
            ? traceId.ToString()
            : Guid.NewGuid().ToString("N");

    internal static string ResultCodeFor(string action) => action switch
    {
        var value when value.EndsWith(".blocked", StringComparison.Ordinal) => "BLOCKED",
        var value when value.EndsWith(".rejected", StringComparison.Ordinal) => "REJECTED",
        var value when value.EndsWith(".difference", StringComparison.Ordinal) => "ATTENTION",
        var value when value.EndsWith(".reconciliation_required", StringComparison.Ordinal) => "ATTENTION",
        var value when value.EndsWith(".stale", StringComparison.Ordinal) => "ATTENTION",
        var value when value.EndsWith(".failed", StringComparison.Ordinal) => "FAILED",
        var value when value.EndsWith(".queued", StringComparison.Ordinal) => "PENDING",
        var value when value.EndsWith(".started", StringComparison.Ordinal) => "PENDING",
        var value when value.EndsWith(".requested", StringComparison.Ordinal) => "PENDING",
        var value when value.EndsWith(".awaiting-renewal", StringComparison.Ordinal) => "ATTENTION",
        var value when value.EndsWith(".uncertain", StringComparison.Ordinal) => "ATTENTION",
        _ => "SUCCEEDED"
    };
}
