using System.Text.Json;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Services;

internal static class InstrumentSnapshotReadiness
{
    public static async Task<string?> FailureAsync(ApplicationDbContext db, Guid workspaceId, Guid? snapshotId,
        CancellationToken cancellationToken)
    {
        var json = await db.InstrumentSnapshots.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.Id == snapshotId)
            .Select(x => x.InstrumentIdsJson).SingleOrDefaultAsync(cancellationToken);
        Guid[] ids;
        try { ids = json is null ? [] : JsonSerializer.Deserialize<Guid[]>(json) ?? []; }
        catch (JsonException) { ids = []; }
        if (ids.Length == 0 || ids.Distinct().Count() != ids.Length)
            return "Geçerli bir çalışma alanı enstrüman snapshot'ı bulunamadı.";
        var count = await InstrumentCatalogService.LatestCatalog(db).AsNoTracking()
            .CountAsync(x => ids.Contains(x.Id) && x.Status == InstrumentStatus.Active &&
                x.Provider == "BINANCE" && x.Environment == ExchangeEnvironment.Live, cancellationToken);
        return count == ids.Length ? null :
            "İşlem çifti bilgileri değişmiş veya parite işleme kapatılmış. Kataloğu yenileyin; yeni strateji sürümü ve backtest ile tekrar deneyin.";
    }
}
