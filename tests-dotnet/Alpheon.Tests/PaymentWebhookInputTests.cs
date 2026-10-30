using System.Text;
using Alpheon.Web.Payments;

namespace Alpheon.Tests;

public sealed class PaymentWebhookInputTests
{
    [Fact]
    public async Task BodyReaderEnforcesActualByteLimitAndStrictUtf8()
    {
        const int limit = 32;
        await using var exact = new MemoryStream(Encoding.UTF8.GetBytes(new string('a', limit)));
        Assert.Equal(new string('a', limit),
            await PaymentEndpoints.ReadUtf8BodyAsync(exact, limit, CancellationToken.None));

        await using var oversized = new MemoryStream(Encoding.UTF8.GetBytes(new string('b', limit + 1)));
        Assert.Null(await PaymentEndpoints.ReadUtf8BodyAsync(oversized, limit, CancellationToken.None));

        await using var invalidUtf8 = new MemoryStream([0xC3, 0x28]);
        Assert.Null(await PaymentEndpoints.ReadUtf8BodyAsync(invalidUtf8, limit, CancellationToken.None));
    }
}
