using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class TelegramDeliverySchedulingTests
{
    [Theory]
    [InlineData(NotificationPreferenceKeys.RiskStop)]
    [InlineData(NotificationPreferenceKeys.BotStopped)]
    [InlineData(NotificationPreferenceKeys.DataConnectionIssue)]
    public void Operationally_critical_events_bypass_digest(string kind) =>
        Assert.True(TelegramIntegrationService.IsCritical(kind));

    [Theory]
    [InlineData(NotificationPreferenceKeys.RiskStop)]
    [InlineData(NotificationPreferenceKeys.BotStopped)]
    [InlineData(NotificationPreferenceKeys.DataConnectionIssue)]
    public void Operationally_critical_events_bypass_quiet_hours(string kind)
    {
        var preference = QuietHoursPreference();
        var duringQuietHours = new DateTimeOffset(2026, 9, 12, 20, 30, 0, TimeSpan.Zero);

        Assert.Null(TelegramIntegrationService.GetQuietHoursDelayUntil(kind, preference, duringQuietHours));
    }

    [Fact]
    public void NonCriticalEvent_is_delayed_until_quiet_hours_end()
    {
        var preference = QuietHoursPreference();
        var duringQuietHours = new DateTimeOffset(2026, 9, 12, 20, 30, 0, TimeSpan.Zero);

        Assert.Equal(
            new DateTimeOffset(2026, 9, 13, 5, 30, 0, TimeSpan.Zero),
            TelegramIntegrationService.GetQuietHoursDelayUntil(
                NotificationPreferenceKeys.NewSignal,
                preference,
                duringQuietHours));
    }

    [Fact]
    public void Digest_is_scheduled_for_next_local_digest_window()
    {
        var preference = QuietHoursPreference();
        var beforeWindow = new DateTimeOffset(2026, 8, 31, 4, 0, 0, TimeSpan.Zero);
        var afterWindow = new DateTimeOffset(2026, 8, 31, 7, 0, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 8, 31, 5, 30, 0, TimeSpan.Zero),
            TelegramIntegrationService.GetNextDigestUtc(preference, beforeWindow));
        Assert.Equal(new DateTimeOffset(2026, 9, 1, 5, 30, 0, TimeSpan.Zero),
            TelegramIntegrationService.GetNextDigestUtc(preference, afterWindow));
    }

    [Fact]
    public void Newly_added_kind_inherits_existing_workspace_schedule()
    {
        var existing = QuietHoursPreference();
        var preferences = new Dictionary<string, NotificationPreference>(StringComparer.Ordinal)
        {
            [existing.Key] = existing
        };

        Assert.Same(existing, TelegramIntegrationService.ResolveSchedulePreference(
            NotificationPreferenceKeys.ApiTokenExpiry,
            preferences));
    }

    [Fact]
    public void Exact_preference_takes_priority_over_workspace_schedule_fallback()
    {
        var fallback = QuietHoursPreference();
        var exact = new NotificationPreference
        {
            WorkspaceId = fallback.WorkspaceId,
            Key = NotificationPreferenceKeys.ApiTokenExpiry,
            Enabled = true,
            DeliveryMode = NotificationDeliveryMode.Instant,
            TimeZoneId = "UTC"
        };
        var preferences = new Dictionary<string, NotificationPreference>(StringComparer.Ordinal)
        {
            [fallback.Key] = fallback,
            [exact.Key] = exact
        };

        Assert.Same(exact, TelegramIntegrationService.ResolveSchedulePreference(exact.Key, preferences));
    }

    [Fact]
    public void Workspace_without_preferences_has_no_schedule_fallback() =>
        Assert.Null(TelegramIntegrationService.ResolveSchedulePreference(
            NotificationPreferenceKeys.NewSignal,
            new Dictionary<string, NotificationPreference>(StringComparer.Ordinal)));

    [Fact]
    public void Test_message_bypasses_workspace_schedule()
    {
        var existing = QuietHoursPreference();
        var preferences = new Dictionary<string, NotificationPreference>(StringComparer.Ordinal)
        {
            [existing.Key] = existing
        };

        Assert.Null(TelegramIntegrationService.ResolveSchedulePreference("telegram_test", preferences));
    }

    [Fact]
    public void Digest_groups_short_events_and_sends_long_events_without_truncation()
    {
        var first = new string('A', 2000);
        var second = new string('B', 2000);
        var longSingle = new string('C', 3490);
        var batches = TelegramIntegrationService.ComposeDigestMessages(
            ["Kısa sinyal", "Pozisyon kapandı", first, second, longSingle],
            new DateTimeOffset(2026, 9, 22, 6, 0, 0, TimeSpan.Zero));

        Assert.Equal([3, 1, 1], batches.Select(x => x.Count));
        Assert.All(batches, batch => Assert.InRange(batch.Message.Length, 1, 3500));
        Assert.Contains("Kısa sinyal", batches[0].Message);
        Assert.Contains("Pozisyon kapandı", batches[0].Message);
        Assert.Contains(first, batches[0].Message);
        Assert.Contains(second, batches[1].Message);
        Assert.Equal(longSingle, batches[2].Message);
    }

    private static NotificationPreference QuietHoursPreference() => new()
    {
        WorkspaceId = Guid.NewGuid(),
        Key = NotificationPreferenceKeys.NewSignal,
        Enabled = true,
        DeliveryMode = NotificationDeliveryMode.Digest,
        QuietHoursStart = new TimeOnly(23, 0),
        QuietHoursEnd = new TimeOnly(8, 30),
        TimeZoneId = "Europe/Istanbul"
    };
}
