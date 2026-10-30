namespace Alpheon.Tests;

public sealed class SettingsErrorDisclosureTests
{
    [Fact]
    public void IntegrationSettingsDoNotRenderRawExceptionMessages()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "Settings.razor"));

        Assert.DoesNotContain("= ex.Message", source, StringComparison.Ordinal);
        Assert.DoesNotContain("= exception.Message", source, StringComparison.Ordinal);
        Assert.Contains("@inject ILogger<Settings> Logger", source, StringComparison.Ordinal);
        Assert.Contains("Telegram işlemi tamamlanamadı", source, StringComparison.Ordinal);
        Assert.Contains("API anahtarı oluşturulamadı", source, StringComparison.Ordinal);
        Assert.DoesNotContain("status.LastErrorCode ??", source, StringComparison.Ordinal);
        Assert.Contains("@TelegramFailureLabel(status.LastErrorCode)", source, StringComparison.Ordinal);
        Assert.Contains("Bot sohbet erişimini kaybetti. Hesabı yeniden bağlayın.", source, StringComparison.Ordinal);
        Assert.Contains("Bir süre sonra test mesajı gönderin.", source, StringComparison.Ordinal);
        Assert.Contains("Test mesajı teslimat kuyruğuna alındı. Bir süre sonra durumu yenileyin.", source, StringComparison.Ordinal);
        Assert.Contains("await Telegram.QueueTestAsync", source, StringComparison.Ordinal);
        var confirmFlow = source[
            source.IndexOf("private async Task ConfirmAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async Task TestAsync()", StringComparison.Ordinal)];
        Assert.Contains("Telegram hesabı bağlandı. Test mesajı teslimat kuyruğuna alındı.", confirmFlow, StringComparison.Ordinal);
        Assert.Contains("Telegram hesabı bağlandı ancak test mesajı hazırlanamadı.", confirmFlow, StringComparison.Ordinal);
        Assert.True(
            confirmFlow.IndexOf("await Telegram.ConfirmAsync", StringComparison.Ordinal) <
            confirmFlow.IndexOf("await Telegram.QueueTestAsync", StringComparison.Ordinal));
        var testFlow = source[
            source.IndexOf("private async Task TestAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async Task DisconnectAsync()", StringComparison.Ordinal)];
        Assert.DoesNotContain("LoadStatusAsync", testFlow, StringComparison.Ordinal);
        var pollingFlow = source[
            source.IndexOf("private async Task PollAsync", StringComparison.Ordinal)..
            source.IndexOf("private async Task RunAsync", StringComparison.Ordinal)];
        Assert.Contains("link.ExpiresAt <= DateTimeOffset.UtcNow", pollingFlow, StringComparison.Ordinal);
        Assert.Contains("link = null;", pollingFlow, StringComparison.Ordinal);
        Assert.Contains("Telegram eşleştirme bağlantısının süresi doldu. Yeni bir bağlantı oluşturun.", pollingFlow, StringComparison.Ordinal);
        Assert.Contains("Telegram bağlantı durumu otomatik yenilenemedi. Durumu yenileyip tekrar deneyin.", pollingFlow, StringComparison.Ordinal);
        Assert.Contains("Logger.LogWarning(exception", pollingFlow, StringComparison.Ordinal);
        var refreshFlow = source[
            source.IndexOf("private async Task RefreshAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async Task LoadTradingViewAsync()", StringComparison.Ordinal)];
        Assert.Contains("link.ExpiresAt <= DateTimeOffset.UtcNow", refreshFlow, StringComparison.Ordinal);
        Assert.Contains("status?.RequiresConfirmation != true", refreshFlow, StringComparison.Ordinal);
        Assert.Contains("link = null;", refreshFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("Telegram.ProcessPendingDeliveriesAsync", source, StringComparison.Ordinal);
        Assert.Contains("private bool CanManageWorkspace =>", source, StringComparison.Ordinal);
        Assert.Contains("Telegram bağlantısını yalnız çalışma alanı sahibi veya yöneticisi değiştirebilir.", source, StringComparison.Ordinal);
        Assert.Contains("disabled=\"@(!CanManageWorkspace || busy)\"", source, StringComparison.Ordinal);
        Assert.Equal(4, source.Split("if (execution is null || !CanManageWorkspace) return;", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void TelegramTestShowsTheQueuedDeliveryResultInsteadOfInferringFromConnectionHealth()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "Settings.razor"));

        Assert.Contains("testDeliveryId = await Telegram.QueueTestAsync", source, StringComparison.Ordinal);
        Assert.Contains("Telegram.GetTestDeliveryStatusAsync", source, StringComparison.Ordinal);
        Assert.Contains("TelegramDeliveryState.Delivered =>", source, StringComparison.Ordinal);
        Assert.Contains("Son test mesajı Telegram tarafından kabul edildi", source, StringComparison.Ordinal);
        Assert.Contains("Son test mesajı henüz teslim edilmedi", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Test mesajı gönderildi", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OperationalPagesDoNotRenderRawExceptionMessages()
    {
        var root = FindRepositoryRoot();
        string[] pages = ["Activity", "Notifications", "Reports", "SystemHealth", "Team", "Universe"];

        foreach (var page in pages)
        {
            var source = File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", page + ".razor"));
            Assert.DoesNotContain("= ex.Message", source, StringComparison.Ordinal);
            Assert.DoesNotContain("= exception.Message", source, StringComparison.Ordinal);
            Assert.Contains($"@inject ILogger<{page}> Logger", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StrategyLabOnlyShowsRawMessagesForExpectedCustomerErrors()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "StrategyLab.razor"));

        Assert.Contains("@inject ILogger<StrategyLab> Logger", source, StringComparison.Ordinal);
        Assert.Equal(9, source.Split("catch (Exception ex) when", StringSplitOptions.None).Length - 1);
        Assert.Equal(9, source.Split("Logger.LogError(ex", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("catch (Exception ex) { succeeded = false; message = ex.Message; }", source, StringComparison.Ordinal);
        Assert.Contains("Paper çalışma oluşturulamadı. Emir gönderilmedi", source, StringComparison.Ordinal);
        Assert.Contains("Sistem Sağlığı ekranından deployment durumlarını hemen kontrol edin", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PaperEngineOnlyShowsRawMessagesForExpectedCustomerErrors()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "Alpheon.Web", "Components", "Pages", "Onboarding.razor"));

        Assert.Contains("@inject ILogger<Onboarding> Logger", source, StringComparison.Ordinal);
        Assert.Equal(1, source.Split("catch (Exception exception) when", StringSplitOptions.None).Length - 1);
        Assert.Equal(3, source.Split("Logger.LogError(exception", StringSplitOptions.None).Length - 1);
        Assert.Contains("Acil durdurma sonucu doğrulanamadı", source, StringComparison.Ordinal);
        Assert.Contains("Durumu yeniden oku", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PythonEngineCommandsDoNotReturnInternalInvalidOperationDetails()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Infrastructure", "Engine", "PythonEngineClient.cs"));

        Assert.DoesNotContain("ex is InvalidOperationException ? ex.Message", source, StringComparison.Ordinal);
        Assert.Contains("Motor işlemi şu anda tamamlanamadı. Paper motoru durumunu kontrol edip tekrar deneyin.", source, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Alpheon.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Alpheon repo kökü bulunamadı.");
    }
}
