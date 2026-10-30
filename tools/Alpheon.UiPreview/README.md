# Yerel uygulama önizlemesi

Bu host, üretimdeki `AppLayout` ve uygulama Razor sayfalarını örnek verilerle gösterir. Üst etiket çalışma alanının örnek veriler olduğunu ve eğitimde gerçek piyasa modunun ayrıca seçilebildiğini belirtir. SQL, üretim altyapısı, worker veya borsa hesabı/ödeme istemcisi kaydedilmez. Yalnız `/demo` içinde açıkça **Gerçek geçmiş piyasa verisi** seçilince halka açık Binance Spot mumları okunur ve çevrimdışı ortak Python motoru çalışır; API anahtarı veya gerçek emir yoktur. Aboneliği durdurma yalnız örnek bellek durumunu değiştirir; diğer yazma çağrıları hata döndürür. Yalnız `127.0.0.1:5199` üzerinde dinler.

## Başlatma

Repo kökünde, önce güncel Web bileşenlerini derleyin:

```powershell
dotnet build src/Alpheon.Web/Alpheon.Web.csproj
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-launch-profile
```

`http://127.0.0.1:5199/` adresi kontrol merkezine yönlenir. Sol menü gerçek uygulama yollarında gezinir: `/uygulama`, `/uygulama/strateji`, `/uygulama/coin-evreni`, `/uygulama/sinyaller`, `/uygulama/islemler`, `/uygulama/raporlar`, `/uygulama/borsa-baglantilari`, `/uygulama/baslangic`, `/uygulama/abonelik`, `/uygulama/ayarlar`, `/uygulama/bildirimler`, `/uygulama/ekip`, `/uygulama/faaliyetler` ve `/uygulama/sistem-sagligi`. Sayfaların kendi `@layout AppLayout` tanımları ve Web projesinin `styles.css`, `app.css`, `public-ui.css`, scoped CSS ile `site.js` dosyaları kullanılır.

Kamusal açılış görünümü `/preview/anasayfa`, plan ekranı `/fiyatlandirma` adresinde aynı bileşenlerle incelenebilir.

Gerçek mumlarla grafik doğrulaması `/grafik-dogrulama` adresindedir. Önce `python tools/prepare_real_chart_evidence.py` çalıştırın. Ekran Binance futures mumlarını ve mevcut tarihsel simülasyon arşivindeki giriş/son çıkışları gösterir; canlı paper işlem kayıtları değildir. Kaynak/hash ve yerel defter sayımı ekrandadır. Ayrıntı: `docs/product/REAL-MARKET-CHART-VALIDATION.md`.

EMA/RSI/ATR doğrulaması `/gosterge-dogrulama` adresindedir. `python tools/prepare_indicator_evidence.py` 330 gerçek mumda Python gösterge referansı hazırlar; `tools/verify_chart_indicators.cjs` tarayıcıda sayısal eşleşme ve etkileşimleri doğrular. Ayrıntı: `docs/product/CHART-INDICATORS.md`.

`/uygulama/akis` yalnız **Canlı kaydı başlat** seçilince public Binance SOLUSDT futures aggregate işlemlerini okur ve özel App_Data dizinine kaydeder. `/akis-dogrulama` kaydedilmiş gerçek kaynak örneğini gösterir. Kayıtlı ve gerçek bağlantı E2E'leri `tools/verify_market_flow.cjs` / `tools/verify_market_flow_live.cjs`; sınırlar ve saklama ayrıntıları `docs/product/MARKET-FLOW.md` içindedir.

Yeni gerçek akış kayıtları BTC/ETH/SOL için standart defterin ilk 50 alış/satış kademesini de yaklaşık üç saniyede bir saklar. Grafik altındaki emir defteri ve ısı haritası aynı Replay kesitini izler. Kullanım ve sınırlar `docs/product/MARKET-DEPTH-HEATMAP.md` dosyasındadır. `ALPHEON_PREVIEW_DEPTH_FIXTURE=1` ve `ALPHEON_DEPTH_EVIDENCE=<yazılabilir kanıt dizini>` ile başlatıldığında yalnız açıkça sentetik taşıma kullanılır; `tools/verify_market_depth.cjs` gerçek üretim ekranı/servisi, kayıt/reopen, hatalı kaynak, hücre hesabı ve responsive davranışı sınar. Bu test modunda tanımlanan `/depth-evidence/*` yolları üretim uygulamasında yoktur.

Gerçek public kaynak koşusunda fixture bayrağını kullanmayın. Yalnız `ALPHEON_DEPTH_EVIDENCE=<dizin>` vermek, gerçek HTTP istemcisini koruyup kayıtları o özel dizine yönlendirir. Böylece mevcut uygulama kayıtları değişmeden gerçek kaynak E2E'si tekrarlanabilir.

`/cizim-araclari-dogrulama` gerçek `MarketChartPair` ve `MarketChart` bileşenlerine açıkça sentetik, zaman damgalı fiyat gözlemleri verir. Fiyat 100/102/98, durdur/devam et, tekrar, kesinti, eski/gelecek zaman, bozuk mum/tutar ve sembol/oturum kontrolleri sayfa içi fiyat uyarısını gerçek dış bağlantı olmadan sınar. Bu rota yalnız önizleme projesindedir. Üretim canlı fiyat izni, akış sayfasında sağlıklı `live` durumu ve son işlem zamanından gelir; kayıtlı sayfalar bu izni vermez.

