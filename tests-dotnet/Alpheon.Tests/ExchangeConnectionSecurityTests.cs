using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class ExchangeConnectionSecurityTests
{
    [Fact]
    public void BinanceSignatureIsDeterministicLowercaseHmacSha256()
    {
        var signature = ExchangeConnectionService.CreateSignature(
            "test-secret",
            "recvWindow=5000&timestamp=1660000000000");

        Assert.Equal("b0bafaa3354d80ce811ccac174e882c783287ca86d9e638b43ff2a76c19918fb", signature);
        Assert.DoesNotContain(signature, char.IsUpper);
    }
}
