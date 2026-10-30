using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Contracts;
using Microsoft.Extensions.Logging;

namespace Alpheon.Infrastructure.Services;

public sealed partial class MarketFlowService
{
    private readonly Dictionary<string, (long Bytes, long Modified, MarketFlowRecording Value)> recordingCache = new();
    private const int MaxMetadataBytes = 512 * 1024;
    private sealed record RecordingMetadata(string Name, string Note, string? Revision, bool Healthy = true, IReadOnlyList<MarketFlowBookmark>? Bookmarks = null);

    private static string RecordingPath(string directory, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var guid)) throw new MarketFlowRecordingException("not_found", "Kayıt bulunamadı. Listeyi yenileyin.");
        return Path.Combine(directory, guid.ToString("N") + ".jsonl");
    }

    private static string MetadataPath(string path) => Path.ChangeExtension(path, ".meta.json");
    private static bool IsSharingViolation(IOException error) => (error.HResult & 0xffff) is 32 or 33;
    private static FileStream OpenRecording(string path, FileShare share)
    {
        try { return new(path, FileMode.Open, FileAccess.Read, share, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan); }
        catch (FileNotFoundException) { throw new MarketFlowRecordingException("not_found", "Kayıt bulunamadı. Listeyi yenileyin."); }
        catch (DirectoryNotFoundException) { throw new MarketFlowRecordingException("not_found", "Kayıt bulunamadı. Listeyi yenileyin."); }
        catch (IOException error) when (IsSharingViolation(error)) { throw new MarketFlowRecordingException("in_use", "Kayıt kullanımda. Canlı kaydı veya indirmeyi durdurup yeniden deneyin."); }
    }

    private static async Task<RecordingMetadata> ReadMetadataAsync(string path, CancellationToken token)
    {
        var file = new FileInfo(MetadataPath(path));
        if (!file.Exists) return new("", "", null);
        if (file.Length > MaxMetadataBytes) return new("", "", $"invalid-{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}", false);
        var bytes = await File.ReadAllBytesAsync(file.FullName, token);
        try
        {
            var value = JsonSerializer.Deserialize<RecordingMetadata>(bytes, Json);
            if (value is null || value.Name is null || value.Note is null || value.Name.Length > 80 || value.Note.Length > 2000 || !Guid.TryParseExact(value.Revision, "N", out _) || !ValidBookmarks(value.Bookmarks)) throw new JsonException();
            return value with { Healthy = true };
        }
        catch (JsonException) { return new("", "", "invalid-" + Convert.ToHexStringLower(SHA256.HashData(bytes)), false); }
    }

    private static MarketFlowRecording Describe(FileInfo file, ParsedRecording parsed) => new(Path.GetFileNameWithoutExtension(file.Name),
        parsed.StartedAt ?? new DateTimeOffset(file.CreationTimeUtc), file.Length, parsed.Accumulator.Symbol, parsed.Accumulator.TickSize,
        Duration: parsed.StartedAt is { } start && parsed.EndedAt is { } end ? end - start : null,
        Events: parsed.Accumulator.Count, Gaps: parsed.Accumulator.Gaps, DepthGaps: parsed.Depth?.Gaps ?? 0,
        Integrity: parsed.Accumulator.Gaps > 0 || parsed.Depth?.Gaps > 0 ? "gaps" : "verified");

    private async Task<MarketFlowRecording> InspectRecordingAsync(FileInfo file, CancellationToken token)
    {
        MarketFlowRecording result;
        if (recordingCache.TryGetValue(file.FullName, out var cached) && cached.Bytes == file.Length && cached.Modified == file.LastWriteTimeUtc.Ticks)
            result = cached.Value;
        else
        {
            result = new(Path.GetFileNameWithoutExtension(file.Name), new DateTimeOffset(file.CreationTimeUtc), file.Length, "", 0, Integrity: "invalid");
            try
            {
                using var input = OpenRecording(file.FullName, FileShare.Read);
                if (input.Length > MaxBytes + 512_000) throw new InvalidDataException();
                result = Describe(file, await ReadRecordingAsync(input, token));
            }
            catch (MarketFlowRecordingException error) when (error.Code == "in_use")
            {
                result = result with { Integrity = "in_use" };
                // Read only the flushed header while another circuit is writing the journal.
                try
                {
                    using var input = OpenRecording(file.FullName, FileShare.ReadWrite);
                    using var reader = new StreamReader(input);
                    var line = await reader.ReadLineAsync(token);
                    if (line is null || line.Length > 8192) throw new InvalidDataException();
                    using var header = JsonDocument.Parse(line); var (symbol, tick) = Header(header.RootElement);
                    result = result with { Symbol = symbol, TickSize = tick };
                }
                catch (Exception error2) when (error2 is IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or UnauthorizedAccessException) { }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException or UnauthorizedAccessException)
            { result = result with { Integrity = error is UnauthorizedAccessException ? "unavailable" : "invalid" }; }
            if (result.Integrity is "verified" or "gaps" or "invalid")
            {
                if (recordingCache.Count >= 20) recordingCache.Clear();
                recordingCache[file.FullName] = (file.Length, file.LastWriteTimeUtc.Ticks, result);
            }
        }
        try
        {
            var metadata = await ReadMetadataAsync(file.FullName, token);
            return result with { Name = metadata.Name, Note = metadata.Note, Revision = metadata.Revision, MetadataHealthy = metadata.Healthy, BookmarkCount = metadata.Bookmarks?.Count ?? 0 };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return result with { MetadataHealthy = false }; }
    }

    public async Task UpdateRecordingAsync(string recordingId, string name, string note, string? revision, CancellationToken cancellationToken = default)
    {
        name = (name ?? "").Trim(); note = (note ?? "").Replace("\r\n", "\n").Trim();
        if (name.Length > 80 || note.Length > 2000 || name.Any(char.IsControl) || note.Any(c => char.IsControl(c) && c is not ('\n' or '\t')))
            throw new MarketFlowRecordingException("validation", "Ad en çok 80, not en çok 2.000 karakter olmalı. Geçersiz kontrol karakterlerini kaldırın.");
        await operations.WaitAsync(cancellationToken);
        var accessChecked = false;
        try
        {
            var path = RecordingPath(await DirectoryAsync(cancellationToken), recordingId);
            accessChecked = true;
            using var guard = OpenRecording(path, FileShare.None);
            var current = await ReadMetadataAsync(path, cancellationToken);
            if (current.Revision != revision) throw new MarketFlowRecordingException("stale", "Bu kayıt başka pencerede değişti. Taslağı kapatıp güncel kaydı yeniden açın.");
            await WriteMetadataAsync(path, current with { Name = name, Note = note, Revision = Guid.NewGuid().ToString("N"), Healthy = true }, cancellationToken);
        }
        catch (Exception error) when (accessChecked && error is IOException or UnauthorizedAccessException) { throw new MarketFlowRecordingException("storage", "Ad ve not kaydedilemedi. Kayıt alanının erişimini ve boş alanı kontrol edin."); }
        finally { operations.Release(); }
    }

    public async Task DeleteRecordingAsync(string recordingId, string? revision, CancellationToken cancellationToken = default)
    {
        await operations.WaitAsync(cancellationToken);
        string? stagedMetadata = null, metadataPath = null;
        var removed = false; var accessChecked = false;
        try
        {
            var path = RecordingPath(await DirectoryAsync(cancellationToken), recordingId);
            accessChecked = true;
            using var guard = OpenRecording(path, FileShare.Delete);
            var current = await ReadMetadataAsync(path, cancellationToken);
            if (current.Revision != revision) throw new MarketFlowRecordingException("stale", "Bu kayıt başka pencerede değişti. Listeyi yenileyip silmeyi yeniden onaylayın.");
            cancellationToken.ThrowIfCancellationRequested();
            metadataPath = MetadataPath(path);
            if (File.Exists(metadataPath))
            {
                stagedMetadata = metadataPath + "." + Guid.NewGuid().ToString("N") + ".delete";
                File.Move(metadataPath, stagedMetadata);
            }
            File.Delete(path); removed = true; recordingCache.Remove(path);
            lock (sync)
            {
                if (this.recordingId == recordingId) { accumulator = new(); depth = null; depthState = "unavailable"; received = null; this.recordingId = null; state = "idle"; message = "Kayıt silindi. Yeni bir oturum açabilirsiniz."; healthy = true; }
            }
        }
        catch (Exception error) when (accessChecked && error is IOException or UnauthorizedAccessException) { throw new MarketFlowRecordingException("storage", "Kayıt silinemedi. Kayıt alanının erişimini kontrol edip yeniden deneyin."); }
        finally
        {
            try
            {
                if (stagedMetadata is not null)
                {
                    if (removed) DeleteTemporary(stagedMetadata);
                    else File.Move(stagedMetadata, metadataPath!);
                }
            }
            finally { operations.Release(); }
        }
    }

    public async Task<MarketFlowRecordingExport> ExportRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        await operations.WaitAsync(cancellationToken);
        FileStream? bundle = null;
        try
        {
            var path = RecordingPath(await DirectoryAsync(cancellationToken), recordingId);
            using var source = OpenRecording(path, FileShare.Read);
            if (source.Length > MaxBytes + 512_000) throw new InvalidDataException();
            var parsed = await ReadRecordingAsync(source, cancellationToken);
            var info = Describe(new FileInfo(path), parsed);
            var metadata = await ReadMetadataAsync(path, cancellationToken);
            if (!metadata.Healthy) throw new MarketFlowRecordingException("metadata_invalid", "Oturumun ad ve not bilgisi doğrulanamadı. Önce bilgileri düzenleyip kaydedin.");
            ValidateBookmarkTimes(metadata, BookmarkTimes(parsed));
            info = info with { Name = metadata.Name, Note = metadata.Note, Revision = metadata.Revision, BookmarkCount = metadata.Bookmarks?.Count ?? 0 };
            source.Position = 0;
            var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(source, cancellationToken));
            source.Position = 0;
            bundle = new FileStream(Path.Combine(Path.GetTempPath(), "alpheon-recording-" + Guid.NewGuid().ToString("N") + ".zip"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            using (var archive = new ZipArchive(bundle, ZipArchiveMode.Create, leaveOpen: true))
            {
                await using (var entry = archive.CreateEntry(recordingId + ".jsonl", CompressionLevel.Fastest).Open()) await source.CopyToAsync(entry, cancellationToken);
                await using (var entry = archive.CreateEntry("oturum.json", CompressionLevel.Fastest).Open())
                    await JsonSerializer.SerializeAsync(entry, new { formatVersion = 1, recording = info, bookmarks = metadata.Bookmarks ?? [], sha256 = checksum }, Json, cancellationToken);
            }
            bundle.Position = 0;
            return new(bundle, $"alpheon-{info.Symbol}-{info.CreatedAt:yyyyMMdd-HHmmss}-{recordingId[..8]}.zip");
        }
        catch (MarketFlowRecordingException) { if (bundle is not null) await bundle.DisposeAsync(); throw; }
        catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException)
        { if (bundle is not null) await bundle.DisposeAsync(); throw new MarketFlowRecordingException("invalid", "Kayıt bütünlüğü doğrulanamadı. Bu oturum dışa aktarılamaz."); }
        catch { if (bundle is not null) await bundle.DisposeAsync(); throw; }
        finally { operations.Release(); }
    }

    private void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { logger?.LogWarning("Kayıt yönetimi geçici dosyası temizlenemedi. Failure: {Failure}", error.GetType().Name); }
    }
}
