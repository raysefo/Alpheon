namespace Alpheon.Domain;

public sealed class BacktestEvidenceAttestation : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid BacktestRunId { get; set; }
    public required string VerificationHash { get; set; }
    public required string ProtectedVerificationCode { get; set; }
    public required string SnapshotJson { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ValidUntil { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public required string IssuedByUserId { get; set; }
}
