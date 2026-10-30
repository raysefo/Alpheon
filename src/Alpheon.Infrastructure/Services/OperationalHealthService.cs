using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class OperationalHealthService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    TimeProvider timeProvider) : IOperationalHealthService
{
    private sealed record DeploymentHealthRow(DeploymentState State, DateTimeOffset? LastHeartbeatAt, DateTimeOffset UpdatedAt);
    private sealed record BacktestHealthRow(BacktestState State, DateTimeOffset QueuedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);
    private sealed record ExchangeHealthRow(ExchangeHealthState HealthState, DateTimeOffset? LastValidatedAt, DateTimeOffset? LastSuccessfulCallAt);
    private sealed record TestnetHealthRow(DeploymentState State, DateTimeOffset? StartedAt, DateTimeOffset? LastHeartbeatAt, DateTimeOffset? LastReconciliationAt);

    public async Task<WorkspaceOperationalHealthSummary> GetAsync(
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty) throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));
        if (string.IsNullOrWhiteSpace(userId)) throw new UnauthorizedAccessException("Oturum açmanız gerekir.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var isMember = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive, cancellationToken);
        if (!isMember) throw new UnauthorizedAccessException("Bu çalışma alanının sistem sağlığını görüntüleme yetkiniz yok.");

        var now = timeProvider.GetUtcNow();
        var catalog = await db.InstrumentCatalog.AsNoTracking()
            .Where(x => x.Status == InstrumentStatus.Active)
            .GroupBy(_ => 1)
            .Select(x => new { Count = x.Count(), LastObservedAt = x.Max(item => item.ObservedAt) })
            .SingleOrDefaultAsync(cancellationToken);
        var deployments = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Mode == DeploymentMode.Paper &&
                        (x.State == DeploymentState.Starting || x.State == DeploymentState.Running ||
                         (x.UpdatedAt ?? x.CreatedAt) >= now.AddDays(-1)))
            .Select(x => new DeploymentHealthRow(x.State, x.LastHeartbeatAt, x.UpdatedAt ?? x.CreatedAt))
            .ToListAsync(cancellationToken);
        var backtests = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.CreatedAt >= now.AddDays(-1))
            .Select(x => new BacktestHealthRow(x.State, x.QueuedAt, x.StartedAt, x.CompletedAt))
            .ToListAsync(cancellationToken);
        var telegram = await db.TelegramConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.RevokedAt == null)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.State, x.LastVerifiedAt, x.LastSuccessfulDeliveryAt, x.LastFailureAt })
            .FirstOrDefaultAsync(cancellationToken);
        var telegramFailures = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(x => x.WorkspaceId == workspaceId && x.State == TelegramDeliveryState.Failed && x.CreatedAt >= now.AddDays(-1), cancellationToken);
        var exchanges = await db.ExchangeConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.RevokedAt == null)
            .Select(x => new ExchangeHealthRow(x.HealthState, x.LastValidatedAt, x.LastSuccessfulCallAt))
            .ToListAsync(cancellationToken);
        var testnet = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Mode == DeploymentMode.Testnet && x.State != DeploymentState.Archived)
            .Select(x => new TestnetHealthRow(x.State, x.StartedAt, x.LastHeartbeatAt, x.LastReconciliationAt))
            .ToListAsync(cancellationToken);

        var items = new List<OperationalHealthItem>
        {
            CatalogItem(catalog?.Count ?? 0, catalog?.LastObservedAt, now),
            DeploymentItem(deployments, now),
            BacktestItem(backtests, now),
            TelegramItem(telegram?.State, telegram?.LastVerifiedAt, telegram?.LastSuccessfulDeliveryAt, telegram?.LastFailureAt, telegramFailures),
            ExchangeItem(exchanges),
            TestnetItem(testnet, now),
            new("live-lock", "Canlı emir güvenlik kilidi", OperationalHealthLevel.Healthy,
                "Canlı emirler bütün hukuk, paper, testnet ve operasyon kapıları tamamlanana kadar servis katmanında kapalı.", now,
                "/uygulama/borsa-baglantilari", "Bağlantıları görüntüle")
        };
        return new WorkspaceOperationalHealthSummary(OperationalHealthPolicy.Overall(items.Select(x => x.Level)), now, items);
    }

    private static OperationalHealthItem CatalogItem(int count, DateTimeOffset? observedAt, DateTimeOffset now)
    {
        var level = OperationalHealthPolicy.Freshness(observedAt, now, TimeSpan.FromHours(8), TimeSpan.FromHours(24));
        var summary = count == 0
            ? "Aktif enstrüman kataloğu bulunamadı; yeni strateji seçimi güvenli biçimde engellenmelidir."
            : level switch
            {
                OperationalHealthLevel.Healthy => $"{count:N0} aktif parite doğrulandı; katalog güncel.",
                OperationalHealthLevel.Attention => $"{count:N0} aktif parite var ancak katalog yenileme zamanı yaklaşıyor.",
                _ => $"{count:N0} aktif parite var fakat katalog 24 saatten eski."
            };
        return new("catalog", "Enstrüman kataloğu", level, summary, observedAt, "/uygulama/coin-evreni", "Coin evrenini aç");
    }

    private static OperationalHealthItem DeploymentItem(
        IReadOnlyList<DeploymentHealthRow> deployments,
        DateTimeOffset now)
    {
        var active = deployments.Where(x => x.State is DeploymentState.Starting or DeploymentState.Running).ToArray();
        var failed = deployments.Count(x => x.State == DeploymentState.Failed && now - x.UpdatedAt < TimeSpan.FromDays(1));
        var stale = active.Count(x =>
            x.LastHeartbeatAt is not null
                ? now - x.LastHeartbeatAt >= TimeSpan.FromMinutes(3)
                : now - x.UpdatedAt >= TimeSpan.FromMinutes(3));
        var level = stale > 0 ? OperationalHealthLevel.Critical : failed > 0 ? OperationalHealthLevel.Attention : OperationalHealthLevel.Healthy;
        var summary = stale > 0
            ? $"{stale} aktif paper deployment heartbeat vermiyor; gerçek emirler etkilenmez."
            : failed > 0
                ? $"{active.Length} aktif, {failed} başarısız paper deployment var."
                : active.Length > 0 ? $"{active.Length} paper deployment çalışıyor." : "Çalışan paper deployment yok; sistem güvenli biçimde bekliyor.";
        var observed = active.Select(x => (DateTimeOffset?)x.LastHeartbeatAt).Where(x => x.HasValue).DefaultIfEmpty().Max();
        return new("paper", "Paper motorları", level, summary, observed, "/uygulama/baslangic", "Paper motorunu aç");
    }

    private static OperationalHealthItem BacktestItem(IReadOnlyList<BacktestHealthRow> backtests, DateTimeOffset now)
    {
        var stuck = backtests.Count(x =>
            (x.State == BacktestState.Queued && now - x.QueuedAt >= TimeSpan.FromMinutes(15)) ||
            (x.State == BacktestState.Running && x.StartedAt is not null && now - x.StartedAt >= TimeSpan.FromHours(4)));
        var failed = backtests.Count(x => x.State == BacktestState.Failed);
        var running = backtests.Count(x => x.State is BacktestState.Queued or BacktestState.Running);
        var level = stuck > 0 ? OperationalHealthLevel.Critical : failed > 0 ? OperationalHealthLevel.Attention : OperationalHealthLevel.Healthy;
        var summary = stuck > 0 ? $"{stuck} backtest beklenen sürenin üzerinde bekliyor."
            : failed > 0 ? $"Son 24 saatte {failed} backtest başarısız; {running} çalışma sırada veya çalışıyor."
            : running > 0 ? $"{running} backtest sırada veya çalışıyor." : "Backtest kuyruğu boş.";
        var observed = backtests.Select(x => (DateTimeOffset?)(x.CompletedAt ?? x.StartedAt ?? x.QueuedAt)).DefaultIfEmpty().Max();
        return new("backtest", "Backtest kuyruğu", level, summary, observed, "/uygulama/raporlar", "Raporları aç");
    }

    private static OperationalHealthItem TelegramItem(
        TelegramConnectionState? state,
        DateTimeOffset? verifiedAt,
        DateTimeOffset? successfulAt,
        DateTimeOffset? failureAt,
        int recentFailures)
    {
        if (state is null)
            return new("telegram", "Telegram", OperationalHealthLevel.NotConfigured, "Telegram hesabı henüz bağlanmadı.", null, "/uygulama/ayarlar", "Telegram'ı bağla");
        var level = state switch
        {
            TelegramConnectionState.Active when recentFailures == 0 => OperationalHealthLevel.Healthy,
            TelegramConnectionState.Error => OperationalHealthLevel.Critical,
            _ => OperationalHealthLevel.Attention
        };
        var summary = state == TelegramConnectionState.Active && recentFailures == 0
            ? "Telegram bağlantısı etkin ve son 24 saatte kalıcı teslimat hatası yok."
            : state == TelegramConnectionState.MutedByPlan
                ? "Bağlantı korunuyor fakat mevcut plan Telegram gönderimini durduruyor."
                : $"Telegram bağlantısı dikkat gerektiriyor; son 24 saatte {recentFailures} kalıcı hata var.";
        return new("telegram", "Telegram", level, summary, failureAt ?? successfulAt ?? verifiedAt, "/uygulama/ayarlar", "Telegram ayarlarını aç");
    }

    private static OperationalHealthItem ExchangeItem(IReadOnlyList<ExchangeHealthRow> exchanges)
    {
        if (exchanges.Count == 0)
            return new("exchange", "Borsa testnet bağlantısı", OperationalHealthLevel.NotConfigured, "Borsa testnet bağlantısı kurulmadı; paper akışı kullanılabilir.", null,
                "/uygulama/borsa-baglantilari", "Testnet bağlantısı ekle");
        var critical = exchanges.Count(x => x.HealthState is ExchangeHealthState.InvalidPermissions or ExchangeHealthState.Error);
        var attention = exchanges.Count(x => x.HealthState is ExchangeHealthState.Degraded or ExchangeHealthState.Pending);
        var level = critical > 0 ? OperationalHealthLevel.Critical : attention > 0 ? OperationalHealthLevel.Attention : OperationalHealthLevel.Healthy;
        var summary = critical > 0 ? $"{critical} bağlantının yetkisi veya doğrulaması hatalı."
            : attention > 0 ? $"{attention} bağlantı doğrulama bekliyor veya kısıtlı çalışıyor."
            : $"{exchanges.Count} testnet bağlantısı sağlıklı.";
        var observed = exchanges.Select(x => (DateTimeOffset?)(x.LastSuccessfulCallAt ?? x.LastValidatedAt)).DefaultIfEmpty().Max();
        return new("exchange", "Borsa testnet bağlantısı", level, summary, observed, "/uygulama/borsa-baglantilari", "Bağlantıları aç");
    }

    private static OperationalHealthItem TestnetItem(IReadOnlyList<TestnetHealthRow> deployments, DateTimeOffset now)
    {
        if (deployments.Count == 0)
            return new("testnet", "Testnet yürütme ve mutabakat", OperationalHealthLevel.NotConfigured,
                "Testnet deployment henüz oluşturulmadı; 90 günlük paper kanıtı tamamlanana kadar bu beklenen durumdur.", null,
                "/uygulama/borsa-baglantilari", "Testnet kapısını aç");
        var critical = deployments.Count(x => x.State is DeploymentState.Blocked or DeploymentState.Failed or DeploymentState.Paused);
        var running = deployments.Where(x => x.State == DeploymentState.Running).ToArray();
        var stale = running.Count(x => x.LastHeartbeatAt is null || now - x.LastHeartbeatAt >= TimeSpan.FromMinutes(3) ||
                                       x.LastReconciliationAt is null || now - x.LastReconciliationAt >= TimeSpan.FromMinutes(10));
        var level = critical > 0 || stale > 0 ? OperationalHealthLevel.Critical
            : running.Length == 0 ? OperationalHealthLevel.Attention : OperationalHealthLevel.Healthy;
        var longestDays = running.Where(x => x.StartedAt is not null).Select(x => (now - x.StartedAt!.Value).TotalDays).DefaultIfEmpty(0).Max();
        var summary = critical > 0 ? $"{critical} testnet deployment mutabakat veya bağlantı nedeniyle durduruldu."
            : stale > 0 ? $"{stale} testnet deployment heartbeat veya mutabakat zamanını aştı."
            : running.Length > 0 ? $"{running.Length} testnet deployment çalışıyor; en uzun doğrulanmış çalışma {longestDays:0.0} gün. 14 gün dolmadan canlı kapı açılmaz."
            : "Testnet deployment var ancak çalışan yürütme yok.";
        var observed = deployments.Select(x => x.LastReconciliationAt ?? x.LastHeartbeatAt ?? x.StartedAt).Where(x => x is not null).DefaultIfEmpty().Max();
        return new("testnet", "Testnet yürütme ve mutabakat", level, summary, observed,
            "/uygulama/borsa-baglantilari", "Testnet durumunu aç");
    }
}
