namespace Alpheon.Application;

public sealed record TrainingMarketRequest(string Symbol, DateOnly StartDate, int Days, decimal RiskPercent);
public sealed record TrainingMarketCandle(DateTimeOffset Timestamp, decimal Close);
public sealed record TrainingMarketDecision(DateTimeOffset Timestamp, string Symbol, bool Passed, string Reason);
public sealed record TrainingMarketPosition(string Symbol, string Direction, decimal EntryPrice, decimal Stop, decimal Quantity);
public sealed record TrainingMarketScenario(IReadOnlyList<DriftTrade> Trades,
    IReadOnlyList<TrainingMarketDecision> Decisions, IReadOnlyList<TrainingMarketPosition> Positions);
public sealed record TrainingMarketResult(TrainingMarketRequest Request, DateTimeOffset FetchedAt,
    string Source, string DataHash, int CandleCount, IReadOnlyList<TrainingMarketCandle> Candles,
    TrainingMarketScenario Backtest, TrainingMarketScenario Normal, TrainingMarketScenario Costs,
    string ConfigHash, string SnapshotJson);
public interface ITrainingMarketDemoService
{
    Task<TrainingMarketResult> RunAsync(TrainingMarketRequest request, CancellationToken cancellationToken = default);
}
