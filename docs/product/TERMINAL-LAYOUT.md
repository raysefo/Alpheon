# Terminal düzeni

## Koddan önce belirlenen başarısızlık ve E2E senaryoları

- Varsayılanda araç alanı kapalı olmalı; grafik, mum/gösterge/akış değerleri, Replay ve pozisyon seviyeleri erişilebilir kalmalı. Paneller/Çizimler kısayolları doğru araç sekmesini açmalı. CVD/AVWAP ayarları yalnız ilgili veri varken seçilebilmeli.
- EMA/RSI/ATR/akış/CVD/AVWAP/footprint/profil aç-kapat anahtarları çizgi/paneli gerçekten kaldırıp geri getirmeli; Replay sınırı, çizimler, kaydırma ve hesaplanan değerler korunmalı. Kontrol alanını kapatmak göstergeleri kapatmamalı.
- Kullanıcı/çalışma alanı bazlı sürümlü düzen; sembol/kayıt değişiminde korunmalı, farklı kullanıcı/çalışma alanında karışmamalı. Araç sekmesi, bilgi alanı, görünür mum sayısı ve panel/gösterge tercihleri yeniden açılışta geri gelmeli. Replay ve tam ekran kaydedilmemeli.
- Hatalı JSON/şema, engelli veya dolu saklamada grafik çalışmalı, eski kayıt otomatik bozulmamalı. Varsayılan düzeni geri yükleme yalnız düzen tercihlerini sıfırlamalı; çizimleri/veriyi silmemeli.
- Native tam ekran, çıkış düğmesi, Escape ve fullscreenchange doğru durum/fokus/ölçülere dönmeli. API desteklenmez veya reddedilirse pencere içi geniş görünüm çalışmalı. Çıkış ve dispose sayfa kaydırma kilidini kaldırmalı; iki grafik örneği karışmamalı.
- Tam ekranda çizim, crosshair, zoom/pan, Replay, gösterge ve alt paneller çalışmalı. Gizlenen araç/sekme etkin yarım çizim/AVWAP seçimini bırakmamalı. Geçmiş/geçerli çizimler ve kısmi veri kuralları değişmemeli.
- 375/414/768/1024/1440 px'de taşma olmamalı; kontroller en az 44 px, klavye odağı görünür olmalı. Açılan araç alanı mobilde ve tam ekranda ulaşılabilir olmalı; farklı boyutlarda gerçek bağlamda görsel inceleme yapılmalı.
- Mevcut çizim, grafik, AVWAP ve footprint etkileşimleri yeni araç alanından normal kullanıcı adımlarıyla tekrar sınanmalı. Kanıtlar yerel Blazor üretim bileşeni, ekran görüntüsü ve tekrarlanabilir E2E JSON çıktıları olmalı.

## Kullanım ve kapsam

- Üst çubuktaki **Paneller**, EMA/RSI/ATR/alış-satış akışı/CVD/AVWAP/footprint/hacim profili anahtarlarını açar. **Çizimler** aynı alanı doğrudan çizim araçlarıyla açar. Araç paneli seçicisinden CVD ve AVWAP ayarlarına geçilir. Araçları kapatmak çizimleri veya açık göstergeleri kapatmaz.
- Araç alanı geniş ekranda grafiğin sağında, dar ekranda grafiğin üstünde açılır. Varsayılanda kapalıdır. CVD/AVWAP değerleri kapalıyken de grafiğin üstünde görünür. Footprint ve hacim profili altta tam genişliği kullanır; sütun düzeni korunur. Uzun açıklamalar **Grafik bilgileri** altında toplanır.
- **Tam ekran**, tarayıcının gerçek tam ekran API'sini kullanır. API desteklenmez veya reddedilirse aynı düğme pencereyi kaplayan görünümü açar ve bunu açıkça bildirir. Çıkış düğmesi/Escape önceki sayfa konumuna ve odağa döner. Seçim/çizim işlemi etkinse Escape önce o işlemi iptal eder. Tam ekrandayken arka sayfa klavye odağına kapatılır; çıkış ve dispose önceki durumları geri yükler.
- Düzen bu tarayıcıda kullanıcı ve çalışma alanına göre hatırlanır. Sunucunun doğrulanmış kullanıcı/çalışma alanından ürettiği SHA-256 kapsamı kullanılır. Sembol veya kayıt değişimi aynı düzeni korur; farklı kapsam ayrı tercihler alır. Saklananlar gösterge/panel anahtarları, açık araç alanı ve sekmesi, bilgi alanı ve görünür mum sayısıdır. Replay konumu, tam ekran, işlem verileri ve çizimler düzen kaydına dahil değildir. Bu özellik cihazlar arasında eşitleme yapmaz.
- Bozuk, büyük veya okunamayan kayıtta varsayılanlar açılır ve eski kayıt otomatik üzerine yazılmaz. Dolu saklamada sayfa üzerindeki tercihler çalışmaya devam eder; durum mesajı gösterilir. **Varsayılan düzen** açıkça yalnız düzeni sıfırlar; çizimleri silmez.

