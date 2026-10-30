# Alım-satım akışı pilotu

## Uygulamadan önce E2E hata senaryoları

- `m=true` agresif satış, `m=false` agresif alış olmalı. USDT hacmi p×q; delta alış−satış; toplam baz hacim q olmalı.
- Aynı aggTrade kimliği yeniden sayılmamalı; sırasız kayıt, bozuk fiyat/miktar/sembol ve eksik kimlik aralığı sessizce kabul edilmemeli.
- Kopma, veri gecikmesi, kota/sağlayıcı hatası ve yeniden bağlantı görünür olmalı; eksik dönem tam veri gibi gösterilmemeli.
- Tek SOLUSDT perpetual kaynağı, 5 saniyelik UTC dilimler; Spot/TRY ve mevcut paper defteri ile karışmamalı.
- Ham kayıt ve kaynak/zaman metadatası yerel oturum dosyasına yazılmalı. Durdurma/yeniden yükleme aynı toplamları ve OHLCV'yi üretmeli; bozuk/eksik kayıt anlaşılır hata vermeli.
- Replay seçili mumun akış ve deltasını gösterip sonraki akış noktalarını gizlemeli. Crosshair, aç/kapat ve mevcut EMA/RSI/ATR/benchmark panelleri çalışmalı.
- Sayfadan ayrılma ve durdurma bağlantıyı/timer'ı kapatmalı. İki çalışma alanı veya kullanıcı birbirinin kayıtlarını okuyamamalı. Oturum yolu kullanıcı girdisinden oluşturulmamalı.
- Kayıt boyutu, mesaj boyutu, süre ve yeniden bağlanma girişimleri sınırlı olmalı; disk hatası kayıt varmış gibi sunulmamalı.
- Masaüstü/mobil 44px kontroller, boş/yetersiz veri, yeniden açma, sıfır/negatif delta ve tarayıcı hataları doğrulanmalı.

Kaynak: Binance USDⓈ-M `aggTrades` / `solusdt@aggTrade`. Bu, agresif işlem yönüdür; pozisyon long/short, emir defteri veya footprint değildir. Başlangıç ve kesinti dilimleri kısmi veridir. Pilot yalnız açık piyasa verisi okur; trading motoru veya emir çalıştırmaz.

## Kullanım

Uygulama menüsünde **Alım–satım akışı** veya `/uygulama/akis` → **Canlı kaydı başlat**. BTCUSDT, ETHUSDT veya SOLUSDT perpetual seçilebilir; ilk istekte son 1.000 aggregate trade alınır. Devamında `fromId=sonKimlik+1` kullanılır. Normal sorgu aralığı 3 saniyedir; dolu sayfalar sıradaki kimlikten alınarak birikmiş veriler tüketilir. Kayıt başladıktan sonraki bağlantı kopması/kota hatasında en fazla beş deneme ve en fazla 60 saniyelik bekleme uygulanır. Kaynak zamanı ve yerel alınma zamanı ayrı gösterilir; 15 saniyedir yeni veri yoksa gecikme durumu görünür.

### Başlangıç hazırlığı ve hata mesajları

Dosya açılmadan ve mevcut oturum değiştirilmeden önce sembolün fiyat adımı doğrulanır. Bu salt okunur metadata GET isteği, geçici 408/500/502/503/504, bağlantı kesilmesi veya zaman aşımında en fazla üç kez denenir. Beklemeler 500 ms ve 1 saniye; hazırlığın toplam süre sınırı 20 saniyedir. Başlat düğmesi bu sırada **Başlatılıyor…** gösterir. Sayfadan ayrılma hazırlığı iptal eder.

429/418 durumunda `Retry-After` bekleme süresi gösterilir; aynı devrede süre dolmadan yeniden başlatmak sağlayıcıya yeni istek göndermez. Geçersiz veri, kalıcı HTTP hatası ve disk hatası otomatik tekrar edilmez. Yeniden deneme yalnız metadata aşamasına aittir; dosya açma ve kayıt başlatma bütünü tekrar edilmez.

Kaynak hataları `source_unavailable`, `source_timeout`, `source_rejected`, `source_rate_limited`, `metadata_invalid`; saklama hataları `recording_storage` veya `recording_quota` koduyla ayırt edilir. Kullanıcıya açıklayıcı Türkçe mesaj gösterilir. Tanı kayıtları aşama, sembol, deneme ve güvenli durum/tür bilgisini içerir; sağlayıcı yanıt gövdesini veya ham istisna ayrıntısını içermez.

