using Alpheon.Application;
using Alpheon.Contracts;
using System.Text.Json;

namespace Alpheon.Infrastructure.Services;

public sealed partial class MarketFlowService
{
    private static bool ValidBookmarkText(string? title, string? note) => title is { Length: >= 1 and <= 80 } && note is { Length: <= 1000 }
        && !title.Any(char.IsControl) && !note.Any(c => char.IsControl(c) && c is not ('\n' or '\t'));
    private static bool ValidBookmarks(IReadOnlyList<MarketFlowBookmark>? items) => items is null || items.Count <= 50
        && items.All(x => x is not null && x.Id != Guid.Empty && x.Time >= 0 && x.Time % 5 == 0 && ValidBookmarkText(x.Title, x.Note))
        && items.Select(x => x.Id).Distinct().Count() == items.Count && items.Select(x => x.Time).Distinct().Count() == items.Count;

    private static HashSet<long> BookmarkTimes(ParsedRecording parsed)
    {
        var (candles, _) = parsed.Accumulator.Build();
        // Replay requires three source bars. Never move an early bookmark to another bar.
        return candles.Skip(2).Select(x => x.Timestamp.ToUnixTimeSeconds()).ToHashSet();
    }
    private static void ValidateBookmarkTimes(RecordingMetadata metadata, HashSet<long> times)
    {
        if (!metadata.Healthy || metadata.Bookmarks?.Any(x => !times.Contains(x.Time)) == true)
            throw new MarketFlowRecordingException("metadata_invalid", "Yer imi bilgileri bu kayıtla eşleşmiyor. Kaydı yeniden açıp dosya bütünlüğünü kontrol edin.");
    }
    private static MarketFlowBookmarks BookmarkState(string recordingId, RecordingMetadata metadata) => new(recordingId, metadata.Revision,
        (metadata.Bookmarks ?? []).OrderBy(x => x.Time).ToArray());
    private async Task WriteMetadataAsync(string path, RecordingMetadata metadata, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(metadata, Json);
        if (bytes.Length > MaxMetadataBytes) throw new MarketFlowRecordingException("metadata_limit", "Oturum bilgileri boyut sınırına ulaştı. Notları kısaltın.");
        var temporary = MetadataPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, MetadataPath(path), overwrite: true);
        }
        finally { DeleteTemporary(temporary); }
    }
    private static async Task<HashSet<long>> ReadBookmarkTimesAsync(Stream source, CancellationToken token)
    {
        if (source.Length > MaxBytes + 512_000) throw new InvalidDataException();
        return BookmarkTimes(await ReadRecordingAsync(source, token));
    }

    public Task<MarketFlowBookmarks> GetBookmarksAsync(string recordingId, CancellationToken cancellationToken = default) =>
        AccessBookmarksAsync(recordingId, null, null, cancellationToken);

    public Task<MarketFlowBookmarks> SaveBookmarkAsync(string recordingId, Guid? bookmarkId, long time, string title, string note, string? revision, CancellationToken cancellationToken = default)
    {
        title = (title ?? "").Trim(); note = (note ?? "").Replace("\r\n", "\n").Trim();
        if (!ValidBookmarkText(title, note)) throw new MarketFlowRecordingException("validation", "Yer imi adı 1–80, not en çok 1.000 karakter olmalı; kontrol karakterlerini kaldırın.");
        return AccessBookmarksAsync(recordingId, revision, (current, times) =>
        {
            if (!times.Contains(time)) throw new MarketFlowRecordingException("invalid_time", "Bu an kayıtlı Replay mumlarında bulunamadı. Kaydı yeniden açıp bir kaynak mumu seçin.");
            var items = (current.Bookmarks ?? []).ToList();
            if (bookmarkId is { } id)
            {
                var index = items.FindIndex(x => x.Id == id);
                if (index < 0 || items[index].Time != time) throw new MarketFlowRecordingException("stale", "Yer imi değişti veya kaldırıldı. Listeyi yenileyip yeniden açın.");
                items[index] = new(id, time, title, note);
            }
            else
            {
                if (items.Any(x => x.Time == time)) throw new MarketFlowRecordingException("duplicate_time", "Bu anda zaten bir yer imi var. Listedeki yer imini düzenleyin.");
                if (items.Count >= 50) throw new MarketFlowRecordingException("bookmark_limit", "Bu oturumda en çok 50 yer imi saklanabilir. Yeni bir işaret için eski bir yer imini kaldırın.");
                items.Add(new(Guid.NewGuid(), time, title, note));
            }
            return current with { Bookmarks = items.OrderBy(x => x.Time).ToArray(), Revision = Guid.NewGuid().ToString("N") };
        }, cancellationToken);
    }

    public Task<MarketFlowBookmarks> DeleteBookmarkAsync(string recordingId, Guid bookmarkId, string? revision, CancellationToken cancellationToken = default) =>
        AccessBookmarksAsync(recordingId, revision, (current, _) =>
        {
            var items = current.Bookmarks ?? [];
            if (!items.Any(x => x.Id == bookmarkId)) throw new MarketFlowRecordingException("stale", "Yer imi zaten kaldırılmış veya değişmiş. Listeyi yenileyin.");
            return current with { Bookmarks = items.Where(x => x.Id != bookmarkId).ToArray(), Revision = Guid.NewGuid().ToString("N") };
        }, cancellationToken);

    private async Task<MarketFlowBookmarks> AccessBookmarksAsync(string recordingId, string? revision,
        Func<RecordingMetadata, HashSet<long>, RecordingMetadata>? change, CancellationToken token)
    {
        await operations.WaitAsync(token);
        var accessChecked = false;
        try
        {
            var path = RecordingPath(await DirectoryAsync(token), recordingId); accessChecked = true;
            using var source = OpenRecording(path, change is null ? FileShare.Read : FileShare.None);
            var times = await ReadBookmarkTimesAsync(source, token);
            var current = await ReadMetadataAsync(path, token);
            ValidateBookmarkTimes(current, times);
            if (change is null) return BookmarkState(recordingId, current);
            if (current.Revision != revision) throw new MarketFlowRecordingException("stale", "Bu oturum başka pencerede değişti. Taslağı kapatıp yer imi listesini yenileyin.");
            var next = change(current, times);
            await WriteMetadataAsync(path, next, token);
            return BookmarkState(recordingId, next);
        }
        catch (MarketFlowRecordingException) { throw; }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        { throw new MarketFlowRecordingException("invalid", "Kayıt bütünlüğü doğrulanamadı. Bu oturumun yer imleri kullanılamaz."); }
        catch (Exception error) when (accessChecked && error is IOException or UnauthorizedAccessException)
        { throw new MarketFlowRecordingException("storage", "Yer imi işlemi tamamlanamadı. Kayıt alanının erişimini ve boş alanı kontrol edin."); }
        finally { operations.Release(); }
    }
}
