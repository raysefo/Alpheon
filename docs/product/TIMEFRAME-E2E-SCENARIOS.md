# Zaman dilimi E2E hata senaryoları

Bu senaryolar test kodundan önce yazılmıştır. Üretim `MarketChart` bileşeni ve `/akis-dogrulama` Blazor sayfası kullanılır; birim testi eklenmez. Gerçek public kaynaklı kayıt ile bilinçli eksik/kısmi veri fixture kanıtları ayrı raporlanır.

1. Kullanıcı 5 / 15 / 60 saniye seçtiğinde denetim görünmüyor, yanlış seçiliyor veya diğer paneller kayboluyor.
2. Unix zamanına hizalı gruplamada OHLC sırası, baz hacim, alış/satış quote hacmi veya fiyat seviyeleri yanlış toplanıyor; 5 saniyeye dönüş kaynak veriyi değiştiriyor.
3. İlk/son eksik grup, kaynak kısmi bayrağı veya aradaki kayıp 5 saniye aralığı tam veri gibi sunuluyor; boş gruplar sahte mumla dolduruluyor.
4. Replay kesimi büyük mumun içinde kalırken seçim 15/60 saniyeye değişince kesim zamanını ileri/geri taşıyor; aynı büyük mumdaki henüz erişilmemiş kaynak OHLC/akış/hacim/gösterge verisi sızıyor.
5. Her kaynak Replay öneki aynı kesime kadar bağımsız hesaplanan 5/15/60 saniye OHLCV, akış, seviye toplamları ve gösterge değerleriyle uyuşmuyor.
6. Replay tek adımı kaynak zamanını korumuyor veya ileri kaynakları değiştirmek mevcut büyük mumun geçmiş önekini değiştiriyor.
7. EMA/RSI/ATR seçilen mumlarla yeniden hesaplanmıyor; kısmi güncel mum değişince göstergeler eski kalıyor.
8. CVD/AVWAP kaynak zamanlı başlangıcı ve kalıcı çizim zaman/fiyat modeli zaman dilimi değişince taşınıyor, siliniyor veya yeniden yazılıyor.
9. Zaman dilimi tercihi aynı sahipte sayfa yenilemeyle korunmuyor; normal OHLC grafiğine akış zaman dilimi denetimi sızıyor veya verisi değişiyor.
10. 375 / 414 / 768 / 1024 / 1440 pikselde sayfa yatay taşıyor, zaman dilimi seçimi veya görünür düğmeler 44 pikselin altında kalıyor; klavye odağı okunmuyor.
11. Tarayıcı hatası oluşuyor veya doğrulama sonunda JSON sonuçları ve masaüstü/mobil PNG kanıtları üretilemiyor.

Çalıştırma: önizleme `127.0.0.1:5199` açıkken Playwright `browser_run_code_unsafe` ile `tools/verify_timeframes.cjs` çalıştırılır. Dönen JSON `.playwright-mcp/timeframe-evidence/results.json` olarak saklanır. Betik izole tarayıcı bağlamında çalışır. Kaynak fixture kimliği, denetlenen önek sayısı, kenar durumları ve görseller sonuçta belirtilir; bu üretim yayını veya canlı işlem kabulü değildir.