**Durdur ve incele** dosyayı kapatır. **Kayıtlı oturum → Oturumu aç** ile aynı mum/akış verileri geri yüklenir; grafik Replay'i kullanılır. Canlı snapshot geldiğinde mevcut grafiğin güvenli yenileme davranışı gereği Replay duraklar; kesintisiz tarihsel inceleme için önce kayıt durdurulur. Uygulama içi sayfa değişimi bağlantıyı durdurur; kopmuş tarayıcı devresi framework tarafından atıldığında da hizmet kapanır.

Grafikte yeşil alış çubukları pozitif, kırmızı satış çubukları eksenin altında; mavi çizgi deltadır. Bilgi satırındaki satış miktarı pozitif hacimdir. Hacim paneli SOL baz miktarı, akış paneli USDT işlem tutarıdır. 5 saniyelik mumların OHLCV'si kaydedilen işlemlerden üretilir. `m=true` alıcı maker olduğundan agresif satış; `m=false` agresif alıştır. Her pakette `p×q` ile tutar hesaplanır. Bunlar Binance aggregate paketleridir; tekil borsa emir sayısı olarak yorumlanmaz.

Kaynak şeması ve sınırlar: [Binance USDⓈ-M Market Data / Compressed Aggregate Trades](https://developers.binance.com/en/docs/catalog/core-trading-derivatives-trading-usd-s-m-futures/api/rest-api/market-data). REST kaynağı son 48 saatle sınırlıdır; bu pilot geçmişi eksiksiz doldurduğunu veya 24 saatlik toplam verdiğini iddia etmez. İlk/son dilim, kimlik boşluğu ve bağlantı kesintisine komşu dilimler kısmi gösterilir. Bağlantı kopmasından sonra aynı kimlikten devam edilse bile kesinti işareti ihtiyatlı biçimde korunur.

## Saklama ve erişim

### Kayıtlı oturumları yönetme

Menüde **Kayıtlı oturumlar** veya akış sayfasındaki **Kayıtları yönet** bağlantısı `/uygulama/kayitlar` ekranını açar. Coin, başlangıç/bitiş tarihi ve ad/not araması birlikte kullanılabilir. Tarih sınırları dahildir; tarihler sunucunun yerel saatine göredir. Kullanılan alan ve 20 oturum / 256 MB toplamı filtrelerden etkilenmez.

Tarih alanları, kartlar ve grafik tarihleri **gg/aa/yyyy** biçimindedir. Alan biçimi tarayıcı dilinden bağımsızdır; takvim seçimi korunur. `29102026` gibi sekiz rakam da `29/10/2026` olarak kabul edilir. Geçersiz gün ve ters aralık açıklanır; filtreleri temizleme, hatalı tarih taslağını da sıfırlar. Aynı tarih bileşeni strateji karşılaştırması ve gerçek veri demosunda zorunlu tarih/minimum/maksimum denetimlerini uygular.

Her kart kayıt süresini, dosya boyutunu, işlem sayısını ve işlem/defter kesintilerini gösterir. Süre başlatma ile kapanış arasındadır; başlangıçta alınan geçmiş işlemlerin zaman aralığı değildir. **Doğrulandı** tüm dosyanın Replay ile aynı v1–v4 okuyucusundan geçtiğini belirtir. **Kesintili · Doğrulandı** dosyanın tutarlı olduğunu, fakat kayıtta kesintiler bulunduğunu gösterir. Kullanımdaki, eksik kapanışlı veya bozuk dosya sağlıklı gösterilmez. Değişmemiş dosyanın doğrulama özeti hizmet kapsamı içinde boyut/son yazma zamanıyla önbelleklenir; açma ve dışa aktarma dosyayı tekrar doğrular.

**Adı ve notu düzenle** ile isteğe bağlı 80 karakter ad ve 2.000 karakter not saklanır. Boş ad varsayılan etiketi kullanır. Bilgiler ham JSONL'yi değiştirmeyen `<id>.meta.json` yan dosyasına atomik yazılır. Revizyon kontrolü başka pencerede kaydedilmiş bilgilerin eski taslakla ezilmesini veya silinmesini engeller. Adlar akıştaki kayıt seçicisinde de görünür. **Grafikte aç** doğru oturumu Replay için yükler.

**Dışa aktar** bir ZIP indirir: orijinal byte'larıyla `<id>.jsonl` ve ad/not, kayıt özeti, SHA-256 içeren `oturum.json`. Paket sunucunun kullanıcı/alan dizinlerini içermez. ZIP geçici dosyadan, yetkili Blazor devresi üzerinden aktarılır; aktarım bitince geçici dosya kapatılarak kaldırılır. Dışa aktarılan dosyayı içeri alma bu özelliğin kapsamında değildir.

### Replay yer imleri ve anlık notlar

Kaydı **Durdur ve incele** ile kapatın veya kayıtlı bir oturumu açın. Grafikte **Replay** seçip bir kaynak mumu belirleyin; **Bu ana yer imi ekle** ile 80 karaktere kadar ad ve 1.000 karaktere kadar not kaydedin. Oturum başına en çok 50 yer imi bulunur. Aynı kaynak anını yeniden seçmek mevcut yer iminin düzenleyicisini açar. İlk iki kaynak mumu, Replay'in üç mum gereksinimi nedeniyle işaretlenmez.

**Replay yer imleri** listesi ad, not ve gg/aa/yyyy biçiminde tarihi gösterir. **Bu ana git** Replay'i duraklatıp tam o 5 saniyelik kaynak mumuna döner. İki grafik açıksa farklı periyotlarda aynı kaynak zamanı izlenir. Mavi grafik noktaları o ana kadar görünen yer imlerini gösterir; büyük periyotta aynı muma düşen işaretler gruplanır. Gelecekte kalan noktalar Replay sırasında gizlenir.

Yer imleri UTC saniyesiyle aynı `<id>.meta.json` dosyasında saklanır; ham JSONL değişmez. Oturum ad/not düzenlemesi yer imlerini korur, ZIP'in `oturum.json` dosyası `bookmarks` dizisini içerir. Oturum silinince yer imleri de yan dosyayla kaldırılır. Eski yan dosyalar yer imi olmadan açılır. Metadata üst sınırı Unicode notlar dahil 512 KB'dır; yeni SQL şeması yoktur.

**Düzenle** zamanı ve kimliği korur; **Sil** yalnız seçilen yer imi ve notu için onay ister. Eski revizyon veya belirsiz bağlantı sonucunda taslak korunur ve tekrar kaydetme engellenir. Pencereyi kapatıp **Listeyi yenile** ile güncel durumu alın. Her işlem gerçek kayıt dosyasını ve kullanıcı/alan erişimini yeniden doğrular. Notlar tarayıcı depolamasına ve uygulama loglarına yazılmaz.

### Oturumları silme ve erişim

**Sil** önce kaydı adıyla gösteren bir onay açar. **Vazgeç/Escape** dosyaya dokunmaz; **Evet, kalıcı olarak sil** yalnız seçili kaydı ve yan bilgisini kaldırır. Kullanımdaki dosya başka tarayıcı devresinden de değiştirilemez, silinemez veya dışa aktarılamaz. Her işlem geçerli kullanıcı/alanı ve güncel alan erişimini denetler; kayıtlar diğer üyelere veya yöneticilere açılmaz. Yeni SQL tablosu veya migration yoktur.

Hizmet açıkça başlatılınca çalışır; otomatik trading worker değildir. Kayıt kökü sunucunun `App_Data/MarketFlow/{workspaceId}/{userId-SHA256}/` dizinidir. Dosya adı yalnız sunucunun ürettiği GUID'dir. Listeleme/açma her işlemde doğrulanmış çalışma alanı ve kullanıcıya bağlanır; dosyalar wwwroot'ta değildir. Önizlemenin App_Data dizini de Git'ten hariç tutulur.

JSONL başlığı sürüm, kaynak URL'si, sembol, UTC zaman ve 5 saniye periyodunu taşır. Ham sağlayıcı satırları ve alınma zamanları, kesinti işaretleri ve son olay/kesinti sayılı kapanış özeti yazılır. Yinelenen kimlik yeniden sayılmaz; aynı kimlikte farklı içerik, sırasız/geçersiz veri, eksik kapanış veya uyuşmayan özet reddedilir. Şema/kayıt hatasında veri otomatik sentetiğe çevrilmez.

Oturum 1 saat, 250.000 paket ve yaklaşık 64 MB ile sınırlıdır; boyut denetimi yanıt yazımı sonunda yapıldığı için son batch kadar aşım olabilir. Yeni kayıt başlangıcında kullanıcı için 20 dosya / 256 MB kotası denetlenir; geçmiş dosyalar otomatik silinmez. Tek HTTP yanıtı 512 KB / 1.000 pakettir. Bu ilk sürüm sınırlı bir yerel pilottur; çok kullanıcılı ortak piyasa yayını veya kalıcı yüksek hacimli veri arşivi değildir.

## Tekrar çalıştırılabilir doğrulama

Servis E2E için `.playwright-mcp/market-flow-evidence/source-aggtrades.json` ve bağımsız Decimal referansını içeren `expected.json` bulunmalıdır. Kaydedilmiş gerçek kaynak cevabı HTTP fixture olarak oynatılır; gerçek dosya saklama/açma ve kimlik sırası uçtan uca çalışır:

```powershell
python tools/prepare_market_flow_evidence.py
dotnet restore tools/Alpheon.FlowVerify/Alpheon.FlowVerify.csproj --packages C:\Users\User\.nuget\packages --source C:\Users\User\.nuget\packages -p:NuGetAudit=false
dotnet run --project tools/Alpheon.FlowVerify/Alpheon.FlowVerify.csproj --no-restore
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore
dotnet build tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-restore
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-build --no-restore --no-launch-profile
```

Kayıtlı kaynak ekranı `/akis-dogrulama`; gerçek bağlantı ekranı `/uygulama/akis`. Playwright `browser_run_code_unsafe` aracında `filename: tools/verify_market_flow.cjs` (kayıtlı veri) veya `filename: tools/verify_market_flow_live.cjs` (kısa gerçek bağlantı, iki kayıt oluşturur ve kapatır) kullanılır. Araçların döndürdüğü JSON ayrı sonuç dosyalarına saklanır. Önizleme yalnız loopback üzerinde çalışır; üretim yayını değildir.

Hazırlama betiği mevcut ham cevabın hash'ini doğrular; dosya yoksa bir public GET yapar. Yeni kesit için `--refresh` kullanıp servis ve tarayıcı E2E'sini tekrar çalıştırın.

## 15.10.2026 kanıtları

- Servis ve dosya E2E: **20/20**. Gerçek kaynağın 1.000 paketinden üretilen 63 dilimde decimal OHLCV/alış/satış/delta eşleşti. Yeniden açma, tekrar saymama, kimlik boşluğu, kesinti/yeniden deneme, kullanıcı/çalışma alanı ayrımı, yol geçişi, bozuk veri/kayıt ve disk başlangıç hatası doğrulandı.
- Kayıtlı kaynak grafik E2E: **14/14**. 61 seçilebilir Replay kesitinin alış/satış/delta değerleri ve son noktaları, saniyeli zaman etiketi, crosshair, aç/kapat ve mobil hedefler geçti.
- Gerçek public API + Blazor + dosya E2E: **7/7**. İlk kayıt 1.000'den 1.015 pakete ilerledi; durdurma/yeniden açma aynı verileri gösterdi. İkinci kayıt uygulama içi gezinmeyle kapandı. Gerçek dosyaların kapanış özeti, ID sürekliliği, SHA-256 ve kapandıktan sonra değişmemesi ayrıca `live-recording-audit.json` ile doğrulandı.
- Gösterge regresyonu **29/29**, etkileşimli grafik **37/37**, gerçek mum/işlem regresyonu **36/36**. Tarayıcı çalışma hatası yok. Gizli akış düğmesinin 0px boyutunu yanlışlıkla kontrol eden eski mobil test, yalnız görünür kontrolleri ölçecek şekilde düzeltildi.
- Web ve UiPreview derlemeleri 0 uyarı / 0 hata. Sandbox .NET TLS/SSPI bağlantıyı engelledi; aynı kaynak Python'dan okundu. İstemci kodu değiştirilmeden yalnız loopback önizlemesi izinli kullanıcı ortamında başlatılarak gerçek HTTPS akışı doğrulandı. Paket geri yüklemesinde yerel NuGet önbelleği ve açık paket yolu kullanıldı.
- Tüm kanıtlar `.playwright-mcp/market-flow-evidence/` dizinindedir. Servis hata senaryoları simüle edilmiş HTTP cevaplarıdır; gerçek bağlantı kanıtı ayrı tutulur. SQL, paper trading, testnet veya gerçek emir akışı çalıştırılmadı.
