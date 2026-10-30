namespace Alpheon.Application;

public sealed record RiskPrice(DateTimeOffset At, decimal Close);
public sealed record RiskMarket(string Symbol, IReadOnlyList<RiskPrice> Prices);
public sealed record RiskPosition(string PositionId, string Symbol, string Direction, decimal RemainingQty,
    decimal EntryPrice, decimal CurrentStop, decimal? MarkPrice, DateTimeOffset? PriceAt);
public sealed record RiskEngine(Guid EngineId, string Name, string SettlementAsset, string Status, string? Message,
    string? LedgerId, DateTimeOffset? ObservedAt, decimal? Equity, int TimeframeSeconds,
    IReadOnlyList<RiskPosition> Positions, IReadOnlyList<RiskMarket> Markets);
public sealed record WorkspaceRiskSnapshot(DateTimeOffset CollectedAt, int LookbackDays,
    IReadOnlyList<RiskEngine> Engines, int ExcludedTestnetDeployments);
public sealed record RiskCoin(string Symbol, int Engines, decimal GrossNotional, decimal NetNotional,
    decimal EntryStopRisk, decimal MarkStopRisk, bool SameDirectionOverlap);
public sealed record RiskAsset(string Asset, decimal Equity, decimal GrossNotional, decimal NetNotional,
    decimal EntryStopRisk, decimal MarkStopRisk, int KnownEngines, int UnknownEngines, IReadOnlyList<RiskCoin> Coins);
public sealed record RiskCorrelation(string Left, string Right, int Samples, double? Coefficient, string? Message);
public interface IWorkspaceRiskService
{
    Task<WorkspaceRiskSnapshot> ReadAsync(Guid workspaceId, string userId, int lookbackDays = 30,
        CancellationToken cancellationToken = default);
}

public static class WorkspaceRiskCalculator
{
    public static IReadOnlyList<RiskAsset> Aggregate(IEnumerable<RiskEngine> engines)
    {
        // A ledger owns its wallet and positions. Never sum a wallet once per deployment.
        return engines.GroupBy(x => x.SettlementAsset).Select(group =>
        {
            var known = group.Where(x => x.Status is "fresh" or "duplicate" && x.Equity is > 0 && x.LedgerId is not null)
                .DistinctBy(x => x.LedgerId).ToArray();
            var rows = known.SelectMany(e => e.Positions.Select(p => (Engine: e.EngineId, Position: p))).ToArray();
            var coins = rows.GroupBy(x => x.Position.Symbol).Select(g =>
            {
                var p = g.Select(x => x.Position).ToArray();
                decimal Gross(RiskPosition x) => x.RemainingQty * x.MarkPrice!.Value;
                decimal Signed(RiskPosition x) => x.Direction == "LONG" ? Gross(x) : -Gross(x);
                decimal Stop(RiskPosition x, decimal price) => x.RemainingQty * Math.Max(0,
                    x.Direction == "LONG" ? price - x.CurrentStop : x.CurrentStop - price);
                return new RiskCoin(g.Key, g.Select(x => x.Engine).Distinct().Count(), p.Sum(Gross), p.Sum(Signed),
                    p.Sum(x => Stop(x, x.EntryPrice)), p.Sum(x => Stop(x, x.MarkPrice!.Value)),
                    g.GroupBy(x => x.Position.Direction).Any(x => x.Select(y => y.Engine).Distinct().Count() > 1));
            }).OrderByDescending(x => x.GrossNotional).ToArray();
            return new RiskAsset(group.Key, known.Sum(x => x.Equity!.Value), coins.Sum(x => x.GrossNotional),
                coins.Sum(x => x.NetNotional), coins.Sum(x => x.EntryStopRisk), coins.Sum(x => x.MarkStopRisk),
                known.Length, group.Count(x => x.Status is not ("fresh" or "duplicate")), coins);
        }).OrderBy(x => x.Asset).ToArray();
    }

    public static IReadOnlyList<RiskCorrelation> Correlations(IEnumerable<RiskEngine> engines)
    {
        var sources = engines.Where(x => x.Status is "fresh" or "duplicate").SelectMany(e => e.Markets
            .Where(m => e.Positions.Any(p => p.Symbol == m.Symbol)).Select(m => (Engine: e, Market: m)))
            .DistinctBy(x => (x.Engine.SettlementAsset, x.Market.Symbol, x.Engine.TimeframeSeconds)).ToArray();
        var result = new List<RiskCorrelation>();
        for (var i = 0; i < sources.Length; i++) for (var j = i + 1; j < sources.Length; j++)
        {
            var a = sources[i]; var b = sources[j];
            if (a.Engine.SettlementAsset != b.Engine.SettlementAsset || a.Market.Symbol == b.Market.Symbol) continue;
            if (a.Engine.TimeframeSeconds != b.Engine.TimeframeSeconds)
            { result.Add(new(a.Market.Symbol, b.Market.Symbol, 0, null, "Mum aralıkları farklı.")); continue; }
            Dictionary<DateTimeOffset, double> Returns(RiskMarket market)
            {
                var prices = market.Prices;
                var returns = new Dictionary<DateTimeOffset, double>();
                for (var n = 1; n < prices.Count; n++)
                {
                    if (prices[n].Close <= 0 || prices[n - 1].Close <= 0 || prices[n].At <= prices[n - 1].At)
                        throw new InvalidDataException("Korelasyon fiyat sırası geçersiz.");
                    if (prices[n].At - prices[n - 1].At == TimeSpan.FromSeconds(a.Engine.TimeframeSeconds))
                        returns.Add(prices[n].At, (double)(prices[n].Close / prices[n - 1].Close - 1));
                }
                return returns;
            }
            var left = Returns(a.Market); var right = Returns(b.Market);
            var common = left.Keys.Intersect(right.Keys).ToArray();
            double? coefficient = null;
            var message = "En az 30 ortak kapanmış mum getirisi gerekir.";
            if (common.Length >= 30)
            {
                var mx = common.Average(t => left[t]); var my = common.Average(t => right[t]);
                var xx = common.Sum(t => Math.Pow(left[t] - mx, 2));
                var yy = common.Sum(t => Math.Pow(right[t] - my, 2));
                if (xx > 1e-20 && yy > 1e-20)
                { coefficient = Math.Clamp(common.Sum(t => (left[t] - mx) * (right[t] - my)) / Math.Sqrt(xx * yy), -1, 1); message = ""; }
                else message = "Sabit fiyat serisinden korelasyon hesaplanamaz.";
            }
            result.Add(new(a.Market.Symbol, b.Market.Symbol, common.Length, coefficient, coefficient is null ? message : null));
        }
        return result;
    }
}
