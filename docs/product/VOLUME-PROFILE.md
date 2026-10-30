# Hacim Profili

## Uygulamadan önce belirlenen hata ve E2E senaryoları

- Gerçek kaydedilmiş aggTrade fiyat/miktar/yön verisinden bağımsız Python Decimal referansı hazırlanmalı. Görünür ve sabit zaman aralıklarında her fiyat grubunun alış/satış USDT tutarı, toplamı, deltası ve POC/VAH/VAL eşleşmeli.
- Fiyat grupları 0,01 / 0,05 / 0,10 / 0,50 alt sınırlarıyla hesaplanmalı; tam sınır fiyatları doğru gruba düşmeli. Tutarlar korunmalı, boş fiyat grupları sıfır olmalı.
- POC en yüksek toplam USDT hacimli grup olmalı. Eşitlikte düşük fiyat seçilmeli. Değer alanı POC'tan başlayıp hemen komşu fiyat gruplarının büyük hacimli olanına doğru tek satır genişlemeli; eşitlikte alt fiyat önce alınmalı. İlk kez toplamın en az %70'ine ulaşınca durmalı. VAL alt sınır, VAH üst grubun hariç üst sınırı olmalı. Tek satır, tümü sıfır ve eşit hacim durumları açıkça sınanmalı.
- Görünür aralık mum merkezlerine göre ceil(from)..floor(to) olmalı; zoom, pan, Eski/Yeni, sıfırla ve yeniden boyutlandırma profil aralığını güncellemeli. Sabit aralık pan/zoom ile değişmemeli; ters uç seçimi anlaşılır biçimde tek dilime indirilmeli.
- Replay'in her kesitinde sonraki dilimler ve tutarlar dışarıda kalmalı. Sabit başlangıç Replay'in ilerisindeyse profil boş olmalı. Sonu Replay'in ilerisindeyse hesap son gösterilen dilimde kesilmeli. Oynatma/duraklatma/adım/sıfırla tutarlı olmalı.
- Eksik/bozuk fiyat seviyeleri veya uyuşmayan toplamlar eski profil ve grafik çizgilerini temizlemeli; hata görünmeli. Seviyesiz eski snapshot'ta düğme ve profil gizli olmalı. 120'den fazla fiyat grubunda kesmeden adımı büyütme açıklaması gösterilmeli.
- Aynı canlı mumdaki yeni işlemler toplamı güncellemeli; gerçek oturumu durdurma/yeniden açma aynı profil üretmeli. Kaynak ve kısmi veri durumu belirtilmeli; boşluklar tam veri gibi sunulmamalı.
- POC/VAH/VAL çizgileri profille açılıp kapanmalı, Replay sırasında yalnız geçmiş kesitten hesaplanmalı; pozisyon çizgileri ve diğer göstergeler korunmalı. Sembol/kayıt değişimi eski sabit seçimi temizlemeli. Kaldırma sonrasında dinleyici/saat/animasyon işi kalmamalı.
- Hücre fare ve klavye odağında aynı fiyat/hacim ayrıntısını göstermeli; bar genişlikleri tutarla orantılı olmalı. 375/414/768/1024/1440px görünümde sayfa taşmamalı, kontroller en az 44px olmalı, odak görünmeli.

Bu özellik mevcut SOLUSDT 5 saniyelik işlem kayıtlarına uygulanır. Birim baz SOL miktarı değil USDT işlem tutarıdır. Yerel önizleme kanıtı, üretim yayını veya paper/gerçek emir kabulü anlamına gelmez.

## Kullanım ve hesap

`/uygulama/akis` ekranında kayıt başlatıldığında veya kayıtlı oturum açıldığında **Hacim Profili** görünür. Varsayılan **Grafikte görünür aralık** modu zoom/pan ve görünür mum seçimini izler. **Seçili aralık** modunda başlangıç/bitiş dilimleri seçilir ve grafik kaydırıldığında bu seçim korunur. Başlangıç bitişin sonrasına taşınırsa bitiş de aynı dilime alınır; ters yönde seçimde başlangıç bitişe alınır. Yeni sembol veya farklı başlangıç zamanlı kayıt görünür aralık moduna döner.

Kırmızı ve yeşil yatay parçalar satış ve alış USDT tutarıdır; toplam genişlik, bu profildeki en hacimli gruba oranlıdır. Sayısal toplam her satırın yanında bulunur. POC altın çizgi/çerçeveyle, değer alanı açık maviyle belirtilir. Fiyat satırına fareyle gelmek veya Tab ile odaklanmak fiyat aralığını, satış, alış, toplam ve deltayı gösterir. Grafikte POC, VAL, VAH etiketli noktalı çizgiler aynı hesapla güncellenir; çakışan fiyat etiketleri birleştirilir. Hacim Profili düğmesi görünümü ve bu çizgileri birlikte kapatır.

Fiyat adımı 0,01 / 0,05 / 0,10 / 0,50 USDT'dir. Fiyat grupları 1e8 sabit ölçekle alt sınıra yerleştirilir. En düşük ve en yüksek grup arasındaki boş gruplar sıfır hacimle korunur. Profil en fazla 120 grup gösterir; daha geniş dağılımda veri kesilmeden adımı büyütme açıklaması çıkar. Kaynak seviyeleri ve toplamları doğrulanır; eksik/geçersiz veride eski profil ve çizgiler temizlenir. Sıfır hacimde POC veya değer alanı üretilmez.

