using System.Data;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class BacktestEvidenceAttestationService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    IDataProtectionProvider dataProtection) : IBacktestEvidenceAttestationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDataProtector protector = dataProtection.CreateProtector("Alpheon.BacktestEvidenceVerification.v1");

    public async Task<BacktestEvidenceIssued> IssueAsync(
        Guid workspaceId, string userId, Guid runId, CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty || runId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            throw new UnauthorizedAccessException("Kanıt doğrulaması için geçerli kullanıcı ve çalışma alanı gerekir.");
        await using (var authorizationDb = await dbFactory.CreateDbContextAsync(cancellationToken))
            await RequireReaderAsync(authorizationDb, workspaceId, userId, cancellationToken);
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PriorityReports, cancellationToken);
        await using var strategyDb = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(() =>
            IssueSerializableAsync(workspaceId, userId, runId, cancellationToken));
    }

    private async Task<BacktestEvidenceIssued> IssueSerializableAsync(
        Guid workspaceId, string userId, Guid runId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        await RequireReaderAsync(db, workspaceId, userId, cancellationToken);

        var existing = await db.BacktestEvidenceAttestations.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.BacktestRunId == runId, cancellationToken);
        if (existing is not null)
        {
            if (existing.RevokedAt is not null || existing.ValidUntil <= DateTimeOffset.UtcNow)
                throw new InvalidOperationException("Bu raporun doğrulama kaydı artık etkin değil.");
            var existingEvidence = Deserialize(existing.SnapshotJson);
            var existingCode = protector.Unprotect(existing.ProtectedVerificationCode);
            await transaction.CommitAsync(cancellationToken);
            return new(existingCode, existingEvidence);
        }

        var source = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.Id == runId && item.WorkspaceId == workspaceId && item.State == BacktestState.Succeeded)
            .Select(item => new BacktestPdfSource(
                item.Id, item.StrategyVersionId, item.StrategyVersion!.StrategyDefinition!.Name,
                item.StrategyVersion.VersionNumber, item.StrategyVersion.CanonicalConfigJson, item.ConfigHash,
                item.EngineVersion, item.DataSetId, item.DataHash, item.StartAt, item.EndAt, item.CompletedAt,
                item.MetricsJson, item.GateResultsJson, item.TradeLedgerHash, item.SignalLedgerHash,
                item.ArtifactRetainUntil, item.ArtifactsDeletedAt))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new FileNotFoundException("Başarılı backtest kanıtı bulunamadı.");

        var now = DateTimeOffset.UtcNow;
        var model = BacktestPdfReportService.BuildModel(source, now);
        var entity = new BacktestEvidenceAttestation
        {
            WorkspaceId = workspaceId,
            BacktestRunId = runId,
            VerificationHash = string.Empty,
            ProtectedVerificationCode = string.Empty,
            SnapshotJson = string.Empty,
            IssuedAt = now,
            ValidUntil = now.AddYears(5),
            IssuedByUserId = userId
        };
        var code = BacktestEvidenceCode.Issue(entity.Id);
        var evidence = ToEvidence(model, entity.IssuedAt, entity.ValidUntil);
        entity.VerificationHash = BacktestEvidenceCode.Hash(code);
        entity.ProtectedVerificationCode = protector.Protect(code);
        entity.SnapshotJson = JsonSerializer.Serialize(evidence, JsonOptions);
        db.BacktestEvidenceAttestations.Add(entity);
        db.AuditLogs.Add(new AuditLog
        {
            WorkspaceId = workspaceId,
            UserId = userId,
            Action = "backtest.evidence.issued",
            Subject = $"backtest:{runId:N}",
            CorrelationId = AuditWriter.ResolveCorrelationId(System.Diagnostics.Activity.Current),
            ResultCode = "SUCCEEDED",
            DetailJson = JsonSerializer.Serialize(new { attestationId = entity.Id, validUntil = entity.ValidUntil }, JsonOptions)
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(code, evidence);
    }

    public async Task<BacktestEvidenceVerification?> VerifyAsync(
        string? verificationCode, CancellationToken cancellationToken = default)
    {
        var parsed = BacktestEvidenceCode.Parse(verificationCode);
        if (parsed is null) return null;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.BacktestEvidenceAttestations.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == parsed.Value.Id, cancellationToken);
        var expectedHash = entity?.VerificationHash ?? new string('0', 64);
        if (!BacktestEvidenceCode.FixedTimeHashEquals(expectedHash, parsed.Value.Code) || entity is null ||
            entity.RevokedAt is not null || entity.ValidUntil <= DateTimeOffset.UtcNow)
            return null;
        try { return Deserialize(entity.SnapshotJson); }
        catch (JsonException) { return null; }
    }

    private static BacktestEvidenceVerification ToEvidence(BacktestPdfModel model, DateTimeOffset issuedAt, DateTimeOffset validUntil) => new(
        model.RunId, model.StrategyName, model.VersionNumber, model.StartAt, model.EndAt, model.CompletedAt,
        issuedAt, validUntil, model.EngineVersion, model.DataSetId, model.SettlementAsset, model.MarketType,
        model.Instruments, model.AllGatesPassed, model.Hashes.ToDictionary(x => x.Label, x => x.Value, StringComparer.Ordinal));

    private static BacktestEvidenceVerification Deserialize(string json) =>
        JsonSerializer.Deserialize<BacktestEvidenceVerification>(json, JsonOptions)
        ?? throw new JsonException("Kanıt snapshotı okunamadı.");

    private static async Task RequireReaderAsync(ApplicationDbContext db, Guid workspaceId, string userId, CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role))
            throw new UnauthorizedAccessException("Bu backtest kanıtını yayımlama yetkiniz yok.");
    }
}
