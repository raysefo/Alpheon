# Grafik çizimleri

## Koddan önce belirlenen başarısızlık ve E2E senaryoları

- Yatay seviye yalnız fiyat panelindeki gerçek bir muma tıklanarak yerleşmeli; fiyat etiketi ve saklanan zaman/fiyat aynı olmalı. İki farklı mumla trend çizilmeli; aynı mum, alt panel, fiyat/zaman ekseni veya grafik dışı tıklama kabul edilmemeli.
- Seçim, uç noktayı taşıma, bütün çizgiyi taşıma, listeden seçme, sayısal fiyat düzenleme ve silme fare/klavye/dokunma yoluyla çalışmalı. Escape yarım çizimi/sürüklemeyi iptal etmeli; geçersiz fiyat kaydedilmemeli.
- Boş alan kaydırma/zoom, teknik göstergeler ve crosshair korunmalı. Çizim, Replay başlangıcı ve AVWAP başlangıcı seçimleri birbirini kapatmalı. Replay adımı/oynatma çizim düzenlemesini iptal etmeli.
- Çizim konumu zaman/fiyat koordinatlarıyla saklanmalı; pan, zoom, fiyat ölçeği, gösterge paneli, pencere ve ekran boyutu değişince aynı mum/fiyatı izlemeli. Mobilde çizim ve taşıma kaydırmayla çakışmamalı; kontroller 44px olmalı.
- Yeniden yükleme ve yeni sayfa çizimleri geri getirmeli; kullanıcı/çalışma alanı, sembol ve kayıt bağlamları ayrılmalı. Saklama engeli/kota/hatalı JSON eski çizimleri bozmayıp açık durum göstermeli. Girdi doğrulaması ve çizim sayısı/boyut sınırı olmalı.
- Replay'de uç noktalarından biri gelecekte olan çizgi tamamen gizlenmeli; liste/fiyat etiketi de gelecekteki bilgiyi göstermemeli. Yeniden görünür olduğunda model değişmemeli. Gelecek çizim seçiliyse Replay geri sarınca seçim ve düzenleme temizlenmeli.
- Boş veri, sembol/kayıt değişimi ve dispose eski katman/işleyici/fiyat etiketi bırakmamalı. İki grafik örneği birbirini değiştirmemeli.
- Yerel üretim Blazor bileşenleriyle gerçek kayıt ve normal mum grafiğinde yerleştirme/sürükleme/saklama/Replay doğrulanmalı; masaüstü ve mobil görseller, JSON sonuçları ve tekrar çalıştırılabilir E2E aracı üretilmeli.

## Kapsam

Yatay fiyat seviyesi, iki noktalı trend, ölçüm cetveli, dikdörtgen bölge ve Fibonacci desteklenir. Çizimler zaman/fiyat koordinatlarıyla yalnız bu tarayıcıda kullanıcı/çalışma alanı, sembol ve grafik/kayıt bağlamına göre saklanır. Seçili yatay seviyeye sayfa içi fiyat uyarısı kurulabilir. Her bağlamda en çok 32 çizim saklanır. Bağlamı sunucudan doğrulanamayan grafik çizimleri yalnız açık sayfada tutar.

## Kullanım

Grafikte **Yatay seviye** düğmesine basıp fiyat panelinde bir muma tıklayın. **Trend çizgisi** için iki farklı mumda birer nokta seçin. Seçim başladığında fiyat paneli otomatik görünür olur; Replay ve AVWAP başlangıç seçimiyle aynı anda açık kalmaz.

Çizgiye tıklamak veya **Çizim** listesinden seçmek uç noktaları ve fiyat düzenleyicisini açar. Uç noktayı sürüklemek yalnız o ucu; çizginin gövdesini sürüklemek bütün çizgiyi taşır. Yatay çizginin gövdesini taşırken başlangıç mumu korunur. Fiyat alanlarını klavyeyle düzenleyip **Fiyatı kaydet** düğmesini kullanabilirsiniz. **Çizimi sil** / Delete seçili çizimi siler; Escape yarım çizimi/sürüklemeyi iptal eder. Boş alanda normal pan/zoom devam eder.

