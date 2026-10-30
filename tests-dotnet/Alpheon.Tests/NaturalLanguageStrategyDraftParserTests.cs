using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class NaturalLanguageStrategyDraftParserTests
{
    [Fact]
    public void Parses_supported_turkish_simple_mode_fields_and_non_usdt_pairs()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse(
            "Spot, sadece long. Sinyal 1 saat, rejim 4 saat. İşlem başına risk %0,8; en fazla 3 açık pozisyon. " +
            "Drawdown %7,5, günlük kayıp %1,5, maksimum tutma 48 saat, stop 1,5 ATR, ilk kâr hedefi 2R. BTC/TRY ve ETH-TRY.");

        Assert.True(result.HasChanges);
        Assert.False(result.RequiresReview);
        Assert.Equal(MarketType.Spot, result.MarketType);
        Assert.Equal("1h", result.SignalTimeframe);
        Assert.Equal("4h", result.RegimeTimeframe);
        Assert.Equal(0.8m, result.RiskPercent);
        Assert.Equal(3, result.MaxPositions);
        Assert.True(result.AllowLong);
        Assert.False(result.AllowShort);
        Assert.Equal(7.5m, result.MaxDrawdownPercent);
        Assert.Equal(1.5m, result.DailyLossPercent);
        Assert.Equal(48, result.MaxHoldHours);
        Assert.Equal(1.5m, result.StopAtr);
        Assert.Equal(2m, result.TakeProfitR);
        Assert.Equal(["BTC/TRY", "ETH/TRY"], result.RequestedPairs);
    }

    [Fact]
    public void Spot_short_conflict_is_fail_closed()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("Spot piyasada sadece short, BTC/TRY.");

        Assert.Null(result.AllowLong);
        Assert.False(result.AllowShort);
        Assert.Contains(result.Warnings, item => item.Contains("Spot piyasada SHORT", StringComparison.Ordinal));
    }

    [Fact]
    public void Mixed_quote_pairs_are_not_returned_for_application()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("BTC/TRY ve ETH/USDC ile spot long.");

        Assert.Empty(result.RequestedPairs);
        Assert.Contains(result.Warnings, item => item.Contains("farklı kotasyon", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("İşlem başına risk %3", "risk")]
    [InlineData("En fazla 12 pozisyon", "pozisyon")]
    [InlineData("Drawdown %8", "drawdown")]
    [InlineData("Maksimum tutma 36 saat", "tutma")]
    [InlineData("Stop 4 ATR", "Stop")]
    public void Unsupported_or_unsafe_values_are_not_applied(string input, string warningPart)
    {
        var result = NaturalLanguageStrategyDraftParser.Parse(input);

        Assert.False(result.HasChanges);
        Assert.Contains(result.Warnings, item => item.Contains(warningPart, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Conflicting_market_types_are_not_applied()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("Spot ve vadeli piyasa.");

        Assert.Null(result.MarketType);
        Assert.Contains(result.Warnings, item => item.Contains("piyasa türü uygulanmadı", StringComparison.Ordinal));
    }

    [Fact]
    public void Regime_only_phrase_does_not_leak_into_signal_timeframe()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("Rejim 4 saatlik olsun.");

        Assert.Equal("4h", result.RegimeTimeframe);
        Assert.Null(result.SignalTimeframe);
    }

    [Fact]
    public void Perpetual_both_directions_and_usdc_pair_are_explicit()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("Perpetual, long ve short, SOL/USDC, 15 dakikalık.");

        Assert.Equal(MarketType.Perpetual, result.MarketType);
        Assert.Equal("15m", result.SignalTimeframe);
        Assert.True(result.AllowLong);
        Assert.True(result.AllowShort);
        Assert.Equal(["SOL/USDC"], result.RequestedPairs);
    }

    [Fact]
    public void Negated_short_is_never_interpreted_as_enabling_short()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("Perpetual olsun, long açık ama short olmasın.");

        Assert.True(result.AllowLong);
        Assert.False(result.AllowShort);
    }

    [Fact]
    public void Negated_market_is_not_inferred_from_keyword_presence()
    {
        var result = NaturalLanguageStrategyDraftParser.Parse("Spot olmasın.");

        Assert.Null(result.MarketType);
        Assert.Contains(result.Warnings, item => item.Contains("Olumsuz piyasa", StringComparison.Ordinal));
    }

    [Fact]
    public void Empty_unknown_and_oversized_input_produce_guidance_only()
    {
        Assert.False(NaturalLanguageStrategyDraftParser.Parse(" ").HasChanges);
        Assert.False(NaturalLanguageStrategyDraftParser.Parse("Bir şeyler yap.").HasChanges);
        Assert.False(NaturalLanguageStrategyDraftParser.Parse(new string('a', NaturalLanguageStrategyDraftParser.MaximumInputLength + 1)).HasChanges);
    }

    [Fact]
    public void Turkish_expression_eval_has_zero_false_rejects_for_supported_phrases()
    {
        string[] supported =
        [
            "Spot ve yalnızca long, BTC/TRY", "spot yalnız long ETH/USDC", "vadeli yalnızca short SOL/USDT",
            "perpetual çift yön BTC/USDC", "sinyal 15 dakika", "sinyal zaman dilimi 1 saat",
            "rejim 4 saat", "rejim zaman dilimi 1 günlük", "işlem başı risk yüzde 0,5",
            "islem basi risk: 2", "en çok 4 açık pozisyon", "en cok 1 pozisyon",
            "maksimum drawdown yüzde 5", "drawdown: 10", "günlük zarar yüzde 2,5",
            "gunluk kayip: 1", "pozisyon süresi 120 saat", "pozisyon suresi 24 saat",
            "zarar durdur 1,2 ATR", "stop mesafesi: 2 ATR", "ilk kâr al hedefi 3R",
            "kar al hedefi: 1,5 R", "BTC_TRY ve ETH_TRY", "btc-try"
        ];

        var falseRejects = supported.Count(input =>
        {
            var result = NaturalLanguageStrategyDraftParser.Parse(input);
            return !result.HasChanges || result.RequiresReview;
        });

        Assert.Equal(0, falseRejects);
    }

    [Fact]
    public void Turkish_expression_eval_has_zero_false_accepts_for_unknown_phrases()
    {
        string[] unsupported =
        [
            "Borsa bugün nasıl?", "Riskli olanı seç", "BTC ve TRY fiyatını göster", "Bana kazandır",
            "Grid bot kur", "RSI düşünce al", "Kaldıraç 10x", "Her şeyi otomatik yap",
            "Geçen ayı göster", "Telegram bildirimini aç"
        ];

        Assert.Equal(0, unsupported.Count(input => NaturalLanguageStrategyDraftParser.Parse(input).HasChanges));
    }

    [Theory]
    [InlineData("long açma", "long")]
    [InlineData("short kullanma", "short")]
    [InlineData("yalnızca short istemiyorum", "short")]
    [InlineData("spot kullanma", "market")]
    [InlineData("vadeli istemiyoruz", "market")]
    [InlineData("perpetual açılmasın", "market")]
    public void Turkish_negation_eval_never_enables_denied_choice(string input, string deniedChoice)
    {
        var result = NaturalLanguageStrategyDraftParser.Parse(input);

        if (deniedChoice == "long") Assert.NotEqual(true, result.AllowLong);
        else if (deniedChoice == "short") Assert.NotEqual(true, result.AllowShort);
        else Assert.Null(result.MarketType);
    }
}
