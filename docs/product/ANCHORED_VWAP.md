# Anchored VWAP

## Uygulamadan önce doğrulama senaryoları

- Kaydedilmiş gerçek 1000 aggTrade paketinden bağımsız Python Decimal hesabı: her başlangıç ve Replay sınırındaki çizilmiş fiyatlar eşleşmeli.
- Başlangıç mumu hem listeden hem fiyat grafiğine tıklanarak seçilebilmeli. Alt panellere tıklama başlangıcı değiştirmemeli. Replay seçimi ile AVWAP seçimi birbirini kapatmalı; Escape seçimi iptal etmeli.
- Replay başlangıçtan önceyse çizgi/değer olmamalı; ilerleme yalnız açığa çıkan mumları kullanmalı. Gelecek tutar/hacim değişikliği geçmişi değiştirmemeli.
- Crosshair fiyat/hacim panellerinde aynı zamanın AVWAP değerini göstermeli. Pan/zoom başlangıcı değiştirmemeli. Kapat/aç aynı başlangıç ve Replay sınırını korumalı.
- Aynı mumun yeni snapshot'ı eski hacmi ikinci kez eklememeli. Kayıt/simge değişimi eski başlangıcı taşımamalı.
- Eksik akış, ID kesintisi, yeniden bağlanma veya 5 saniyelik zaman boşluğu yeni bölüm oluşturmalı; ayrı çizgiler boşluğu birleştirmemeli. Kesintiye dokunan mumlar dışlanmalı.
- Kısmi ilk/son mum yalnız gözlenen işlemlerle sayılmalı ve kısmi etiketi sonraki değerlere taşınmalı.
- Sıfır hacim ve sıfır tutar birikimi değiştirmemeli; ilk pozitif hacimden önce değer olmamalı. Pozitif tutar/sıfır hacim, negatif/sonlu olmayan tutar/hacim ve yinelenen akış zamanı güvenilir çizgi üretmemeli.
- 32 bölüm sınırı açıklanmalı ve daha geç başlangıç seçimi ile düzelmeli. Boş veri/dispose çizgiyi temizlemeli.
- 375/414/768/1024/1440 px genişliklerde taşma olmamalı; kontroller en az 44 px ve klavye odağı görünür olmalı.
- Kısa gerçek public veri kaydı durdurulup yeni sayfada açıldığında aynı çizgi oluşmalı; ham JSONL üzerinden bağımsız hesapla doğrulanmalı.

## Yöntem ve kapsam

AVWAP = Σ(agresif alış tutarı + agresif satış tutarı) / Σ(baz hacim).
Tutarlar p×q, hacim q toplamıdır; OHLC tipik fiyat yaklaşımı kullanılmaz.
Başlangıç mumu dahildir. Her sağlam bölüm kendi tutar/hacim birikimiyle başlar.
Kesintili mum dışlanır. Hacimsiz mumda önceki birikim varsa aynı değer korunur.
Yalnız kayıtlı SOLUSDT public işlem akışına uygulanır; günlük tüm piyasa verisi değildir.
Ek veri kaynağı, hesap anahtarı veya emir işlemi gerektirmez.

## Doğrulama — 17 Ekim 2026

- Web ve UiPreview: sıfır uyarı, sıfır hata. Yeni modül production static asset manifestinde mevcut.
- AVWAP arayüzü 42, gerçek public veri kaydı 8, mevcut grafik/EMA/RSI/ATR/akış/footprint/profil/hizalama/CVD regresyonları 223: toplam 273 E2E kontrolü geçti.
- Kaydedilmiş 1000 gerçek aggTrade paketinden 303 başlangıç/Replay durumu ve 6034 fiyat, bağımsız Python Decimal hesabıyla eşleşti.
- Yeni canlı kaydın 1021 gerçek işleminden hesaplanan 122 AVWAP noktası bağımsız doğrulandı. En büyük mutlak fiyat farkı 7.63106597923E-14. Durdurulan kayıt yeni Blazor sayfasında aynı çizgiyi üretti.
- 375/414/768/1024/1440 px: yatay taşma yok; kontroller en az 44 px. Fiyat grafiğinde gerçek fare seçimi, alt panelde seçimin reddi, Escape, ortak crosshair ve Replay seçimleri doğrulandı.
- Kesintili son mumda eski bölümün fiyat etiketi gizlenir; kesinti üstünden çizgi geçmez.

Kanıtlar: `.playwright-mcp/vwap-evidence/results.json`, `live-recording-audit.json`, ham public JSONL kaydı ve masaüstü/mobil PNG görüntüleri.
Tekrarlama: önce `python tools/prepare_vwap_evidence.py`, Web ve UiPreview build; sonra loopback UiPreview üzerinde Playwright `tools/verify_vwap.cjs` ve `tools/verify_vwap_live.cjs` dosyalarını çalıştırın. JSON sonuçlarını ilgili `ui-results.json` / `live-results.json` dosyalarına kaydedin. Mevcut sekiz regresyonun sonuçlarıyla `python tools/finalize_vwap_evidence.py` bağımsız ham kayıt denetimini ve raporu tekrar üretir. Canlı araç kısa bir public veri kaydı açar, durdurur ve yeni sayfada tekrar açar.

Kapsam: gerçek production grafik bileşenleriyle yerel Blazor önizlemesi. Kesinti ve geçersiz veri senaryoları ayrıca simüle edildi. Bu kanıt üretime dağıtım, hesap, SQL, worker veya emir doğrulaması değildir.
