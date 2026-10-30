using Alpheon.Application;
using Alpheon.Contracts;
using Microsoft.AspNetCore.Components;

namespace Alpheon.Web.Components.Pages;

public partial class MarketFlow
{
    private MarketFlowBookmarks? chartBookmarks;
    private bool loadingBookmarks;
    private DateTimeOffset nextBookmarkLoad;
    private bool BookmarksReady => snapshot.RecordingId is not null && snapshot.RecordingHealthy && snapshot.State is "stopped" or "recorded";

    private async Task LoadBookmarks()
    {
        if (loadingBookmarks || !BookmarksReady || DateTimeOffset.UtcNow < nextBookmarkLoad) return;
        loadingBookmarks = true;
        try { _ = await BookmarkAction((id) => FlowService.GetBookmarksAsync(id, lifetime.Token), "list", "Yer imleri yenilendi."); }
        finally { loadingBookmarks = false; }
    }
    private Task<Components.ChartBookmarkResult> ReloadChartBookmarks() => BookmarkAction(id => FlowService.GetBookmarksAsync(id, lifetime.Token), "list", "Yer imleri yenilendi.");
    private Task<Components.ChartBookmarkResult> SaveChartBookmark(Components.ChartBookmarkRequest request) => BookmarkAction(
        id => FlowService.SaveBookmarkAsync(id, request.Id, request.Time, request.Title, request.Note, request.Revision, lifetime.Token), "save", "Yer imi kaydedildi.");
    private Task<Components.ChartBookmarkResult> DeleteChartBookmark(Guid id, string? revision) => BookmarkAction(
        recordingId => FlowService.DeleteBookmarkAsync(recordingId, id, revision, lifetime.Token), "delete", "Yer imi kaldırıldı.");

    private async Task<Components.ChartBookmarkResult> BookmarkAction(Func<string, Task<MarketFlowBookmarks>> action, string operation, string success)
    {
        var recordingId = snapshot.RecordingId;
        if (disposed || !BookmarksReady || recordingId is null) return new(false, "Yer imi kullanmak için canlı kaydı durdurup kayıtlı oturumu açın.", Stale: true);
        try
        {
            var state = await action(recordingId);
            if (disposed || snapshot.RecordingId != recordingId) return new(false, "İncelenen kayıt değişti. Güncel kaydın yer imi listesini kontrol edin.", Stale: true);
            chartBookmarks = state; nextBookmarkLoad = DateTimeOffset.MinValue;
            await InvokeAsync(StateHasChanged);
            return new(true, success, state);
        }
        catch (MarketFlowRecordingException error)
        {
            nextBookmarkLoad = DateTimeOffset.UtcNow.AddSeconds(10);
            return new(false, error.Message, Stale: error.Code is "stale" or "not_found" or "metadata_invalid");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        { return new(false, "İşlem sonucu yer imi listesinden kontrol edilmeli.", UnknownOutcome: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            nextBookmarkLoad = DateTimeOffset.UtcNow.AddSeconds(10);
            Logger.LogWarning("Yer imi işlemi tamamlanamadı. Operation: {Operation}, Failure: {Failure}", operation, error.GetType().Name);
            return new(false, error is UnauthorizedAccessException ? "Çalışma alanı erişimi değişti. Sayfayı yenileyin." : "Yer imi işlemi tamamlanamadı. Bağlantıyı ve kayıt alanını kontrol edip yeniden deneyin.", Stale: error is UnauthorizedAccessException);
        }
    }
}
