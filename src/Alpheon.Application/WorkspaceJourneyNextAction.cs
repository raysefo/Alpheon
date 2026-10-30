using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record WorkspaceJourneyContext(
    bool TelegramEntitled,
    bool TestnetEntitled,
    DateTimeOffset Now);

/// <summary>
/// Extends the strategy-local next action with workspace integrations and promotion gates.
/// Missing health evidence never produces a new side effect.
/// </summary>
public static class WorkspaceJourneyNextActionPolicy
{
    public const int RequiredPaperDays = TestnetPromotionPolicy.MinimumPaperEvidenceDays;
    public const int RequiredClosedTrades = TestnetPromotionPolicy.MinimumClosedPaperTrades;

    public static StrategyNextAction Decide(
        StrategyNextAction strategyAction,
        WorkspaceOperationalHealthSummary? health,
        IReadOnlyCollection<DeploymentSummary> deployments,
        WorkspaceJourneyContext context)
    {
        if (strategyAction.Kind != StrategyNextActionKind.MonitorPaper || health is null || strategyAction.DeploymentId is not { } deploymentId)
            return strategyAction;

        var paper = deployments.FirstOrDefault(item => item.Id == deploymentId && item.Mode == DeploymentMode.Paper);
        if (paper is null) return strategyAction;

        if (context.TelegramEntitled)
        {
            var telegram = Find(health, "telegram");
            if (telegram?.Level == OperationalHealthLevel.NotConfigured)
                return FromHealth(StrategyNextActionKind.ConnectTelegram, "Paper bildirimlerini bağlayın",
                    "Sinyal, pozisyon ve risk olaylarını teknik token veya chat ID girmeden Telegram'dan takip edin.", telegram);
            if (telegram?.Level is OperationalHealthLevel.Attention or OperationalHealthLevel.Critical)
                return FromHealth(StrategyNextActionKind.ResolveTelegram, "Telegram bağlantısı ilgi bekliyor",
                    telegram.Summary, telegram);
        }

        if (paper.State != DeploymentState.Running || paper.StartedAt is null || paper.StartedAt > context.Now)
            return strategyAction with
            {
                Title = "Paper motorunun başlamasını izleyin",
                Description = "Testnet hazırlığı için aynı değişmez sürümle çalışan paper kanıtı gerekir. Motor başlamadan süre sayılmaz."
            };

        var elapsedDays = Math.Max(0, (context.Now - paper.StartedAt.Value).TotalDays);
        if (!TestnetPromotionPolicy.HasMinimumPaperEvidence(paper.StartedAt, paper.ClosedTradeCount, context.Now))
            return strategyAction with
            {
                Title = "Paper kanıtı birikiyor",
                Description = $"Testnet kapısı için en az {RequiredPaperDays} gün ve {RequiredClosedTrades} kapanmış işlem gerekir. Güncel kanıt: {Math.Floor(elapsedDays):0} gün, {paper.ClosedTradeCount} kapanış."
            };

        if (!context.TestnetEntitled)
            return new(StrategyNextActionKind.UpgradeForTestnet, "Paper kapısı hazır; testnet plan hakkı gerekiyor",
                "Aynı sürümü gerçek para kullanmadan borsa testnet'inde doğrulamak için Profesyonel plana geçin.",
                "Planları incele", strategyAction.StrategyVersionId, strategyAction.BacktestRunId, paper.Id, "/uygulama/abonelik");

        var exchange = Find(health, "exchange");
        if (exchange?.Level == OperationalHealthLevel.NotConfigured)
            return FromHealth(StrategyNextActionKind.ConnectExchange, "Testnet borsa bağlantısını kurun",
                "Paper kapısı tamamlandı. Yalnız işlem yetkili, para çekme yetkisiz testnet anahtarını doğrulayın.", exchange,
                strategyAction.StrategyVersionId, strategyAction.BacktestRunId, paper.Id);
        if (exchange?.Level is OperationalHealthLevel.Attention or OperationalHealthLevel.Critical)
            return FromHealth(StrategyNextActionKind.ResolveExchange, "Testnet bağlantısı ilgi bekliyor", exchange.Summary, exchange,
                strategyAction.StrategyVersionId, strategyAction.BacktestRunId, paper.Id);

        var testnet = Find(health, "testnet");
        if (testnet?.Level == OperationalHealthLevel.NotConfigured)
            return FromHealth(StrategyNextActionKind.PrepareTestnet, "Testnet doğrulamasını başlatın",
                "Paper kanıtı ve borsa bağlantısı hazır. Aynı sürüm için testnet deployment kapılarını inceleyin.", testnet,
                strategyAction.StrategyVersionId, strategyAction.BacktestRunId, paper.Id);
        if (testnet?.Level is OperationalHealthLevel.Attention or OperationalHealthLevel.Critical)
            return FromHealth(StrategyNextActionKind.ResolveTestnet, "Testnet yürütmesi ilgi bekliyor", testnet.Summary, testnet,
                strategyAction.StrategyVersionId, strategyAction.BacktestRunId, paper.Id);
        if (testnet?.Level == OperationalHealthLevel.Healthy)
            return FromHealth(StrategyNextActionKind.MonitorTestnet, "Testnet kanıtını izleyin",
                "Canlı mod için en az 14 günlük sıfır kritik mutabakat farkı gerekir; sağlık kartı canlı emir izni değildir.", testnet,
                strategyAction.StrategyVersionId, strategyAction.BacktestRunId, paper.Id);

        return strategyAction;
    }

    private static OperationalHealthItem? Find(WorkspaceOperationalHealthSummary health, string key) =>
        health.Items.FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.Ordinal));

    private static StrategyNextAction FromHealth(
        StrategyNextActionKind kind,
        string title,
        string description,
        OperationalHealthItem item,
        Guid? strategyVersionId = null,
        Guid? backtestRunId = null,
        Guid? deploymentId = null) =>
        new(kind, title, description, item.ActionLabel ?? "Ayarları aç", strategyVersionId, backtestRunId,
            deploymentId, item.ActionHref);
}
