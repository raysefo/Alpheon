namespace Alpheon.Domain;

public enum StrategyGoal
{
    ProtectCapital = 1,
    FollowTrend = 2,
    SeekOpportunity = 3
}

public sealed record StrategyTemplate(
    string Code,
    StrategyGoal Goal,
    string Name,
    string Description,
    string SuitableFor,
    MarketType MarketType,
    string SignalTimeframe,
    string RegimeTimeframe,
    decimal RiskPercent,
    int MaxPositions,
    decimal TargetAllocationPercent,
    decimal MaxDrawdownPercent,
    decimal DailyLossPercent,
    int MaxConsecutiveLosses,
    int MaxHoldHours,
    decimal StopAtr,
    decimal TakeProfitR,
    decimal TakeProfitFractionPercent,
    decimal TrailingAtr,
    bool AllowShort,
    bool DynamicUniverse);

public static class StrategyTemplateCatalog
{
    public static IReadOnlyList<StrategyTemplate> All { get; } =
    [
        new(
            "capital-shield",
            StrategyGoal.ProtectCapital,
            "Sermaye koruma",
            "Düşük işlem riski, sıkı günlük durdurma ve sınırlı eşzamanlı pozisyonla sakin bir paper başlangıcı.",
            "İlk stratejisini kontrollü biçimde sınamak isteyen kullanıcı",
            MarketType.Spot,
            "4h",
            "1d",
            0.50m,
            2,
            15m,
            5m,
            1m,
            3,
            120,
            2m,
            2m,
            40m,
            2.4m,
            false,
            false),
        new(
            "balanced-trend",
            StrategyGoal.FollowTrend,
            "Dengeli trend",
            "Orta vadeli trendleri izler; risk, hedef ve trailing mesafelerini dengeli varsayılanlarla kurar.",
            "Gün içinde ekran takip etmeden trend yaklaşımı denemek isteyen kullanıcı",
            MarketType.Spot,
            "1h",
            "4h",
            1m,
            2,
            30m,
            7.5m,
            1.5m,
            4,
            72,
            1.5m,
            1.5m,
            40m,
            2.4m,
            false,
            true),
        new(
            "active-opportunity",
            StrategyGoal.SeekOpportunity,
            "Aktif fırsat",
            "Daha kısa sinyal aralığı ve daha geniş coin dağılımıyla daha fazla paper fırsatı arar.",
            "Daha sık sinyal görmek isteyen, dalgalanmayı izleyebilen deneyimli kullanıcı",
            MarketType.Perpetual,
            "15m",
            "4h",
            1.50m,
            3,
            30m,
            10m,
            2.5m,
            5,
            48,
            1.5m,
            2m,
            40m,
            2m,
            true,
            true)
    ];

    public static StrategyTemplate GetRequired(string code) =>
        All.SingleOrDefault(item => string.Equals(item.Code, code, StringComparison.Ordinal))
        ?? throw new ArgumentOutOfRangeException(nameof(code), "Bilinmeyen strateji şablonu.");
}
