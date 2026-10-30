# Kümülatif Delta (CVD)

## Uygulamadan önce belirlenen hata ve E2E senaryoları

- Kaydedilmiş gerçek aggTrade p/q/m verisinden bağımsız Decimal referansı hazırlanmalı. CVD = seçilen başlangıç mumundan itibaren gözlenen agresif alış USDT eksi satış USDT toplamıdır. Başlangıç mumunun başındaki sıfır baz alınır; ilk nokta o mumun deltasıdır. Pozitif, negatif ve sıfır değerler korunmalı.
- Kayıt başı/seçili mum başlangıcı değişmeli; pan/zoom CVD bazını değiştirmemeli. Başlangıç Replay'in ilerisindeyse değer üretilmemeli. Bütün Replay kesitleri referansla eşleşmeli; gelecekteki veri değişimi geçmiş CVD'yi etkilememeli.
- Kısmi ilk/son dilim bir veri kesintisi sayılmamalı; gözlenen tutar kısmi etiketiyle gösterilmeli. Snapshot'taki son mumun geçici kısmi durumu her yenilemede sıfırlama yaratmamalı.
- Gerçek ID boşluğu/bağlantı kesintisinin dokunduğu mumlar sunucuda ayrıca Discontinuous olarak işaretlenmeli; aynı mum içindeki kopma da kayıttan tekrar açıldığında korunmalı. Bu mumlarda CVD noktası gösterilmemeli. Sonraki sağlam mum sıfır bazlı yeni bölüm başlatmalı; çizgiler bölümler arasında birleşmemeli. Zaman boşluğu da yeni bölüm başlatmalı. Eski snapshot'ta yalnız iç kısmi mum varsa ihtiyatlı kesinti uygulanmalı.
- Aynı mumdaki ek işlemler bir kez sayılmalı; tekrar edilen snapshot CVD'yi şişirmemeli. Yeni kayıt/sembol seçimi önceki başlangıcı ve değerleri temizlemeli. Boş, eksik, bozuk, yinelenen akış verisi eski CVD bırakmamalı. 32'den fazla bölümde daha geç başlangıç seçme açıklamasıyla görünüm sınırlandırılmalı.
- Ortak crosshair fiyat ve CVD panellerinde aynı tarih/değeri göstermeli; son değere dönüş, seçili başlangıç, aç/kapat, sıfır çizgisi ve Replay oynat/duraklat/adım çalışmalı. CVD aç/kapat diğer gösterge ve profil çizgilerini bozmamalı; sayfadan ayrılınca saat/dinleyiciler temizlenmeli.
- 375/414/768/1024/1440px ekranda kontroller en az 44px olmalı, sayfa taşmamalı, klavye odağı görünmeli. Masaüstü/mobil grafik görüntüleri incelenmeli.
- Kısa gerçek public veri oturumunda aynı mum CVD'si güncellenmeli. Durdurma ve yeni Blazor devresinde dosyadan yeniden açma aynı noktaları üretmeli. Ham dosya Decimal hesabıyla bağımsız denetlenmeli. Simüle kesinti kanıtı gerçek bağlantı kanıtından ayrı tutulmalı.

Bu kapsam mevcut SOLUSDT 5 saniyelik public işlem pilotudur. Birim USDT işlem tutarıdır. Kayıt başlamadan önceki işlemler bilinmez; CVD günlük veya tüm borsanın eksiksiz toplamı olarak sunulmaz. Üretim yayını veya emir kabulü değildir.

## Kullanım ve hesap

`/uygulama/akis` ekranında kayıt başlatın veya bir oturum açın. **CVD** düğmesi en alttaki ayrı CVD panelini ve üstteki başlangıç/okuma alanını birlikte açar/kapatır. Diğer fiyat, hacim, akış, gösterge ve profil panelleri korunur. **Kayıt başı** modu yüklenen ilk dilimden başlar. **Seçili mum** modunda başlangıç mumu listeden seçilir; seçim Replay'i duraklatır. Zoom/pan başlangıcı değiştirmez. Uygulama sayfasındaki kayıt kimliği anahtarı her yeni oturumda bileşeni yeniden oluşturur; ayrıca sembol veya ilk mum zamanı değiştiğinde başlangıç sıfırlanır.

