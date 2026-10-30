namespace Alpheon.Domain;

public sealed record PlanCatalogPrice(
    Guid Id,
    BillingInterval Interval,
    decimal Amount,
    string Currency,
    int TrialDays);

public sealed record PlanCatalogEntry(
    Guid Id,
    string Code,
    string Name,
    string Description,
    PlanFeature Features,
    int MaxWorkers,
    int MaxTeamMembers,
    int MaxUniverseSize,
    int ReportRetentionDays,
    int ArtifactRetentionDays,
    int DisplayOrder,
    IReadOnlyList<PlanCatalogPrice> Prices)
{
    public bool Has(PlanFeature feature) => (Features & feature) == feature;
    public PlanCatalogPrice? Price(BillingInterval interval) => Prices.SingleOrDefault(x => x.Interval == interval);
}

public static class PlanCatalog
{
    public static readonly DateTimeOffset SeededAt = new(2026, 8, 30, 0, 0, 0, TimeSpan.Zero);

    public static readonly PlanCatalogEntry Paper = new(
        Guid.Parse("10000000-0000-0000-0000-000000000001"),
        "PAPER",
        "Paper",
        "Risk almadan temel paper-trading deneyimi.",
        PlanFeature.PaperTrading,
        1,
        1,
        5,
        30,
        7,
        1,
        []);

    public static readonly PlanCatalogEntry Analysis = new(
        Guid.Parse("10000000-0000-0000-0000-000000000002"),
        "ANALYSIS",
        "Analiz",
        "Strateji laboratuvarı, Telegram ve küçük ekiplerle genişletilmiş veri görünürlüğü.",
        PlanFeature.PaperTrading | PlanFeature.StrategyLab | PlanFeature.ExtendedHistory | PlanFeature.Telegram | PlanFeature.Team,
        1,
        3,
        20,
        1095,
        90,
        2,
        [
            Price("20000000-0000-0000-0000-000000000001", BillingInterval.Monthly, 690m),
            Price("20000000-0000-0000-0000-000000000002", BillingInterval.Yearly, 6900m)
        ]);

    public static readonly PlanCatalogEntry Professional = new(
        Guid.Parse("10000000-0000-0000-0000-000000000003"),
        "PRO",
        "Profesyonel",
        "Ekipler için testnet, mutabakat ve öncelikli raporlama.",
        PlanFeature.PaperTrading | PlanFeature.StrategyLab | PlanFeature.ExtendedHistory | PlanFeature.Telegram |
        PlanFeature.Team | PlanFeature.PriorityReports | PlanFeature.ExchangeTestnet | PlanFeature.TradingView | PlanFeature.ExternalApi,
        2,
        10,
        50,
        1825,
        365,
        3,
        [
            Price("20000000-0000-0000-0000-000000000003", BillingInterval.Monthly, 1490m),
            Price("20000000-0000-0000-0000-000000000004", BillingInterval.Yearly, 14900m)
        ]);

    public static IReadOnlyList<PlanCatalogEntry> All { get; } = [Paper, Analysis, Professional];

    public static PlanCatalogEntry Get(string code) =>
        All.Single(x => string.Equals(x.Code, code, StringComparison.Ordinal));

    private static PlanCatalogPrice Price(string id, BillingInterval interval, decimal amount) =>
        new(Guid.Parse(id), interval, amount, "TRY", 14);
}
