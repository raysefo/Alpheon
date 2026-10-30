# Terminal: zaman dilimi, sembol ve karşılaştırma

25 Ekim 2026 kullanıcı onayı: üç adım sırayla uygulanır. Mevcut SOLUSDT akışı ve kayıtlar temel alınır. İlk sembol listesi BTCUSDT, ETHUSDT ve SOLUSDT; iki grafik aynı oturumu bağımsız 5/15/60 saniyelik sürelerde inceler. Ana ve karşılaştırma görünümünde zaman aralığı, crosshair zamanı ve Replay kesiti eşitlenir. Masaüstünde yan yana, dar ekranda alt alta yerleşir.

## Uygulamadan önce başarısızlık ve E2E senaryoları

- Üç kaynak dilimi mevcutken büyük periyodun tek kısmi mumu da gösterilmeli; sırf görüntüde üç büyük mum oluşmadığı için Replay grafiği boşaltılmamalı. Eksik veriyi tamamlamak için mum üretilmemeli.

1. Zaman dilimi: ham 5 saniyelik OHLCV/alış/satış/fiyat seviyesi tutarları korunmalı; kısmi/kesintili veriler ve zaman boşlukları birleşimde gizlenmemeli. Replay kaynağı önce kesilmeli, sonra gruplanmalı. Süre geçişi gerçek zaman sınırını, çizim modelini ve AVWAP başlangıcını değiştirmemeli; EMA/RSI/ATR yeni mumlarla hesaplanmalı. Tercih yenilemede geri gelmeli. Ayrıntılı senaryolar TIMEFRAME-SCENARIOS.md ve TIMEFRAME-E2E-SCENARIOS.md altında tutulur.
2. Sembol: yalnız izin verilen sembol sorgulanmalı; kayıt ve snapshot doğru sembolü taşımalı. Aynı işlem kimliği farklı oturum/sembollerde birbirine karışmamalı. Kaynak fiyat adımı doğrulanmalı ve footprint/profil seçimlerine yansımalı. Desteklenmeyen sembol, eksik/bozuk metadata ve farklı sembollü paket güvenli hata vermeli. Başlatmadan önce doğrulama başarısızsa incelenen eski kayıt bozulmamalı. Eski sürüm SOLUSDT kayıtları yeniden açılmalı, yeni kayıtlar metadata ile aynı sonuçları üretmeli. Kayıt seçimi sembolü güncellemeli; çalışan kayıtta sembol değişimi engellenmeli. Kullanıcı/çalışma alanı sınırları korunmalı.
3. İki grafik: aç/kapat her seferinde yalnız iki örnek oluşturmalı, eski dinleyici/saat kalmamalı. Her grafiğin zaman dilimi ve araç tercihleri bağımsız tutulmalı; eşitleme yalnız aynı çift içinde olmalı. Fare zoom/pan, crosshair ve Replay UTC zamanı üzerinden eşleşmeli; fiyat koordinatları veya mum indeksleri kopyalanmamalı. Eşitleme geri besleme döngüsü oluşturmamalı. Tek Replay saati etkili olmalı; iki grafikten de oynat/duraklat/adım/sıfırla çalışmalı. Görünür zaman aralığı ve çizimler süre değişimiyle kaymamalı. Eşleşmeyen/kesintili zamanda sahte fiyat üretilmemeli. Karşılaştırmayı kapatmak ana grafiği veya kaydı silmemeli.
4. Entegrasyon: 375/414/768/1024/1440 px genişlikler, 44 px dokunma hedefleri, klavye, tam ekran/çıkış, boş ve az veri, eski düzen kaydı, sayfadan ayrılma ve iki grafik arasında odak doğrulanmalı. Mevcut çizim, terminal, Replay, AVWAP ve footprint hizalaması regresyonları çalıştırılmalı.

## Kanıt sınırı

Tarayıcı E2E'si gerçek üretim bileşenlerini yerel önizlemede çalıştırır. Kaydedilmiş açık piyasa paketleri, sentetik hata senaryoları ve varsa yeni açık piyasa okumaları raporda ayrı belirtilir. Hesap/emir veya üretim yayını bu kapsamda değildir. Her aşama için tekrarlanabilir JSON sonuçları ve ekran görüntüleri saklanır. Birim testleri eklenmez.

