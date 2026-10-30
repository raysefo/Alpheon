using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class TestnetOrderPresentationTests
{
    [Fact]
    public void AllOrderStatesHaveCustomerLabels()
    {
        foreach (var state in Enum.GetValues<TestnetOrderState>())
        {
            Assert.NotEqual(state.ToString(), TestnetOrderPresentation.State(state));
            Assert.NotEqual("Kontrol gerekli", TestnetOrderPresentation.State(state));
        }
    }

    [Fact]
    public void UnknownErrorIsNotExposedAsRawProviderText()
    {
        Assert.DoesNotContain("raw-provider-error", TestnetOrderPresentation.Explanation("raw-provider-error"));
        Assert.Equal("", TestnetOrderPresentation.Explanation(null));
        Assert.Contains("yeniden sorgulayacak", TestnetOrderPresentation.Explanation("exchange_timeout"));
    }
}
