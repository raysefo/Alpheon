using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Services;
using System.Security.Cryptography;
using System.Text;

namespace Alpheon.Tests;

public sealed class PaperDeploymentWorkerTests
{
    [Fact]
    public void NotificationPage_RequiresStrictSequenceAndSafePayload()
    {
        var timestamp = new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);
        var valid = new[]
        {
            new PaperNotification(11, "event-a", NotificationPreferenceKeys.NewSignal, "Yeni sinyal", timestamp),
            new PaperNotification(12, "event-b", NotificationPreferenceKeys.PositionLifecycle, "Pozisyon açıldı", timestamp)
        };

        Assert.True(PaperNotificationPage.IsValid(valid, 10));
        Assert.False(PaperNotificationPage.IsValid(valid, 11));
        Assert.False(PaperNotificationPage.IsValid(
        [
            valid[0],
            valid[0] with { EventKey = "event-duplicate" }
        ], 10));
        Assert.False(PaperNotificationPage.IsValid(
        [valid[0] with { NotificationKind = "unsupported" }], 10));
        Assert.False(PaperNotificationPage.IsValid(
        [valid[0] with { Message = new string('x', 3501) }], 10));
    }

    [Fact]
    public void DashboardLaunchUsesImmutableConfigAndKeepsSecretsOutOfArguments()
    {
        var workspaceId = Guid.Parse("ba10e45e-6992-49df-bfcb-25097e95aa08");
        var engineInstanceId = Guid.Parse("de7fc7d9-3a04-4d48-84bd-0f37f49c9bd1");
        var options = new PythonEngineOptions
        {
            PythonExecutable = "python",
            ApiKey = "deployment-internal-key-123456789",
            RestartDelaySeconds = 21
        };

        var startInfo = PaperDeploymentWorker.CreateDashboardStartInfo(
            Path.GetFullPath("dashboard.py"),
            Path.GetFullPath("config.json"),
            Path.GetFullPath("paper.db"),
            Path.GetFullPath("paper.log"),
            19091,
            workspaceId,
            engineInstanceId,
            options);
        var arguments = startInfo.ArgumentList.ToArray();

        Assert.Contains("--supervise", arguments);
        Assert.Equal(Path.GetFullPath("config.json"), arguments[arguments.ToList().IndexOf("--config") + 1]);
        Assert.Equal(Path.GetFullPath("paper.db"), arguments[arguments.ToList().IndexOf("--db") + 1]);
        Assert.Equal(workspaceId.ToString("D"), arguments[arguments.ToList().IndexOf("--workspace-id") + 1]);
        Assert.Equal("19091", arguments[arguments.ToList().IndexOf("--port") + 1]);
        Assert.DoesNotContain(arguments, item => item.Contains(options.ApiKey, StringComparison.Ordinal));
        Assert.Equal(
            WorkspaceEngineApiKey.Derive(options.ApiKey, workspaceId, engineInstanceId),
            startInfo.Environment["ALPHEON_INTERNAL_API_KEY"]);
        Assert.NotEqual(options.ApiKey, startInfo.Environment["ALPHEON_INTERNAL_API_KEY"]);
        Assert.Equal(workspaceId.ToString("D"), startInfo.Environment["ALPHEON_WORKSPACE_ID"]);
        Assert.DoesNotContain("ALPHEON_TELEGRAM_BOT_TOKEN", startInfo.Environment.Keys);
        Assert.DoesNotContain("ALPHEON_TELEGRAM_CHAT_ID", startInfo.Environment.Keys);
        Assert.Equal("1", startInfo.Environment["ALPHEON_NOTIFICATION_OUTBOX_ONLY"]);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
    }

    [Theory]
    [InlineData(EngineState.Stopped)]
    [InlineData(EngineState.Offline)]
    [InlineData(EngineState.Provisioning)]
    public void NonRunningStatesAreExplicitlyRepresented(EngineState state)
    {
        Assert.DoesNotContain(state, new[] { EngineState.Starting, EngineState.Healthy, EngineState.Degraded });
    }

    [Fact]
    public void DeploymentCannotStartWithoutMatchingImmutableBacktestEvidence()
    {
        var versionId = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var deployment = new Deployment
        {
            Name = "Kanıt testi",
            CreatedByUserId = "user-1",
            SettlementAsset = "TRY",
            StrategyVersionId = versionId,
            InstrumentSnapshotId = snapshotId,
            GateEvaluationJson = BacktestGatePolicyTests.AllPassedFixture
        };
        var backtest = new BacktestRun
        {
            RequestedByUserId = "user-1",
            EngineVersion = "test-v1",
            DataSetId = "fixture:test",
            CostModelSnapshotJson = "{\"settlement_asset\":\"TRY\"}",
            StrategyVersionId = versionId,
            InstrumentSnapshotId = snapshotId,
            State = BacktestState.Succeeded,
            ConfigHash = new string('a', 64),
            DataHash = new string('b', 64),
            TradeLedgerHash = new string('c', 64),
            SignalLedgerHash = new string('d', 64),
            GateResultsJson = BacktestGatePolicyTests.AllPassedFixture
        };

        Assert.Null(PaperDeploymentWorker.ValidateDeploymentEvidence(
            deployment, new string('a', 64), snapshotId, backtest));
        deployment.GateEvaluationJson = "{\"minimum_150_trades\":true}";
        Assert.Contains("kabul kapıları", PaperDeploymentWorker.ValidateDeploymentEvidence(
            deployment, new string('a', 64), snapshotId, backtest));
        deployment.GateEvaluationJson = BacktestGatePolicyTests.AllPassedFixture;
        Assert.Contains("config hash", PaperDeploymentWorker.ValidateDeploymentEvidence(
            deployment, new string('e', 64), snapshotId, backtest), StringComparison.OrdinalIgnoreCase);
        backtest.SignalLedgerHash = null;
        Assert.Contains("ledger", PaperDeploymentWorker.ValidateDeploymentEvidence(
            deployment, new string('a', 64), snapshotId, backtest), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BacktestArtifactMustExistStayBoundedAndMatchItsLedgerHash()
    {
        var path = Path.Combine(Path.GetTempPath(), $"alpheon-ledger-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllText(path, "symbol,pnl\nETHUSDC,12.4\n", new UTF8Encoding(false));
            var expected = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            Assert.True(BacktestJobWorker.ValidateArtifact(path, expected, 1024));
            Assert.False(BacktestJobWorker.ValidateArtifact(path, new string('0', 64), 1024));
            Assert.False(BacktestJobWorker.ValidateArtifact(path, expected, 2));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void PerformanceSummaryContractRejectsWrongPeriodOrImpossibleMetrics()
    {
        var period = TelegramPerformanceSummaryPolicy.LatestCompleted(
            NotificationPreferenceKeys.WeeklySummary,
            "UTC",
            new DateTimeOffset(2026, 9, 7, 10, 0, 0, TimeSpan.Zero));
        var valid = new PerformancePeriodDto(
            period.StartUtc, period.EndUtc, 12, 4, 25m, 2m, -1m, 0.04m, 1,
            [new SymbolPerformanceDto("ETHUSDC", 25m)], "USDC");

        Assert.True(PaperDeploymentWorker.ValidPerformanceSummary(valid, period));
        Assert.False(PaperDeploymentWorker.ValidPerformanceSummary(
            valid with { PeriodEnd = period.EndUtc.AddHours(1) }, period));
        Assert.False(PaperDeploymentWorker.ValidPerformanceSummary(
            valid with { ClosedTrades = 13 }, period));
        Assert.False(PaperDeploymentWorker.ValidPerformanceSummary(
            valid with { MaxDrawdown = 1.01m }, period));
        Assert.False(PaperDeploymentWorker.ValidPerformanceSummary(
            valid with { SettlementAsset = "" }, period));
    }
}
