using Alpheon.Application;

namespace Alpheon.UiPreview;

// Synthetic interface fixtures; production CSV/SQL/HTTP provenance is exercised separately by E2E.
public sealed class PortfolioFixtures : IWorkspaceRiskService, IUncertaintyService
{
    public Task<WorkspaceRiskSnapshot> ReadAsync(Guid workspaceId, string userId, int lookbackDays = 30,
        CancellationToken cancellationToken = default)
    {
        Check(workspaceId, userId); var now = DateTimeOffset.UtcNow;
        var at = now.AddMinutes(-2);
        RiskMarket Market(string symbol, decimal price, int factor) => new(symbol, Enumerable.Range(0, 100)
            .Select(i => new RiskPrice(at.AddHours((i - 99) * 4), price + i * factor + (decimal)Math.Sin(i * .41) * factor * 5)).ToArray());
        var btc = Market("BTCUSDT", 62000, 25); var eth = Market("ETHUSDT", 2500, 2);
        RiskEngine Engine(int n, string name, string status, string ledger, decimal capital, RiskPosition[] positions, RiskMarket[] markets, string asset = "USDT") =>
            new(Guid.Parse($"00000000-0000-0000-0000-{n:000000000000}"), name, asset, status,
                status == "stale" ? "Motorun fiyat kanıtı eski; toplamın dışında." : status == "duplicate" ? "Aynı kayıt defteri tek sayılır." : null,
                ledger, status == "stale" ? now.AddHours(-6) : now, capital, 14400, positions, markets);
        RiskPosition Position(string id, string symbol, string direction, decimal qty, decimal entry, decimal stop, decimal mark) => new(id, symbol, direction, qty, entry, stop, mark, at);
        RiskEngine[] engines = [
            Engine(1, "Trend A", "fresh", new string('a',64), 10000, [Position("a", "BTCUSDT", "LONG", .10m, 62000, 60000, btc.Prices[^1].Close)], [btc]),
            Engine(2, "Momentum B", "fresh", new string('b',64), 10000, [Position("b", "BTCUSDT", "LONG", .12m, 63000, 61000, btc.Prices[^1].Close), Position("c", "ETHUSDT", "SHORT", 2, 2800, 2950, eth.Prices[^1].Close)], [btc, eth]),
            Engine(3, "Eski motor C", "stale", new string('c',64), 5000, [Position("d", "SOLUSDT", "LONG", 20, 130, 120, 135)], []),
            Engine(4, "Trend A · ortak defter", "duplicate", new string('a',64), 10000, [Position("a", "BTCUSDT", "LONG", .10m, 62000, 60000, btc.Prices[^1].Close)], [btc]),
            Engine(5, "TRY araştırması", "fresh", new string('d',64), 100000, [Position("e", "BTCTRY", "LONG", .001m, 2600000, 2500000, 2700000)], [], "TRY")];
        return Task.FromResult(new WorkspaceRiskSnapshot(now, lookbackDays, engines, 1));
    }
    public Task<UncertaintyReport> AnalyzeAsync(Guid workspaceId, string userId, UncertaintyRequest request,
        CancellationToken cancellationToken = default)
    {
        Check(workspaceId, userId);
        var small = request.RunId == Guid.Parse("44444444-4444-4444-4444-444444444444");
        var count = small ? 18 : 120;
        var observations = Enumerable.Range(0, count * 3).Select(i => new UncertaintyObservation(
            TrainingDemoData.Start.AddMinutes(i * 30), i % 3 == 2 ? (i / 3 % 17 < 10 ? -220m : 390m) : i % 3 == 0 ? 25m : -25m, i % 3 == 2 ? 1 : 0)).ToArray();
        var evidence = new UncertaintyEvidence(request.RunId, "TRY", 10000, "EquityMTM", "SYNTHETIC-config-v1",
            "SYNTHETIC-data", "SYNTHETIC-trades", "SYNTHETIC-equity", count, TrainingDemoData.Start, TrainingDemoData.End, observations);
        return Task.FromResult(UncertaintyCalculator.Calculate(evidence, request, cancellationToken));
    }
    private static void Check(Guid workspaceId, string userId)
    {
        if (workspaceId != Guid.Parse("11111111-1111-1111-1111-111111111111") || userId != "fixture")
            throw new UnauthorizedAccessException("Önizleme çalışma alanı eşleşmiyor.");
    }
}