Her mumun deltası `buyQuote − sellQuote` USDT'dir. Başlangıç mumunun başında sıfır kabul edilir; ilk çizilen değer o mumun deltasıdır. Yeni snapshot'ta mevcut deltalardan yeniden hesaplanır; aynı snapshot veya aynı mumdaki işlemler tekrar eklenmez. Replay'de yalnız son gösterilen muma kadarki veriler kullanılır. Seçili başlangıç ilerideyse çizgi ve değer boş kalır. Fiyat/CVD panelindeki ortak crosshair aynı zamandaki CVD değerini, bölüm numarasını ve varsa kısmi etiketi gösterir. Veri kesintisindeki mum için sayı verilmez. Noktalı sıfır çizgisi her bölümün yerel başlangıç bazını gösterir.

`MarketFlowBar.Discontinuous` opsiyonel alanı, bağlantı kesintisi veya kimlik boşluğunun dokunduğu mumu normal başlangıç/son kısmi durumundan ayırır. Bağlantı koptuğunda son mum, sonraki ilk işlemin mumu ve ID boşluğunun iki komşu mumu işaretlenir; aynı mum içindeki boşluk da korunur. İşaretli mumun toplamı kesinti öncesi/sonrasını ayıramadığı için ihtiyatlı olarak CVD'de kullanılmaz. Bir sonraki sağlam mum yeni sıfır bazlı bölüm açar. Zaman boşluğu veya mumun akışının eksik olması da bölüm ayırır. Her bölüm ayrı grafik serisidir; aralarında bağlayıcı çizgi yoktur. Yalnız gözlenen kısmi ilk/son mum bölümü kendi başına ayırmaz; o mumdan itibaren kısmi etiketi taşınır. Alanı bulunmayan doğrudan JS snapshot'larında iç kısmi mumlar ihtiyatlı kesinti sayılır.

Ham JSONL dosya biçimi sürüm 1 olarak kalır. Eski kayıtlar ham işlem ve interruption satırlarından yeniden okunup yeni işaretleri üretir. Bozuk/negatif/sonlu olmayan tutar veya yinelenen akış zamanı CVD'yi temizleyip açıklama gösterir. Kaynak/saklama sınırları `MARKET-FLOW.md` ile aynıdır. 32'den fazla bölümde çizgi kısaltılmaz; daha geç bir başlangıç seçme açıklaması gösterilir. Hesap tarayıcıda JS sayılarıyla yapılır; bağımsız Decimal karşılaştırmalarında sayısal tolerans uygulanır. Kaynak, ilk kayıt kesiti ve birim açıklamaları grafikte bulunur; otomatik işlem veya fiyat tahmini üretilmez.

## 17.10.2026 kanıtları

