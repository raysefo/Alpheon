using System.Reflection;
using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;

namespace Alpheon.UiPreview;

// Opt-in browser evidence only. No production endpoints, storage, workers or external calls.
public sealed class UsabilityFixtures
{
    private readonly Dictionary<string, string> scenarios = new(StringComparer.Ordinal);
    private string Scenario(string area) { lock (scenarios) return scenarios.GetValueOrDefault(area, "normal"); }
    public bool Set(string area, string value)
    {
        if (area is not ("trades" or "signals" or "notifications" or "deployments" or "health") ||
            value is not ("normal" or "empty" or "fail" or "running" or "ready" or "starting" or "slow")) return false;
        lock (scenarios) scenarios[area] = value;
        return true;
    }
    private static Exception Unavailable() => new InvalidOperationException("synthetic-private-source-failure");
    private static void Wrap<T>(IServiceCollection services, Func<T, MethodInfo, object?[]?, object?> call) where T : class
    {
        var original = (T)services.Last(x => x.ServiceType == typeof(T)).ImplementationInstance!;
        services.AddSingleton(FixtureProxy.For<T>((method, args) => call(original, method, args)));
    }
    public void Register(IServiceCollection services)
    {
        Wrap<IEngineClient>(services, (original, method, args) => method.Name switch
        {
            "GetTradesAsync" => Scenario("trades") switch
            {
                "fail" => Task.FromException<IReadOnlyList<TradeDto>>(Unavailable()),
                "empty" => Task.FromResult<IReadOnlyList<TradeDto>>([]),
                _ => Task.FromResult(Trades)
            },
            "GetSignalsAsync" when Scenario("signals") == "fail" => Task.FromException<IReadOnlyList<SignalEvaluationDto>>(Unavailable()),
            "GetSignalsAsync" when Scenario("signals") == "empty" => Task.FromResult<IReadOnlyList<SignalEvaluationDto>>([]),
            "GetStatusAsync" when Scenario("health") == "fail" => Task.FromException<BotHealthDto?>(Unavailable()),
            _ => method.Invoke(original, args)
        });
        Wrap<IStrategyOperationsService>(services, (original, method, args) => method.Name == "ListDeploymentsAsync"
            ? Deployments(original) : method.Invoke(original, args));
        Wrap<INotificationPreferenceService>(services, (original, method, args) => method.Name switch
        {
            "GetAsync" when Scenario("notifications") == "fail" => Task.FromException<IReadOnlyList<NotificationPreferenceState>>(Unavailable()),
            "SetAsync" when Scenario("notifications") == "slow" => SlowFailure(),
            _ => method.Invoke(original, args)
        });
        Wrap<IAuditTrailService>(services, (original, method, args) =>
        {
            if (method.Name != "GetPageAsync") return method.Invoke(original, args);
            var request = (AuditTrailPageRequest)args![2]!;
            var rows = AuditEntries.Where(x => request.Result is null || x.ResultCode.Equals(request.Result.ToString(), StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(new AuditTrailPage(rows, rows.Length, 1, 25));
        });
    }
    private static async Task SlowFailure() { await Task.Delay(800); throw Unavailable(); }
    private async Task<IReadOnlyList<DeploymentSummary>> Deployments(IStrategyOperationsService original)
    {
        if (Scenario("deployments") == "empty") return [];
        var rows = await original.ListDeploymentsAsync(Guid.Empty, "fixture");
        return Scenario("deployments") switch
        {
            "running" => rows.Select(x => x with { State = DeploymentState.Running }).ToArray(),
            "ready" => rows.Select(x => x with { State = DeploymentState.Ready }).ToArray(),
            "starting" => rows.Select(x => x with { State = DeploymentState.Starting }).ToArray(),
            _ => rows
        };
    }
    private static readonly IReadOnlyList<TradeDto> Trades =
    [
        new(DateTimeOffset.Parse("2026-10-29T10:00:00Z"), "BTCTRY", "ENTRY", "LONG", 0, 3450000, .01m, 12, 0, "TREND_CONTINUATION"),
        new(DateTimeOffset.Parse("2026-10-29T09:00:00Z"), "ETHTRY", "CLOSE", "SHORT", -120, 138000, .1m, 8, 2, "STOP_LOSS_EXIT"),
        new(DateTimeOffset.Parse("2026-10-29T08:00:00Z"), "SOLTRY", "PARTIAL_TP1", "LONG", 280, 5800, 1, 4, 0, "TP1_1.5R_HIT_TICK"),
        new(DateTimeOffset.Parse("2026-10-29T07:00:00Z"), "BTCTRY", "CLOSE", "LONG", 310, 3450000, .01m, 12, 0, "TRAILING_STOP_EXIT"),
        new(DateTimeOffset.Parse("2026-10-29T06:00:00Z"), "ETHTRY", "CLOSE", "SHORT", 12, 138000, .1m, 8, 0, "TIME_EXIT")
    ];
    private static readonly AuditEntrySummary[] AuditEntries =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), DateTimeOffset.Parse("2026-10-29T10:00:00Z"), "backtest.queued", "backtest:fixture", "Örnek Kullanıcı", "synthetic-correlation-backtest", "pending"),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), DateTimeOffset.Parse("2026-10-29T09:00:00Z"), "deployment.created", "deployment:fixture", "Örnek Kullanıcı", "synthetic-correlation-deployment", "succeeded")
    ];
}
