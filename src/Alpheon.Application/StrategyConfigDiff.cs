using System.Globalization;
using System.Text.Json;

namespace Alpheon.Application;

public sealed record StrategyConfigSnapshot(string VersionLabel, string CanonicalConfigJson);
public sealed record StrategyParameterValue(string VersionLabel, string Value);
public sealed record StrategyParameterDifference(
    string Key,
    string Label,
    string Category,
    string EffectHint,
    IReadOnlyList<StrategyParameterValue> Values);

public static class StrategyConfigDiff
{
    private static readonly IReadOnlyDictionary<string, (string Label, string Category, string Effect)> Definitions =
        new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
        {
            ["market_type"] = ("Piyasa türü", "Piyasa", "Spot ve perpetual koşulları, maliyetleri ve kullanılabilir yönleri değiştirir."),
            ["quote_asset"] = ("Kotasyon varlığı", "Piyasa", "Muhasebe para birimini, minimum emirleri ve karşılaştırılabilir sermaye tabanını değiştirir."),
            ["settlement_asset"] = ("Uzlaşma varlığı", "Piyasa", "PnL ve maliyetlerin hangi varlıkla tutulduğunu değiştirir."),
            ["selected_instruments"] = ("Seçili coin/pariteler", "Coin evreni", "Fırsat sayısını, likidite profilini ve portföy çeşitliliğini değiştirir."),
            ["excluded_instruments"] = ("Hariç tutulan pariteler", "Coin evreni", "Stratejinin işlem yapamayacağı pariteleri değiştirir."),
            ["allowed_directions"] = ("İşlem yönleri", "Piyasa", "Long veya short fırsatlarının kapsama girip girmediğini değiştirir."),
            ["signal_timeframe"] = ("Sinyal zaman dilimi", "Sinyal", "Sinyal sıklığını ve piyasa gürültüsüne duyarlılığı değiştirir."),
            ["regime_timeframe"] = ("Rejim zaman dilimi", "Sinyal", "Ana piyasa rejiminin ne kadar hızlı değiştiğini etkiler."),
            ["risk_per_trade"] = ("İşlem başına risk", "Risk", "Her stopta hedeflenen portföy kaybını ve pozisyon büyüklüğünü değiştirir."),
            ["max_positions"] = ("Azami açık pozisyon", "Risk", "Eş zamanlı maruziyet ve çeşitlendirme sınırını değiştirir."),
            ["max_gross_exposure"] = ("Azami brüt maruziyet", "Risk", "Toplam sermaye kullanımının üst sınırını değiştirir."),
            ["max_symbol_exposure"] = ("Coin başına maruziyet", "Risk", "Tek bir coin/paritede yoğunlaşma sınırını değiştirir."),
            ["max_drawdown"] = ("Azami düşüş", "Risk", "Stratejinin kendini durduracağı portföy kaybı eşiğini değiştirir."),
            ["daily_loss_limit"] = ("Günlük kayıp sınırı", "Risk", "Gün içi risk durdurmasının hassasiyetini değiştirir."),
            ["stop_atr_multiplier"] = ("Stop ATR çarpanı", "Çıkış", "Stop mesafesini, pozisyon büyüklüğünü ve kayıp sıklığını birlikte etkiler."),
            ["trailing_atr_multiplier"] = ("Trailing ATR çarpanı", "Çıkış", "Kârın ne kadar yakından takip edilip korunacağını değiştirir."),
            ["take_profit_r"] = ("Kâr alma R hedefi", "Çıkış", "İlk kâr alma seviyesini ve getiri dağılımını değiştirir."),
            ["take_profit_fraction"] = ("Kâr alma oranı", "Çıkış", "İlk hedefte kapatılan pozisyon payını değiştirir."),
            ["max_hold_hours"] = ("Azami taşıma süresi", "Çıkış", "Pozisyonların zaman aşımıyla kapanma sıklığını değiştirir."),
            ["adx_threshold"] = ("ADX eşiği", "İndikatör", "Zayıf trendlerin elenme seviyesini değiştirir."),
            ["min_quote_volume"] = ("Asgari kotasyon hacmi", "Likidite", "İşlem evreninin likidite tabanını ve kayma riskini değiştirir."),
            ["slippage_bps"] = ("Kayma varsayımı", "Maliyet", "Backtest işlem maliyetini ve net getiri eşiğini doğrudan değiştirir."),
            ["fee_bps"] = ("Komisyon varsayımı", "Maliyet", "İşlem başına maliyeti ve net performansı doğrudan değiştirir."),
            ["funding_bps"] = ("Funding varsayımı", "Maliyet", "Perpetual taşıma maliyetini ve net performansı değiştirir.")
        };

