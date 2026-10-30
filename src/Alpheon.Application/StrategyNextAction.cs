using Alpheon.Domain;

namespace Alpheon.Application;

public enum StrategyNextActionKind
{
    CreateStrategy,
    QueueBacktest,
    WaitForBacktest,
    ReviewStrategy,
    CreatePaper,
    MonitorPaper,
    ResolvePaper,
    ConnectTelegram,
    ResolveTelegram,
    UpgradeForTestnet,
    ConnectExchange,
    ResolveExchange,
    PrepareTestnet,
    ResolveTestnet,
    MonitorTestnet
}

public sealed record StrategyNextAction(
    StrategyNextActionKind Kind,
    string Title,
    string Description,
    string ActionLabel,
    Guid? StrategyVersionId = null,
    Guid? BacktestRunId = null,
    Guid? DeploymentId = null,
    string? Href = null);

/// <summary>
/// Selects one safe, state-driven next action for Strategy Studio.
/// Newest immutable strategy version is authoritative; older evidence never advances a newer version.
/// </summary>
public static class StrategyNextActionPolicy
{
    private static readonly HashSet<DeploymentState> ActiveStates =
    [
        DeploymentState.Draft,
        DeploymentState.AwaitingEvidence,
        DeploymentState.Ready,
        DeploymentState.Starting,
        DeploymentState.Running
    ];

    public static StrategyNextAction Decide(
        IReadOnlyCollection<StrategyVersionOption> versions,
        IReadOnlyCollection<BacktestSummary> backtests,
        IReadOnlyCollection<DeploymentSummary> deployments)
    {
        var version = versions.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.VersionId).FirstOrDefault();
        if (version is null)
            return new(StrategyNextActionKind.CreateStrategy, "İlk değişmez sürümünüzü oluşturun",
                "Bir şablon seçin veya kurallarınızı yazarak başlayın; coinleri doğrulayıp stratejinizi kaydedin.",
                "Strateji formuna git", Href: "#strategy-form");

        var run = backtests.Where(item => item.StrategyVersionId == version.VersionId)
            .OrderByDescending(item => item.QueuedAt).ThenByDescending(item => item.Id).FirstOrDefault();
        if (run is null || run.State == BacktestState.Cancelled)
            return new(StrategyNextActionKind.QueueBacktest, "Yeni sürüm backtest bekliyor",
                $"{version.StrategyName} v{version.VersionNumber} için aynı değişmez ayarlarla geçmiş veri kanıtı oluşturun.",
                "Backtest oluştur", version.VersionId);

        if (run.State is BacktestState.Queued or BacktestState.Running)
            return new(StrategyNextActionKind.WaitForBacktest, "Backtest sonucu hazırlanıyor",
                "Çalışma tamamlanmadan paper kararı verilemez. Durumu yenileyebilir veya diğer ayarları inceleyebilirsiniz.",
                "Durumu yenile", version.VersionId, run.Id);

        if (run.State == BacktestState.Failed)
            return new(StrategyNextActionKind.ReviewStrategy, "Backtest tamamlanamadı",
                "Teknik kod yerine güvenli kurtarma açıklamasını inceleyin ve aynı sürümü düzeltin veya yeniden deneyin.",
                "Sürümü incele", version.VersionId, run.Id);

        if (run.State != BacktestState.Succeeded || !BacktestGatePolicy.AllPassed(run.GateResultsJson))
            return new(StrategyNextActionKind.ReviewStrategy, "Kanıt kapıları henüz geçilmedi",
                "Başarılı çalışan sonuç, bütün risk ve dayanıklılık kapılarını geçmedi. Paper oluşturmadan önce sürümü inceleyin.",
                "Sürümü incele", version.VersionId, run.Id);

        var matchingDeployments = deployments
            .Where(item => item.StrategyVersionId == version.VersionId && item.BacktestRunId == run.Id && item.Mode == DeploymentMode.Paper)
            .ToArray();
        var unhealthy = matchingDeployments.FirstOrDefault(item => item.State is DeploymentState.Paused or DeploymentState.Blocked or DeploymentState.Failed ||
            item.State is not (DeploymentState.Stopped or DeploymentState.Archived) && !ActiveStates.Contains(item.State) && item.State != DeploymentState.Stopping);
        if (unhealthy is not null)
            return new(StrategyNextActionKind.ResolvePaper, "Paper motoru ilgi bekliyor",
                "Yeni işlem kararı üretmeden önce durdurma nedenini ve workspace sağlık kanıtını inceleyin.",
                "Sistem sağlığını aç", version.VersionId, run.Id, unhealthy.Id, "/uygulama/sistem-sagligi");

        var active = matchingDeployments.FirstOrDefault(item => ActiveStates.Contains(item.State) || item.State == DeploymentState.Stopping);
        if (active is not null)
            return new(StrategyNextActionKind.MonitorPaper, "Paper kanıtı birikiyor",
                "Sinyal, işlem ve risk kayıtlarını izleyin. Paper sonuçları gelecek getiri garantisi değildir.",
                "Paper merkezini aç", version.VersionId, run.Id, active.Id, "/uygulama");

        if (matchingDeployments.Length == 0 || matchingDeployments.All(item => item.State is DeploymentState.Stopped or DeploymentState.Archived))
            return new(StrategyNextActionKind.CreatePaper, "Backtest kapıları geçti",
                "Aynı sürüm ve kanıt snapshotıyla izole paper motoru hazırlayabilirsiniz. Bu işlem gerçek emir göndermez.",
                "Paper motoru hazırla", version.VersionId, run.Id);

        return new(StrategyNextActionKind.ResolvePaper, "Paper durumu doğrulanmalı",
            "Beklenmeyen deployment durumu için yeni yan etki oluşturmadan sistem sağlığını inceleyin.",
            "Sistem sağlığını aç", version.VersionId, run.Id, Href: "/uygulama/sistem-sagligi");
    }
}