## 25 Ekim 2026 doğrulaması

Yerel Blazor önizlemesinde **194/194 E2E kontrolü** geçti:

| Senaryo grubu | Kontrol |
| --- | ---: |
| Yeni terminal, gerçek tam ekran, tercihlerin geri yüklenmesi ve beş genişlik | 28 |
| Kapsam, hatalı/engelli/dolu saklama, alternatif tam ekran ve yaşam döngüsü | 14 |
| Çizim araçları, sürükleme, kayıt ve Replay | 28 |
| Mevcut grafik, zoom/pan, sinyal ve Replay | 37 |
| AVWAP hesaplama ve etkileşim regresyonu | 42 |
| Footprint başlık/gövde/alt satır hizalaması | 11 |
| Footprint çapraz dengesizlik ve yığılmış seviyeler | 34 |

- Gerçek Chromium tam ekranı 1440×1100 görünümü doldurur; grafik alt sınırı 1048 px olarak ölçüldü. Kontrol alanı açıkken de sığma kontrolü geçti. 375/414/768/1024/1440 px'de yatay taşma yok; denetimler en az 44×44 px. Mobil inceleme Chromium görünüm emülasyonudur.
- Üretim statik varlık manifesti yeni `market-chart-layout.js` dosyasını içerir. Web derlemesi başarılı: **0 hata, 4 mevcut NuGet güvenlik uyarısı** (`System.Security.Cryptography.Pkcs 9.0.11`, NU1902/NU1903). UiPreview: **0 hata, 0 uyarı**. Bu değişiklik paket sürümlerini değiştirmez.
- Hesaplamalar için daha önce kaydedilen 1000 gerçek açık piyasa işlemi ve mevcut kayıt kullanıldı. Yeni canlı veri toplama, üretim kimlik doğrulaması, gerçek hesap/emir, fiziksel cihaz veya yayın kabulü yapılmadı. Saklama ve tam ekran API hata durumları izole tarayıcıda açıkça simüle edildi.
- Kanıt klasörü `.playwright-mcp/terminal-evidence`: yedi E2E JSON sonucu, iki derleme çıktısı, beş ekran görüntüsü ve dosya SHA-256 değerlerini içeren `results.json`. Paylaşılabilir kopya Codex görselleştirme klasöründe `alpheon-terminal-20261025` altındadır.

## Tekrarlama

Önce Web, ardından UiPreview projesini derleyip önizlemeyi `http://127.0.0.1:5199` adresinde başlatın. Playwright `browser_run_code_unsafe` aracına aşağıdaki dosyaları `filename` olarak verin; araçlar izole tarayıcı bağlamları kullanır:

| Dosya | Dönen JSON'un kaydedileceği ad |
| --- | --- |
| `tools/verify_terminal_layout.cjs` | `ui-results.json` |
| `tools/verify_terminal_edges.cjs` | `edges-results.json` |
| `tools/verify_drawings.cjs` | `drawings-results.json` |
| `tools/verify_interactive_chart.cjs` | `chart-regression.json` |
| `tools/verify_vwap.cjs` | `vwap-regression.json` |
| `tools/verify_footprint_alignment.cjs` | `alignment-regression.json` |
| `tools/verify_imbalance.cjs` | `imbalance-regression.json` |

JSON sonuçlarını ve derleme çıktılarını kanıt klasörüne kaydettikten sonra `python tools/finalize_terminal_evidence.py` bütün sonuçları, statik varlık manifestini ve kaynak işlem özetini denetler; nihai raporu ve paylaşılabilir kopyayı oluşturur. Ekran görüntüleri terminal E2E dosyası tarafından üretilir.
