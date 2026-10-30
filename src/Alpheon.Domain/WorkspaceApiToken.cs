namespace Alpheon.Domain;

[Flags]
public enum ApiAccessScope
{
    None = 0,
    StrategiesRead = 1,
    DeploymentsRead = 2,
    SignalsRead = 4,
    ReportsRead = 8,
    AllRead = StrategiesRead | DeploymentsRead | SignalsRead | ReportsRead
}

public sealed class WorkspaceApiToken : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Name { get; set; }
    public required string TokenHash { get; set; }
    public required string DisplayPrefix { get; set; }
    public ApiAccessScope Scopes { get; set; }
    public required string CreatedByUserId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public long AuthenticatedRequestCount { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
