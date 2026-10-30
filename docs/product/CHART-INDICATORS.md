# Grafik göstergeleri

## Koddan önce belirlenen E2E senaryoları

- EMA 20/50/200 ve ATR, aynı OHLCV ve ayarlarda `alpheon_core.calculate_indicators` ile eşleşmeli.
- EMA başlangıcı ilk kapanış, adjust=False; ilk 19/49/199 değer boş olmalı. ATR rolling mean, ilk 19 değer boş; Wilder ATR kullanılmamalı.
- RSI motor filtresi olarak sunulmamalı. Yardımcı RSI 14, ilk 14 fiyat farkının basit ortalamasıyla başlayıp Wilder düzeltmesi uygular; sabit seri 50, yalnız artan 100, yalnız azalan 0.
- Yetersiz geçmişte sıfır değer çizilmemeli; hazırlık durumu görünmeli.
- Replay, ileri ve geri seçimde gelecek gösterge noktalarını gizlemeli. Aynı geçmişi tek başına hesaplamakla tüm serinin o tarihteki sonucu aynı olmalı.
- Yenileme, sembol değişimi, boş veri, bozuk mum, aç/kapat ve benchmark birlikte çalışmalı. Gösterge panelinden crosshair aynı zamanın değerlerini göstermeli.
- Aktif strateji ayarları (ATR periyodu, stop çarpanı) kullanılmalı; ayar yoksa varsayılan olduğu belirtilmeli. Çok zaman dilimli stratejilerde ham ATR çarpımı gerçek risk stopu olarak sunulmamalı.
- Mobilde okunabilir paneller ve en az 44px kontroller; tarayıcı hatası olmamalı.

Gösterge hesaplamaları yalnız yüklenmiş mum geçmişini kullanır. Farklı başlangıç geçmişi olan motor EMA değeri birebir aynı olmayabilir. RSI yardımcı analizdir; motorun işlem kuralları değişmez.

## Kullanım ve hesap kaynağı

Genel bakış grafiğinde EMA, RSI ve ATR düğmeleri görünür. EMA 20/50/200 fiyat panelindedir; hacim, RSI ve ATR kendi ölçeklerinde alt panellerdedir. Crosshair hangi panelde olursa olsun aynı mumun fiyat ve göstergelerini gösterir. Aç/kapat seçimi yenilemede ve sembol geçişinde korunur. Replay tüm serileri aynı zaman kesitinde tutar; ilk geçerli değer oluşana kadar hazırlık etiketi ve boş veri noktası kullanılır.

`Dashboard.razor`, `PerformanceDto.LatestRun` içindeki `config` değerini bileşene iletir. Geçerli `atr_period` ve `stop_atr_multiplier` kullanılır; ayar okunamadığında ATR 20 ve 1,5 çarpanı grafik varsayılanı olarak açıkça belirtilir. EMA dönemleri motor kodundaki sabit 20/50/200 değerleridir. ATR, true range'in basit hareketli ortalamasıdır. RSI 14, klasik ilk 14 fark ortalamasıyla başlatılan Wilder düzeltmesidir; 30/70 yalnız yardımcı referanstır.

`wwwroot/js/market-chart-indicators.js`, motorun EMA/ATR formüllerinin tarayıcı karşılığıdır. Hesaplama sunucuya fare/Replay istekleri göndermez. ATR × çarpan gösterilen mum için örnek mesafedir; özellikle çok zaman dilimli motorun `risk_atr` tabanlı gerçek stopuyla eşitlik iddiası yoktur. Açık pozisyon stopları mevcut pozisyon kayıtlarından gösterilmeye devam eder.

## Tekrar çalıştırma

Repo kökünde (gerçek grafik snapshot'ı yoksa önce `python tools/prepare_real_chart_evidence.py`):

```powershell
python tools/prepare_indicator_evidence.py
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore
dotnet build tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-restore
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-build --no-restore --no-launch-profile
```

Ekran: `http://127.0.0.1:5199/gosterge-dogrulama`. Playwright `browser_run_code_unsafe` aracında `filename: tools/verify_chart_indicators.cjs` çalıştırılır; dönen JSON `results.json` olarak saklanır. Mevcut regresyonlar: `tools/verify_interactive_chart.cjs` ve `tools/verify_real_chart.cjs`.

Hazırlama betiği ilk çalışmada yalnız tek, sınırlı, anahtarsız Binance futures kline GET isteğiyle 330 gerçek kapanmış mum indirir. Sonraki çalıştırmalar kayıtlı ham yanıtın SHA-256'sını doğrular. Gerçek Python `alpheon_core.calculate_indicators` fonksiyonu EMA/ATR için referans üretir; RSI için bağımsız pandas Wilder referansı kullanılır. Strateji/backtest/emir çalıştırılmaz. Test ATR 7 × 2,4 ayarı arşiv işlemlerinin üretildiği ayar olarak sunulmaz.

## 15.10.2026 doğrulaması

- Gösterge E2E: **29/29**. İki ATR ayarında (20 × 1,5 ve 7 × 2,4), 330 mum üzerinde toplam 3.936 değer/hazırlık karşılaştırması; en büyük mutlak fark `3.552713678800501e-14`.
- EMA 200'ün ilk noktası, Replay adımı, tüm prefix nokta sayıları, gelecek fiyatların geçmişi değiştirmemesi, RSI düz/yükselen/düşen seri sınırları, ayar hatası, MTF açıklaması, boş veri, gösterge paneli crosshair'i, mobil 44px hedefler, benchmark birlikte çalışma, tüm göstergeleri kapatma ve yenilemede seçimin korunması geçti.
- Önceki sentetik grafik E2E: **37/37**; gerçek mum/işlem zamanı regresyonu: **36/36**. Tarayıcı çalışma hatası yok.
- Web ve UiPreview derlemeleri 0 uyarı / 0 hata. İlk UiPreview derlemesi eski önizleme sürecinin DLL kilidi nedeniyle başarısızdı; bu süreci kapattıktan sonra güncel derleme ve E2E tamamlandı.
- Gösterge modülü standart `/js/market-chart-indicators.js` yolundan yüklenir. Web statik dosya manifestinde yayın kopyalama bilgisi (`PreserveNewest`) doğrulandı; önizlemeye özel modül rotası kullanılmaz.
- Kanıtlar: `.playwright-mcp/indicator-evidence/` içinde ham mumlar, URL/çekilme zamanı/hash, motor kaynak hash'i, referans snapshot, JSON sonuçlar ve masaüstü/mobil PNG'ler.
- Bu çalışma yerel arayüz ve hesap doğrulamasıdır. Canlı paper işlem doğrulaması ve üretim yayını kapsamı değişmedi.
