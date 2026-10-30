using Alpheon.Contracts;

namespace Alpheon.Application;

public sealed class MarketFlowStartException(string code, string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    public string Code { get; } = code;
}

public sealed class MarketFlowRecordingException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public sealed record MarketFlowRecordingExport(Stream Content, string DownloadName);

public interface IMarketFlowService : IAsyncDisposable
{
    MarketFlowSnapshot Snapshot { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StartAsync(string symbol, CancellationToken cancellationToken = default);
    Task StopAsync();
    Task<IReadOnlyList<MarketFlowRecording>> ListAsync(CancellationToken cancellationToken = default);
    Task LoadAsync(string recordingId, CancellationToken cancellationToken = default);
    Task UpdateRecordingAsync(string recordingId, string name, string note, string? revision, CancellationToken cancellationToken = default);
    Task DeleteRecordingAsync(string recordingId, string? revision, CancellationToken cancellationToken = default);
    Task<MarketFlowRecordingExport> ExportRecordingAsync(string recordingId, CancellationToken cancellationToken = default);
    Task<MarketFlowBookmarks> GetBookmarksAsync(string recordingId, CancellationToken cancellationToken = default);
    Task<MarketFlowBookmarks> SaveBookmarkAsync(string recordingId, Guid? bookmarkId, long time, string title, string note, string? revision, CancellationToken cancellationToken = default);
    Task<MarketFlowBookmarks> DeleteBookmarkAsync(string recordingId, Guid bookmarkId, string? revision, CancellationToken cancellationToken = default);
}

public static class MarketFlowSymbols
{
    public static IReadOnlyList<string> Supported { get; } = Array.AsReadOnly(new[] { "BTCUSDT", "ETHUSDT", "SOLUSDT" });
    public static bool IsSupported(string? symbol) => symbol is "BTCUSDT" or "ETHUSDT" or "SOLUSDT";
}
