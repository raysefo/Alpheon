using System.Net;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class TelegramSendResponseTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("broken")]
    [InlineData("{\"ok\":true}")]
    [InlineData("{\"ok\":\"true\",\"result\":{\"message_id\":1}}")]
    [InlineData("{\"ok\":true,\"result\":{\"message_id\":\"wrong\"}}")]
    [InlineData("{\"ok\":true,\"result\":{\"message_id\":0}}")]
    public void HttpSuccessWithoutValidAcknowledgment_IsNotDelivered(string body)
    {
        var result = TelegramIntegrationService.ParseSendResponse(body, HttpStatusCode.OK);
        Assert.False(result.Succeeded);
        Assert.Null(result.MessageId);
        Assert.Equal("invalid_response", result.ErrorCode);
    }

    [Fact]
    public void ProviderFailure_PreservesSafeCodeWithoutDescription()
    {
        var result = TelegramIntegrationService.ParseSendResponse("{\"ok\":false,\"error_code\":429,\"description\":\"secret chat\"}", HttpStatusCode.OK);
        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.TooManyRequests, result.StatusCode);
        Assert.Equal("telegram_429", result.ErrorCode);
    }

    [Fact]
    public void ValidAcknowledgment_ContainsMessageIdentity()
    {
        var result = TelegramIntegrationService.ParseSendResponse("{\"ok\":true,\"result\":{\"message_id\":42}}", HttpStatusCode.OK);
        Assert.True(result.Succeeded);
        Assert.Equal("42", result.MessageId);
    }
}
