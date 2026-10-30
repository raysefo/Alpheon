using System.Globalization;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace Alpheon.Infrastructure.Services;

public sealed class UncertaintyService(IDbContextFactory<ApplicationDbContext> factory,
    IBacktestArtifactService artifacts, IEntitlementService entitlements) : IUncertaintyService
{
    public async Task<UncertaintyReport> AnalyzeAsync(Guid workspaceId, string userId, UncertaintyRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role)) throw new UnauthorizedAccessException("Çalışma alanını okuma yetkiniz yok.");
        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PriorityReports, cancellationToken);
        var run = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(
            x => x.WorkspaceId == workspaceId && x.Id == request.RunId && x.State == BacktestState.Succeeded, cancellationToken)
            ?? throw new InvalidOperationException("Başarılı backtest bu çalışma alanında bulunamadı.");
        var version = await db.StrategyVersions.IgnoreQueryFilters().AsNoTracking().SingleAsync(
            x => x.WorkspaceId == workspaceId && x.Id == run.StrategyVersionId, cancellationToken);
        if (version.ConfigHash != run.ConfigHash || version.EngineVersion != run.EngineVersion ||
            version.InstrumentSnapshotId != run.InstrumentSnapshotId || run.StartAt >= run.EndAt || string.IsNullOrWhiteSpace(run.TradeLedgerHash))
            throw new InvalidDataException("Backtest sürüm, dönem veya ledger kanıtı eşleşmiyor.");
        using var config = JsonDocument.Parse(version.CanonicalConfigJson);
        var capital = config.RootElement.GetProperty("initial_capital").GetDecimal();
        var asset = config.RootElement.GetProperty("settlement_asset").GetString() ?? throw new InvalidDataException();
        if (capital <= 0) throw new InvalidDataException("Başlangıç sermayesi pozitif olmalıdır.");
        var tradesFile = await artifacts.ResolveAsync(workspaceId, userId, run.Id, "trades.csv", cancellationToken);
        List<Trade> trades;
        await using (var stream = tradesFile.Content) trades = ReadCsv(stream,
            ["position_id", "symbol", "entry_time", "exit_time", "net_pnl", "fees", "funding"], row => new Trade(
                row("position_id"), row("symbol"), Time(row("entry_time")), Time(row("exit_time")),
                Number(row("net_pnl")), Number(row("fees")), Number(row("funding"))));
        if (trades.Select(x => x.Id).Distinct().Count() != trades.Count || trades.Any(x => string.IsNullOrWhiteSpace(x.Id) ||
            !x.Symbol.EndsWith(asset, StringComparison.Ordinal) || x.Entry < run.StartAt || x.Exit >= run.EndAt || x.Entry > x.Exit || x.Fees < 0) ||
            trades.Where((x, i) => i > 0 && x.Exit < trades[i - 1].Exit).Any())
            throw new InvalidDataException("Pozisyon yaşam döngüsü, para birimi veya CSV sırası geçersiz.");
        using var metrics = JsonDocument.Parse(run.MetricsJson ?? "{}");
        var m = metrics.RootElement;
        var tolerance = Math.Max(.01m, capital / 100_000_000);
        if (m.GetProperty("settlement_asset").GetString() != asset || m.GetProperty("trades").GetInt32() != trades.Count ||
            Math.Abs(m.GetProperty("closed_net_pnl").GetDecimal() - trades.Sum(x => x.Net)) > tolerance ||
            Math.Abs(m.GetProperty("final_equity").GetDecimal() - capital - m.GetProperty("portfolio_net_pnl").GetDecimal()) > tolerance ||
            Math.Abs(m.GetProperty("portfolio_net_pnl").GetDecimal() - m.GetProperty("closed_net_pnl").GetDecimal() - m.GetProperty("open_net_pnl").GetDecimal()) > tolerance ||
            Math.Abs(m.GetProperty("accounting_error").GetDecimal()) > tolerance)
            throw new InvalidDataException("Backtest işlem ve muhasebe toplamları eşleşmiyor.");
        var observations = new List<UncertaintyObservation>();
        string source; string? equityHash = null;
        if (BacktestArtifactService.ManifestContains(run.ArtifactManifestJson, "equity.csv"))
        {
            equityHash = BacktestArtifactService.RequiredManifestHash(run.ArtifactManifestJson, "equity.csv")
                ?? throw new InvalidDataException("Equity kanıtı hash içermelidir; kapanmış işlem yoluna sessiz geçiş yapılmaz.");
            var equityFile = await artifacts.ResolveAsync(workspaceId, userId, run.Id, "equity.csv", cancellationToken);
            List<Equity> equity;
            await using (var stream = equityFile.Content) equity = ReadCsv(stream, ["timestamp", "equity"], row => new Equity(Time(row("timestamp")), Number(row("equity"))));
            if (equity.Count == 0 || equity.Any(x => x.At < run.StartAt || x.At >= run.EndAt || x.Value <= 0) ||
                equity.Where((x, i) => i > 0 && x.At <= equity[i - 1].At).Any() ||
                Math.Abs(equity[^1].Value - m.GetProperty("final_equity").GetDecimal()) > tolerance ||
                trades.Any(x => x.Exit > equity[^1].At))
                throw new InvalidDataException("Equity dönemi, sırası veya son muhasebe değeri geçersiz.");
            var previous = capital; var trade = 0;
            foreach (var point in equity)
            {
                var closures = 0;
                while (trade < trades.Count && trades[trade].Exit <= point.At) { closures++; trade++; }
                observations.Add(new(point.At, point.Value - previous, closures)); previous = point.Value;
            }
            source = "EquityMTM";
        }
        else
        {
            observations.AddRange(trades.Select(x => new UncertaintyObservation(x.Exit, x.Net, 1)));
            source = "ClosedPositionNet";
        }
        var evidence = new UncertaintyEvidence(run.Id, asset, capital, source, run.ConfigHash, run.DataHash,
            run.TradeLedgerHash, equityHash, trades.Count, run.StartAt, run.EndAt, observations, run.EngineVersion);
        return await Task.Run(() => UncertaintyCalculator.Calculate(evidence, request, cancellationToken), cancellationToken);
    }

    private static List<T> ReadCsv<T>(Stream stream, string[] required, Func<Func<string, string>, T> read)
    {
        using var csv = new TextFieldParser(stream) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
        csv.SetDelimiters(",");
        if (csv.EndOfData) return [];
        var header = csv.ReadFields() ?? [];
        if (required.Any(x => header.Count(h => h == x) != 1)) throw new InvalidDataException("CSV şeması geçersiz.");
        var indices = required.ToDictionary(x => x, x => Array.IndexOf(header, x));
        var result = new List<T>();
        while (!csv.EndOfData)
        {
            if (result.Count >= 50000) throw new InvalidDataException("CSV 50000 gözlem sınırını aşıyor.");
            var fields = csv.ReadFields() ?? [];
            if (fields.Length != header.Length) throw new InvalidDataException("CSV satırı eksik.");
            result.Add(read(key => fields[indices[key]]));
        }
        return result;
    }
    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    private static DateTimeOffset Time(string text)
    {
        if (!text.EndsWith('Z') && !(text.Length >= 6 && text[^6] is '+' or '-' && text[^3] == ':'))
            throw new InvalidDataException("CSV zamanı timezone içermelidir.");
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
    }
    private sealed record Trade(string Id, string Symbol, DateTimeOffset Entry, DateTimeOffset Exit, decimal Net, decimal Fees, decimal Funding);
    private sealed record Equity(DateTimeOffset At, decimal Value);
}