## Tamamlanan kullanım

1. **Periyot:** Akış grafiğinde 5 sn, 15 sn ve 1 dk seçilir. Aynı kaydın mumları, hacmi, fiyat seviyeleri ve göstergeleri yeniden gruplanır. Replay'in kaynaktaki zamanı sabit kalır; her adım bir 5 saniyelik kaynak dilimidir. Önce kaynak kesilir, sonra büyük mum oluşturulur. Kısmi ilk/son mumlar ve kesintiler korunur. Yeterli kaynak varken ilk tek büyük mum da görünür; göstergeler yetersiz geçmişte “hazırlanıyor” der. Çizim ve CVD/AVWAP başlangıçları kaynak zamanında saklanır.
2. **Sembol:** `/uygulama/akis` üzerindeki BTCUSDT / ETHUSDT / SOLUSDT seçimi yeni kayıt içindir. Çalışan kayıtta seçim kilitlidir. İncelenen kayıt kendi sembolünü ve fiyat adımını gösterir; başka bir kayıt açıldığında seçim de güncellenir. Sunucu izin listesini ve borsanın TRADING/PERPETUAL/USDT bilgisini doğrular. Fiyat adımı `PRICE_FILTER.tickSize` alanından alınır; `pricePrecision` yerine kullanılmaz. [Resmi kaynak şeması](https://developers.binance.com/en/docs/catalog/core-trading-derivatives-trading-usd-s-m-futures/api/rest-api/market-data). Footprint/profil adımları bu değerin 1/5/10/50 katlarıdır; kuruş altı fiyat etiketleri ayrıdır.
3. **İkinci grafiği aç:** Aynı oturum iki periyotta açılır. İlk görünüm 5 sn, karşılaştırma 1 dk ile başlar; her tarafın son periyot ve araç tercihi kendi görünümünde hatırlanır. Desktop'ta yan yana, 1024 px altındaki görünümde alt alta yerleşir. Zoom/pan UTC aralığıyla bağlanır. Ortak imleç aynı anı gösterir; karşı tarafta o anı kapsayan mum okunur. Replay iki taraftan yönetilebilir ve tek saat ilerler. Karşılaştırmayı kapatmak onun dinleyicilerini/saatini temizler; ana çizimleri silmez. Çizim kapsamları iki görünümde bağımsızdır.

Yeni JSONL kayıtları sürüm 2'dir ve sembol/fiyat adımını içerir. Sürüm 1 SOLUSDT kayıtları 0,01 fiyat adımıyla açılmaya devam eder. Geçersiz sembol veya kaynak metadata'sı incelenen kaydı değiştirmeden reddedilir. Bozuk tutar, yinelenen zaman ve eski kısmi veri işaretleri gruplamada kaybolmaz; doğrulanamayan tutarlar, CVD/AVWAP çizgileri ve footprint işaretleri temizlenir.

## Doğrulama sonucu — 25 Ekim 2026

**383/383 E2E kontrolü geçti.**

| Paket | Kontrol | Tekrarlama aracı |
| --- | ---: | --- |
| Zaman dilimi ve bağımsız kaynak/önek hesapları | 29 | `tools/verify_timeframes.cjs` |
| Üç sembol, HTTP hata senaryoları ve gerçek JSONL turu | 86 | `tools/Alpheon.MultiFlowVerify` |
| Önceki gerçek SOL kaydı, kesinti, ID, saklama ve erişim | 26 | `tools/Alpheon.FlowVerify` |
| Gerçek akış sayfası, sembol seçimi ve fiyat adımları | 22 | `tools/verify_multi_symbols.cjs` |
| İki grafik, native fare, ortak Replay, yalıtım ve temizleme | 26 | `tools/verify_chart_pair.cjs` |
| Terminal, tam ekran ve düzen | 28 | `tools/verify_terminal_layout.cjs` |
| Saklama/kapsam/tam ekran hata durumları | 14 | `tools/verify_terminal_edges.cjs` |
| Mevcut grafik ve Replay | 37 | `tools/verify_interactive_chart.cjs` |
| Çizimler ve kayıt | 28 | `tools/verify_drawings.cjs` |
| AVWAP, eski/kısmi/bozuk veri ve kaynak zamanları | 42 | `tools/verify_vwap.cjs` |
| Footprint sütun hizalaması | 11 | `tools/verify_footprint_alignment.cjs` |
| Çapraz dengesizlik ve yığılmış seviyeler | 34 | `tools/verify_imbalance.cjs` |

- Ayrıca dört gerçek public HTTP GET ile borsa metadata'sı ve BTC/ETH/SOL için 1.000'er paket alındı. Üç kaynak da HTTP 200 döndü. Dönen fiyat adımları BTC 0,10; ETH 0,01; SOL 0,01 USDT idi. Ham yanıtlar, kaynak URL'leri ve alınma zamanı `provider-read.json` içindedir. Bu okuma, üç sembol için canlı arayüz kaydı veya gerçek emir kanıtı olarak sunulmaz.
- Tarayıcı hesap kontrolleri daha önce kaydedilen gerçek 1.000 SOL paketiyle, kaynak öneklerinden bağımsız hesaplarla yapıldı. Çoklu sembol servis/sayfa hata kontrollerinde açıkça sentetik HTTP fixture'ları kullanıldı. Kayıt dosyaları gerçekten yazıldı ve açıldı. Görsel genişlikler 375/414/768/1024/1600 px; terminal/regresyon paketleri ayrıca 1440 px'i içerir. Bunlar Chromium emülasyonlarıdır, fiziksel telefon kabulü değildir.
- Karşılaştırma kapatılırken sürücü Replay saatinin durduğu, tekrar aç/kapat sırasında tek üye kaldığı, başka eşitleme grubunun bu çifti değiştiremediği ve farklı gösterge hazırlık metinlerinin fiyat panellerini hizasız bırakmadığı doğrulandı.
- Son Web ve UiPreview derlemeleri sıfır hatayla tamamlandı. Yerel paket önbelleğinden geri yüklemede `NuGetAudit=false` kullanıldı; bu derleme önceki `System.Security.Cryptography.Pkcs 9.0.11` güvenlik uyarılarının giderildiği anlamına gelmez. Paket sürümleri değiştirilmedi.

## Kanıt ve tekrar çalıştırma

Birleştirilmiş sonuç `.playwright-mcp/market-terminal-evidence/results.json` dosyasıdır. Her paketin kontrol listesi, iki derleme çıktısı, yeni modüllerin statik varlık manifesti doğrulaması, kaynak dosya SHA-256 değerleri, public yanıtlar ve ekran görüntüleri birlikte saklanır. Paylaşılabilir kopya Codex görselleştirme kökündeki `alpheon-terminal-steps-20261025` dizinidir.

Önce Web, sonra UiPreview projesini derleyin. Normal önizleme: `dotnet run --project tools/Alpheon.UiPreview --no-build --no-restore --no-launch-profile`. Gerçek kayıt ekranı `/uygulama/akis`, kayıtlı gerçek kaynak ekranları `/akis-dogrulama` ve `/karsilastirma-dogrulama` adresleridir. Kaynak fixture'ları yoksa mevcut hazırlama araçlarını kullanın; yeni canlı kaynak indirmesini eski sabit kaydın yerine otomatik koymayın.

Sembol servis paketi `dotnet run --project tools/Alpheon.MultiFlowVerify --no-restore` ile kendi HTTP/disk fixture'larını üretir. Sembol sayfa paketi için önizlemeyi yalnız o koşuda `ALPHEON_PREVIEW_FLOW_FIXTURE=1` ile başlatın; üretim servisi korunur, yalnız HTTP kaynağı izole veriye bağlanır ve dosyalar ayrı doğrulama köküne yazılır. Bu ortam değişkeni üretim uygulamasında kullanılmaz. Diğer `.cjs` dosyaları Playwright `browser_run_code_unsafe` aracında `filename` olarak çalıştırılır; her biri izole tarayıcı bağlamı kullanır ve sonuç JSON'u döndürür. Sonuçları birleşik klasöre kaydedip `python tools/finalize_market_terminal_evidence.py` çalıştırın.
