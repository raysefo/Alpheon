using Alpheon.Application;
using Alpheon.Contracts;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class TelegramPerformanceSummaryPolicyTests
{
    [Fact]
    public void PlanStateReconciliation_MutesAndReactivatesOnlyEligibleStates()
    {
        var connection = Connection(TelegramConnectionState.Active);

        Assert.True(TelegramIntegrationService.ReconcilePlanState(connection, entitled: false));
        Assert.Equal(TelegramConnectionState.MutedByPlan, connection.State);
        Assert.True(TelegramIntegrationService.ReconcilePlanState(connection, entitled: true));
        Assert.Equal(TelegramConnectionState.Active, connection.State);
        Assert.False(TelegramIntegrationService.ReconcilePlanState(connection, entitled: true));

        var revoked = Connection(TelegramConnectionState.Revoked);
        Assert.False(TelegramIntegrationService.ReconcilePlanState(revoked, entitled: true));
        Assert.Equal(TelegramConnectionState.Revoked, revoked.State);
    }

    [Fact]
    public void DailyPeriod_UsesLastCompletedLocalDayAfterDefaultNine()
    {
        var period = TelegramPerformanceSummaryPolicy.LatestCompleted(
            NotificationPreferenceKeys.DailySummary,
            "Europe/Istanbul",
            new DateTimeOffset(2026, 9, 7, 7, 30, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 9, 6), period.StartLocal);
        Assert.Equal(new DateOnly(2026, 9, 7), period.EndLocalExclusive);
        Assert.Equal(new DateTimeOffset(2026, 9, 5, 21, 0, 0, TimeSpan.Zero), period.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 9, 6, 21, 0, 0, TimeSpan.Zero), period.EndUtc);
        Assert.Equal("paper-performance:daily:20260906", period.EventKey);
    }

    [Fact]
    public void DailyPeriod_DoesNotIncludeCurrentDayBeforeNine()
    {
        var period = TelegramPerformanceSummaryPolicy.LatestCompleted(
            NotificationPreferenceKeys.DailySummary,
            "Europe/Istanbul",
            new DateTimeOffset(2026, 9, 7, 5, 30, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 9, 5), period.StartLocal);
        Assert.Equal(new DateOnly(2026, 9, 6), period.EndLocalExclusive);
        Assert.Equal("paper-performance:daily:20260905", period.EventKey);
    }

    [Fact]
    public void WeeklyPeriod_BeforeMondayDeliveryUsesPriorCompletedWeek()
    {
        var period = TelegramPerformanceSummaryPolicy.LatestCompleted(
            NotificationPreferenceKeys.WeeklySummary,
            "Europe/Istanbul",
            new DateTimeOffset(2026, 9, 7, 5, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateOnly(2026, 8, 24), period.StartLocal);
        Assert.Equal(new DateOnly(2026, 8, 31), period.EndLocalExclusive);
        Assert.Equal("paper-performance:weekly:20260824", period.EventKey);
    }

    [Fact]
    public void Message_IsSettlementAwareAndExplainsPaperEvidence()
    {
        var period = TelegramPerformanceSummaryPolicy.LatestCompleted(
            NotificationPreferenceKeys.DailySummary,
            "UTC",
            new DateTimeOffset(2026, 9, 7, 10, 0, 0, TimeSpan.Zero));
        var summary = new PerformancePeriodDto(
            period.StartUtc,
            period.EndUtc,
            4,
            2,
            125.25m,
            4.5m,
            -1.25m,
            0.0325m,
            1,
            [new SymbolPerformanceDto("ETHTRY", 100m), new SymbolPerformanceDto("SOLTRY", 25.25m)],
            "TRY");

        var message = TelegramPerformanceSummaryPolicy.FormatMessage(period, summary);

        Assert.Contains("+125,25 TRY", message);
        Assert.Contains("%3,25", message);
        Assert.Contains("ETHTRY: +100,00 TRY", message);
        Assert.Contains("paper işlem kayıtlarına dayanır", message);
        Assert.DoesNotContain("USDT", message);
    }

    [Theory]
    [InlineData(NotificationPreferenceKeys.DailySummary)]
    [InlineData(NotificationPreferenceKeys.WeeklySummary)]
    public void PerformanceSummary_IsNotWrappedInAnotherDigest(string kind) =>
        Assert.False(TelegramIntegrationService.ShouldBundleIntoDigest(kind, NotificationDeliveryMode.Digest));

    [Fact]
    public void OrdinaryEvent_CanStillUseDigest() =>
        Assert.True(TelegramIntegrationService.ShouldBundleIntoDigest(
            NotificationPreferenceKeys.NewSignal, NotificationDeliveryMode.Digest));

    private static TelegramConnection Connection(TelegramConnectionState state) => new()
    {
        WorkspaceId = Guid.NewGuid(),
        LinkedByUserId = "owner",
        TelegramChatIdProtected = "protected-chat",
        TelegramUserIdProtected = "protected-user",
        State = state
    };
}