Saklama anahtarı sunucunun doğruladığı kullanıcı/çalışma alanı ile grafik bağlamının SHA-256 özeti, sembol ve kotasyon varlığından oluşur. Akış oturumunda bağlam kayıt kimliğini içerir. Bu bir tarayıcı içi ayrımdır; sunucu eşitleme veya şifreli kasa değildir. Kayıt biçimi sürüm 2, en çok 32 çizim / 32 KB. Eski sürüm 1 yatay/trend kayıtları okunur; yalnız gerçek bir değişiklikte sürüm 2 olarak kaydedilir. Aynı saklama anahtarı korunur. Hatalı biçim, yinelenen kimlik, geçersiz zaman/fiyat ve aşırı boyut kabul edilmez; bozuk eski kayıt otomatik silinmez veya üzerine yazılmaz. Tarayıcı kotası/erişim engelinde açık sayfa çalışmaya devam eder ve saklanamadığı belirtilir.

Replay her iki ucu da yüklenen ve görünür geçmişte olan çizimleri gösterir. Gelecekte ucu bulunan trendin tamamı; geleceğe bağlı yatay seviye; bunların liste kaydı, düzenleyicisi ve fiyat etiketi gizlenir. Saklanan model değiştirilmez. Çizimler fiyat ölçeğini kendileri büyütmez; görünür fiyat aralığının dışındaki çizgi listeden düzenlenebilir.

## Ölçüm, bölge ve Fibonacci

**Çizimler → Ölçüm cetveli** ile iki ayrı mumda iki fiyat seçilir. Sonuç B−A fiyat farkı, (B−A)/A×100 yüzde değişimi, gerçek geçen süre ve yüklenen kaynak mum aralığı sayısıdır. Aşağı yön eksi işaret taşır; aynı fiyattaki iki ayrı mum sıfır değişim verir. Süre zaman farkından, mum sayısı kaynak kayıtlarından hesaplanır; veri boşluğu için mum uydurulmaz.

**Dikdörtgen bölge** iki çapraz noktadan destek/direnç alanı çizer; **Fibonacci** A→B hareketinin geri çekilmesini gösterir. Fibonacci'de %0 bitiş B, %100 başlangıç A'dır; ara oranlar %23,6 / %38,2 / %50 / %61,8 / %78,6. Hesap B + (A−B)×oran formülünü iki yönde de kullanır. Sıfır fiyat aralığı bölge ve Fibonacci için reddedilir. Tüm iki noktalı araçların iki fiyatı düzenlenir; uçlar ve gövde sürüklenir. Grafikte yalnız seçili aracın açıklaması gösterilir; birbirine çok yakın Fibonacci etiketlerinin tümü ayrıntı alanında okunabilir.

## Sayfa içi fiyat uyarısı

**Alım–satım akışı → Canlı kaydı başlat → Çizimler → Yatay seviye** yoluyla bir seviye çizin. Seçili çizimde **Bu seviyede uyar** düğmesine basın. Güncel fiyatın hangi tarafında olduğuna göre bir sonraki yukarı veya aşağı geçiş izlenir. Fiyat zaten seviyedeyse farklı seviye seçilmesi istenir. Panel kapalıyken de bildirimi grafik altında görürsünüz. **Bildirimi kapat**, **Uyarıyı kaldır** ve tetikleme sonrası **Uyarıyı yeniden kur** ayrı işlemlerdir.

Yalnız `live` durumunda, kaydı sağlıklı akış ve en çok 15 saniyelik geçerli son işlem gözlemi kabul edilir; 5 saniyeden fazla gelecekteki zaman reddedilir. Eşik, kurulumdan sonraki yeni gözlemlerin kapanış fiyatıyla bir defa geçilmelidir. Mumun kurulum öncesindeki high/low değeri, aynı timestamp, render, periyot değişimi ve sayfayı yenileme yeni bildirim üretmez. Gözlemler arasında 15 saniyeden fazla varsa, kaynak kesintiliyse veya Replay/kayıt durdurma yaşandıysa ilk sağlıklı gözlem yeni baz olur; kaçırılmış bir geçiş tahmin edilmez. Seviye fiyatını değiştirmek veya taşımak uyarıyı kaldırır; yeniden kurmak gerekir. İki grafik, semboller ve oturumlar bağımsızdır.

