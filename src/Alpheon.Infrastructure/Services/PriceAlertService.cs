using System.Data;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed class PriceAlertService(
    IDbContextFactory<ApplicationDbContext> factory,
    IWorkspaceExecutionContextAccessor contexts,
    PriceAlertMarketClient market,
    PriceAlertMonitor monitor,
    IEntitlementService entitlements,
    IOptions<PythonEngineOptions> options) : IPriceAlertService
{
    public async Task<PriceAlertChart> GetChartAsync(string symbol, CancellationToken cancellationToken = default)
    {
        if (!MarketFlowSymbols.IsSupported(symbol)) throw new PriceAlertValidationException("Desteklenmeyen coin çifti.");
        var context = await contexts.RequireAsync(cancellationToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var role = await RequireMemberAsync(db, context, cancellationToken);
        var levels = await db.PriceAlerts.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId && x.Symbol == symbol && x.State == PriceAlertState.Active)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(20)
            .Select(x => new PriceAlertLevel(x.Id, x.Price, x.Direction, x.TelegramRequested, x.UpdatedAt ?? x.CreatedAt)).ToArrayAsync(cancellationToken);
        var (connection, hint) = await TelegramAsync(db, context.WorkspaceId, role, cancellationToken);
        return new(symbol, levels, WorkspaceRolePermissions.CanWrite(role), connection is not null, hint);
    }

    public async Task<PriceAlertPage> GetAsync(PriceAlertState? state, int page, CancellationToken cancellationToken = default)
    {
        var context = await contexts.RequireAsync(cancellationToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var role = await RequireMemberAsync(db, context, cancellationToken);
        var own = db.PriceAlerts.IgnoreQueryFilters().AsNoTracking().Where(x => x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId);
        var active = await own.CountAsync(x => x.State == PriceAlertState.Active, cancellationToken);
        var activeSymbols = await own.Where(x => x.State == PriceAlertState.Active).Select(x => x.Symbol).Distinct().ToListAsync(cancellationToken);
        var unread = await own.CountAsync(x => x.State == PriceAlertState.Triggered && x.ReadAt == null, cancellationToken);
        var filtered = state is null ? own : own.Where(x => x.State == state);
        var total = await filtered.CountAsync(cancellationToken);
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / 10d)));
        var rows = await filtered.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Skip((page - 1) * 10).Take(10).ToListAsync(cancellationToken);
        var rowIds = rows.Select(x => x.Id).ToArray();
        var rearmed = await own.Where(x => x.RearmedFromId != null && rowIds.Contains(x.RearmedFromId.Value))
            .ToDictionaryAsync(x => x.RearmedFromId!.Value, x => x.Id, cancellationToken);
        var deliveryIds = rows.Where(x => x.TelegramDeliveryId != null).Select(x => x.TelegramDeliveryId!.Value).ToArray();
        var deliveries = await db.TelegramDeliveries.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == context.WorkspaceId && deliveryIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var (connection, hint) = await TelegramAsync(db, context.WorkspaceId, role, cancellationToken);
        return new(rows.Select(x =>
        {
            var delivery = x.TelegramDeliveryId is { } id ? deliveries.GetValueOrDefault(id) : null;
            return new PriceAlertItem(x.Id, x.Symbol, x.Price, x.Direction, x.State, x.CreatedAt, x.TriggeredAt, x.ObservedPrice,
                x.SourceTime, x.State == PriceAlertState.Triggered && x.ReadAt == null, x.TelegramRequested,
                delivery?.State, delivery?.DeliveredAt, delivery?.LastErrorCode ?? x.TelegramErrorCode,
                x.UpdatedAt ?? x.CreatedAt, x.RearmedFromId, rearmed.TryGetValue(x.Id, out var child) ? child : null);
        }).ToArray(), total, page, active, unread, WorkspaceRolePermissions.CanWrite(role), connection != null, hint,
            monitor.Sources().Where(x => activeSymbols.Contains(x.Symbol)).ToArray());
    }

    public Task<Guid> CreateAsync(string symbol, decimal price, PriceAlertDirection direction, bool telegram, CancellationToken cancellationToken = default) =>
        CreateNewAsync(symbol, price, direction, telegram, null, cancellationToken);

    public async Task<Guid> RearmAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var context = await contexts.RequireAsync(cancellationToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var role = await RequireMemberAsync(db, context, cancellationToken);
        if (!WorkspaceRolePermissions.CanWrite(role)) throw new UnauthorizedAccessException("Alarm yeniden kurma yetkiniz yok.");
        var source = await db.PriceAlerts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == id && x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId && x.State == PriceAlertState.Triggered, cancellationToken)
            ?? throw new PriceAlertValidationException("Yalnız kendi tetiklenmiş alarmınızı yeniden kurabilirsiniz. Listeyi yenileyin.");
        var existing = await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.RearmedFromId == id &&
            x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
        return existing ?? await CreateNewAsync(source.Symbol, source.Price, source.Direction, source.TelegramRequested, source.Id, cancellationToken);
    }

    private async Task<Guid> CreateNewAsync(string symbol, decimal price, PriceAlertDirection direction, bool telegram, Guid? rearmedFromId, CancellationToken cancellationToken)
    {
        Validate(symbol, price, direction);
        var context = await contexts.RequireAsync(cancellationToken);
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        var role = await RequireMemberAsync(strategyDb, context, cancellationToken);
        if (!WorkspaceRolePermissions.CanWrite(role)) throw new UnauthorizedAccessException("Alarm oluşturma yetkiniz yok.");
        var tick = await market.TickSizeAsync(symbol, cancellationToken);
        if (price % tick != 0) throw new PriceAlertValidationException($"Fiyat, {tick:0.########} USDT fiyat adımına uygun olmalı.");
        var id = Guid.NewGuid();
        var result = id;
        await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var currentRole = await RequireMemberAsync(db, context, cancellationToken);
            if (!WorkspaceRolePermissions.CanWrite(currentRole)) throw new UnauthorizedAccessException("Alarm oluşturma yetkiniz yok.");
            if (await db.PriceAlerts.IgnoreQueryFilters().AnyAsync(x => x.Id == id, cancellationToken)) return;
            if (rearmedFromId is { } sourceId)
            {
                if (!await db.PriceAlerts.IgnoreQueryFilters().AnyAsync(x => x.Id == sourceId && x.WorkspaceId == context.WorkspaceId &&
                    x.UserId == context.UserId && x.State == PriceAlertState.Triggered, cancellationToken))
                    throw new PriceAlertValidationException("Yeniden kurulacak tetiklenmiş alarm bulunamadı. Listeyi yenileyin.");
                var existing = await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.RearmedFromId == sourceId &&
                    x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(cancellationToken);
                if (existing is { } child) { result = child; return; }
            }
            var connection = telegram ? (await TelegramAsync(db, context.WorkspaceId, currentRole, cancellationToken)).Connection : null;
            if (telegram && connection is null) throw new PriceAlertValidationException("Telegram için yönetici yetkisi, uygun plan ve onaylı bağlantı gerekli.");
            var active = db.PriceAlerts.IgnoreQueryFilters().Where(x => x.WorkspaceId == context.WorkspaceId && x.State == PriceAlertState.Active);
            if (await active.CountAsync(x => x.UserId == context.UserId, cancellationToken) >= 20 || await active.CountAsync(cancellationToken) >= 200)
                throw new PriceAlertValidationException("Aktif alarm sınırına ulaşıldı. Kullanıcı başına 20, çalışma alanı başına 200 alarm kullanılabilir.");
            db.PriceAlerts.Add(new PriceAlert { Id = id, WorkspaceId = context.WorkspaceId, UserId = context.UserId,
                Symbol = symbol, Price = price, TickSize = tick, Direction = direction, TelegramRequested = telegram,
                TelegramConnectionId = connection?.Id, TelegramConfirmedAt = connection?.ConfirmedAt, RearmedFromId = rearmedFromId });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
        return result;
    }

    public async Task UpdateAsync(Guid id, DateTimeOffset revision, decimal price, PriceAlertDirection direction, bool telegram, CancellationToken cancellationToken = default)
    {
        var context = await contexts.RequireAsync(cancellationToken);
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        var role = await RequireMemberAsync(strategyDb, context, cancellationToken);
        if (!WorkspaceRolePermissions.CanWrite(role)) throw new UnauthorizedAccessException("Alarm düzenleme yetkiniz yok.");
        var target = await strategyDb.PriceAlerts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id &&
            x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId && x.State == PriceAlertState.Active, cancellationToken)
            ?? throw new PriceAlertValidationException("Alarm artık aktif değil veya bulunamadı. Listeyi yenileyin.");
        Validate(target.Symbol, price, direction);
        var tick = await market.TickSizeAsync(target.Symbol, cancellationToken);
        if (price % tick != 0) throw new PriceAlertValidationException($"Fiyat, {tick:0.########} USDT fiyat adımına uygun olmalı.");
        await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var currentRole = await RequireMemberAsync(db, context, cancellationToken);
            if (!WorkspaceRolePermissions.CanWrite(currentRole)) throw new UnauthorizedAccessException("Alarm düzenleme yetkiniz yok.");
            var connection = telegram ? (await TelegramAsync(db, context.WorkspaceId, currentRole, cancellationToken)).Connection : null;
            if (telegram && connection is null) throw new PriceAlertValidationException("Telegram için yönetici yetkisi, uygun plan ve onaylı bağlantı gerekli.");
            var at = DateTimeOffset.UtcNow;
            if (at <= revision) at = revision.AddTicks(1);
            var changed = await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.Id == id && x.WorkspaceId == context.WorkspaceId &&
                x.UserId == context.UserId && x.State == PriceAlertState.Active && (x.UpdatedAt ?? x.CreatedAt) == revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Price, price).SetProperty(x => x.TickSize, tick)
                    .SetProperty(x => x.Direction, direction).SetProperty(x => x.TelegramRequested, telegram)
                    .SetProperty(x => x.TelegramConnectionId, connection == null ? (Guid?)null : connection.Id)
                    .SetProperty(x => x.TelegramConfirmedAt, connection == null ? null : connection.ConfirmedAt)
                    .SetProperty(x => x.UpdatedAt, at), cancellationToken);
            if (changed != 1) throw new PriceAlertValidationException("Alarm başka bir işlemde değişti, tetiklendi veya iptal edildi. Listeyi yenileyip tekrar düzenleyin.");
            await transaction.CommitAsync(cancellationToken);
        });
    }

    private static void Validate(string symbol, decimal price, PriceAlertDirection direction)
    {
        if (!MarketFlowSymbols.IsSupported(symbol) || !Enum.IsDefined(direction)) throw new PriceAlertValidationException("Coin çifti veya yön geçersiz.");
        if (price is <= 0 or > 1_000_000_000_000m || price != decimal.Round(price, 8)) throw new PriceAlertValidationException("Pozitif, en fazla 8 ondalıklı bir fiyat girin.");
    }

    public async Task CancelAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var context = await contexts.RequireAsync(cancellationToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await RequireMemberAsync(db, context, cancellationToken);
        await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.Id == id && x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId && x.State == PriceAlertState.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, PriceAlertState.Cancelled).SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow), cancellationToken);
    }

    public async Task MarkReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var context = await contexts.RequireAsync(cancellationToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await RequireMemberAsync(db, context, cancellationToken);
        await db.PriceAlerts.IgnoreQueryFilters().Where(x => x.Id == id && x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId && x.State == PriceAlertState.Triggered && x.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAt, DateTimeOffset.UtcNow), cancellationToken);
    }

    private async Task<(TelegramConnection? Connection, string Hint)> TelegramAsync(ApplicationDbContext db, Guid workspaceId, WorkspaceRole role, CancellationToken token)
    {
        if (!WorkspaceRolePermissions.CanManage(role)) return (null, "Telegram gönderimini çalışma alanı sahibi veya yöneticisi açabilir.");
        if (!await entitlements.HasFeatureAsync(workspaceId, PlanFeature.Telegram, token)) return (null, "Telegram, Analiz ve üzeri planlarda kullanılabilir.");
        if (string.IsNullOrWhiteSpace(options.Value.Telegram.BotToken)) return (null, "Telegram botu sunucuda henüz yapılandırılmamış.");
        var connection = await db.TelegramConnections.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.WorkspaceId == workspaceId && x.State == TelegramConnectionState.Active && x.ConfirmedAt != null, token);
        return connection is null ? (null, "Ayarlar'dan Telegram bağlantısını kurup onaylayın.") :
            (connection, $"Çalışma alanının onaylı Telegram bağlantısı: {connection.DisplayName ?? connection.Username ?? "Bağlı hesap"}.");
    }

    private static async Task<WorkspaceRole> RequireMemberAsync(ApplicationDbContext db, WorkspaceExecutionContext context, CancellationToken token) =>
        await db.WorkspaceMemberships.IgnoreQueryFilters().Where(x => x.WorkspaceId == context.WorkspaceId && x.UserId == context.UserId && x.IsActive &&
            db.Workspaces.Any(w => w.Id == x.WorkspaceId && w.IsActive))
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(token) ?? throw new UnauthorizedAccessException("Çalışma alanı üyeliğiniz etkin değil.");
}
