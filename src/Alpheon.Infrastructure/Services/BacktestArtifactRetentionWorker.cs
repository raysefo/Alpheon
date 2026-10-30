using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed class BacktestArtifactRetentionWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PythonEngineOptions> options,
    IHostEnvironment environment,
    ILogger<BacktestArtifactRetentionWorker> logger) : BackgroundService
{
    private readonly PythonEngineOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CleanupBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Backtest artefakt saklama çevrimi başarısız oldu.");
            }

            try { await Task.Delay(TimeSpan.FromHours(6), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }

    internal async Task CleanupBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var terminalStates = new[] { BacktestState.Succeeded, BacktestState.Failed, BacktestState.Cancelled };
        var expired = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(run => run.ArtifactsDeletedAt == null && run.ArtifactRetainUntil != null && run.ArtifactRetainUntil <= now && terminalStates.Contains(run.State))
            .OrderBy(run => run.ArtifactRetainUntil)
            .Take(25)
            .ToListAsync(cancellationToken);
        if (expired.Count == 0) return;

        var artifactsRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.BacktestArtifactsPath));
        // A missing mount must never turn every expired run into "deleted".
        if (!Directory.Exists(artifactsRoot))
            throw new DirectoryNotFoundException("Artefakt deposuna erişilemiyor; saklama temizliği durduruldu.");
        foreach (var run in expired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var executionStrategy = db.Database.CreateExecutionStrategy();
                await executionStrategy.ExecuteAsync(async () =>
                {
                    await using var cleanupDb = await dbFactory.CreateDbContextAsync(cancellationToken);
                    await using var transaction = await cleanupDb.Database.BeginTransactionAsync(cancellationToken);
                    // Conditional UPDATE takes an exclusive row lock until commit.
                    // Another host must re-evaluate this predicate after that lock;
                    // a committed cleanup therefore cannot produce a second audit.
                    var claimed = await cleanupDb.BacktestRuns.IgnoreQueryFilters()
                        .Where(item => item.Id == run.Id && item.WorkspaceId == run.WorkspaceId &&
                            item.ArtifactsDeletedAt == null && item.ArtifactRetainUntil != null &&
                            item.ArtifactRetainUntil <= now && terminalStates.Contains(item.State))
                        .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ArtifactsDeletedAt, now), cancellationToken);
                    if (claimed == 0) return;

                    DeleteJobDirectory(artifactsRoot, run.WorkspaceId, run.Id);
                    cleanupDb.AuditLogs.Add(new AuditLog
                    {
                        WorkspaceId = run.WorkspaceId,
                        UserId = null,
                        Action = "backtest.artifacts.expired",
                        Subject = $"backtest:{run.Id:N}",
                        CorrelationId = AuditWriter.ResolveCorrelationId(System.Diagnostics.Activity.Current),
                        ResultCode = "SUCCEEDED",
                        DetailJson = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            result = "success",
                            detail = new { run.ArtifactRetainUntil, deletedAt = now, summaryPreserved = true }
                        })
                    });
                    await cleanupDb.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                });
            }
            catch (IOException exception)
            {
                logger.LogWarning(exception, "Backtest artefaktı kullanımda olduğu için sonraki çevrime bırakıldı. RunId={RunId}", run.Id);
            }
            catch (UnauthorizedAccessException exception)
            {
                logger.LogError(exception, "Backtest artefaktı güvenli biçimde silinemedi. RunId={RunId}", run.Id);
            }
        }
    }

    internal static bool DeleteJobDirectory(string artifactsRoot, Guid workspaceId, Guid runId)
    {
        var jobDirectory = BacktestArtifactRetentionPolicy.ResolveJobDirectory(artifactsRoot, workspaceId, runId);
        // Validate ancestors before inspecting children: an intermediate junction
        // must not redirect this workspace-scoped operation to another location.
        for (var ancestor = new DirectoryInfo(jobDirectory); ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Exists || ancestor.LinkTarget is not null)
                RejectReparsePoint(ancestor);
        }
        if (!Directory.Exists(jobDirectory)) return false;
        ValidateTree(new DirectoryInfo(jobDirectory));
        Directory.Delete(jobDirectory, recursive: true);
        return true;
    }

    private static void ValidateTree(DirectoryInfo directory)
    {
        RejectReparsePoint(directory);
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            RejectReparsePoint(entry);
            if (entry is DirectoryInfo child) ValidateTree(child);
        }
    }

    private static void RejectReparsePoint(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null)
            throw new UnauthorizedAccessException("Bağlantılı artefakt dizini veya dosyası otomatik silinemez.");
    }
}
