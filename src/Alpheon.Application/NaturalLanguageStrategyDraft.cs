using System.Globalization;
using System.Text.RegularExpressions;
using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record NaturalLanguageStrategyDraft(
    MarketType? MarketType,
    string? SignalTimeframe,
    string? RegimeTimeframe,
    decimal? RiskPercent,
    int? MaxPositions,
    bool? AllowLong,
    bool? AllowShort,
    decimal? MaxDrawdownPercent,
    decimal? DailyLossPercent,
    int? MaxHoldHours,
    decimal? StopAtr,
    decimal? TakeProfitR,
    IReadOnlyList<string> RequestedPairs,
    IReadOnlyList<string> AppliedFacts,
    IReadOnlyList<string> Warnings)
{
    public bool HasChanges => MarketType is not null || SignalTimeframe is not null || RegimeTimeframe is not null ||
                              RiskPercent is not null || MaxPositions is not null || AllowLong is not null ||
                              AllowShort is not null || MaxDrawdownPercent is not null || DailyLossPercent is not null ||
                              MaxHoldHours is not null || StopAtr is not null || TakeProfitR is not null ||
                              RequestedPairs.Count > 0;

    public bool RequiresReview => Warnings.Count > 0;
}

/// <summary>
/// Converts a deliberately small Turkish phrase set into a reviewable simple-mode draft.
/// It does not infer missing values, query an AI service, persist a strategy, or authorize execution.
/// </summary>
public static partial class NaturalLanguageStrategyDraftParser
{
    public const int MaximumInputLength = 1_000;
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly decimal[] DrawdownChoices = [5m, 7.5m, 10m];
    private static readonly decimal[] DailyLossChoices = [1m, 1.5m, 2.5m];
    private static readonly int[] HoldChoices = [24, 48, 72, 120];
    private static readonly decimal[] StopChoices = [1.2m, 1.5m, 2m];
    private static readonly decimal[] TakeProfitChoices = [1m, 1.5m, 2m, 3m];

    public static NaturalLanguageStrategyDraft Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return Empty("Stratejiyi nasıl kurmak istediğinizi yazın.");
        if (input.Length > MaximumInputLength)
            return Empty($"Açıklama en fazla {MaximumInputLength} karakter olabilir.");

        var text = WhitespaceRegex().Replace(input.Trim().ToLower(Turkish), " ");
        var facts = new List<string>();
        var warnings = new List<string>();

        MarketType? market = null;
        var spotDenied = Denied(text, "spot");
        var perpetualDenied = Denied(text, "perpetual") || Denied(text, "vadeli");
        var wantsSpot = Word(text, "spot") && !spotDenied;
        var wantsPerpetual = (Word(text, "perpetual") || Word(text, "vadeli")) && !perpetualDenied;
        if (wantsSpot) market = Alpheon.Domain.MarketType.Spot;
        if (wantsPerpetual)
        {
            if (market is not null) warnings.Add("Hem spot hem perpetual/vadeli istendi; piyasa türü uygulanmadı.");
            market = market is null ? Alpheon.Domain.MarketType.Perpetual : null;
        }
        if ((spotDenied || perpetualDenied) && market is null)
            warnings.Add("Olumsuz piyasa ifadesinden piyasa türü çıkarılmadı; spot veya perpetual seçimini açıkça belirtin.");
        if (market is not null) facts.Add($"Piyasa: {(market == Alpheon.Domain.MarketType.Spot ? "Spot" : "Perpetual")}");

        bool? allowLong = null;
        bool? allowShort = null;
        var hasLong = Word(text, "long");
        var hasShort = Word(text, "short");
        var longDenied = Denied(text, "long");
        var shortDenied = Denied(text, "short");
        var onlyLong = !longDenied && (Phrase(text, "sadece long") || Phrase(text, "yalnız long") || Phrase(text, "yalniz long") || Phrase(text, "yalnızca long") || Phrase(text, "yalnizca long"));
        var onlyShort = !shortDenied && (Phrase(text, "sadece short") || Phrase(text, "yalnız short") || Phrase(text, "yalniz short") || Phrase(text, "yalnızca short") || Phrase(text, "yalnizca short"));
        var bothDirections = !longDenied && !shortDenied &&
                             ((hasLong && hasShort) || Phrase(text, "çift yön") || Phrase(text, "cift yon"));
        if (onlyLong) { allowLong = true; allowShort = false; }
        else if (onlyShort) { allowLong = false; allowShort = true; }
        else if (bothDirections) { allowLong = true; allowShort = true; }
        else
        {
            if (hasLong) allowLong = !longDenied;
            if (hasShort) allowShort = !shortDenied;
        }
        if (allowLong == false && allowShort == false)
        {
            allowLong = allowShort = null;
            warnings.Add("LONG ve SHORT birlikte kapatılamaz; yön ayarı uygulanmadı.");
        }

