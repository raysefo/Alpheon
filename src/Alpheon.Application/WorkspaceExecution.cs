using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record WorkspaceExecutionContext(
    Guid WorkspaceId,
    string WorkspaceName,
    string UserId,
    WorkspaceRole Role);

public interface IWorkspaceExecutionContextAccessor
{
    Task<WorkspaceExecutionContext> RequireAsync(CancellationToken cancellationToken = default);
}

public sealed record WorkspaceEngineRoute(
    Guid WorkspaceId,
    Guid EngineInstanceId,
    Uri BaseUri,
    string DatabasePath,
    string? EngineVersion,
    EngineState State);

public interface IEngineRouteResolver
{
    Task<WorkspaceEngineRoute> ResolveAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}

public interface IAuditWriter
{
    Task WriteAsync(
        Guid workspaceId,
        string? userId,
        string action,
        string subject,
        object? detail = null,
        CancellationToken cancellationToken = default);
}

public sealed record AuditEntrySummary(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Action,
    string Subject,
    string ActorLabel,
    string CorrelationId,
    string ResultCode);

public enum AuditResultFilter { Succeeded, Pending, Attention, Blocked, Rejected, Failed }

public sealed record AuditTrailPageRequest(
    int Page = 1,
    int PageSize = 25,
    AuditResultFilter? Result = null);

public sealed record AuditTrailPage(
    IReadOnlyList<AuditEntrySummary> Items,
    int TotalCount,
    int Page,
    int PageSize)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;
}

public interface IAuditTrailService
{
    Task<AuditTrailPage> GetPageAsync(
        Guid workspaceId,
        string userId,
        AuditTrailPageRequest request,
        CancellationToken cancellationToken = default);
}

public static class AuditTrailPaging
{
    public static (int Page, int PageSize) Normalize(int page, int pageSize, int totalCount)
    {
        var normalizedSize = Math.Clamp(pageSize, 10, 100);
        var totalPages = Math.Max(1, (int)Math.Ceiling(Math.Max(0, totalCount) / (double)normalizedSize));
        return (Math.Clamp(page, 1, totalPages), normalizedSize);
    }

    public static string ResultCode(AuditResultFilter filter) => filter switch
    {
        AuditResultFilter.Succeeded => "SUCCEEDED",
        AuditResultFilter.Pending => "PENDING",
        AuditResultFilter.Attention => "ATTENTION",
        AuditResultFilter.Blocked => "BLOCKED",
        AuditResultFilter.Rejected => "REJECTED",
        AuditResultFilter.Failed => "FAILED",
        _ => throw new ArgumentOutOfRangeException(nameof(filter))
    };
}
