namespace Alpheon.Application;

public sealed record DriftTrade(string PositionId, string Symbol, DateTimeOffset EntryAt,
    DateTimeOffset ExitAt, decimal NetPnl, decimal Fees, decimal Funding);
public sealed record DriftTotals(int ClosedPositions, decimal NetPnl, decimal Fees, decimal Funding, decimal? WinRate);
public sealed record DriftSymbol(string Symbol, DriftTotals Backtest, DriftTotals Paper);
public sealed record DriftAnalysisReport(DateTimeOffset StartAt, DateTimeOffset EndAt, string SettlementAsset,
    decimal InitialCapital, DriftTotals Backtest, DriftTotals Paper, IReadOnlyList<DriftSymbol> Symbols,
    IReadOnlyList<string> Notes, string ConfigHash, string DataHash, string TradeLedgerHash)
{
    public decimal NetDifference => Paper.NetPnl - Backtest.NetPnl;
    public decimal? NetDifferencePercent => Backtest.NetPnl == 0 ? null : NetDifference / Math.Abs(Backtest.NetPnl) * 100;
    public decimal ReturnDifferencePoints => InitialCapital > 0 ? NetDifference / InitialCapital * 100 : 0;
}

public interface IDriftAnalysisService
{
    Task<DriftAnalysisReport> AnalyzeAsync(Guid workspaceId, string userId, Guid backtestId, Guid deploymentId,
        CancellationToken cancellationToken = default);
}

// Both inputs are complete closed-position lifecycles, never portfolio MTM or event tails.
public static class DriftAnalysisCalculator
{
    public static DriftAnalysisReport Compare(IReadOnlyList<DriftTrade> backtest, IReadOnlyList<DriftTrade> paper,
        DateTimeOffset start, DateTimeOffset end, string asset, decimal capital, string configHash,
        string dataHash, string tradeHash, IReadOnlyList<string>? notes = null)
    {
        if (start >= end || capital <= 0 || string.IsNullOrWhiteSpace(asset))
            throw new InvalidOperationException("Ortak tarih aralığı ve pozitif başlangıç sermayesi gerekir.");
        var b = Cut(backtest, start, end);
        var p = Cut(paper, start, end);
        return new(start, end, asset, capital, Sum(b), Sum(p),
            b.Concat(p).Select(x => x.Symbol).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(symbol => new DriftSymbol(symbol, Sum(b.Where(x => x.Symbol == symbol)), Sum(p.Where(x => x.Symbol == symbol)))).ToArray(),
            notes ?? [], configHash, dataHash, tradeHash);
    }

    private static DriftTrade[] Cut(IReadOnlyList<DriftTrade> trades, DateTimeOffset start, DateTimeOffset end)
    {
        if (trades.Any(x => x.EntryAt > x.ExitAt || x.Fees < 0 || string.IsNullOrWhiteSpace(x.PositionId) || string.IsNullOrWhiteSpace(x.Symbol)) ||
            trades.Select(x => x.PositionId).Distinct(StringComparer.Ordinal).Count() != trades.Count)
            throw new InvalidDataException("Pozisyon kanıtı eksik, yinelenmiş veya geçersiz.");
        return trades.Where(x => x.EntryAt >= start && x.ExitAt < end).ToArray();
    }

    private static DriftTotals Sum(IEnumerable<DriftTrade> source)
    {
        var rows = source.ToArray();
        return new(rows.Length, rows.Sum(x => x.NetPnl), rows.Sum(x => x.Fees), rows.Sum(x => x.Funding),
            rows.Length == 0 ? null : rows.Count(x => x.NetPnl > 0) * 100m / rows.Length);
    }
}
