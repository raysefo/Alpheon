namespace Alpheon.Application;

public sealed record UncertaintyRequest(Guid RunId, int Scenarios = 1000, int BlockLength = 5,
    int Seed = 42, decimal DrawdownLimitPercent = 20, decimal ExtraCostPerPosition = 0);
public sealed record UncertaintyObservation(DateTimeOffset At, decimal NetChange, int ClosedPositions);
public sealed record UncertaintyEvidence(Guid RunId, string Asset, decimal InitialCapital, string Source,
    string ConfigHash, string DataHash, string TradeHash, string? EquityHash, int ClosedPositions,
    DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, IReadOnlyList<UncertaintyObservation> Observations,
    string EngineVersion = "alpheon-core-v1");
public sealed record ScenarioQuantiles(double P5, double P50, double P95);
public sealed record ScenarioOutcome(double ReturnPercent, double MaxDrawdownPercent);
public sealed record ScenarioBand(int Observation, double P5, double P50, double P95);
public sealed record ScenarioDistribution(ScenarioQuantiles Return, ScenarioQuantiles Drawdown,
    double LossSharePercent, double DrawdownLimitSharePercent, IReadOnlyList<ScenarioOutcome> Outcomes,
    IReadOnlyList<ScenarioBand> Band);
public sealed record UncertaintyReport(UncertaintyRequest Request, UncertaintyEvidence Evidence, string Method,
    string? InsufficientReason, ScenarioDistribution? Baseline, ScenarioDistribution? Stressed);
public interface IUncertaintyService
{
    Task<UncertaintyReport> AnalyzeAsync(Guid workspaceId, string userId, UncertaintyRequest request,
        CancellationToken cancellationToken = default);
}

public static class UncertaintyCalculator
{
    public const string Method = "circular-block-fixed-money-v1";
    public static UncertaintyReport Calculate(UncertaintyEvidence evidence, UncertaintyRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.RunId != evidence.RunId || evidence.InitialCapital <= 0 || request.Seed < 0 ||
            request.Scenarios is < 100 or > 5000 || request.BlockLength is < 1 or > 100 ||
            request.DrawdownLimitPercent is <= 0 or > 100 || request.ExtraCostPerPosition < 0 ||
            request.ExtraCostPerPosition > evidence.InitialCapital ||
            (long)evidence.Observations.Count * request.Scenarios > 20_000_000)
            throw new InvalidOperationException("Sermaye, senaryo, blok, seed veya maliyet geçersiz; hesaplama en fazla 20 milyon gözlem adımı olabilir.");
        if (evidence.Observations.Where((x, i) => x.ClosedPositions < 0 || x.At < evidence.PeriodStart || x.At >= evidence.PeriodEnd ||
            (i > 0 && x.At < evidence.Observations[i - 1].At)).Any() ||
            evidence.Observations.Sum(x => x.ClosedPositions) != evidence.ClosedPositions)
            throw new InvalidDataException("Belirsizlik gözlem sırası veya kapanmış pozisyon kapsamı geçersiz.");
        if (evidence.ClosedPositions < 30 || evidence.Observations.Count / request.BlockLength < 10)
            return new(request, evidence, Method, "En az 30 kapanmış pozisyon ve 10 blokluk gözlem gerekir. Bu alt sınır tek başına istatistiksel yeterlilik garantisi değildir.", null, null);
        var count = evidence.Observations.Count;
        var bandSteps = Enumerable.Range(0, Math.Min(count, 60) + 1).Select(i => i * count / Math.Min(count, 60)).Distinct().ToArray();
        var baselineBands = bandSteps.Select(_ => new double[request.Scenarios]).ToArray();
        var stressedBands = bandSteps.Select(_ => new double[request.Scenarios]).ToArray();
        var baseline = new ScenarioOutcome[request.Scenarios]; var stressed = new ScenarioOutcome[request.Scenarios];
        // Explicit PRNG makes the seed reproducible independently of System.Random implementation changes.
        uint state = (uint)request.Seed + 1;
        int Next(int max) { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return (int)(state % (uint)max); }
        for (var scenario = 0; scenario < request.Scenarios; scenario++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cash = (double)evidence.InitialCapital; var stressCash = cash; var peak = cash; var stressPeak = cash;
            double dd = 0, stressDd = 0; var band = 1;
            baselineBands[0][scenario] = cash; stressedBands[0][scenario] = cash;
            for (var step = 0; step < count;)
            {
                var start = Next(count);
                for (var k = 0; k < request.BlockLength && step < count; k++, step++)
                {
                    var observation = evidence.Observations[(start + k) % count];
                    if (cash > 0) cash = Math.Max(0, cash + (double)observation.NetChange);
                    if (stressCash > 0) stressCash = Math.Max(0, stressCash + (double)observation.NetChange -
                        (double)request.ExtraCostPerPosition * observation.ClosedPositions);
                    peak = Math.Max(peak, cash); stressPeak = Math.Max(stressPeak, stressCash);
                    dd = Math.Max(dd, (peak - cash) / peak * 100); stressDd = Math.Max(stressDd, (stressPeak - stressCash) / stressPeak * 100);
                    if (band < bandSteps.Length && step + 1 == bandSteps[band])
                    { baselineBands[band][scenario] = cash; stressedBands[band++][scenario] = stressCash; }
                }
            }
            baseline[scenario] = new((cash / (double)evidence.InitialCapital - 1) * 100, dd);
            stressed[scenario] = new((stressCash / (double)evidence.InitialCapital - 1) * 100, stressDd);
        }
        static ScenarioQuantiles Quantiles(double[] values)
        {
            Array.Sort(values);
            double Q(double p) { var n = (values.Length - 1) * p; var i = (int)n; return values[i] + (values[Math.Min(i + 1, values.Length - 1)] - values[i]) * (n - i); }
            return new(Q(.05), Q(.5), Q(.95));
        }
        ScenarioDistribution Distribution(ScenarioOutcome[] outcomes, double[][] bands) => new(
            Quantiles(outcomes.Select(x => x.ReturnPercent).ToArray()), Quantiles(outcomes.Select(x => x.MaxDrawdownPercent).ToArray()),
            outcomes.Count(x => x.ReturnPercent < 0) * 100d / outcomes.Length,
            outcomes.Count(x => x.MaxDrawdownPercent >= (double)request.DrawdownLimitPercent) * 100d / outcomes.Length,
            outcomes, bands.Select((values, i) => { var q = Quantiles(values); return new ScenarioBand(bandSteps[i], q.P5, q.P50, q.P95); }).ToArray());
        return new(request, evidence, Method, null, Distribution(baseline, baselineBands), Distribution(stressed, stressedBands));
    }
}