- Servis/dosya E2E **26/26**: gerçek kaydedilmiş kaynak üzerinde OHLCV/alış/satış/fiyat seviyeleri, tekrar saymama, dosya saklama/açma ve hata kontrolleri. Yeni kontroller normal kısmi uçların kesinti sayılmadığını, ID boşluğunun iki komşusunda ve aynı mum içinde işaretin korunduğunu, interruption satırından tekrar üretildiğini doğruladı. Kesinti/kota/hata cevapları HTTP fixture'larıdır; gerçek bağlantı kanıtından ayrıdır.
- CVD tarayıcı E2E **35/35**: **15.10.2026'da kaydedilmiş gerçek 1.000 işlem / 63 dilimden**, bağımsız Python Decimal ile hazırlanan **303 başlangıç/Replay seçimi ve 6.034 nokta** eşleşti. Gerçek çizilmiş grafik serileri karşılaştırıldı. Ayrı seriler, kesinti sonrası sıfır bazlı başlangıç, zaman boşluğu, eski snapshot, sıfır/negatif delta, geçersiz/eksik veri, tekrar snapshot, bölüm sınırı, ortak crosshair ve Replay doğrulandı.
- Gerçek canlı public API + dosya + yeni Blazor devresi **8/8**: aynı mum CVD'si ek işlemlerle değişti. Durdurulan oturum yeni sayfada dosyadan açıldığında bütün noktalar ve okuma alanı aynı kaldı. Gerçek Replay ve seçili başlangıç sınandı. **17.10.2026 tarihli 1.013 işlemli dosyadan 63 noktanın** tamamı ayrıca bağımsız Decimal ile eşleşti; kapanış, kimlik sırası, SHA-256 ve kesinti sayısı denetlendi (`live-recording-audit.json`).
- Regresyon: grafik **37/37**, göstergeler **29/29**, akış **14/14**, footprint **25/25**, gerçek mum/işlem **36/36**, hacim profili **36/36**, kolon hizası **11/11**. Toplam **257 kontrol**, tarayıcı çalışma hatası yok.
- Web ve UiPreview derlemeleri **0 uyarı / 0 hata**. Üretim statik varlık manifestinde `market-chart-cvd.js` mevcut. 375/414/768/1024/1440px sayfa taşması, en az 44px kontroller ve görünür klavye odağı doğrulandı. Masaüstü/mobil kontroller ve CVD çizimi görsel olarak incelendi. Bunlar yerel önizleme kanıtıdır; SQL, kimlik doğrulama, paper/gerçek emir veya üretim yayını kabulü değildir.

Kanıtlar `.playwright-mcp/cvd-evidence/` altındadır: `results.json`, `reference.json`, `service-results.json`, `ui-results.json`, `live-results.json`, `live-recording-audit.json`, simüle kesintilerden yeniden açılan `gap-snapshot.json` / `retry-snapshot.json`, ayrı regresyon JSON'ları ve CVD kontrol/grafik PNG'leri. `cvd-controls-desktop.png`, `cvd-chart-desktop.png`, `cvd-controls-mobile.png` ve `cvd-pane-mobile.png` temel görsel kanıtlardır. Canlı grafik ayrıca `cvd-live-chart.png` olarak saklanır.

## Tekrar doğrulama

Önce `MARKET-FLOW.md` içindeki kaynak hazırlığını uygulayın. Aşağıdaki araçlar mevcut kaydedilmiş cevabı kullanır; ilk hazırlama dosya yoksa public GET yapabilir. CVD referans hazırlığı yeni veri indirmez:

```powershell
python tools/prepare_market_flow_evidence.py
python tools/prepare_cvd_evidence.py
dotnet run --project tools/Alpheon.FlowVerify/Alpheon.FlowVerify.csproj --no-restore
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore
dotnet build tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-restore
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-build --no-restore --no-launch-profile
```

Önizleme açıkken Playwright `browser_run_code_unsafe` aracında `filename: tools/verify_cvd.cjs`, ardından kısa gerçek public kayıt açıp kapatan `tools/verify_cvd_live.cjs` çalıştırılır. Dönen JSON'lar `ui-results.json` / `live-results.json` olarak kaydedilir. Önceki yedi regresyon betiğinin sonuçları aynı dizinde `*-regression.json` adlarıyla tutulur. `python tools/finalize_cvd_evidence.py`, tamamlanan sonuçları toplar ve gerçek ham dosyayı Decimal ile bağımsız denetler; uzun replay veya trading motoru başlatmaz. Bu çalışmada sandbox .NET TLS sınırı nedeniyle gerçek public HTTPS doğrulaması yalnız loopback önizlemesi izinli kullanıcı ortamında başlatılarak yapıldı; istemci güvenlik ayarı değiştirilmedi.