        if (market == Alpheon.Domain.MarketType.Spot && allowShort == true)
        {
            allowShort = false;
            if (allowLong == false) allowLong = null;
            warnings.Add("Spot piyasada SHORT desteklenmediği için SHORT uygulanmadı.");
        }
        if (allowLong is not null || allowShort is not null)
            facts.Add($"Yön: {DirectionLabel(allowLong, allowShort)}");

        var signalTimeframe = ParseTimeframe(text, "sinyal");
        var regimeTimeframe = ParseTimeframe(text, "rejim");
        if (signalTimeframe is null && !Word(text, "rejim"))
        {
            var generic = GenericTimeframeRegex().Match(text);
            if (generic.Success) signalTimeframe = ToTimeframe(generic.Groups[1].Value, generic.Groups[2].Value);
        }
        if (signalTimeframe is not null) facts.Add($"Sinyal zaman dilimi: {TimeframeLabel(signalTimeframe)}");
        if (regimeTimeframe is not null) facts.Add($"Rejim zaman dilimi: {TimeframeLabel(regimeTimeframe)}");

        var risk = ParseDecimal(RiskRegex().Match(text));
        if (risk is not null)
        {
            if (risk < 0.5m || risk > 2m) { warnings.Add("İşlem başına risk yalnız %0,5–%2 aralığında uygulanabilir."); risk = null; }
            else facts.Add($"İşlem başına risk: %{Format(risk.Value)}");
        }

        int? maxPositions = null;
        var positionMatch = PositionRegex().Match(text);
        if (positionMatch.Success && int.TryParse(positionMatch.Groups[1].Value, out var parsedPositions))
        {
            if (parsedPositions is < 1 or > 4) warnings.Add("Basit taslakta en fazla açık pozisyon 1–4 aralığında olmalıdır.");
            else { maxPositions = parsedPositions; facts.Add($"En fazla açık pozisyon: {parsedPositions}"); }
        }

        var drawdown = ParseChoice(text, DrawdownRegex(), DrawdownChoices, "Maksimum drawdown", warnings, facts);
        var dailyLoss = ParseChoice(text, DailyLossRegex(), DailyLossChoices, "Günlük kayıp durdurması", warnings, facts);
        var maxHold = ParseIntChoice(text, HoldRegex(), HoldChoices, "Maksimum tutma", "saat", warnings, facts);
        var stopAtr = ParseChoice(text, StopRegex(), StopChoices, "Stop mesafesi", warnings, facts, " ATR");
        var takeProfitR = ParseChoice(text, TakeProfitRegex(), TakeProfitChoices, "İlk kâr hedefi", warnings, facts, "R");

        var pairs = PairRegex().Matches(input.ToUpperInvariant())
            .Select(match => TradingPairNormalizer.Normalize(match.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (pairs.Length > 0)
        {
            var quotes = pairs.Select(pair => { TradingPairNormalizer.TrySplit(pair, out _, out var quote); return quote; })
                .Distinct(StringComparer.Ordinal).ToArray();
            if (quotes.Length > 1)
            {
                warnings.Add("Tek stratejide farklı kotasyon/settlement varlıkları kullanılamaz; coin çiftleri uygulanmadı.");
                pairs = [];
            }
            else facts.Add($"Katalogda doğrulanacak çiftler: {string.Join(", ", pairs)}");
        }

        if (facts.Count == 0 && warnings.Count == 0)
            warnings.Add("Desteklenen açık bir ayar bulunamadı. Piyasa, yön, zaman dilimi, risk veya BTC/TRY biçiminde coin çifti belirtin.");

        return new(market, signalTimeframe, regimeTimeframe, risk, maxPositions, allowLong, allowShort,
            drawdown, dailyLoss, maxHold, stopAtr, takeProfitR, pairs, facts, warnings);
    }

    private static NaturalLanguageStrategyDraft Empty(string warning) =>
        new(null, null, null, null, null, null, null, null, null, null, null, null, [], [], [warning]);

    private static bool Word(string text, string word) => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant);
    private static bool Phrase(string text, string phrase) => text.Contains(phrase, StringComparison.Ordinal);
    private static bool Denied(string text, string word) => Regex.IsMatch(text,
        $@"\b{Regex.Escape(word)}\s+(?:olmasın|olmasin|olmayacak|kapalı|kapali|istemiyorum|istemiyoruz|istemem|açma|acma|açılmasın|acilmasin|kullanma|kullanmayalım|kullanmayalim|yok)\b",
        RegexOptions.CultureInvariant);

