using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record PlanFeaturePromise(PlanFeature Feature, string Label);

public static class PlanPromisePresentation
{
    public static IReadOnlyList<PlanFeaturePromise> FeaturePromises { get; } =
    [
        new(PlanFeature.StrategyLab, "Basit + Uzman Strateji Stüdyosu"),
        new(PlanFeature.Telegram, "Telegram bildirimleri"),
        new(PlanFeature.PriorityReports, "Doğrulanmış PDF/CSV/JSON kanıt dışa aktarma"),
        new(PlanFeature.ExchangeTestnet, "Binance testnet ve mutabakat"),
        new(PlanFeature.TradingView, "TradingView sinyal bağlantısı"),
        new(PlanFeature.ExternalApi, "Salt okunur dış API")
    ];

    public static IReadOnlyList<string> Highlights(PlanCatalogEntry plan, bool includeTrial = false) =>
        BuildHighlights(plan.Features, plan.MaxWorkers, plan.MaxTeamMembers, plan.MaxUniverseSize,
            plan.ReportRetentionDays, plan.ArtifactRetentionDays,
            includeTrial && plan.Prices.Count > 0 ? plan.Prices[0].TrialDays : null);

    public static IReadOnlyList<string> Highlights(BillingPlanOption plan, bool includeTrial = false) =>
        BuildHighlights(plan.Features, plan.MaxWorkers, plan.MaxTeamMembers, plan.MaxUniverseSize,
            plan.ReportRetentionDays, plan.ArtifactRetentionDays, includeTrial ? plan.TrialDays : null);

    public static string Availability(PlanFeature available, PlanFeature required) =>
        (available & required) == required ? "Dahil" : "—";

    public static string Retention(int days) => days switch
    {
        30 => "30 gün",
        365 => "1 yıl",
        1095 => "3 yıl",
        1825 => "5 yıl",
        _ when days > 0 => $"{days} gün",
        _ => throw new ArgumentOutOfRangeException(nameof(days), "Saklama süresi pozitif olmalıdır.")
    };

    private static IReadOnlyList<string> BuildHighlights(
        PlanFeature features,
        int maxWorkers,
        int maxTeamMembers,
        int maxUniverseSize,
        int reportRetentionDays,
        int artifactRetentionDays,
        int? trialDays)
    {
        if (maxWorkers < 1 || maxTeamMembers < 1 || maxUniverseSize < 1)
            throw new ArgumentOutOfRangeException(nameof(maxWorkers), "Plan limitleri pozitif olmalıdır.");

        var items = new List<string>
        {
            $"{maxWorkers} aktif paper worker",
            $"{maxUniverseSize} coin/parite",
            $"Tek backtestte {Retention(reportRetentionDays)} tarihsel veri",
            $"Kanıt dosyaları {Retention(artifactRetentionDays)} saklanır",
            $"{maxTeamMembers} ekip üyesi"
        };
        items.AddRange(FeaturePromises.Where(item => (features & item.Feature) == item.Feature).Select(item => item.Label));
        if (trialDays is > 0) items.Add($"{trialDays} gün deneme");
        return items;
    }
}
