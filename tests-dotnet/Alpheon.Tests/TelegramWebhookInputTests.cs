using System.Text;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class TelegramWebhookInputTests
{
    [Fact]
    public async Task Reader_AcceptsExactByteLimitAndLeavesStreamOpen()
    {
        var text = new string('ü', 32768);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        Assert.Equal(text, await TelegramWebhookPayloadReader.ReadAsync(stream));
        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task Reader_StopsBeforeReadingUnboundedBody()
    {
        using var stream = new MemoryStream(new byte[1_000_000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => TelegramWebhookPayloadReader.ReadAsync(stream));
        Assert.Equal(TelegramWebhookPayloadReader.MaximumBytes + 1, stream.Position);
    }

    [Fact]
    public async Task Reader_RespectsCancellation()
    {
        using var stream = new MemoryStream(new byte[100]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TelegramWebhookPayloadReader.ReadAsync(stream, cancellation.Token));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"message\":1}")]
    [InlineData("{\"message\":{\"chat\":null}}")]
    [InlineData("{\"message\":{\"chat\":{},\"from\":{}}}")]
    [InlineData("{\"message\":{\"chat\":{\"type\":\"private\",\"id\":\"wrong\"},\"from\":{\"id\":1}}}")]
    public void ParseStart_RejectsUnexpectedJsonShapesWithoutThrowing(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        Assert.Null(TelegramIntegrationService.ParseStart(document.RootElement));
    }
}
