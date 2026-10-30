using Alpheon.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Alpheon.Web.Components;

public partial class MarketChart
{
    [Parameter] public bool BookmarksEnabled { get; set; }
    [Parameter] public bool BookmarksReady { get; set; }
    [Parameter] public string? BookmarkRecordingId { get; set; }
    [Parameter] public MarketFlowBookmarks? Bookmarks { get; set; }
    [Parameter] public Func<Task<ChartBookmarkResult>>? ReloadBookmarks { get; set; }
    [Parameter] public Func<ChartBookmarkRequest, Task<ChartBookmarkResult>>? SaveBookmark { get; set; }
    [Parameter] public Func<Guid, string?, Task<ChartBookmarkResult>>? DeleteBookmark { get; set; }
    private bool bookmarkBusy;
    private bool BookmarkScopeValid(string scope, string symbol) => !disposed && !bookmarkBusy && BookmarksEnabled && BookmarksReady &&
        !string.IsNullOrEmpty(DrawingScope) && scope == DrawingScope && symbol == Symbol && !string.IsNullOrEmpty(BookmarkRecordingId);

    [JSInvokable]
    public async Task<ChartBookmarkResult> ReloadChartBookmarks(string scope, string symbol)
    {
        if (!BookmarkScopeValid(scope, symbol) || ReloadBookmarks is null) return new(false, "Grafik değişti veya kayıt kullanılamıyor. Kaydı yeniden açın.", Stale: true);
        bookmarkBusy = true;
        try { return await ReloadBookmarks(); } finally { bookmarkBusy = false; }
    }
    [JSInvokable]
    public async Task<ChartBookmarkResult> SaveChartBookmark(string scope, string symbol, string? id, long time, string title, string note, string? revision)
    {
        if (!BookmarkScopeValid(scope, symbol) || SaveBookmark is null) return new(false, "Grafik değişti veya kayıt kullanılamıyor. Kaydı yeniden açın.", Stale: true);
        Guid? bookmarkId = null;
        if (!string.IsNullOrEmpty(id))
        {
            if (!Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty) return new(false, "Yer imi seçimi geçersiz.", Stale: true);
            bookmarkId = parsed;
        }
        if (time < 0 || time % 5 != 0 || title is null || note is null || title.Length > 80 || note.Length > 1000)
            return new(false, "Geçerli bir kaynak mumu, ad ve not seçin.");
        bookmarkBusy = true;
        try { return await SaveBookmark(new(bookmarkId, time, title, note, revision)); } finally { bookmarkBusy = false; }
    }
    [JSInvokable]
    public async Task<ChartBookmarkResult> DeleteChartBookmark(string scope, string symbol, string id, string? revision)
    {
        if (!BookmarkScopeValid(scope, symbol) || DeleteBookmark is null || !Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty)
            return new(false, "Grafik veya yer imi değişti. Listeyi yenileyin.", Stale: true);
        bookmarkBusy = true;
        try { return await DeleteBookmark(parsed, revision); } finally { bookmarkBusy = false; }
    }
}
