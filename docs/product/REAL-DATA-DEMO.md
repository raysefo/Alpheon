# Gerçek geçmiş piyasa verili eğitim

`/demo` → **Eğitim verisi: Gerçek geçmiş piyasa verisi** → enstrüman, UTC başlangıç günü, 7/14/30 günlük dönem ve risk → **Gerçek veriyi al ve çalıştır**.

Kaynak Binance'in anahtarsız piyasa verisi uç noktasıdır: `https://data-api.binance.vision/api/v3/klines`. BTCUSDT, ETHUSDT veya SOLUSDT Spot; 4 saat; en erken 01.06.2020; seçilen bitiş UTC bugünden ileri olamaz. Başlangıç dahil/bitiş hariç kesit ve önceki 500 mum alınır. Sonuçtaki fiyat grafiği gerçek kapanışlardır. Kaynak, çekilme zamanı, seri başına mum sayısı ve SHA-256 gösterilir. Sağlayıcı erişilemiyorsa veya mumlar eksik/tekrarlı/açık/süreksiz/geçersizse sonuç üretilmez. Sentetik veriye otomatik geçilmez.

`training_demo_job.py` mevcut `alpheon_core.BacktestRunner` kullanır; yeni strateji motoru yoktur. `StrategyConfig` 4h Spot Long, 100.000 USDT simülasyon sermayesi ve seçilen risk; dinamik evren kapalı, tek enstrüman ve BTC benchmark. Ön hazırlıkta işlem açılmaz; Spot funding sıfırdır. Kapanan pozisyonlar gerçek motor çıktısıdır; açık kalanlar ayrıca gösterilir. Karar örnekleri geçen filtreleri ve son reddedilenleri içerir, en fazla 12 adettir. İşlem oluşturmak için filtreler gevşetilmez.

Backtest maliyet varsayımları %0,075 taker komisyon, 2 bps spread, 5 bps kayma ve sonraki mumda tam dolumdur. Normal tarihsel yürütme bir **ek 4h mum** gecikmesi ve %90 dolumdur. Maliyet stresi aynı gecikme/dolum, %0,15 komisyon, 15 bps kayma ve 2 bps spreaddir. Bunlar aynı gerçek mumlarda hesaplanan varsayımlardır; canlı paper gözlemi, hesap ücret tarifesi veya gerçek gerçekleşmiş emir değildir. Ortak strateji hash'i değişmez; yürütme varsayımları ayrı ve açıkça belgelenir.

JSON indirme istek, ham mumlu `snapshotJson`, kaynak/zaman/hash ve üç motor sonucunu taşır. `dataHash`, `snapshotJson.klines` nesnesinin alan sırası korunmuş, boşluksuz JSON UTF-8 SHA-256'sıdır. Tekrar koşuda position UUID'leri yenilenir; muhasebe/zaman/sembol/kararlar aynı kalır. Komut:

```powershell
python tools/verify_market_demo_export.py .playwright-mcp/alpheon-real-data/downloaded-market-demo.json --output .playwright-mcp/alpheon-real-data/offline-replay-results.json
```

Sunucu Python ve mevcut Python bağımlılıklarını gerektirir. `PythonEngine:PythonExecutable` kullanılır. `TrainingDemo:ScriptPath` varsayılanı content root'a göre `../../training_demo_job.py`; paket farklı yerdeyse mutlak veya content root'a göre yol tanımlayın. `training_demo_job.py` ve yanındaki `alpheon_core.py` sunucuda bulunmalıdır. SQL, API anahtarı, arka plan trading worker veya migration gerekmez.

Hizmet tek uygulama örneğinde bir motor işi yürütür; meşgulse reddeder. Yeni istekler arasında en az 5 saniye, en fazla iki 15 saniyelik HTTPS isteği ve toplam 90 saniyelik sınır vardır. Başarılı veri/sonuç önbelleği en fazla 24 kayıt / 30 dakika; doğrulanmayan veri önbelleğe alınmaz. Bu sınırlar uygulama örneği başınadır. İptal/sayfa kapanması alt süreci sonlandırır. Parametre değişikliği önceki sonuç ve ilerlemeyi siler.

Doğrulama senaryoları uygulamadan önce `REAL-DATA-DEMO-SCENARIOS.md` içinde yazıldı. Kısa servis/HTTP/gerçek motor E2E, kaydedilmiş gerçek mumları fixture HTTP cevabı olarak kullanır:

```powershell
dotnet run --project tools/Alpheon.TrainingDemoVerify/Alpheon.TrainingDemoVerify.csproj
```

Önce `.playwright-mcp/alpheon-real-data/market-input.json` gerçek veri kaydı bulunmalı; servis testinin geçerli tarihi bu kayıtla 01–30.09.2026'dır. Playwright aracında `filename: tools/verify_real_data_demo.cjs` çalıştırılır; `http://127.0.0.1:5199` önizlemesi önceden başlatılmalıdır. Betik gerçek sağlayıcıdan veri alır, masaüstü/mobil seçim/indirme/senaryo farkı/iptal/geçersiz kılma/sıfırlamayı doğrular ve JSON/PNG üretir. Eski sentetik akış için `tools/verify_training_demo.cjs` korunur. Üretim yayını veya uzun kabul replays'i bu çalışma kapsamında yapılmaz.

11.10.2026 doğrulaması: Web ve önizleme build 0 uyarı/hata; gerçek sağlayıcılı Playwright 30 kontrol ve sekiz PNG (1440/390px), sentetik/rapor akışı regresyonu 27 kontrol, servis/HTTP/ortak motor 13 E2E, indirilen ham mum hash'i ve çevrimdışı tekrar hesaplama 8 kontrol geçti. Gerçek ETHUSDT 01–30.09.2026, %0,50 risk örneğinde iki kapanmış pozisyon; net backtest 202,84 USDT, normal simülasyon 98,55 USDT; açık pozisyon 0. Bunlar simülasyon sonuçlarıdır.

Yerel Windows sandbox .NET TLS/SSPI bağlantısını engelledi; kaynak istemcisi değiştirilmeden önizleme izinli kullanıcı ortamında tekrar başlatıldı ve gerçek HTTPS akışı doğrulandı. Önizleme yalnız loopback üzerinde kalır. Bu, üretim yayını değildir.
