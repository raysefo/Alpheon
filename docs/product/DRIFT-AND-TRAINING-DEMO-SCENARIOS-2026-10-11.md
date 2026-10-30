# Sapma analizi ve eğitim demosu: uygulama öncesi senaryolar

## Sapma analizi

1. Yalnız etkin çalışma alanı üyeleri kendi başarılı backtest ve paper deployment verisini okuyabilir. Başka alanın kimliği, live/testnet seçimi ve farklı strateji sürümü reddedilir.
2. Sürüm/config hash, settlement varlığı ve başlangıç sermayesi eşleşmeden parasal sonuç karşılaştırılmaz. Ortak zaman aralığı yoksa açıklayıcı engel gösterilir.
3. Tarihler UTC, aralık [başlangıç, bitiş). Yalnız bu kesitte açılıp kapanan pozisyonların bütün yaşam döngüsü karşılaştırılır. Önceden açılmış/açık pozisyonlar ayrı kapsam dışında belirtilir.
4. Paper giriş komisyonu, kısmi çıkış, funding ve düzeltmeler pozisyon bazında toplanır. CLOSE satırındaki kümülatif funding yeniden eklenmez. MTM portföy neti kapanmış pozisyon neti ile karıştırılmaz.
5. Eksik giriş/kapanış, bilinmeyen olay, aşırı satır sayısı, erişilemeyen motor veya bozuk CSV/hash kanıtında sonuç üretilmez. Son 500 kayıt bütün geçmiş diye sunulmaz.
6. Ham backtest dosyası mevcut artifact hizmetiyle retention/hash/yetki kontrolünden geçer; bu nedenle mevcut Profesyonel rapor hakkı gereklidir. Yeni migration veya ticari plan değişikliği yoktur.
7. Net PnL, komisyon, funding, kapanan pozisyon ve kazanma oranı farkları gösterilir. Sıfır backtest tabanı yüzdeye bölünmez. Örnek sayısı ve farklı piyasa veri kesiti olasılığı açıklanır; sapma nedenleri kanıtlanmış nedensellik diye sunulmaz.

## Eğitim demosu

1. /demo giriş/SQL/API anahtarı gerektirmeden çalışır; açık sentetik veri etiketi bütün adımlarda görünür. Gerçek motor, borsa, e-posta, ödeme veya üretim kayıtlarına yazılmaz.
2. Strateji adı ve risk düzenlenebilir, boş ad/geçersiz risk ilerlemeyi engeller. Değişiklikler önceki örnek sonuçları geçersiz kılar.
3. Dört adım: strateji, örnek backtest, paper takibi, sapma raporu. Tamamlanmamış adımlara atlanmaz; sonuçlar seçilen riskle tutarlı değişir.
4. Backtest işlem/equity örnekleri, paper açık pozisyonları ve kabul/red gerekçeli sinyaller doludur. Normal ve artan maliyet senaryosu rapor farkını değiştirir; sürüm uyuşmazlığı karşılaştırmayı engeller.
5. Geri dönme, yeniden çalıştırma ve sıfırlama çalışır. İki tarayıcı oturumunun demo durumu birbirinden bağımsızdır; yenileme varsayılan örneğe döner.
6. Klavye ve 390px/1440px görünümde form, tablolara yerel kaydırma, en az 44px kontrol hedefleri; yatay sayfa taşması ve tarayıcı konsol hatası yok.

## Tekrarlanabilir doğrulama çıktısı

Kısa .NET build; gerçek Python HTTP/SQLite kanıt uç noktasının izole ledger ile kontrolü; Playwright ile bütün eğitim adımları, iki maliyet senaryosu, engel/sıfırlama/oturum izolasyonu ve gerçek rapor panelinin fixture akışı. JSON sonuçlar ve masaüstü/mobil ekran görüntüleri saklanır. Bu doğrulama gerçek borsa veya üretim SQL kabulü sayılmaz.
