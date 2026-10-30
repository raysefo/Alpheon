using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Alpheon.UiPreview;

// Fixtures use local synthetic data. Billing interactions change only in-memory preview state.
public static class PreviewFixtures
{
    private static readonly Guid WorkspaceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 9, 22, 9, 0, 0, TimeSpan.FromHours(3));
    private static readonly Guid RunId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid DifferentRunId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static Task<T> Ready<T>(T value) => Task.FromResult(value);
    private static InvalidOperationException Denied() => new("Önizlemede veri değiştirilemez veya dış işlem yapılamaz.");
    private static void Add<T>(IServiceCollection services, Func<MethodInfo, object?[]?, object?> read) where T : class =>
        services.AddSingleton(FixtureProxy.For<T>((method, args) => read(method, args)));

    public static void Register(IServiceCollection services)
    {
        services.AddIdentityCore<ApplicationUser>().AddUserStore<PreviewUserStore>();
        Add<IWorkspaceService>(services, (m, _) => m.Name switch
        {
            "ListAsync" => Ready<IReadOnlyList<WorkspaceSummary>>([new(WorkspaceId, "Örnek çalışma alanı", "ornek", WorkspaceRole.Owner)]),
            "GetPrimaryAsync" => Ready<WorkspaceSummary?>(new(WorkspaceId, "Örnek çalışma alanı", "ornek", WorkspaceRole.Owner)),
            _ => throw Denied()
        });
        var previewBilling = Billing;
        Add<IBillingPortalService>(services, (m, _) => m.Name == "GetAsync" ? Ready(previewBilling) : throw Denied());
        Add<IEntitlementService>(services, (m, _) => m.Name == "HasFeatureAsync" ? Ready(true) : throw Denied());
        Add<IEngineClient>(services, (m, args) => m.Name switch
        {
            "GetStatusAsync" => Ready<BotHealthDto?>(new(new("HEALTHY", Now, 12, Now, "connected", "preview"), new(100000, 99000, 101250, .021m, "TRY"))),
            "GetUniverseAsync" => Ready<UniverseSnapshotDto?>(new(Now, ["BTCTRY", "ETHTRY", "SOLTRY"], "READY", "TRY", "BTCTRY")),
            "GetPerformanceAsync" => Ready<PerformanceDto?>(new(12, 8, 1250, 120, 20, null, "TRY")),
            "GetSignalsAsync" => Ready<IReadOnlyList<SignalEvaluationDto>>([
                new(Now, "BTCTRY", true, [], 82, JsonSerializer.SerializeToElement(new { spread = .0003m })),
                new(Now, "ETHTRY", true, [], 76, JsonSerializer.SerializeToElement(new { spread = .0004m })),
                new(Now, "SOLTRY", false, ["spread_too_wide"], 51, JsonSerializer.SerializeToElement(new { spread = .002m }))]),
            "GetPositionsAsync" => Ready<IReadOnlyList<PositionDto>>([
                new("BTCTRY", "LONG", 3420000, 3350000, .004m, Now.AddHours(-8), 3350000, 3525000, 3470000),
                new("ETHTRY", "SHORT", 138000, 140800, .1m, Now.AddHours(-4), 140800, 133800, 135000, true)]),
            "GetTradesAsync" => Ready<IReadOnlyList<TradeDto>>([new(Now.AddHours(-3), "BTCTRY", "CLOSE", "LONG", 280, 3450000, .01m, 12, 0, "Örnek kapanış")]),
            "GetEquityAsync" => Ready<IReadOnlyList<EquityPointDto>>(Enumerable.Range(0, 20).Select(i => new EquityPointDto(Now.AddDays(-19 + i), 100000 + i * 65)).ToArray()),
            "GetCandlesAsync" => Ready<IReadOnlyList<CandleDto>>(ChartCandles(args?[0] as string ?? "BTCTRY")),
            "GetStrategyComparisonAsync" => Ready<StrategyComparisonDto?>(new(false, "Örnek veri")),
            "GetReadinessAsync" => Ready<ReadinessDto?>(null),
            "GetSettingsAsync" => Ready<EngineSettingsDto?>(null),
            _ => throw Denied()
        });
        Add<IStrategyOperationsService>(services, (m, _) => m.Name switch
        {
            "ListBacktestsAsync" => Ready<IReadOnlyList<BacktestSummary>>([Run(RunId, WorkspaceId), Run(DifferentRunId, DifferentRunId)]),
            "ListDeploymentsAsync" => Ready<IReadOnlyList<DeploymentSummary>>([
                new(WorkspaceId, "Dengeli trend · örnek paper", DeploymentMode.Paper, DeploymentState.Paused, "TRY", TrainingDemoData.Start, "Önizleme", WorkspaceId, RunId, null, null, null, 15),
                new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Örnek testnet", DeploymentMode.Testnet, DeploymentState.Paused, "TRY", Now.AddDays(-1), "Mutabakat gerekli", WorkspaceId, null, null, null, null, 0)]),
            _ => throw Denied()
        });
        Add<IDriftAnalysisService>(services, (_, args) =>
        {
            if ((Guid)args![0]! != WorkspaceId || (string)args[1]! != "fixture" || (Guid)args[3]! != WorkspaceId)
                return Task.FromException<DriftAnalysisReport>(new UnauthorizedAccessException("Örnek çalışma alanı eşleşmiyor."));
            return (Guid)args[2]! == RunId ? Ready(TrainingDemoData.Report()) :
                Task.FromException<DriftAnalysisReport>(new InvalidOperationException("Strateji sürümleri farklı. Paper sürümünü aynı dönemde yeniden backtest edin."));
        });
        Add<IStrategyCatalogService>(services, (m, _) => m.Name switch
        {
            "ListAsync" => Ready<IReadOnlyList<StrategySummary>>([new(WorkspaceId, "Dengeli trend araştırması", "Sentetik eğitim stratejisi", "Active", new(WorkspaceId, 1, "demo-config-v1", 1, "alpheon-core-v1", TrainingDemoData.Start, "Eğitim örneği", DemoConfig, null))]),
            "ListVersionsAsync" => Ready<IReadOnlyList<StrategyVersionOption>>([new(WorkspaceId, "Dengeli trend araştırması", WorkspaceId, 1, "demo-config-v1", TrainingDemoData.Start, "Eğitim örneği", DemoConfig)]),
            _ => throw Denied()
        });
        Add<IInstrumentCatalogService>(services, (m, _) => m.Name switch
        {
            "SearchAsync" => Ready<IReadOnlyList<InstrumentCatalogItem>>([new(WorkspaceId, "Örnek", ExchangeEnvironment.Testnet, MarketType.Spot, "BTCTRY", "BTC", "TRY", "TRY", InstrumentStatus.Active, .01m, .00001m, .00001m, 100m, Now)]),
            "GetRecentClosedCandlesAsync" => Ready<IReadOnlyList<CandleDto>>([]),
            _ => throw Denied()
        });
        Add<IOperationalHealthService>(services, (m, _) => m.Name == "GetAsync" ? Ready(new WorkspaceOperationalHealthSummary(OperationalHealthLevel.Healthy, Now,
            [new("paper", "Paper motoru", OperationalHealthLevel.Healthy, "Örnek durum", Now), new("exchange", "Borsa bağlantısı", OperationalHealthLevel.NotConfigured, "Önizlemede bağlantı yok", null)])) : throw Denied());
        Add<ITradingViewIntegrationService>(services, (m, _) => m.Name switch
        {
            "ListConnectionsAsync" => Ready<IReadOnlyList<TradingViewConnectionSummary>>([]),
            "ListSignalsAsync" => Ready<IReadOnlyList<ExternalSignalSummary>>([]),
            _ => throw Denied()
        });
        Add<ITelegramIntegrationService>(services, (m, _) => m.Name == "GetStatusAsync" ? Ready(new TelegramConnectionStatus("disconnected", null, null, null, null, null, null, null, false, false)) : throw Denied());
        Add<IWorkspaceApiTokenService>(services, (m, _) => m.Name == "ListAsync" ? Ready<IReadOnlyList<WorkspaceApiTokenSummary>>([]) : throw Denied());
        Add<ITeamService>(services, (m, _) => m.Name == "GetAsync" ? Ready(new TeamOverview(
            [new(WorkspaceId, "fixture", "ornek@alpheon.local", "Örnek Kullanıcı", WorkspaceRole.Owner, true)], [], 3, WorkspaceRole.Owner, true, true)) : throw Denied());
        Add<IAuditTrailService>(services, (m, args) => m.Name == "GetPageAsync" ? Ready(new AuditTrailPage(
            [new(WorkspaceId, Now.AddHours(-2), "preview.opened", "Örnek çalışma alanı", "Örnek Kullanıcı", "preview", "succeeded")], 1, ((AuditTrailPageRequest)args![2]!).Page, 25)) : throw Denied());
        Add<INotificationPreferenceService>(services, (m, _) => m.Name == "GetAsync" ? Ready<IReadOnlyList<NotificationPreferenceState>>(
            NotificationPreferenceKeys.Defaults.Select(x => new NotificationPreferenceState(x.Key, x.Value, NotificationDeliveryMode.Instant, null, null, "Europe/Istanbul")).ToArray()) : throw Denied());
        Add<ISubscriptionService>(services, (m, args) =>
        {
            if (m.Name != "StopRenewalAsync") throw Denied();
            var target = (Guid?)args![2];
            previewBilling = previewBilling with
            {
                State = SubscriptionState.CancelAtPeriodEnd,
                RenewalStopped = true,
                PendingPlanPriceId = target,
                PendingPlanName = previewBilling.Options.FirstOrDefault(x => x.PriceId == target)?.PlanName
            };
            return Ready(new PlanChangeResult(true, "Sentetik önizleme: otomatik yenileme durduruldu."));
        });
        Add<ITeamInvitationEmailSender>(services, (_, _) => throw Denied());
    }

    private const string DemoConfig = "{\"initial_capital\":100000,\"settlement_asset\":\"TRY\",\"quote_asset\":\"TRY\",\"risk_per_trade\":0.01,\"selected_symbols\":[\"BTCTRY\",\"ETHTRY\",\"SOLTRY\"]}";
    private static IReadOnlyList<CandleDto> ChartCandles(string symbol)
    {
        // Deterministic, symbol-specific fixtures for chart interactions; never market evidence.
        var basis = symbol switch { "BTCTRY" => 3_420_000m, "ETHTRY" => 138_000m, "SOLTRY" => 5_800m, _ => 0m };
        if (basis == 0) return [];
        var volume = symbol switch { "BTCTRY" => 12m, "ETHTRY" => 120m, _ => 2400m };
        return Enumerable.Range(0, 240).Select(i =>
        {
            var open = basis * (1m + (i - 239) * .0001m + (decimal)Math.Sin(i / 9d) * .006m);
            var close = open + basis * (decimal)Math.Sin(i * 1.7d) * .002m;
            var high = Math.Max(open, close) + basis * .0015m;
            var low = Math.Min(open, close) - basis * .0015m;
            return new CandleDto(symbol, Now.AddHours((i - 239) * 4), open, high, low, close, volume * (1 + i % 9 * .2m));
        }).ToArray();
    }

    private static BacktestSummary Run(Guid id, Guid version) => new(id, version, BacktestState.Succeeded,
        TrainingDemoData.Start, TrainingDemoData.End, TrainingDemoData.End, TrainingDemoData.End, null,
        JsonSerializer.Serialize(new { net_pnl = TrainingDemoData.Report().Backtest.NetPnl, trades = 18, fees = 540, funding = 38, profit_factor = 2.1m }),
        "{\"passed\":false}", "TRY", null, "demo-market-data", "demo-closed-position-ledger", "demo-signals", DateTimeOffset.UtcNow.AddDays(14), null);

    private static BillingOverview Billing => new(WorkspaceId, PlanCatalog.Analysis.Code, PlanCatalog.Analysis.Name,
        PlanCatalog.Analysis.Prices[0].Id, 690, SubscriptionState.Active, DateTimeOffset.UtcNow.AddDays(14), null, null, false,
        PlanCatalog.All.SelectMany(plan => plan.Prices.Select(price => new BillingPlanOption(price.Id, plan.Code, plan.Name,
            plan.Description, price.Interval, price.Amount, price.Currency, price.TrialDays, plan.Features, plan.MaxWorkers,
            plan.MaxTeamMembers, plan.MaxUniverseSize, plan.ReportRetentionDays, plan.ArtifactRetentionDays))).ToArray(), []);
}

public sealed class PreviewAuthenticationStateProvider : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "fixture"), new Claim(ClaimTypes.Name, "ornek@alpheon.local")], "Preview"))));
}

public sealed class PreviewUserStore : IUserStore<ApplicationUser>
{
    public void Dispose() { }
    public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult("fixture");
    public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken) => throw new InvalidOperationException("Önizlemede kullanıcı değiştirilemez.");
    public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken cancellationToken) => throw new InvalidOperationException("Önizlemede kullanıcı değiştirilemez.");
    public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new InvalidOperationException("Önizlemede kullanıcı oluşturulamaz.");
    public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new InvalidOperationException("Önizlemede kullanıcı değiştirilemez.");
    public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) => throw new InvalidOperationException("Önizlemede kullanıcı silinemez.");
    public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);
    public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);
}
