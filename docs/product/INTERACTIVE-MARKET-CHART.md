# Etkileşimli fiyat ve işlem grafiği

EMA 20/50/200, yardımcı RSI 14 ve strateji ayarlı ATR panelleri: [CHART-INDICATORS.md](CHART-INDICATORS.md).

15.10.2026 gerçek piyasa verisi doğrulaması ve işlem zamanı düzeltmeleri: [REAL-MARKET-CHART-VALIDATION.md](REAL-MARKET-CHART-VALIDATION.md).

## Uygulamadan önce doğrulama senaryoları

- Mum, hacim, işlem işareti ve mevcut giriş/stop/TP1/trailing fiyat etiketleri aynı sembolün verisini gösterir.
- Crosshair üzerinde tarih, OHLC ve hacim okunur; fare tekeriyle zoom ve sürüklemeyle pan yapılır; Eski/Yeni ve görünür mum seçimi klavyeyle kullanılabilir.
- Replay başlangıcı grafikteki mumdan veya zaman sürgüsünden seçilir. Sonraki mumlar, hacim, benchmark ve gelecek işlemler görünmez. Güncel açık pozisyon çizgileri geçmişte gösterilmez.
- Tek adım, oynat/duraklat, hız seçimi, sona gelince durma ve son verilere dönme çalışır. Bu yalnız grafik oynatımıdır; emir veya motor yeniden çalıştırması değildir.
- Veri yenilenmesi sırasında Replay kesiti korunur ve oynatma durur; sembol değişince Replay ve eski görünüm sıfırlanır.
- Boş/az veri, yinelenen veya geçersiz mum, sabit/düşük fiyat, sıfır hacim ve tek benchmark serisi kontrollü davranır.
- Mobil 375/414, tablet 768, laptop 1024 ve masaüstü 1440 genişliklerinde taşma olmaz; dokunma hedefleri en az 44 px'dir.
- Sayfadan ayrılınca ve bileşen kaldırılınca zamanlayıcılar, olay dinleyicileri ve grafik temizlenir. Tarayıcı hatası ve üretim sistemine yazma oluşmaz.

Doğrulama: yerel sentetik UiPreview üzerinde tarayıcı E2E; ekran görüntüleri ve JSON sonuç dosyası alınır. Üretim SQL, gerçek borsa verisi veya fiziksel cihaz kabulü değildir.

## Kullanım

`/uygulama` fiyat kanıtı panelinde fareyi grafik üzerinde gezdirerek tarih, açılış/yüksek/düşük/kapanış ve baz varlık hacmini okuyabilirsiniz. Tekerlek yakınlaştırır, sürükleme zaman eksenini kaydırır. Eski/Yeni, görünür mum seçimi ve klavye okları da kullanılabilir. Son verilere dön, mevcut kayıtlara geri getirir; canlı veri aboneliği değildir.

Giriş, stop, TP1 ve trailing seviyeleri fiyat ekseninde ve grafik altındaki açıklamada görünür. İşlem simgesinin bulunduğu mum üzerinde işlem aksiyonu, fiyatı ve net sonucu okunur. Benchmark, fiyat eksenine karıştırılmadan ayrı yüzde panelindedir; başlangıcı yüklenmiş serinin ilk ortak tarihidir.

Replay düğmesi başlangıç seçimini açar. Grafikteki bir muma tıklayın veya sürgüyü kullanın; Oynat/Duraklat, Bir mum ilerle ve 1×/2×/5× hızlarıyla devam edin. Son muma gelince oynatma durur. Gelecek mumlar, hacim, benchmark ve işlem kayıtları kesilir. Güncel açık pozisyon seviyeleri bütün Replay boyunca gizlenir; tarihsel stop durumu mevcut snapshot'tan çıkarılmaz.

Veriyi yenile oynatmayı durdurur ve seçili tarih kesitini korur. Coin değişimi Replay'i sıfırlar. Sayfadan ayrılma, sekmenin arka plana geçmesi ve bileşenin kaldırılması saat/dinleyici temizliğini tetikler.

## Entegrasyon ve tekrar doğrulama

- Bileşen: `src/Alpheon.Web/Components/MarketChart.razor`, `.razor.js`, `.razor.css`.
- Grafik motoru: yerel servis edilen Lightweight Charts 5.2.1; paketin Apache-2.0 LICENSE, NOTICE ve npm bütünlük bilgisi `wwwroot/vendor/lightweight-charts` içindedir. Üretim varlık manifestinde JS modülü ve paket yer alır; çalışma anında CDN gerekmez.
- UiPreview, grafik için her sembole özel 240 adet 4h sentetik mum ve değişken hacim hazırlar. Üretim veri sözleşmesi değişmedi.
- Derleme: `dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore` ardından `dotnet build tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-restore`.
- Önizleme: `dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-build --no-restore --no-launch-profile`.
- E2E: Playwright `browser_run_code_unsafe` aracına `filename: tools/verify_interactive_chart.cjs` verin. Kısa senaryo ekran PNG'lerini `.playwright-mcp/alpheon-interactive-chart` altında üretir; JSON kontrol listesini araç sonucunda döndürür. Bu çalışmanın kaydedilmiş sonucu aynı dizindeki `results.json` dosyasıdır.

Piyasa genelinde alım-satım akışı, footprint, tick veya order-book verisi eklenmedi. Hacim paneli mevcut CandleDto.Volume alanını gösterir. Replay motoru yeniden çalıştırmaz, işlem açmaz ve emir göndermez.

## Son doğrulama — 13 Ekim 2026

Web ve UiPreview derlemeleri sıfır uyarı/hata ile tamamlandı. Kısa tarayıcı E2E senaryosunda 37/37 kontrol geçti, çalışma zamanı hatası oluşmadı. Kontroller gerçek fare zoom/pan hareketleri, crosshair ve işlem fiyatı/net sonucu, Replay kesiti ve hız/duraklatma, otomatik sonlandırma, yenileme/coin değişimi, signal zamanına odaklanma, 375/414/768/1024/1440 px düzenler, mobil Replay kontrolleri, eksik varlık sonrası yeniden deneme ve yaşam döngüsü temizliğini kapsar. Boş/az/geçersiz/yinelenen, sabit/düşük fiyat ve sıfır hacim durumları aynı modülün tarayıcı örneğinde sınandı.

Sekiz PNG ve JSON kontrol listesi `.playwright-mcp/alpheon-interactive-chart` içinde kaydedildi. Bunlar sentetik yerel arayüz ve tarayıcı bileşeni kanıtıdır; üretim SQL, gerçek borsa verisi, canlı worker/testnet veya emir kabulü değildir. Üretime yayınlama yapılmadı.