Uyarılar yalnız sayfa açıkken çalışır; sunucu arka plan işi, cihazlar arası eşitleme, tarayıcı/işletim sistemi bildirimi, e-posta veya emir kanalı içermez. Tetikleme durumu çizimle bu tarayıcıda saklanır; yeniden yükleme eski bildirimi yeniden göstermez. Eski kayıtlar ve Replay canlı uyarı üretemez. İzole önizlemede `/cizim-araclari-dogrulama`, gerçek bileşenleri açıkça sentetik fiyat düğmeleriyle çalıştırır; gerçek piyasa akışı kabulü değildir.

## 19 Ekim 2026 doğrulaması

- Web ve UiPreview build: **0 uyarı / 0 hata**. Yeni çizim modülü üretim statik varlık manifestinde mevcut.
- Çizim arayüzü **28**, saklama/bağlam uç durumları **13**, normal grafik/kayıt/yerel dokunma etkileşimi **14**; mevcut grafik **37**, teknik göstergeler **29**, AVWAP **42**, footprint dengesizlik **34**: toplam **197/197 E2E kontrolü** geçti.
- Gerçek kayıtlı public mumlarda yatay/trend yerleştirme, uç/bütün çizgi taşıma, klavyeyle iki fiyatı düzenleme, geçersiz fiyat, Delete, Escape geri alma, silme ve yeniden yükleme doğrulandı. Sunucu kapsam özeti fixture kimliğiyle bağımsız SHA-256 hesabına eşleşti.
- Normal tarihsel mum grafiğinde fiyat ekseni sürüklendiğinde örnek çizginin y koordinatı 141,3998 px'den 155,2179 px'e değişti; saklanan zaman/fiyat modeli aynı kaldı. Pan/zoom, gösterge paneli değişimi ve iki grafik örneğinin ayrılığı korundu.
- Üretim akış sayfasında var olan gerçek public işlem kaydı açılıp çizim eklendi; yeni Blazor sayfasında aynı kayıt aynı çizimi geri getirdi. Yeni public veri toplama başlatılmadı.
- Chromium'un native touch giriş emülasyonunda yerleştirme, uç sürükleme, bütün çizgi taşıma, boş alanda pan, silme ve yeniden yükleme geçti. Bir uç sürüklenirken yeniden çizilen SVG hedefi nedeniyle tarayıcı pointercancel üretiyordu; çizim katmanındaki dokunma davranışı düzeltildi. Son kayıtta hareket pointerup ile bitti; boş alanın grafik kaydırması korundu. Bu fiziksel cihaz kabulü değildir.
- 375/414/768/1024/1440 px: sayfa taşması yok, araçlar en az 44 px. Masaüstü, mobil ve dokunma görselleri incelendi. Küçük pencerede seçim alanının ekran dışında kalmasını önlemek için çizim/Replay/AVWAP seçiminde fiyat paneli görünür hale getirilir.
- Owner/kayıt/sembol/varlık ayrımı, hatalı JSON/şema/çift kimlik/fiyat/boyut, engelli ve dolu storage, 32 çizim sınırı, boş veri ve dispose açıkça belirtilen tarayıcı girdileriyle sınandı.

Kanıtlar `.playwright-mcp/drawings-evidence/results.json`, ayrı E2E sonuçları, build çıktıları ve altı PNG görselidir. Bunlar yerel Blazor üretim bileşeni doğrulamalarıdır; üretim kimlik doğrulaması, yayın, fiziksel cihaz, hesap/emir veya bulut eşitleme kabulü değildir.

Tekrarlama: Web → UiPreview build; loopback önizlemesi üzerinde Playwright `tools/verify_drawings.cjs`, `tools/verify_drawings_edges.cjs`, `tools/verify_drawings_geometry.cjs` ve yukarıda sayılan dört mevcut regresyon dosyası. Dönen JSON sonuçlarını kanıt klasöründeki aynı adlarla kaydedip `python tools/finalize_drawings_evidence.py` çalıştırın. Araçlar izole tarayıcı bağlamlarında çalışır ve kullanıcının gerçek tarayıcı çizimlerini değiştirmez.
