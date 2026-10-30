# Sapma analizi ve eğitim demosu

## Kullanım

- `/demo`: giriş gerektirmeyen dört adımlı eğitim. **Hazır sentetik örnek** modu 18 backtest / 15 paper pozisyonu, iki açık pozisyon ve altı hazırlanmış sinyal taşır. **Gerçek geçmiş piyasa verisi** modu BTC/ETH/SOL USDT Spot enstrümanı, UTC başlangıç günü ve 7/14/30 günlük dönem seçtirir; gerçek kapanmış mumlar ve ortak Python motoru ile hesaplar. Risk/ad, maliyet senaryoları, sürüm koruması ve sıfırlama çalışır. Gerçek emir/hesap/üretim kaydı yoktur. Ayrıntı: `REAL-DATA-DEMO.md`.
- `/uygulama/raporlar`: başarılı backtest ve paper deployment seçip **Sapmayı hesapla**. Mevcut Profesyonel rapor hakkını kullanır; ham işlem dosyası artifact hizmetinin yetki, retention ve SHA-256 kontrollerinden geçer.

Paper deployment başlangıcı, backtest aralığı ve motorun son kayıtlı gözlem zamanının ortak kesiti alınır. Önceki backtest paper başlangıcından önce bitmişse ortak aralık yoktur: aynı sürümü paper gözlem döneminde yeniden backtest edin. İki tarafta yalnız bu kesitte **açılıp kapanan** pozisyonların tam yaşam döngüsü karşılaştırılır. Net PnL, komisyon, funding, kapanan pozisyon sayısı, kazanma oranı ve sembol katkısı gösterilir. Net fark: paper − backtest; göreli farkın paydası mutlak backtest netidir; taban sıfırsa yüzde hesaplanmaz.

Paper ENTRY/TP1/FUNDING/FUNDING_CORRECTION/CLOSE olayları aynı position_id altında toplanır. CLOSE funding alanı kümülatif özet olduğu için tekrar gider yazılmaz. Funding pozitif gider, negatif kredidir. Açık pozisyon MTM sonucu kapsam dışındadır. Ayrı paper spread/kayma kanıtı ve eşleştirilmiş piyasa veri hash’i mevcut değildir; rapor bunları üretmez ve sapmayı nedensellik/istatistiksel anlamlılık diye sunmaz. Testnet emirleri kendi dolum ve mutabakat ekranında kalır.

Python `/internal/v1/drift-evidence` yalnız motor anahtarı + çalışma alanı başlığıyla, read-only SQLite snapshot üzerinden çalışır. Son 500 kayıt kullanılmaz. En fazla 366 günlük kesit ve 50.000 olay/pozisyon sınırı vardır; eksik yaşam döngüsü, bilinmeyen olay, geçersiz zaman veya aşan boyut sonucu engeller. Hizmet seçili deployment’ın kendi loopback motorunu kullanır; başka çalışma alanına/aynı adrese atanmış motora yönlenmez. Şema migration’ı gerekmez.

## Kısa doğrulama komutları

```powershell
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore -v minimal
dotnet run --project tools/Alpheon.UiPreview/Alpheon.UiPreview.csproj --no-launch-profile
python tools/verify_drift_evidence.py --output .playwright-mcp/drift-python-results.json

# Yerel SQL E2E: yalnız benzersiz AlpheonDriftE2E_* veritabanını oluşturup kaldırır.
$env:ALPHEON_RUN_LOCAL_SQL_TESTS='1'
$env:ALPHEON_DRIFT_E2E_OUTPUT=(Join-Path (Get-Location) '.playwright-mcp/drift-sql-results.json')
dotnet test tests-dotnet/Alpheon.Tests/Alpheon.Tests.csproj --no-restore --filter FullyQualifiedName~DriftAnalysisHttpSqlTests --logger 'trx;LogFileName=drift-e2e.trx' --results-directory .playwright-mcp/drift-e2e
```

Playwright `browser_run_code_unsafe`: `filename: tools/verify_training_demo.cjs`. Önizleme önce başlatılmış olmalıdır. Senaryo başlangıç belgesi: `DRIFT-AND-TRAINING-DEMO-SCENARIOS-2026-10-11.md`.

11.10.2026 doğrulaması: .NET Web/preview build 0 uyarı/hata; HTTP/SQL E2E 12 başarılı senaryo, gerçek Python HTTP/SQLite 9 kontrol, Playwright 27 kontrol (1440px ve 390px, sıfır console/page error ve yatay sayfa taşması). Çıktılar JSON, TRX, 10 PNG ve WebM kaydıdır. Gerçek borsa veya üretim hesabı doğrulanmadı; uygulama canlıya yayınlanmadı.