    public static IReadOnlyList<StrategyParameterDifference> Compare(IReadOnlyList<StrategyConfigSnapshot> snapshots)
    {
        if (snapshots.Count is < 2 or > 3)
            throw new ArgumentOutOfRangeException(nameof(snapshots), "Karşılaştırma için iki veya üç strateji sürümü gerekir.");
        if (snapshots.Select(x => x.VersionLabel).Distinct(StringComparer.Ordinal).Count() != snapshots.Count)
            throw new ArgumentException("Strateji sürüm etiketleri benzersiz olmalıdır.", nameof(snapshots));

        var flattened = snapshots.Select(snapshot =>
        {
            using var document = JsonDocument.Parse(snapshot.CanonicalConfigJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Strateji ayarı bir JSON nesnesi olmalıdır.", nameof(snapshots));
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            Flatten(document.RootElement, null, values);
            return (snapshot.VersionLabel, Values: values);
        }).ToArray();

        var keys = flattened.SelectMany(x => x.Values.Keys).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal);
        var differences = new List<StrategyParameterDifference>();
        foreach (var key in keys)
        {
            var values = flattened.Select(x => new StrategyParameterValue(
                x.VersionLabel,
                x.Values.TryGetValue(key, out var value) ? value : "—")).ToArray();
            if (values.Select(x => x.Value).Distinct(StringComparer.Ordinal).Count() == 1) continue;

            var rootKey = key.Split('.', 2)[0];
            var definition = Definitions.TryGetValue(rootKey, out var found)
                ? found
                : (Label: Humanize(rootKey), Category: "Diğer", Effect: "Bu ayar sürümler arasında değişiyor; etkisini diğer farklarla birlikte değerlendirin.");
            differences.Add(new(key, definition.Label, definition.Category, definition.Effect, values));
        }

        return differences
            .OrderBy(x => CategoryOrder(x.Category))
            .ThenBy(x => x.Label, StringComparer.Create(new CultureInfo("tr-TR"), ignoreCase: true))
            .ToArray();
    }

    private static void Flatten(JsonElement element, string? prefix, IDictionary<string, string> target)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix is null ? property.Name : $"{prefix}.{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.Object) Flatten(property.Value, key, target);
            else target[key] = Format(property.Value);
        }
    }

    private static string Format(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.GetArrayLength() == 0
            ? "Boş"
            : string.Join(", ", value.EnumerateArray().Select(Format)),
        JsonValueKind.String => value.GetString() ?? "—",
        JsonValueKind.True => "Açık",
        JsonValueKind.False => "Kapalı",
        JsonValueKind.Null => "—",
        _ => value.GetRawText()
    };

    private static string Humanize(string key)
    {
        var words = key.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return key;
        var text = string.Join(' ', words);
        return char.ToUpper(text[0], new CultureInfo("tr-TR")) + text[1..];
    }

    private static int CategoryOrder(string category) => category switch
    {
        "Piyasa" => 0,
        "Coin evreni" => 1,
        "Risk" => 2,
        "Çıkış" => 3,
        "Sinyal" => 4,
        "İndikatör" => 5,
        "Likidite" => 6,
        "Maliyet" => 7,
        _ => 8
    };
}
