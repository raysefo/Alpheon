using Alpheon.Domain;

namespace Alpheon.Application;

public static class TestnetOrderPresentation
{
    public static string State(TestnetOrderState state) => state switch
    {
        TestnetOrderState.Pending => "Sırada",
        TestnetOrderState.Submitting => "Sonuç bekleniyor",
        TestnetOrderState.Acknowledged => "Borsada takip ediliyor",
        TestnetOrderState.Filled => "Tamamlandı",
        TestnetOrderState.RetryScheduled => "Yeniden sorgulanacak",
        TestnetOrderState.Rejected => "Reddedildi",
        TestnetOrderState.ReconciliationRequired => "Mutabakat gerekli",
        TestnetOrderState.Cancelled => "Gönderilmedi",
        _ => "Kontrol gerekli"
    };

    public static string Explanation(string? code) => code switch
    {
        null => "",
        "catalog_changed_entry_blocked" => "Parite bilgileri değişti. Yeni strateji sürümü ve backtest hazırlayın.",
        "catalog_blocked_entry_exit_skipped" => "Açılışı gönderilmeyen sanal pozisyonun kapanışı atlandı.",
        "exchange_timeout" or "transport_or_provider" or "invalid_exchange_response" => "Borsa sonucu doğrulanamadı. Sistem emri yeniden sorgulayacak.",
        "exchange_rate_limited" => "Borsa geçici istek sınırı uyguladı. Sistem, borsanın bildirdiği süreden önce yeniden denemeyecek.",
        "exchange_ip_banned" => "Borsa geçici IP erişim engeli uyguladı. Motor durumu korunuyor; belirtilen bekleme süresinden önce yeni istek yapılmayacak.",
        "exchange_fill_evidence_missing" => "Borsa emri için gerçekleşme ve komisyon ayrıntıları henüz alınamadı. Motor güvenli biçimde duraklatıldı.",
        "exchange_fill_evidence_mismatch" => "Borsanın fill/komisyon ayrıntıları emir toplamıyla uyuşmuyor. Manuel mutabakat gerekiyor.",
        "acknowledged_order_not_visible" or "submission_requires_lookup" or "catalog_changed_lookup_required" => "Gönderim sonucu belirsiz. Yeni emir göndermeden borsa kaydı sorgulanıyor.",
        "exchange_order_terminal_unfilled" => "Emir tamamen gerçekleşmeden sonlandı. Gerçekleşen miktarı borsa kaydıyla karşılaştırın.",
        "exchange_order_not_visible" => "Borsa bu emir kimliği için kesin bir kayıt döndürmedi. Yeni emir gönderilmedi; mutabakat açık kaldı.",
        "exchange_order_still_active" => "Emir borsada henüz kesin bir sonuca ulaşmadı. Bir süre sonra yeniden doğrulayın.",
        "manual_reconciliation_entry_not_filled" => "Borsa, pozisyon açılışının hiç gerçekleşmeden sonlandığını doğruladı. Açılış gönderilmedi olarak kapatıldı.",
        "manual_unfilled_entry_exit_skipped" => "Borsada hiç açılmamış pozisyonun paper kapanışı testnet’e gönderilmedi.",
        "partial_fill_recovery_queued" => "Kısmi gerçekleşmeden kalan maruziyet için testnet kapatma emri sıraya alındı. Motor sonuç kesinleşene kadar duraklatılmış kalır.",
        "partial_exposure_resolved" => "Kısmi gerçekleşmeden doğan testnet maruziyeti düzeltme emirleriyle kapatıldı. Güvenli devam kontrolünü çalıştırabilirsiniz.",
        "partial_recovery_superseded" => "Bu kısmi düzeltme emrinden kalan miktar sonraki düzeltme emriyle kapatıldı.",
        "partial_entry_recovery_exit_skipped" => "Kısmi açılış mutabakat sırasında tamamen kapatıldığı için paper kapanışı testnet’e yeniden gönderilmedi.",
        "exchange_result_mismatch" or "filled_result_incomplete" or "exchange_status_inconsistent" => "Borsa yanıtı kayıtlarla uyuşmuyor. Otomatik devam kapalı; mutabakat gerekir.",
        "retry_exhausted" => "Otomatik sorgulama sınırına ulaşıldı. Borsa emir geçmişini kontrol edin.",
        "below_exchange_minimum" => "Miktar borsanın minimum emir sınırını karşılamıyor.",
        _ => "Emir tamamlanamadı. Borsa kaydıyla karşılaştırın; sonucu doğrulamadan yeniden emir oluşturmayın."
    };
}
