using System.Globalization;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Alpheon.Infrastructure.Services;

// One shared public observation per symbol. Baselines deliberately do not survive a process restart.
public sealed class PriceAlertMonitor(IServiceScopeFactory scopes, TimeProvider clock)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<Guid, (DateTimeOffset Revision, PriceObservation Observation)> baselines = [];
    private readonly Dictionary<string, PriceObservation> last = new(StringComparer.Ordinal);
    private Dictionary<string, PriceAlert[]> active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PriceAlertSource> sources = new(StringComparer.Ordinal);
    private readonly object sync = new();

    public IReadOnlyList<string> ActiveSymbols() { lock (sync) return active.Keys.Order(StringComparer.Ordinal).ToArray(); }

    public IReadOnlyList<PriceAlertSource> Sources()
    {
        lock (sync) return sources.Values.OrderBy(x => x.Symbol).Select(x => x.Healthy &&
            x.SourceTime is { } at && clock.GetUtcNow() - at > TimeSpan.FromSeconds(15)
                ? x with { Healthy = false, Message = "Veri gecikti · Taze fiyat bekleniyor" } : x).ToArray();
    }

    public async Task PollAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            await using var db = await factory.CreateDbContextAsync(token);
            var rows = await db.PriceAlerts.IgnoreQueryFilters().AsNoTracking().Where(x => x.State == PriceAlertState.Active &&
                db.Workspaces.Any(w => w.Id == x.WorkspaceId && w.IsActive) &&
                db.WorkspaceMemberships.IgnoreQueryFilters().Any(m => m.WorkspaceId == x.WorkspaceId && m.UserId == x.UserId && m.IsActive))
                .ToListAsync(token);
            var ids = rows.Select(x => x.Id).ToHashSet();
            foreach (var old in baselines.Keys.Where(id => !ids.Contains(id)).ToArray()) baselines.Remove(old);
            var groups = rows.GroupBy(x => x.Symbol).ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);
            foreach (var old in last.Keys.Where(s => !groups.ContainsKey(s)).ToArray()) last.Remove(old);
            lock (sync)
            {
                active = groups;
                foreach (var old in sources.Keys.Where(s => !groups.ContainsKey(s)).ToArray()) sources.Remove(old);
                foreach (var symbol in groups.Keys) sources.TryAdd(symbol, new(symbol, null, null, "Anlık fiyat akışına bağlanıyor", false));
            }
            await QueueTriggeredAsync(db, scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>(), token);
        }
        catch { baselines.Clear(); last.Clear(); lock (sync) active = new(StringComparer.Ordinal); throw; }
        finally { gate.Release(); }
    }

    internal async Task ObserveAsync(string symbol, PriceObservation current, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (!active.TryGetValue(symbol, out var alerts)) return;
            var now = clock.GetUtcNow();
            if (now - current.At > TimeSpan.FromSeconds(15) || current.At - now > TimeSpan.FromSeconds(5) ||
                now - current.ReceivedAt > TimeSpan.FromSeconds(15)) throw new InvalidDataException("Fiyat gözlemi gecikti.");
            last.TryGetValue(symbol, out var before);
            if (before is not null && (current.Id < before.Id || current.At < before.At ||
                current.Id == before.Id && (current.Price != before.Price || current.At != before.At)))
                throw new InvalidDataException("Fiyat akışının sırası bozuldu.");
            if (before?.Id == current.Id) return;
            var gap = before is not null && (current.Id - before.Id != 1 || current.At - before.At > TimeSpan.FromSeconds(15) ||
                current.ReceivedAt - before.ReceivedAt > TimeSpan.FromSeconds(15));
            if (gap) foreach (var alert in alerts) baselines.Remove(alert.Id);
            last[symbol] = current;
            var crossing = new List<PriceAlert>();
            foreach (var alert in alerts)
            {
                // A saved edit starts a new observation window, including in other worker processes.
                var revision = alert.UpdatedAt ?? alert.CreatedAt;
                if (current.At < revision || current.ReceivedAt < revision) continue;
                var previous = baselines.TryGetValue(alert.Id, out var baseline) && baseline.Revision == revision ? baseline.Observation : null;
                baselines[alert.Id] = (revision, current);
                if (previous is null) continue;
                if (alert.Direction == PriceAlertDirection.Above ? previous.Price < alert.Price && current.Price >= alert.Price
                    : previous.Price > alert.Price && current.Price <= alert.Price) crossing.Add(alert);
            }
            lock (sync) sources[symbol] = new(symbol, current.Price, current.At,
                gap ? "Paket boşluğu · Yeni başlangıç alındı" : "İzleniyor · Anlık fiyat akışı", !gap);
            if (crossing.Count == 0) return;
            await using var scope = scopes.CreateAsyncScope();
            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContextAsync(token);
            var changed = false;
            foreach (var alert in crossing)
            {
                // SQL also rejects a crossing calculated with settings superseded by an edit.
                var revision = alert.UpdatedAt ?? alert.CreatedAt;
                changed |= await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.Id == alert.Id && x.State == PriceAlertState.Active &&
                    (x.UpdatedAt ?? x.CreatedAt) == revision &&
                    db.Workspaces.Any(w => w.Id == x.WorkspaceId && w.IsActive) &&
                    db.WorkspaceMemberships.IgnoreQueryFilters().Any(m => m.WorkspaceId == x.WorkspaceId && m.UserId == x.UserId && m.IsActive))
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, PriceAlertState.Triggered)
                        .SetProperty(x => x.TriggeredAt, current.ReceivedAt).SetProperty(x => x.ObservedPrice, current.Price)
                        .SetProperty(x => x.SourceTradeId, current.Id).SetProperty(x => x.SourceTime, current.At)
                        .SetProperty(x => x.UpdatedAt, current.ReceivedAt), token) == 1;
                baselines.Remove(alert.Id);
            }
            var completed = crossing.Select(x => x.Id).ToHashSet();
            lock (sync) active[symbol] = alerts.Where(x => !completed.Contains(x.Id)).ToArray();
            if (changed) await QueueTriggeredAsync(db, scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>(), token);
        }
        catch { Reset(symbol); throw; }
        finally { gate.Release(); }
    }

    internal async Task InterruptAsync(string symbol, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { Reset(symbol); }
        finally { gate.Release(); }
    }

    private void Reset(string symbol)
    {
        last.Remove(symbol);
        if (active.TryGetValue(symbol, out var alerts)) foreach (var alert in alerts) baselines.Remove(alert.Id);
        lock (sync) if (active.ContainsKey(symbol)) sources[symbol] = new(symbol, null, null, "Akış bekleniyor · İlk taze fiyat yeni başlangıç olacak", false);
    }

    private async Task QueueTriggeredAsync(ApplicationDbContext db, ITelegramIntegrationService telegram, CancellationToken token)
    {
        var pending = await db.PriceAlerts.IgnoreQueryFilters().AsNoTracking().Where(x => x.State == PriceAlertState.Triggered &&
            x.TelegramRequested && x.TelegramQueueCompletedAt == null).OrderBy(x => x.TriggeredAt).Take(50).ToListAsync(token);
        foreach (var alert in pending)
        {
            var key = $"price-alert:{alert.Id:N}";
            var existing = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == alert.WorkspaceId && x.EventKey == key).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
            string? error = null;
            if (existing is null)
            {
                var allowed = await db.Workspaces.AnyAsync(w => w.Id == alert.WorkspaceId && w.IsActive, token) &&
                    await db.WorkspaceMemberships.IgnoreQueryFilters().AnyAsync(m => m.WorkspaceId == alert.WorkspaceId &&
                    m.UserId == alert.UserId && m.IsActive && (m.Role == WorkspaceRole.Owner || m.Role == WorkspaceRole.Admin), token);
                var recipient = await db.TelegramConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
                    x.WorkspaceId == alert.WorkspaceId && x.Id == alert.TelegramConnectionId && x.ConfirmedAt == alert.TelegramConfirmedAt &&
                    x.State != TelegramConnectionState.Revoked, token);
                if (!allowed) error = "membership_changed";
                else if (recipient is null || alert.TelegramConfirmedAt is null) error = "connection_changed";
                else
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
                    var at = TimeZoneInfo.ConvertTime(alert.SourceTime!.Value, zone);
                    var direction = alert.Direction == PriceAlertDirection.Above ? "yukarı geçti" : "aşağı geçti";
                    var message = FormattableString.Invariant($"Alpheon · Fiyat alarmı\n{alert.Symbol} · {direction}\nEşik: {alert.Price:0.########} USDT\nGözlenen fiyat: {alert.ObservedPrice:0.########} USDT\n{at:dd/MM/yyyy HH:mm:ss} (İstanbul)\nAlarm: {alert.Id:N}");
                    await telegram.QueueEventAsync(alert.WorkspaceId, key, NotificationPreferenceKeys.PriceAlert, message, token,
                        new TelegramRecipient(recipient.Id, alert.TelegramConfirmedAt.Value, alert.UserId));
                    existing = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
                        .Where(x => x.WorkspaceId == alert.WorkspaceId && x.EventKey == key).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
                    if (existing is null) error = "connection_unavailable";
                }
            }
            await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.Id == alert.Id && x.TelegramQueueCompletedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.TelegramDeliveryId, existing)
                    .SetProperty(x => x.TelegramQueueCompletedAt, clock.GetUtcNow()).SetProperty(x => x.TelegramErrorCode, error), token);
        }
    }
}

public sealed class PriceAlertWorker(PriceAlertMonitor monitor, PriceAlertStream stream, ILogger<PriceAlertWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connections = new Dictionary<string, (CancellationTokenSource Stop, Task Task)>(StringComparer.Ordinal);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await monitor.PollAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) { logger.LogError(error, "Fiyat alarmları kontrol edilemedi."); }
                var symbols = monitor.ActiveSymbols().ToHashSet(StringComparer.Ordinal);
                foreach (var old in connections.Keys.Where(x => !symbols.Contains(x)).ToArray())
                {
                    var item = connections[old]; await item.Stop.CancelAsync(); await item.Task; item.Stop.Dispose(); connections.Remove(old);
                }
                foreach (var symbol in symbols.Where(x => !connections.ContainsKey(x)))
                {
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    connections[symbol] = (stop, stream.RunAsync(symbol, monitor, stop.Token));
                }
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { foreach (var item in connections.Values) await item.Stop.CancelAsync(); await Task.WhenAll(connections.Values.Select(x => x.Task)); foreach (var item in connections.Values) item.Stop.Dispose(); }
    }
}
