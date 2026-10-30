using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.VisualBasic.FileIO;

namespace Alpheon.Infrastructure.Services;

public sealed class DriftAnalysisService(IDbContextFactory<ApplicationDbContext> dbFactory,
    IBacktestArtifactService artifacts, IEntitlementService entitlements, IOptions<PythonEngineOptions> options,
    HttpClient client) : IDriftAnalysisService
{
    public async Task<DriftAnalysisReport> AnalyzeAsync(Guid workspaceId, string userId, Guid backtestId,
        Guid deploymentId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role)) throw new UnauthorizedAccessException("Çalışma alanını okuma yetkiniz yok.");
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PriorityReports, cancellationToken);
        var run = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == backtestId, cancellationToken)
            ?? throw new InvalidOperationException("Backtest bu çalışma alanında bulunamadı.");
        var deployment = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deploymentId, cancellationToken)
            ?? throw new InvalidOperationException("Paper deployment bu çalışma alanında bulunamadı.");
        if (run.State != BacktestState.Succeeded || deployment.Mode != DeploymentMode.Paper)
            throw new InvalidOperationException("Başarılı backtest ve paper deployment seçin. Testnet emirleri ayrı mutabakat raporundan incelenir.");
        if (run.StrategyVersionId != deployment.StrategyVersionId)
            throw new InvalidOperationException("Strateji sürümleri farklı. Paper sürümünü aynı dönemde yeniden backtest edin.");
        var version = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(x => x.WorkspaceId == workspaceId && x.Id == run.StrategyVersionId, cancellationToken);
        if (version.ConfigHash != run.ConfigHash || version.EngineVersion != run.EngineVersion ||
            version.InstrumentSnapshotId != run.InstrumentSnapshotId || deployment.InstrumentSnapshotId != run.InstrumentSnapshotId)
            throw new InvalidOperationException("Sürüm, motor veya enstrüman snapshot kanıtı eşleşmiyor.");
        using var config = JsonDocument.Parse(version.CanonicalConfigJson);
        var asset = config.RootElement.GetProperty("settlement_asset").GetString()!;
        var capital = config.RootElement.GetProperty("initial_capital").GetDecimal();
        if (capital <= 0 || !string.Equals(asset, deployment.SettlementAsset, StringComparison.Ordinal))
            throw new InvalidOperationException("Başlangıç sermayesi veya settlement varlığı eşleşmiyor.");
        if (deployment.StartedAt is null || deployment.EngineInstanceId is null)
            throw new InvalidOperationException("Paper motoru henüz başlamadı.");
        var engine = await db.EngineInstances.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkspaceId == workspaceId && x.Id == deployment.EngineInstanceId, cancellationToken);
        if (engine is null || engine.State is EngineState.Stopped or EngineState.Offline or EngineState.Provisioning ||
            !Uri.TryCreate(engine.BaseUrl.TrimEnd('/') + '/', UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") || !baseUri.IsLoopback)
            throw new InvalidOperationException("Paper motorunun güvenli kanıt uç noktası erişilebilir değil.");
        var otherRoutes = await db.EngineInstances.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id != engine.Id).Select(x => x.BaseUrl).ToListAsync(cancellationToken);
        if (otherRoutes.Any(x => string.Equals(x.TrimEnd('/'), engine.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Motor adresi başka bir motora da atanmış; izolasyon doğrulanamadı.");

        async Task<T> Read<T>(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "internal/v1/" + path));
            request.Headers.Add("X-Alpheon-Internal-Key", WorkspaceEngineApiKey.Derive(options.Value.ApiKey, workspaceId, engine.Id));
            request.Headers.Add("X-Alpheon-Workspace-Id", workspaceId.ToString("D"));
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Paper kanıtı eksik veya kesit sınırını aşıyor. Motor kapsamını ve işlem geçmişini kontrol edin.");
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw new InvalidDataException("Paper kanıtı boş.");
        }
        var status = await Read<BotHealthDto>("status");
        var observed = status.Heartbeat?.UpdatedAt ?? throw new InvalidOperationException("Paper kapsam zamanı bulunamadı.");
        var now = DateTimeOffset.UtcNow;
        var start = run.StartAt > deployment.StartedAt.Value ? run.StartAt : deployment.StartedAt.Value;
        var end = new[] { run.EndAt, observed, now }.Min();
        if (start >= end) throw new InvalidOperationException("Ortak tarih aralığı yok. Paper gözlem dönemini kapsayan aynı sürümle backtest çalıştırın.");
        if (end - start > TimeSpan.FromDays(366)) throw new InvalidOperationException("Ortak kesit 366 günü aşamaz.");
        var evidence = await Read<PaperEvidence>($"drift-evidence?from={Uri.EscapeDataString(start.ToString("O"))}&to={Uri.EscapeDataString(end.ToString("O"))}");
        if (evidence.PeriodStart != start || evidence.PeriodEnd != end || evidence.SettlementAsset != asset || evidence.InitialCapital != capital)
            throw new InvalidDataException("Paper tarih, sermaye veya para birimi kanıtı eşleşmiyor.");
        var file = await artifacts.ResolveAsync(workspaceId, userId, run.Id, "trades.csv", cancellationToken);
        await using var content = file.Content;
        var backtest = ReadTrades(content);
        return DriftAnalysisCalculator.Compare(backtest, evidence.Trades.Select(x => new DriftTrade(x.PositionId, x.Symbol,
                x.EntryAt, x.ExitAt, x.NetPnl, x.Fees, x.Funding)).ToArray(), start, end, asset, capital,
            run.ConfigHash, run.DataHash, run.TradeLedgerHash ?? "",
            ["Kapanmış pozisyon neti karşılaştırılır; açık pozisyon MTM sonucu ve kesit öncesinde açılan pozisyonlar kapsam dışındadır.",
             $"Paper tarafında {evidence.ExcludedPositions} açık veya kesit dışında başlayan pozisyon dışarıda bırakıldı.",
             "Takvim kesiti ve kayıtlı strateji sürümü eşleşir. Paper piyasa verisinin backtest veri hash’iyle aynı olduğu doğrulanmadı; farklar nedensellik kanıtı değildir.",
             "Spread/kayma işlem fiyatına gömülüdür; ayrı paper maliyet kanıtı bulunmadığı için kırılım hesaplanmaz.",
             observed < now.AddMinutes(-5) ? "Paper kapsam zamanı eski; rapor son kayıtlı gözlem anına kadar hazırlanmıştır." : "Rapor paper motorunun son kayıtlı gözlem anına kadar hazırlanmıştır."]);
    }

    private static List<DriftTrade> ReadTrades(Stream stream)
    {
        using var csv = new TextFieldParser(stream) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
        csv.SetDelimiters(",");
        if (csv.EndOfData) return [];
        var header = csv.ReadFields() ?? [];
        string[] required = ["position_id", "symbol", "entry_time", "exit_time", "net_pnl", "fees", "funding"];
        if (required.Any(x => header.Count(h => h == x) != 1)) throw new InvalidDataException("Backtest pozisyon CSV şeması doğrulanamadı.");
        var columns = required.ToDictionary(x => x, x => Array.IndexOf(header, x));
        var result = new List<DriftTrade>();
        while (!csv.EndOfData)
        {
            if (result.Count >= 50000) throw new InvalidDataException("Backtest 50000 pozisyon sınırını aşıyor.");
            var row = csv.ReadFields() ?? [];
            if (row.Length != header.Length) throw new InvalidDataException("Backtest CSV satırı eksik.");
            string Value(string key) => row[columns[key]];
            DateTimeOffset Time(string key)
            {
                var value = Value(key);
                if (!value.EndsWith('Z') && !(value.Length >= 6 && value[^6] is '+' or '-' && value[^3] == ':'))
                    throw new InvalidDataException("Backtest zamanı timezone içermelidir.");
                return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
            }
            decimal Number(string key) => decimal.Parse(Value(key), NumberStyles.Float, CultureInfo.InvariantCulture);
            result.Add(new(Value("position_id"), Value("symbol"), Time("entry_time"), Time("exit_time"),
                Number("net_pnl"), Number("fees"), Number("funding")));
        }
        return result;
    }

    private sealed record PaperEvidence([property: JsonPropertyName("period_start")] DateTimeOffset PeriodStart,
        [property: JsonPropertyName("period_end")] DateTimeOffset PeriodEnd,
        [property: JsonPropertyName("settlement_asset")] string SettlementAsset,
        [property: JsonPropertyName("initial_capital")] decimal InitialCapital,
        [property: JsonPropertyName("excluded_positions")] int ExcludedPositions,
        [property: JsonPropertyName("trades")] List<PaperTrade> Trades);
    private sealed record PaperTrade([property: JsonPropertyName("position_id")] string PositionId, string Symbol,
        [property: JsonPropertyName("entry_at")] DateTimeOffset EntryAt, [property: JsonPropertyName("exit_at")] DateTimeOffset ExitAt,
        [property: JsonPropertyName("net_pnl")] decimal NetPnl, decimal Fees, decimal Funding);
}