POC en büyük alış+satış USDT tutarlı gruptur; eşitlikte düşük fiyat seçilir. Değer alanı POC'tan başlayıp hemen komşu fiyat gruplarının daha hacimlisine tek grup genişler; eşitlikte alt fiyat önce alınır. İlk kez **en az %70** hacme ulaşınca durur; gerçek kapsama yüzdesi özet alanında gösterilir ve %70'i aşabilir. VAL alt grubun dahil alt sınırı, VAH üst grubun hariç üst sınırıdır. POC çizgisi POC grubunun alt sınırını işaretler. Bu yöntem ekrandaki **Hesap yöntemi** açıklamasında da bulunur. Hesaplar tarayıcıda mevcut sunucu fiyat seviyeleriyle yapılır; kayan nokta eşitliklerinde makine hassasiyetine bağlı küçük tolerans uygulanır. Grafik piksel dönüşümünün tam sayı mum sınırında üretebildiği sapma için 1e-8 mantıksal indeks toleransı kullanılır.

Replay her iki modda da hesap sonunu son gösterilen mumla sınırlar. Sabit başlangıç Replay'in ilerisindeyse boş durum; sabit bitiş ilerideyse **Replay sınırında kesildi** açıklaması görünür. Canlı veri geldikçe aynı mumun seviyeleri güncellenir; tarihsel inceleme için önce kayıt durdurulabilir. Kısmi kaynak dilimi veya eksik 5 saniyelik zaman aralığı varsa profil **Kısmi veri** olarak etiketlenir. Kaynak/kayıt sınırları `MARKET-FLOW.md` ve `FOOTPRINT.md` ile aynıdır.

## 15.10.2026 doğrulaması

- Hacim Profili tarayıcı E2E **36/36**: gerçek kaydedilmiş 1.000 işlem / 63 dilimden bağımsız Python Decimal ile hazırlanan **264 profil**, **1.745 fiyat satırı** ve **3.490 bar genişliği** eşleşti. POC, VAL, VAH, tutarlar, delta, alan üyeliği ve kapsama oranı doğrulandı. Zoom/pan, görünür/sabit aralık, Replay, eşit/sıfır hacim, boş grup, eksik veri, yoğun grup koruması, odak, temizleme ve beş ekran genişliği sınandı.
- Gerçek public API + kayıt + soğuk sayfa açılışı E2E **7/7**: aynı 5 saniyelik mumun hacmi yeni işlemlerle değişti. Durdurulan kayıt yeni Blazor devresinde dosyadan açılınca bütün satırlar/özetler aynı kaldı. Replay ilk üç dilimle sınırlı kaldı. **1.007 işlemli** gerçek dosyanın ID sürekliliği/sağlıklı kapanışı ve **36 fiyat grubunun** Decimal toplamı, POC/VAL/VAH ve alan üyeliği ayrıca `live-recording-audit.json` ile doğrulandı.
- Regresyon: etkileşimli grafik **37/37**, göstergeler **29/29**, footprint **25/25**, akış **14/14**, gerçek mum/işlem **36/36**. Toplam **184 E2E kontrolü**, tarayıcı çalışma hatası yok.
- Web ve UiPreview derlemeleri **0 uyarı / 0 hata**. Üretim statik varlık manifesti `js/market-chart-profile.js` modülünü içeriyor. Masaüstü ve mobil ekranlar gerçek uygulama bileşeninde incelendi; 375/414/768/1024/1440px sayfa taşması ve en az 44px kontroller doğrulandı.

Kanıt kökü `.playwright-mcp/volume-profile-evidence/`: `results.json`, `ui-results.json`, `live-results.json`, `live-recording-audit.json`, `reference.json`, ayrı regresyon sonuçları ve `profile-desktop.png`, `profile-mobile.png`, `profile-chart-levels.png`, `profile-live-recording.png`. Kaydedilmiş gerçek veri ve gerçek canlı bağlantı ayrı kanıtlardır; hatalı/boş/eşit hacim senaryoları açıkça belirtilmiş tarayıcı veri mutasyonlarıdır. Üretime yayınlama veya emir/paper kabulü yapılmadı.

## Tekrar çalıştırma

Önce `MARKET-FLOW.md` içindeki kaydedilmiş kaynak/FlowVerify hazırlığı ve Web → UiPreview derleme sırasını uygulayın. Yeni referans için mevcut kaynak cevabı kullanılır; ağdan veri indirilmez:

```powershell
python tools/prepare_volume_profile_evidence.py
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore
dotnet build tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-restore
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-build --no-restore --no-launch-profile
```

Önizleme açıkken Playwright `browser_run_code_unsafe` aracında `filename: tools/verify_volume_profile.cjs` ve kısa gerçek public oturum açıp kapatan `tools/verify_volume_profile_live.cjs` çalıştırılır. Dönen JSON sonuçları `ui-results.json` ve `live-results.json` olarak kaydedilir. Aynı araçla mevcut beş regresyon betiği çalıştırılır; sonuç adları yukarıdaki kanıt dizinindeki `*-regression.json` dosyalarıdır. `python tools/finalize_volume_profile_evidence.py`, sonuçların geçtiğini doğrular, gerçek kaydı bağımsız Decimal ile denetler ve kanıt paketini oluşturur; test veya uzun replay başlatmaz.
