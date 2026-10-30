# Footprint dengesizliği

## Koddan önce belirlenen başarısızlık ve E2E senaryoları

- Aynı satır alış/satış oranı yerine çapraz fiyat karşılaştırılmalı: alış(p) / satış(p−adım), satış(p) / alış(p+adım). Tam 3× ve 4× eşikleri dahil, eşik altı dışarıda olmalı.
- Yalnız aynı mumun komşu fiyat grupları kullanılmalı. Gözlenmeyen komşu, sıfır payda, sıfır pay, kısmi veya kesintili mum işaret üretmemeli. Eksik veri sonsuz oran sayılmamalı.
- Aynı yönde en az üç bitişik fiyat grubundaki dengesizlik seri oluşturmalı. İki seviye, fiyat boşluğu, ters yön ve aradaki eşik altı seviye seriyi kesmeli. Bir hücrenin iki tarafı bağımsız karşılaştırılmalı.
- Fiyat adımı değişince önce hacimler gruplanmalı, sonra oranlar ve seriler yeniden hesaplanmalı. 3×/4×/Kapalı seçimi hacimleri değiştirmemeli; eski işaret bırakmamalı.
- Replay yalnız görünür geçmişi işaretlemeli. Gelecek işlemlerin değişmesi geçmişi etkilememeli. Aynı mum güncellemesi işaretleri yenilemeli; iki kez biriktirmemeli.
- Kaydedilmiş gerçek 1000 public işlemden bağımsız Python Decimal referansı, dört fiyat adımı ve iki eşikte bütün mumların DOM taraf işaretleri, oranları ve seri uzunlukları ile eşleşmeli.
- Fare, klavye ve dokunma/tıklama hücre tutarlarını, karşılaştırılan fiyatı, paydayı, oranı ve işaretlenmeme nedenini göstermeli. Klavye odağı güncellemede korunmalı.
- Dört sütun seçimi ve beş ekran genişliğinde başlık/gövde/toplam kenarları aynı hizada kalmalı. Yeni vurgular kolon kenarına çerçeve eklememeli; mobil yatay kaydırma tablo içinde kalmalı, kontroller en az 44 px olmalı.
- Kapama/açma, boş/geçersiz veri, yinelenen zaman ve dispose eski işaret bırakmamalı. Mevcut footprint, hizalama, grafik, CVD ve AVWAP etkileşimleri korunmalı.

## Yöntem

Karşılaştırılan miktarlar mevcut kayıttaki agresif işlem **USDT tutarlarıdır** (p×q); baz adet veya bekleyen emir miktarı değildir. Varsayılan eşik 3×, alternatif 4× ve Kapalı. Oran karşılaştırmasında 1e-12 sayısal tolerans kullanılır. Seri eşiği sabit üç bitişik fiyat grubudur; serideki bütün seviyeler vurgulanır. Kısmi/kesintili mumun ham hacmi gösterilir, dengesizlik işareti üretilmez. Veri yalnız mevcut SOLUSDT pilotunun kaydedilmiş işlemlerini kapsar.

## 18 Ekim 2026 doğrulaması

- Web ve UiPreview: 0 uyarı / 0 hata. Footprint modülü üretim statik varlık manifestinde mevcut.
- Yeni özellik E2E 34, kayıt açma/yeniden açma 8, ardışık hücreyle düzen/hover 7; mevcut footprint 25, hizalama 11, grafik 37, CVD 35, AVWAP 42: **199/199 kontrol** geçti.
- Kaydedilmiş gerçek 1000 aggTrade paketinden bağımsız Python Decimal hesabı: dört fiyat adımı ve iki eşikte 504 mum durumu, 2116 gözlenen taraf (gözlenmeyen tablo boşluklarıyla 3856 DOM tarafı) eşleşti. 310 dengesizlik ve 14 ardışık taraf vurgusu doğru bulundu.
- Üretim akış sayfasında mevcut 1021 public işlem içeren kayıt yeni Blazor oturumunda aynı hücreleri, oranları ve işaretleri üretti. Görünen altı mumdaki 36 taraf ayrıca ham JSONL üzerinden bağımsız doğrulandı. Bu tur yeni canlı kayıt başlatılmadı.
- 375/414/768/1024/1440 px × gerçek 4/6/8/12 sütun = 20 düzende başlık/gövde/toplam kenar farkı **0 px**. İç düğmede kolon çerçevesi yok; 44 px hedefler ve mobil iç kaydırma korundu. Rozetler hücre içine sığıyor.
- Fare, tıklama/dokunma yolu, klavye odağı, hover oranı ve dört bitişik seviyenin birlikte vurgusu gerçek arayüzde incelendi. Tam eşik, sıfır/eksik payda, kısmi/kesintili/bozuk veri, fiyat boşluğu, aynı mum güncellemesi ve geleceğin geçmişe etkisi açıkça simüle edilen girdilerle doğrulandı.

Kanıt paketi `.playwright-mcp/imbalance-evidence/results.json`, `recording-audit.json`, bağımsız `reference.json`, ayrı E2E sonuçları, build çıktıları ve masaüstü/mobil PNG görüntüleridir. Bu yerel üretim bileşeni doğrulamasıdır; üretim yayını veya hesap/emir kabulü değildir.

Tekrarlama: `python tools/prepare_imbalance_evidence.py`; Web → UiPreview build; loopback önizlemesi açıkken Playwright `tools/verify_imbalance.cjs`, `tools/verify_imbalance_recording.cjs`, `tools/verify_imbalance_layout.cjs` ve yukarıda sayılan beş mevcut regresyon dosyası. Sonuç JSON'larını paketteki aynı adlarla kaydedip `python tools/finalize_imbalance_evidence.py` çalıştırın. Kayıt E2E aracı var olan bir oturumu okur; dış public veri isteği başlatmaz.
