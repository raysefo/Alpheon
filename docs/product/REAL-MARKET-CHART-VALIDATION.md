# Gerçek verili grafik doğrulaması

## Uygulamadan önce belirlenen hata senaryoları

- Paper defterinin boş olması: canlı paper işlemi varmış gibi gösterilmemeli; salt okunur sayım saklanmalı.
- Spot/futures veya sembol karışması: arşivdeki perpetual işlemler yalnız aynı sembolün futures mumlarıyla eşleşmeli.
- Kaynak cevabının eksik, tekrarlı, sırasız, kapanmamış veya bozuk OHLCV içermesi: doğrulama durmalı; sentetik veriye geçilmemeli.
- Milisaniye/saniye, UTC/yerel saat dönüşümü: ham kaynak, DTO, crosshair ve Replay aynı mumu göstermeli.
- İşlem fiyatı mum kapanışına eşit varsayılmamalı; işaret ayrıntısındaki fiyat CSV kaydına eşit olmalı.
- Aralık dışındaki veya eksik mum boşluğundaki işlem son/önceki muma yapıştırılmamalı.
- Replay seçilen kapanmış mumun OHLCV'sini ve o mum içindeki işlemleri göstermeli; sonraki mum ve işlemleri gizlemeli.
- Giriş, kapanış, long/short, kâr/zarar ve küçük fiyat hassasiyeti kaybolmamalı.
- Kaynak bulunamazsa doğrulama ekranı anlaşılır hata göstermeli.
- Mobilde grafik, kaynak açıklaması ve Replay kontrolleri taşmamalı.

## Kapsam

Gerçek piyasa mumları anahtarsız Binance USDⓈ-M futures kline GET uç noktasından alınır.
Mevcut `reports/paper_replay/trades.csv` tarihsel simülasyon arşividir; canlı paper defteri değildir.
Bu doğrulama yeni strateji koşusu veya emir üretmez. Arşivdeki pozisyon özetlerinden giriş ve son çıkış işaretleri oluşturulur; ara TP1 dolumları bu CSV'den yeniden üretilmez. Girişe net kâr yazılmaz; çıkışta gösterilen net toplam pozisyon sonucudur.

## Tekrar çalıştırma

Repo kökünde:

```powershell
python tools/prepare_real_chart_evidence.py
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore
dotnet build tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-restore
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-build --no-restore --no-launch-profile
```

İlk komut eksik kaynakları indirir; sonraki çalıştırmalar kayıtlı ham yanıtların hash'ini doğrular. Üç kısa GET isteğini yenilemek için `--refresh` ekleyin. Uzun strateji Replay'i çalıştırılmaz.

Ekran: `http://127.0.0.1:5199/grafik-dogrulama`. Gerçek `MarketChart.razor` bileşeni, sözleşme DTO'ları ve uygulama yerleşimi kullanılır. Kaynak bağlantısı, çekilme zamanı ve SHA-256 ekrandadır. Sayfa yalnız UiPreview projesindedir.

Playwright `browser_run_code_unsafe` aracında `filename: tools/verify_real_chart.cjs` çalıştırılır. Dönen JSON'u `.playwright-mcp/real-chart-evidence/results.json` olarak saklayın. Önceki sentetik regresyon: `tools/verify_interactive_chart.cjs`. Eksik dosya senaryosu: `snapshot.json` dosyasını geçici yeniden adlandırıp sayfayı yeni tarayıcı bağlamında açın; açıklayıcı hata ve snapshot URL'sinde 404 beklenir, sonra dosyayı geri getirin.

## 15.10.2026 sonuçları

- 243 gerçek, kapanmış ve kesintisiz 4h mum: SOL long (80), SOL short (79), XRP short (84). Kaynak: `https://fapi.binance.com/fapi/v1/klines`; spot ile karıştırılmadı. Kaynak şeması mevcut `alpheon_core.MarketDataProvider` ile aynı.
- 3 mevcut tarihsel pozisyon özetinden 6 giriş/son çıkış işareti. İşlem fiyatları mum kapanışına zorlanmadan arşiv değerleriyle eşleşti.
- 36/36 gerçek veri + sınır E2E kontrolü; 237 seçilebilir Replay mumu için OHLCV/saat/prefix karşılaştırması (ilk iki mum Replay başlangıcı olamaz). Crosshair kaynak değerleri, zoom, pan, gelecek işaretlerin gizlenmesi, UTC/İstanbul, mobil 44px hedefler ve kontrast dahil. Tarayıcı çalışma hatası: 0.
- Ek eksik snapshot E2E: anlaşılır hata + 404 geçti. Dosya geri yüklendi.
- Önceki sentetik grafik regresyonu: 37/37. Web ve UiPreview derlemeleri: 0 uyarı, 0 hata.
- Düzeltmeden önce aralık dışı, veri boşluğu ve mum içi Replay kontrolleri başarısızdı (`before-fix.json`); düzeltmeden sonra geçti.
- Mum aralığı sabit periyotlu motor serisinin en kısa komşu zaman farkından çıkarılır. Replay kapanmış mumun tamamını gösterir; o mumdaki işlemler aynı adımda görünür. Tüm periyotları eksik veya düzensiz seriler için ayrı bir zaman aralığı sözleşmesi gerekir.
- `paper_v2.db`, SQLite `mode=ro` ve `query_only=ON` ile okundu: `trade_history=0`, `positions=0`, `strategy_runs=15`; `market_candles` tablosu yok. Repoda başka SQLite defteri bulunmadı; Development ayarı da bu dosyaya işaret ediyor. Canlı paper doğrulaması **tamamlanmadı**; gerçek ileri-zaman işlem kayıtları gerektiriyor.

Ham yanıtlar, kaynak/hash metadatası, seçili arşiv satırları, ekran görüntüleri ve sonuçlar `.playwright-mcp/real-chart-evidence/` dizinindedir. Canlı emir, trading worker veya üretim yayını çalıştırılmadı.
