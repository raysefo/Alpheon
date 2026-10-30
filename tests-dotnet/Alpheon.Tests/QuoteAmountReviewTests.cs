using System.Text.Json;
using System.Text.Json.Nodes;
using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class QuoteAmountReviewTests
{
    private static JsonObject Config() => new()
    {
        ["quote_asset"] = "BTC", ["signal_timeframe"] = "1h",
        ["initial_capital"] = 0.1m, ["min_quote_volume"] = 0.05m,
        ["quote_amounts_review_hash"] = QuoteAmountReview.Calculate("BTC", "1h", 0.1m, 0.05m)
    };

    [Fact]
    public void MatchingReview_IsAccepted()
    {
        using var document = JsonDocument.Parse(Config().ToJsonString());
        QuoteAmountReview.Validate(document.RootElement);
        Assert.Equal(QuoteAmountReview.Calculate("BTC", "1h", 0.1m, 0.05m), QuoteAmountReview.Calculate(" btc ", "1H", 0.100m, 0.0500m));
    }

    [Theory]
    [InlineData("quote_asset")]
    [InlineData("signal_timeframe")]
    [InlineData("initial_capital")]
    [InlineData("min_quote_volume")]
    [InlineData("quote_amounts_review_hash")]
    public void ChangedOrMissingReview_IsRejected(string field)
    {
        var config = Config();
        switch (field)
        {
            case "quote_asset": config[field] = "TRY"; break;
            case "signal_timeframe": config[field] = "4h"; break;
            case "initial_capital": config[field] = 1m; break;
            case "min_quote_volume": config[field] = 1m; break;
            default: config.Remove(field); break;
        }
        using var document = JsonDocument.Parse(config.ToJsonString());
        Assert.Throws<ArgumentException>(() => QuoteAmountReview.Validate(document.RootElement));
    }
}
