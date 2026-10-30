using Alpheon.Infrastructure.Services;
using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class TelegramNotificationDefaultTests
{
    [Theory]
    [InlineData("daily_summary", null, false)]
    [InlineData("daily_summary", true, true)]
    [InlineData("new_signal", null, true)]
    [InlineData("new_signal", false, false)]
    [InlineData("weekly_summary", null, true)]
    [InlineData("api_token_expiry", null, true)]
    [InlineData("telegram_test", null, true)]
    [InlineData("unknown", null, false)]
    [InlineData("unknown", true, false)]
    public void EffectivePreference_UsesCatalogDefaultsAndRejectsUnknownKinds(string kind, bool? saved, bool expected) =>
        Assert.Equal(expected, TelegramIntegrationService.IsNotificationEnabled(kind, saved));

    [Fact]
    public void ApiTokenExpiryWarning_UsesOneStableEventAndNoSecretValue()
    {
        var now = new DateTimeOffset(2026, 9, 9, 10, 0, 0, TimeSpan.Zero);
        var tokenId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");

        Assert.True(TelegramDeliveryWorker.IsExpiryWarningDue(now.AddDays(14), now));
        Assert.False(TelegramDeliveryWorker.IsExpiryWarningDue(now, now));
        Assert.False(TelegramDeliveryWorker.IsExpiryWarningDue(now.AddDays(14).AddTicks(1), now));
        Assert.Equal("api-token-expiry:112233445566778899aabbccddeeff00", TelegramDeliveryWorker.ExpiryEventKey(tokenId));

        var message = TelegramDeliveryWorker.ExpiryMessage("Rapor istemcisi", now.AddDays(7));
        Assert.Contains("Rapor istemcisi", message, StringComparison.Ordinal);
        Assert.Contains("16.09.2026 10:00 UTC", message, StringComparison.Ordinal);
        Assert.Contains("yeni anahtarı oluşturup istemciyi geçirdikten sonra eski anahtarı kaldırın", message, StringComparison.Ordinal);
        Assert.DoesNotContain("alp_", message, StringComparison.Ordinal);
        Assert.True(NotificationPreferenceKeys.Defaults[NotificationPreferenceKeys.ApiTokenExpiry]);
    }

    [Fact]
    public void Notification_screen_uses_catalog_defaults_instead_of_copying_boolean_values()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "Notifications.razor"));

        Assert.Contains(": NotificationPreferenceKeys.Defaults[item.Key]", source, StringComparison.Ordinal);
        Assert.DoesNotContain("özeti\", false)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("özeti\", true)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Notification_screen_is_read_only_without_workspace_management_permission()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "Notifications.razor"));

        Assert.Contains("canManage = WorkspaceRolePermissions.CanManage(execution.Role);", source, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!canManage)\"", source, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(saving || !canManage)\"", source, StringComparison.Ordinal);
        Assert.Contains("if (execution is null || !canManage) return;", source, StringComparison.Ordinal);
        Assert.Contains("Salt okunur bildirim görünümü", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Notification_screen_does_not_show_unsaved_quiet_hours_as_active()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "Notifications.razor"));

        Assert.Contains("private TimeOnly? quietStart, quietEnd;", source, StringComparison.Ordinal);
        Assert.Contains("quietStart = schedule.QuietHoursStart;", source, StringComparison.Ordinal);
        Assert.Contains("quietEnd = schedule.QuietHoursEnd;", source, StringComparison.Ordinal);
        Assert.Contains("Sessiz saat istemiyorsanız iki saat alanını da boş bırakın.", source, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Alpheon.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Alpheon repo kökü bulunamadı.");
    }
}