    private static string? ParseTimeframe(string text, string prefix)
    {
        var match = Regex.Match(text, $@"\b{prefix}(?:\s+zaman\s+dilimi)?\s*(?:=|:|olarak)?\s*(15|1|4)\s*(dakikalık|dakika|dk|saatlik|saat|günlük|gün|gun|m|h|d)\b", RegexOptions.CultureInvariant);
        return match.Success ? ToTimeframe(match.Groups[1].Value, match.Groups[2].Value) : null;
    }

    private static string? ToTimeframe(string amount, string unit) => (amount, unit) switch
    {
        ("15", "dakikalık" or "dakika" or "dk" or "m") => "15m",
        ("1", "saatlik" or "saat" or "h") => "1h",
        ("4", "saatlik" or "saat" or "h") => "4h",
        ("1", "günlük" or "gün" or "gun" or "d") => "1d",
        _ => null
    };

    private static decimal? ParseChoice(string text, Regex regex, decimal[] choices, string label,
        List<string> warnings, List<string> facts, string suffix = "%")
    {
        var match = regex.Match(text);
        var value = ParseDecimal(match);
        if (value is null) return null;
        if (!choices.Contains(value.Value))
        {
            warnings.Add($"{label} için desteklenen seçenekler: {string.Join(", ", choices.Select(Format))}{suffix}.");
            return null;
        }
        facts.Add($"{label}: {Format(value.Value)}{suffix}");
        return value;
    }

    private static int? ParseIntChoice(string text, Regex regex, int[] choices, string label, string suffix,
        List<string> warnings, List<string> facts)
    {
        var match = regex.Match(text);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var value)) return null;
        if (!choices.Contains(value))
        {
            warnings.Add($"{label} için desteklenen seçenekler: {string.Join(", ", choices)} {suffix}.");
            return null;
        }
        facts.Add($"{label}: {value} {suffix}");
        return value;
    }

    private static decimal? ParseDecimal(Match match)
    {
        if (!match.Success) return null;
        return decimal.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Number,
            CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static string Format(decimal value) => value.ToString("0.##", Turkish);
    private static string TimeframeLabel(string value) => value switch { "15m" => "15 dakika", "1h" => "1 saat", "4h" => "4 saat", "1d" => "1 gün", _ => value };
    private static string DirectionLabel(bool? longValue, bool? shortValue) => (longValue, shortValue) switch
    {
        (true, true) => "LONG ve SHORT",
        (true, false) => "yalnız LONG",
        (false, true) => "yalnız SHORT",
        (true, null) => "LONG açık",
        (null, true) => "SHORT açık",
        _ => "belirtilen yön ayarları"
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
    [GeneratedRegex(@"\b(15|1|4)\s*(dakikalık|dakika|dk|saatlik|saat|günlük|gün|gun|m|h|d)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GenericTimeframeRegex();
    [GeneratedRegex(@"(?:işlem|islem)\s+(?:başına|basina|başı|basi)\s+risk\s*(?:=|:)?\s*(?:%|yüzde\s*)?(\d+(?:[\.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex RiskRegex();
    [GeneratedRegex(@"(?:en\s+fazla|maksimum|en\s+çok|en\s+cok)\s+(\d+)\s+(?:açık\s+)?pozisyon", RegexOptions.IgnoreCase)]
    private static partial Regex PositionRegex();
    [GeneratedRegex(@"(?:maksimum\s+)?drawdown\s*(?:=|:)?\s*(?:%|yüzde\s*)?(\d+(?:[\.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex DrawdownRegex();
    [GeneratedRegex(@"(?:günlük|gunluk)\s+(?:kayıp|kayip|zarar)(?:\s+durdurması)?\s*(?:=|:)?\s*(?:%|yüzde\s*)?(\d+(?:[\.,]\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex DailyLossRegex();
    [GeneratedRegex(@"(?:maksimum\s+)?(?:tutma|pozisyonu\s+tut|pozisyon\s+süresi|pozisyon\s+suresi)\s*(?:=|:)?\s*(\d+)\s*saat", RegexOptions.IgnoreCase)]
    private static partial Regex HoldRegex();
    [GeneratedRegex(@"(?:stop(?:\s+mesafesi)?|zarar\s+durdur(?:ma)?)\s*(?:=|:)?\s*(\d+(?:[\.,]\d+)?)\s*atr", RegexOptions.IgnoreCase)]
    private static partial Regex StopRegex();
    [GeneratedRegex(@"(?:ilk\s+)?(?:kâr|kar)(?:\s+al)?\s+hedefi\s*(?:=|:)?\s*(\d+(?:[\.,]\d+)?)\s*r\b", RegexOptions.IgnoreCase)]
    private static partial Regex TakeProfitRegex();
    [GeneratedRegex(@"(?<![A-Z0-9])([A-Z0-9]{2,15})\s*[/_-]\s*([A-Z0-9]{2,15})(?![A-Z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex PairRegex();
}
