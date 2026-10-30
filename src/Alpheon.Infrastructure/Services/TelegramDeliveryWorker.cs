using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Alpheon.Infrastructure.Services;

public sealed class TelegramDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<TelegramDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = new WorkerFailureBackoff(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        var nextApiTokenExpiryScanAt = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(5);
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var telegram = scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>();
                var now = DateTimeOffset.UtcNow;
                if (now >= nextApiTokenExpiryScanAt)
                {
                    var queued = await QueueApiTokenExpiryWarningsAsync(scope.ServiceProvider, telegram, now, stoppingToken);
                    if (queued > 0)
                        logger.LogInformation("Süresi yaklaşan {QueuedCount} API anahtarı için Telegram bildirimi kuyruğa alındı.", queued);
                    nextApiTokenExpiryScanAt = now.AddHours(1);
                }
                var processed = await telegram.ProcessPendingDeliveriesAsync(stoppingToken);
                if (processed > 0)
                    logger.LogInformation("Telegram teslimat kuyruğunda {ProcessedCount} kayıt işlendi.", processed);
                backoff.Success();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                var retry = backoff.Failure();
                delay = retry.Delay;
                if (retry.IncludeException)
                    logger.LogError(exception, "Telegram teslimat worker döngüsü başarısız oldu; {RetryDelaySeconds} saniye sonra yeniden denenecek.", retry.Delay.TotalSeconds);
                else
                    logger.LogWarning("Telegram teslimat worker hatası sürüyor. Hata={ErrorType}, Ardışık={FailureCount}, Bekleme={RetryDelaySeconds}s",
                        exception.GetType().Name, retry.ConsecutiveFailures, retry.Delay.TotalSeconds);
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    private static async Task<int> QueueApiTokenExpiryWarningsAsync(
        IServiceProvider services,
        ITelegramIntegrationService telegram,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var dbFactory = services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        var entitlements = services.GetRequiredService<IEntitlementService>();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var warningLimit = now.AddDays(14);
        var tokens = await db.WorkspaceApiTokens.IgnoreQueryFilters().AsNoTracking()
            .Where(token => token.RevokedAt == null && token.ExpiresAt > now && token.ExpiresAt <= warningLimit)
            .Where(token => db.Workspaces.IgnoreQueryFilters().Any(workspace => workspace.Id == token.WorkspaceId && workspace.IsActive))
            .Where(token => db.WorkspaceMemberships.IgnoreQueryFilters().Any(membership =>
                membership.WorkspaceId == token.WorkspaceId && membership.UserId == token.CreatedByUserId && membership.IsActive))
            .Select(token => new { token.Id, token.WorkspaceId, token.Name, token.ExpiresAt })
            .ToListAsync(cancellationToken);

        var queued = 0;
        foreach (var token in tokens)
        {
            if (!await entitlements.HasFeatureAsync(token.WorkspaceId, PlanFeature.ExternalApi, cancellationToken))
                continue;
            if (await telegram.QueueEventAsync(token.WorkspaceId, ExpiryEventKey(token.Id),
                    NotificationPreferenceKeys.ApiTokenExpiry, ExpiryMessage(token.Name, token.ExpiresAt), cancellationToken))
                queued++;
        }
        return queued;
    }

    internal static bool IsExpiryWarningDue(DateTimeOffset expiresAt, DateTimeOffset now) =>
        expiresAt > now && expiresAt <= now.AddDays(14);

    internal static string ExpiryEventKey(Guid tokenId) => $"api-token-expiry:{tokenId:N}";

    internal static string ExpiryMessage(string tokenName, DateTimeOffset expiresAt) =>
        $"{tokenName} adlı salt okunur API anahtarının süresi {expiresAt.UtcDateTime:dd.MM.yyyy HH:mm} UTC tarihinde dolacak. Ayarlar'dan yeni anahtarı oluşturup istemciyi geçirdikten sonra eski anahtarı kaldırın.";
}