Playwright `browser_run_code_unsafe` ile `tools/verify_advanced_drawings.cjs`, `tools/verify_price_alerts.cjs` ve `tools/verify_drawing_tools_edges.cjs` dosyaları çizim/uyarı akışlarını, bağımsız hesapları, Replay/periyot/saklama, native dokunma ve görünüm senaryolarını tekrarlar. Betiklerdeki `out` dizinini yazılabilir kanıt konumuna ayarlayın; çıktılar proje dışında tutulur. Kullanım ve hesap yöntemi `docs/product/CHART-DRAWINGS.md` içindedir.

Web DLL'lerine doğrudan referans verilir; Web bileşenleri değişince Web projesini yeniden derleyip önizlemeyi yeniden başlatın. `public-ui.css` gibi yeni stiller fiziksel `wwwroot` yolundan okunur. Önizleme hostunu üretime yayınlamayın ve gerçek API anahtarı girmeyin.

## Senaryo sınırları

Spot hesap `canWithdraw` uyumluluğu için `ALPHEON_PREVIEW_TESTNET_CREDENTIALS=1` ile başlatın ve Playwright'ta `tools/verify_spot_testnet_credentials.cjs` dosyasını çalıştırın. Gerçek form, üretim kimlik doğrulama metodu ve sentetik HTTP yanıtları kullanılır; bağlantılar yalnız bellekte tutulur. Yalnız betikteki `synthetic-*` anahtarlar ve `synthetic-secret` kabul edilir. `/testnet-credential-evidence` yalnız bu açık test modunda, sorgu/anahtar içermeyen istek yolları ve capability değerlerini verir. SQL, gerçek borsa, 2FA ve ödeme doğrulanmaz.

Borsa bağlantısında plan engelini incelemek için `ALPHEON_PREVIEW_TESTNET_ACCESS=denied` ile başlatın. `expired` değeri form açıldıktan sonraki bağlantı çağrısında sentetik plan hatası üretir; dış bağlantı veya kayıt oluşturmaz. `expired` ile `ALPHEON_PREVIEW_FAIL_FIRST_LOAD=1` birlikte ilk yükleme/yeniden deneme akışını da doğrular. Playwright'ta sayfayı `/uygulama/borsa-baglantilari?e2e=denied` veya `?e2e=expired` adresine açıp `tools/verify_testnet_plan_feedback.cjs` dosyasını çalıştırın. Gerçek anahtar kullanmayın.

`/demo` gerçek üründeki girişsiz eğitim sayfasıdır. Varsayılan sentetik örnekte 18/15 pozisyon, iki açık pozisyon ve altı sinyal hazırlanmıştır. Gerçek piyasa modunda sayı ve sonuçlar seçilen veri kesitinde motorun ürettiği kadardır; sıfır işlem olabilir. Başlangıç günü, BTC/ETH/SOL, 7/14/30 gün ve risk seçilebilir; veri izi ve ham mumlar/sonuçlar JSON indirilebilir. Ayrıntı `docs/product/REAL-DATA-DEMO.md`. `/uygulama/raporlar` sapma panelinde `33333333` geçerli fixture, `44444444` sürüm engelidir; SQL/hash/yetki ayrı HTTP/SQL E2E ile kontrol edilir.

Playwright `browser_run_code_unsafe` aracına `filename: tools/verify_training_demo.cjs` vererek 27 etkileşim/görünüm kontrolünü tekrar çalıştırabilirsiniz. Araç JSON sonuç, 10 ekran görüntüsü ve desktop WebM kaydı döndürür; dosyalar `.playwright-mcp/alpheon-training-e2e` altındadır.

Örnek portföy, mum, rapor, plan, ekip ve faaliyet verileri gerçek hesaba ait değildir. Abonelikte aylık/yıllık geçiş onayı ve yenilemeyi durdurma sonucu sentetik bellek durumuyla incelenebilir; host yeniden başlatılınca sıfırlanır. Diğer yazma servisleri bilinçli olarak hata verir. Giriş, ödeme, SQL, rol/yetki, gerçek testnet ve entegrasyon akışları bu araçla doğrulanmaz. Arayüz incelemesinde masaüstü ile mobil genişlikleri, menü gezinmesi, hover/odak durumları, form hatası ve boş durumları ayrı kontrol edin.

İlk bağlantı yükleme hatasını görmek için hostu `ALPHEON_PREVIEW_FAIL_FIRST_LOAD=1` ortam değişkeniyle başlatın. İlk borsa bağlantısı okuması sentetik hata döndürür; “Yeniden yükle” ikinci okumada normal fixture verisini getirir. Bu senaryo için hostu yeniden başlatın. Emir geçmişindeki 12 sentetik kayıt, sayfalamayı ve uzun sembol görünümünü incelemek içindir; gerçek işlem kanıtı değildir.

Gerçek veri akışı için Playwright `filename: tools/verify_real_data_demo.cjs`: 30 kontrol, sekiz PNG ve ham mumlu JSON indirme; çıktı `.playwright-mcp/alpheon-real-data`. Python ortak motoru ve halka açık kaynağa HTTPS erişimi gerekir.
