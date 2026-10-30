namespace Alpheon.Application;

public enum BacktestRecoveryAction { ReviewStrategy, RetryBacktest, ViewSystemHealth }

public sealed record BacktestFailureGuidance(
    string Title,
    string Explanation,
    string ActionLabel,
    BacktestRecoveryAction Action);

public static class BacktestFailureGuidanceCatalog
{
    public static BacktestFailureGuidance Resolve(string? code) => code switch
    {
        "invalid_date_range" or "future_date_range" => Review(
            "Tarih aralığı doğrulanamadı",
            "Backtest başlangıç ve bitiş tarihleri plan sınırları ve tamamlanmış geçmiş dönem içinde olmalıdır.",
            "Ayarları gözden geçir"),
        "no_instruments" => Review(
            "İşlem çifti bulunamadı",
            "Seçili coinlerin tümü kaldırılmış veya denylist nedeniyle çalışma dışında kalmış olabilir.",
            "Coin seçimini düzenle"),
        "insufficient_market_data" or "DataQualityError" => Review(
            "Yeterli kapalı mum bulunamadı",
            "Seçilen coin veya tarih aralığı indikatörlerin ısınması ve güvenilir backtest için yeterli veri üretmedi.",
            "Coin veya zaman dilimini değiştir"),
        "invalid_market_data" => Review(
            "Piyasa verisi kalite kontrolünü geçmedi",
            "Eksik, tekrarlı veya kapanmamış mumlar nedeniyle sonuç üretilmedi; sistem tahminle veri tamamlamadı.",
            "Coin seçimini gözden geçir"),
        "invalid_strategy_config" or "ValueError" => Review(
            "Strateji ayarları doğrulanamadı",
            "Bu sürümde birbiriyle çelişen veya desteklenmeyen parametre bulunuyor.",
            "Parametreleri düzenle"),
        "artifact_hash_mismatch" => Retry(
            "Kanıt dosyası bütünlük kontrolünü geçmedi",
            "Backtest çıktısı ile değişmez hash kaydı eşleşmediği için sonuç güvenli biçimde reddedildi.",
            "Backtesti yeniden oluştur"),
        "holdout_hash_mismatch" or "random_seed_mismatch" or "engine_version_mismatch" or "invalid_result_contract" => Health(
            "Backtest kanıt sözleşmesi eşleşmedi",
            "Motor sürümü, deterministik seed, sonuç alanları veya ayrılmış holdout hash'i değişmez kanıt sözleşmesini geçmedi; sonuç yayımlanmadı.",
            "Sistem sağlığını kontrol et"),
        "timeout" => Retry(
            "Backtest süre sınırına ulaştı",
            "Seçili veri aralığı veya coin sayısı bu çalıştırmada zamanında tamamlanamadı.",
            "Backtesti yeniden dene"),
        "market_data_unavailable" => Health(
            "Piyasa veri kaynağına ulaşılamadı",
            "Binance yanıtı veya veri sayfalaması tamamlanamadı; eksik veriyle sonuç üretilmedi.",
            "Sistem sağlığını kontrol et"),
        "missing_result" or "result_too_large" or "backtest_internal_error" => Health(
            "Backtest güvenli biçimde tamamlanamadı",
            "Worker beklenen ve doğrulanabilir sonuç paketini üretemedi.",
            "Sistem sağlığını kontrol et"),
        _ => Health(
            "Backtest tamamlanamadı",
            "Teknik hata ayrıntısı kullanıcıya açılmadan çalışma durduruldu. Tekrar ederse sistem sağlığını inceleyin.",
            "Sistem sağlığını kontrol et")
    };

    private static BacktestFailureGuidance Review(string title, string explanation, string label) =>
        new(title, explanation, label, BacktestRecoveryAction.ReviewStrategy);
    private static BacktestFailureGuidance Retry(string title, string explanation, string label) =>
        new(title, explanation, label, BacktestRecoveryAction.RetryBacktest);
    private static BacktestFailureGuidance Health(string title, string explanation, string label) =>
        new(title, explanation, label, BacktestRecoveryAction.ViewSystemHealth);
}
