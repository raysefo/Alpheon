using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

public sealed class NotificationPreferenceService(IDbContextFactory<ApplicationDbContext> dbFactory) : INotificationPreferenceService
{
    public async Task<IReadOnlyList<NotificationPreferenceState>> GetAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, manage: false, cancellationToken);
        return await db.NotificationPreferences.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId)
            .OrderBy(x => x.Key)
            .Select(x => new NotificationPreferenceState(x.Key, x.Enabled, x.DeliveryMode, x.QuietHoursStart, x.QuietHoursEnd, x.TimeZoneId))
            .ToListAsync(cancellationToken);
    }

    public async Task SetAsync(Guid workspaceId, string userId, string key, bool enabled, CancellationToken cancellationToken = default)
    {
        if (!NotificationPreferenceKeys.Defaults.ContainsKey(key))
            throw new ArgumentOutOfRangeException(nameof(key), key, "Geçersiz bildirim tercihi.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, manage: true, cancellationToken);
        var preference = await db.NotificationPreferences.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Key == key, cancellationToken);

        if (preference is null)
        {
            var schedule = await db.NotificationPreferences.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.WorkspaceId == workspaceId)
                .OrderBy(x => x.Key)
                .FirstOrDefaultAsync(cancellationToken);
            preference = new NotificationPreference
            {
                WorkspaceId = workspaceId,
                Key = key,
                Enabled = enabled,
                DeliveryMode = schedule?.DeliveryMode ?? NotificationDeliveryMode.Instant,
                QuietHoursStart = schedule?.QuietHoursStart,
                QuietHoursEnd = schedule?.QuietHoursEnd,
                TimeZoneId = schedule?.TimeZoneId ?? "Europe/Istanbul"
            };
            db.NotificationPreferences.Add(preference);
        }
        else
        {
            preference.Enabled = enabled;
            preference.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetScheduleAsync(
        Guid workspaceId,
        string userId,
        NotificationDeliveryMode deliveryMode,
        TimeOnly? quietHoursStart,
        TimeOnly? quietHoursEnd,
        string timeZoneId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId) || timeZoneId.Length > 80)
            throw new ArgumentException("Geçerli bir saat dilimi seçin.", nameof(timeZoneId));
        _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        if ((quietHoursStart is null) != (quietHoursEnd is null))
            throw new ArgumentException("Sessiz saat başlangıç ve bitişini birlikte seçin.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await RequireMembershipAsync(db, workspaceId, userId, manage: true, cancellationToken);
        var existing = await db.NotificationPreferences.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId).ToDictionaryAsync(x => x.Key, cancellationToken);
        foreach (var item in NotificationPreferenceKeys.Defaults)
        {
            if (!existing.TryGetValue(item.Key, out var preference))
            {
                preference = new NotificationPreference { WorkspaceId = workspaceId, Key = item.Key, Enabled = item.Value };
                db.NotificationPreferences.Add(preference);
            }
            preference.DeliveryMode = deliveryMode;
            preference.QuietHoursStart = quietHoursStart;
            preference.QuietHoursEnd = quietHoursEnd;
            preference.TimeZoneId = timeZoneId;
            preference.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task RequireMembershipAsync(
        ApplicationDbContext db,
        Guid workspaceId,
        string userId,
        bool manage,
        CancellationToken cancellationToken)
    {
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role)
            .SingleOrDefaultAsync(cancellationToken);
        if (manage ? !WorkspaceRolePermissions.CanManage(role) : !WorkspaceRolePermissions.CanRead(role))
            throw new UnauthorizedAccessException(manage
                ? "Bildirim ayarlarını yalnız çalışma alanı sahibi veya yöneticisi değiştirebilir."
                : "Bildirim ayarları için çalışma alanı üyeliği gerekli.");
    }
}
