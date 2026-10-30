using System.Globalization;

namespace Alpheon.Web;

public static class Formatters
{
    private static readonly TimeZoneInfo Istanbul = ResolveIstanbul();
    public static string Date(DateTimeOffset? value) => value is null ? "—" : TimeZoneInfo.ConvertTime(value.Value, Istanbul).ToString("dd'/'MM'/'yyyy", CultureInfo.GetCultureInfo("tr-TR"));
    public static string DateTime(DateTimeOffset? value) => value is null ? "—" : TimeZoneInfo.ConvertTime(value.Value, Istanbul).ToString("dd'/'MM'/'yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR"));
    public static string Money(decimal value, string? asset = null) =>
        value.ToString("N2", CultureInfo.GetCultureInfo("tr-TR")) + " " + Asset(asset);
    public static string Asset(string? asset)
    {
        var value = string.IsNullOrWhiteSpace(asset) ? "—" : asset.Trim().ToUpperInvariant();
        return value.Length is >= 2 and <= 15 && value.All(char.IsAsciiLetterOrDigit) ? value : "—";
    }
    public static string Number(decimal value, int digits = 2) => value.ToString($"N{digits}", CultureInfo.GetCultureInfo("tr-TR"));
    public static string Percent(decimal value) => "%" + (value * 100).ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
    public static string TradeAction(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "ENTRY" or "OPEN" => "İşlem açıldı",
        "CLOSE" or "EXIT" => "İşlem kapandı",
        "PARTIAL_TP1" => "İlk kâr hedefinde kısmen kapandı",
        _ => string.IsNullOrWhiteSpace(value) ? "İşlem türü belirtilmedi" : value.Replace('_', ' ')
    };
    public static string TradeDirection(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "LONG" => "Yükseliş",
        "SHORT" => "Düşüş",
        _ => string.IsNullOrWhiteSpace(value) ? "Yön belirtilmedi" : value
    };
    public static string TradeReason(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "ALL_GATES_PASSED" => "Fiyat eğilimi, işlem hacmi ve risk koşulları işlem açmaya uygun bulundu.",
        "WARMUP" => "Değerlendirme için henüz yeterli fiyat geçmişi yok.",
        "LOW_VOLUME" => "İşlem hacmi stratejide belirlenen alt sınırdan düşük.",
        "BETA" => "Coinin genel piyasayla birlikte hareket etme düzeyi seçilen aralığın dışında.",
        "VOLATILITY" => "Fiyat dalgalanması stratejide izin verilen aralığın dışında.",
        "SPREAD_TOO_WIDE" => "Alış ve satış fiyatları arasındaki fark fazla.",
        "NO_ENTRY_REGIME" => "Genel fiyat eğilimi yeni işlem açma koşullarına uymuyor.",
        "MAX_POSITIONS" => "Aynı anda açık tutulabilecek işlem sayısına ulaşıldı.",
        "MAX_TOTAL_RISK" => "Toplam açık risk sınırı yeni bir işleme izin vermedi.",
        "MAX_GROSS_NOTIONAL" => "Açık işlemlere ayrılabilecek toplam tutar aşılacaktı.",
        "MAX_CLUSTER_RISK" => "Birlikte hareket eden coinlerdeki toplam risk sınırı aşılacaktı.",
        "SYMBOL_ALREADY_OPEN" => "Bu coin için zaten açık bir işlem var.",
        "STOP_LOSS_EXIT" => "Fiyat, zararı durdurmak için belirlenen seviyeye ulaştı.",
        "TRAILING_STOP_EXIT" => "Fiyatı takip eden koruma seviyesi işlemi kapattı.",
        "TIME_EXIT" => "İşlemi açık tutmak için belirlenen süre doldu.",
        "TP1_1.5R_HIT" or "TP1_1.5R_HIT_TICK" => "İlk kâr hedefine ulaşıldı; işlemin bir bölümü kapandı.",
        "DAILY_LOSS_LIMIT" => "Günlük kayıp sınırına ulaşıldı.",
        "MAX_DRAWDOWN" => "Bakiyenin en yüksek değerinden düşüş sınırına ulaşıldı.",
        "MAX_DRAWDOWN_FLATTEN" => "Bakiye düşüş sınırına ulaşıldığı için açık işlemler kapatıldı.",
        "CONSECUTIVE_LOSSES" => "Art arda kayıp sınırına ulaşıldı.",
        "SQUEEZE_BREAKOUT" => "Fiyat dar bir aralıktan çıktı ve stratejinin giriş koşullarını sağladı.",
        "TREND_CONTINUATION" => "Fiyat eğiliminin devam etme koşulları sağlandı.",
        "MTF_BREAKOUT" => "Farklı zaman aralıklarında izlenen fiyat sınırı aşıldı.",
        "MTF_PULLBACK_RECLAIM" => "Fiyat, geri çekilmeden sonra stratejinin izlediği seviyeyi yeniden geçti.",
        "TARGET" => "Belirlenen kâr hedefine ulaşıldı.",
        "SIGNAL" => "Stratejinin işlem açma koşulları sağlandı.",
        "ENTRY" or "OPEN" => "Strateji yeni bir işlem açtı.",
        "CLOSE" or "EXIT" => "İşlem kapatıldı; ayrı bir kapanış nedeni bildirilmedi.",
        _ => string.IsNullOrWhiteSpace(value) ? "Neden bilgisi bildirilmedi." : value.Replace('_', ' ')
    };
    private static TimeZoneInfo ResolveIstanbul()
    {
        foreach (var id in new[] { "Europe/Istanbul", "Turkey Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { }
        return TimeZoneInfo.Utc;
    }
}
