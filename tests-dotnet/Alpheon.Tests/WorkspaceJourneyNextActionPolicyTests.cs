using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class WorkspaceJourneyNextActionPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Strategy_work_always_precedes_optional_integrations()
    {
        var strategy = Action(StrategyNextActionKind.QueueBacktest);
        var result = WorkspaceJourneyNextActionPolicy.Decide(strategy, Health(Item("telegram", OperationalHealthLevel.NotConfigured)), [], Context());
        Assert.Same(strategy, result);
    }

    [Fact]
    public void Missing_health_evidence_never_creates_integration_side_effect()
    {
        var strategy = Action(StrategyNextActionKind.MonitorPaper, Guid.NewGuid());
        Assert.Same(strategy, WorkspaceJourneyNextActionPolicy.Decide(strategy, null, [], Context()));
    }

    [Fact]
    public void Entitled_workspace_connects_telegram_before_testnet_promotion()
    {
        var paper = Paper(DeploymentState.Running, Now.AddDays(-100), 40);
        var strategy = Action(StrategyNextActionKind.MonitorPaper, paper.Id);

        var result = WorkspaceJourneyNextActionPolicy.Decide(strategy,
            Health(Item("telegram", OperationalHealthLevel.NotConfigured, "/uygulama/ayarlar", "Telegram'ı bağla")), [paper], Context());

        Assert.Equal(StrategyNextActionKind.ConnectTelegram, result.Kind);
        Assert.Equal("/uygulama/ayarlar", result.Href);
    }

    [Fact]
    public void Telegram_problem_is_resolved_before_optional_promotion()
    {
        var paper = Paper(DeploymentState.Running, Now.AddDays(-100), 40);
        var result = WorkspaceJourneyNextActionPolicy.Decide(Action(StrategyNextActionKind.MonitorPaper, paper.Id),
            Health(Item("telegram", OperationalHealthLevel.Critical)), [paper], Context());
        Assert.Equal(StrategyNextActionKind.ResolveTelegram, result.Kind);
    }

    [Theory]
    [InlineData(89, 30)]
    [InlineData(90, 29)]
    public void Incomplete_paper_evidence_never_offers_testnet(int days, int closedTrades)
    {
        var paper = Paper(DeploymentState.Running, Now.AddDays(-days), closedTrades);
        var result = WorkspaceJourneyNextActionPolicy.Decide(Action(StrategyNextActionKind.MonitorPaper, paper.Id),
            HealthyIntegrations(), [paper], Context());

        Assert.Equal(StrategyNextActionKind.MonitorPaper, result.Kind);
        Assert.Contains($"{closedTrades} kapanış", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Mature_paper_without_entitlement_routes_to_plan_without_creating_testnet()
    {
        var paper = Paper(DeploymentState.Running, Now.AddDays(-90), 30);
        var result = WorkspaceJourneyNextActionPolicy.Decide(Action(StrategyNextActionKind.MonitorPaper, paper.Id),
            HealthyIntegrations(), [paper], Context(testnet: false));

        Assert.Equal(StrategyNextActionKind.UpgradeForTestnet, result.Kind);
        Assert.Equal("/uygulama/abonelik", result.Href);
    }

    [Theory]
    [InlineData(OperationalHealthLevel.NotConfigured, StrategyNextActionKind.ConnectExchange)]
    [InlineData(OperationalHealthLevel.Attention, StrategyNextActionKind.ResolveExchange)]
    [InlineData(OperationalHealthLevel.Critical, StrategyNextActionKind.ResolveExchange)]
    public void Exchange_state_controls_next_testnet_step(OperationalHealthLevel level, StrategyNextActionKind expected)
    {
        var paper = Paper(DeploymentState.Running, Now.AddDays(-91), 31);
        var health = Health(Item("telegram", OperationalHealthLevel.Healthy), Item("exchange", level));

        Assert.Equal(expected, WorkspaceJourneyNextActionPolicy.Decide(
            Action(StrategyNextActionKind.MonitorPaper, paper.Id), health, [paper], Context()).Kind);
    }

    [Theory]
    [InlineData(OperationalHealthLevel.NotConfigured, StrategyNextActionKind.PrepareTestnet)]
    [InlineData(OperationalHealthLevel.Attention, StrategyNextActionKind.ResolveTestnet)]
    [InlineData(OperationalHealthLevel.Critical, StrategyNextActionKind.ResolveTestnet)]
    [InlineData(OperationalHealthLevel.Healthy, StrategyNextActionKind.MonitorTestnet)]
    public void Testnet_state_is_exposed_only_after_all_prior_gates(OperationalHealthLevel level, StrategyNextActionKind expected)
    {
        var paper = Paper(DeploymentState.Running, Now.AddDays(-91), 31);
        var health = Health(Item("telegram", OperationalHealthLevel.Healthy), Item("exchange", OperationalHealthLevel.Healthy), Item("testnet", level));

        Assert.Equal(expected, WorkspaceJourneyNextActionPolicy.Decide(
            Action(StrategyNextActionKind.MonitorPaper, paper.Id), health, [paper], Context()).Kind);
    }

    [Fact]
    public void Future_or_not_running_paper_never_accrues_evidence_days()
    {
        var paper = Paper(DeploymentState.Ready, Now.AddDays(1), 100);
        var result = WorkspaceJourneyNextActionPolicy.Decide(Action(StrategyNextActionKind.MonitorPaper, paper.Id),
            HealthyIntegrations(), [paper], Context());
        Assert.Equal(StrategyNextActionKind.MonitorPaper, result.Kind);
        Assert.Contains("başlamasını", result.Title, StringComparison.Ordinal);
    }

    private static StrategyNextAction Action(StrategyNextActionKind kind, Guid? deploymentId = null) =>
        new(kind, "Başlık", "Açıklama", "Eylem", Guid.NewGuid(), Guid.NewGuid(), deploymentId);

    private static WorkspaceJourneyContext Context(bool telegram = true, bool testnet = true) => new(telegram, testnet, Now);

    private static DeploymentSummary Paper(DeploymentState state, DateTimeOffset? startedAt, int closedTrades) =>
        new(Guid.NewGuid(), "Paper", DeploymentMode.Paper, state, "TRY", startedAt, null, Guid.NewGuid(), Guid.NewGuid(), null, null, null, closedTrades);

    private static WorkspaceOperationalHealthSummary HealthyIntegrations() => Health(
        Item("telegram", OperationalHealthLevel.Healthy),
        Item("exchange", OperationalHealthLevel.Healthy),
        Item("testnet", OperationalHealthLevel.NotConfigured));

    private static WorkspaceOperationalHealthSummary Health(params OperationalHealthItem[] items) =>
        new(OperationalHealthLevel.Healthy, Now, items);

    private static OperationalHealthItem Item(string key, OperationalHealthLevel level, string? href = "/hedef", string? label = "Aç") =>
        new(key, key, level, $"{key} özeti", Now, href, label);
}
