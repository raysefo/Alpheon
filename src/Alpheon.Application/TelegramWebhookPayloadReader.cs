using System.Text;

namespace Alpheon.Application;

public static class TelegramWebhookPayloadReader
{
    public const int MaximumBytes = 65_536;

    public static async Task<string> ReadAsync(Stream body, CancellationToken cancellationToken = default)
    {
        // Content-Length can be absent or inaccurate; reject after at most limit + 1 bytes.
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var remaining = MaximumBytes + 1 - (int)buffer.Length;
            var read = await body.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, remaining)), cancellationToken);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaximumBytes)
                throw new InvalidDataException("Telegram webhook verisi boyut sınırını aşıyor.");
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
