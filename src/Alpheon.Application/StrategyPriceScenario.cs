using Alpheon.Contracts;

namespace Alpheon.Application;

public sealed record StrategyPriceScenarioInput(
    decimal ReferencePrice,
    decimal Atr,
    decimal InitialCapital,
    decimal RiskFraction,
    decimal TargetAllocationFraction,
    decimal MaximumSymbolFraction,
    decimal StopAtrMultiplier,
    decimal TakeProfitRMultiple,
    decimal TrailingAtrMultiplier,
    decimal TickSize,
    decimal StepSize,
    decimal MinimumQuantity,
    decimal MinimumNotional,
    bool AllowShort = false);

public sealed record StrategyPriceScenario(
    decimal ReferencePrice,
    decimal Atr,
    decimal StopDistance,
    decimal TrailingDistance,
    decimal LongStop,
    decimal LongTakeProfit,
    decimal ShortStop,
    decimal ShortTakeProfit,
    decimal RiskBudget,
    decimal AllocationBudget,
    decimal Quantity,
    decimal Notional,
    string LimitingFactor,
    bool MeetsMinimumOrder,
    string? MinimumOrderReason);

public static class StrategyPriceScenarioCalculator
{
    public static StrategyPriceScenario Calculate(StrategyPriceScenarioInput input)
    {
        if (input.ReferencePrice <= 0 || input.Atr <= 0 || input.InitialCapital <= 0 ||
            input.RiskFraction <= 0 || input.TargetAllocationFraction <= 0 || input.MaximumSymbolFraction <= 0 ||
            input.StopAtrMultiplier <= 0 || input.TakeProfitRMultiple <= 0 || input.TrailingAtrMultiplier <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "Fiyat senaryosu için tüm fiyat, bakiye ve risk değerleri pozitif olmalıdır.");

        var stopDistance = input.Atr * input.StopAtrMultiplier;
        if (stopDistance >= input.ReferencePrice)
            throw new ArgumentOutOfRangeException(nameof(input), "ATR stop mesafesi referans fiyata eşit veya daha büyük olamaz.");
        if (input.AllowShort && stopDistance * input.TakeProfitRMultiple >= input.ReferencePrice)
            throw new ArgumentOutOfRangeException(nameof(input), "SHORT ilk hedef mesafesi sıfırın altında fiyat üretemez.");

        var riskBudget = input.InitialCapital * input.RiskFraction;
        var allocationBudget = input.InitialCapital * Math.Min(input.TargetAllocationFraction, input.MaximumSymbolFraction);
        var riskQuantity = riskBudget / stopDistance;
        var allocationQuantity = allocationBudget / input.ReferencePrice;
        var limitingFactor = riskQuantity <= allocationQuantity ? "Risk bütçesi" : "Coin tahsis tavanı";
        var quantity = FloorToStep(Math.Min(riskQuantity, allocationQuantity), input.StepSize);
        var notional = quantity * input.ReferencePrice;
        var meetsMinimum = quantity > 0 && quantity >= input.MinimumQuantity && notional >= input.MinimumNotional;
        var minimumReason = meetsMinimum
            ? null
            : quantity <= 0 || quantity < input.MinimumQuantity
                ? "Hesaplanan miktar borsanın minimum adet sınırının altında."
                : "Hesaplanan nominal değer borsanın minimum emir tutarının altında.";

        return new(
            RoundNearest(input.ReferencePrice, input.TickSize),
            input.Atr,
            stopDistance,
            input.Atr * input.TrailingAtrMultiplier,
            FloorToStep(input.ReferencePrice - stopDistance, input.TickSize),
            CeilToStep(input.ReferencePrice + stopDistance * input.TakeProfitRMultiple, input.TickSize),
            CeilToStep(input.ReferencePrice + stopDistance, input.TickSize),
            FloorToStep(Math.Max(0, input.ReferencePrice - stopDistance * input.TakeProfitRMultiple), input.TickSize),
            riskBudget,
            allocationBudget,
            quantity,
            notional,
            limitingFactor,
            meetsMinimum,
            minimumReason);
    }

    public static decimal? TryCalculateAtr(IReadOnlyCollection<CandleDto> candles, int period)
    {
        if (period < 2 || candles.Count < period + 1) return null;
        var ordered = candles.OrderBy(x => x.Timestamp).ToArray();
        if (ordered.Any(x => x.Open <= 0 || x.High <= 0 || x.Low <= 0 || x.Close <= 0 ||
                             x.High < Math.Max(x.Open, x.Close) || x.Low > Math.Min(x.Open, x.Close)))
            return null;

        var ranges = new List<decimal>(ordered.Length - 1);
        for (var index = 1; index < ordered.Length; index++)
        {
            var current = ordered[index];
            var priorClose = ordered[index - 1].Close;
            ranges.Add(Math.Max(current.High - current.Low,
                Math.Max(Math.Abs(current.High - priorClose), Math.Abs(current.Low - priorClose))));
        }
        var window = ranges.TakeLast(period).ToArray();
        return window.Length == period && window.All(x => x > 0) ? window.Average() : null;
    }

    private static decimal FloorToStep(decimal value, decimal step) =>
        step > 0 ? Math.Floor(value / step) * step : value;

    private static decimal CeilToStep(decimal value, decimal step) =>
        step > 0 ? Math.Ceiling(value / step) * step : value;

    private static decimal RoundNearest(decimal value, decimal step) =>
        step > 0 ? Math.Round(value / step, MidpointRounding.AwayFromZero) * step : value;
}

public static class MarketCandleFreshnessPolicy
{
    public static bool IsFresh(DateTimeOffset lastCandleOpen, string timeframe, DateTimeOffset now)
    {
        var interval = timeframe switch
        {
            "15m" => TimeSpan.FromMinutes(15),
            "1h" => TimeSpan.FromHours(1),
            "4h" => TimeSpan.FromHours(4),
            "1d" => TimeSpan.FromDays(1),
            _ => TimeSpan.Zero
        };
        if (interval == TimeSpan.Zero || lastCandleOpen > now.AddMinutes(1)) return false;
        return now - lastCandleOpen <= interval * 3;
    }
}

public static class TimeframeCoverageGuidancePolicy
{
    private static readonly string[] Ordered = ["15m", "1h", "4h", "1d"];

    public static IReadOnlyList<string> FinerCandidates(string currentTimeframe)
    {
        var index = Array.IndexOf(Ordered, currentTimeframe);
        if (index <= 0) return [];
        return Ordered.Take(index).Reverse().ToArray();
    }

    public static string Label(string timeframe) => timeframe switch
    {
        "15m" => "15 dakika",
        "1h" => "1 saat",
        "4h" => "4 saat",
        "1d" => "1 gün",
        _ => throw new ArgumentOutOfRangeException(nameof(timeframe), "Desteklenmeyen zaman dilimi.")
    };
}
