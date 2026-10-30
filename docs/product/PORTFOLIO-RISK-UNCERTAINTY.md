# Çalışma alanı toplam riski ve sonuçların belirsizlik aralığı

## Kullanım

**Toplam risk** menüsü (`/uygulama/toplam-risk`) başlamış paper deployment'ların tüm motor bağlantılarını okur. Seçili motorla sınırlı değildir. Settlement varlığı seçerek sanal equity, brüt/net pozisyon değeri, giriş–stop riski ve son kapanmış fiyattan stopa olası kaybı inceleyin. TRY ve USDT dönüştürülmeden ayrı hesaplanır. Aynı kayıt defterinin cüzdan ve pozisyonları bir kez sayılır.

Motor işaretlerini kaldırmak yalnız yerel inceleme kapsamını değiştirir; emir, motor durumu veya deployment ayarı yazılmaz. Risk, brüt yük ve coin yoğunlaşma eşikleri bu ekranın inceleme limitleridir. Tek coin/yönün birden fazla motorda açık olması ayrıca uyarılır. Son 30/90 günün ortak kapanmış mum getirilerinden Pearson ilişkisi hesaplanır; en az 30 ortak, değişken gözlem gerekir. Farklı mum aralıkları karşılaştırılmaz. Yetersiz veya sabit seriler sıfır korelasyon diye gösterilmez.

**Raporlar → Sonuçların belirsizlik aralığı** altında başarılı bir backtest seçin (Profesyonel rapor hakkı). Senaryo sayısı, blok uzunluğu, seed, gerileme eşiği ve kapanan pozisyon başına ek maliyeti belirleyin. Hesap kaynak CSV'yi ve kayıtlı strateji kanıtını doğrular; yalnız rapordaki özet getiri rakamını kullanmaz.

Equity kanıtı varsa açık pozisyon değerlemesi içeren kayıtlı equity farkları kullanılır. Manifestte equity hiç yoksa yalnız kapanmış pozisyon netinden hesap yapılır ve açık pozisyon/işlem içi gerileme kapsam dışı olarak belirtilir. Manifestte bulunan equity bozuk, eksik veya hash'sizse hesap durur; sessiz alternatif yapılmaz. Az işlemli gerçek dönemlerden sonuç uydurulmaz: 30 kapanmış pozisyon ve en az 10 blokluk gözlem gerekir. Bunlar yeterlilik garantisi değildir.

Çıktıda getiri P5/P50/P95, maksimum gerileme dağılımı, zarar ve seçilen gerileme eşiğine ulaşan senaryo payları, sermaye bandı, histogramlar ve ek maliyet karşılaştırması bulunur. JSON indirme kaynak gözlemleri, hash'leri, motor sürümünü, yöntemi ve tekrar üretme parametrelerini taşır. Yazdır/PDF yalnız seçili raporu ve veri kanıtını gösterir.

## Veri akışı ve kapsam

- `WorkspaceRiskService`: SQL üyelik kontrolü → çalışma alanının başlamış paper deployment'ları → tekil motor bağlantıları → motor/çalışma alanı anahtarıyla `/internal/v1/risk-evidence` → risk hesaplayıcı.
- Python endpoint: salt okunur SQLite transaction → wallet/heartbeat, açık pozisyonlar ve kayıtlı kapanmış mumlar. Kayıt defteri kimliği path'i açıklamayan SHA-256'dır. Çalışma alanları arasında paylaşılan adres/ledger erişimi durdurulur; güvenli olmayan URL ve belirsiz aynı adresler okunmaz.
- Heartbeat ve wallet'ın en eski gözlem zamanı beş dakikadan eskiyse kapsam eski sayılır. Son kapanmış pozisyon fiyatı iki mum aralığından eski/eksikse ilgili motor toplamın dışında kalır. Eksik kapsam açıkça görünür; bilinmeyen risk sıfır kabul edilmez. Duraklatılan motorlar, erişilebilir ve güncel kanıtları varsa hâlâ açık pozisyon taşıyabilir.
- Paper sermayesi bağımsız sanal cüzdan toplamıdır; ortak gerçek borsa hesabı değildir. Testnet deployment'ları sayıyla belirtilir ve mevcut emir/mutabakat ekranına yönlendirilir; toplam paper riskine katılmaz. Stop hesabı gap/kayma/dolum maliyetini içermez.
- `UncertaintyService`: SQL üyelik + rapor hakkı → başarılı koşu ve strateji/config/motor/enstrüman kimliği → `BacktestArtifactService` retention/manifest/SHA-256 → kapanmış pozisyon ve equity CSV → dönem/sıra/lifecycle/muhasebe kontrolü → blok senaryoları.
- Net PnL komisyon ve funding'i zaten içerir. Stres yalnız kullanıcı tarafından belirtilen **ek** maliyeti örneklenen kapanış sayısına göre düşürür. Kaynak netten mevcut giderler tekrar çıkarılmaz.

## Yöntem

`circular-block-fixed-money-v1`: sabit uzunlukta ardışık gözlem blokları dairesel olarak seçilir. Xorshift32 seed'i aynı kaynak/parametrelerle aynı çekilişleri üretir. Temel ve ek maliyetli hesap aynı blokları kullanır. Yüzdelikler doğrusal interpolasyonla hesaplanır; zirve başlangıç sermayesini kapsar; sermaye sıfıra ulaşırsa senaryo sıfırda durur.

Sabit para değişimleri yeniden örneklenir; bileşik pozisyon boyutlandırması veya strateji motorunun yeniden çalıştırılması değildir. Bandın yatay ekseni gözlem sırasıdır, takvim tahmini değildir. P5–P95 senaryo bandı gelecek getiriyi kapsama garantisi veya %90 güven aralığı değildir. Blok uzunluğuna duyarlılık, dönem seçimi ve geçmişte görülmeyen şoklar dikkate alınmalıdır. Yöntem referansları: [arch zaman serisi bootstrap belgeleri](https://bashtage.github.io/arch/bootstrap/timeseries-bootstraps.html), [NIST bootstrap açıklaması](https://www.itl.nist.gov/div898/handbook/eda/section3/eda334.htm).

Hesap en fazla 50.000 CSV gözlemi, 100–5.000 senaryo, 1–100 gözlem/blok ve toplam 20 milyon gözlem adımı kabul eder. Büyük koşularda senaryo sayısını azaltın. UI ilk sürümde 5/10/20 gözlem blokları sunar. Sonuç parametre/koşu değişince temizlenir ve devam eden hesap iptal edilebilir.

## Kısa doğrulama ve tekrar çalıştırma

Uygulama öncesi başarısızlık senaryoları: [E2E kapsamı](PORTFOLIO-RISK-UNCERTAINTY-SCENARIOS.md). Birim testi eklenmedi. SQL E2E gerçek yerel SQL veritabanı, HTTP, artifact hizmeti ve saklanan CSV'lerle çalışır; kendi benzersiz `AlpheonPortfolioE2E_*` veritabanını ve geçici dosyalarını kaldırır. Python E2E gerçek HTTP handler ve salt okunur SQLite kullanır. UI önizlemesi ayrı, açıkça sentetik fixture'larla gerçek komponent/hesaplayıcıları çalıştırır; gerçek müşteri hesapları veya canlı emirlerle kabul testi değildir.

11.10.2026 doğrulaması: SQL/HTTP **22**, Python HTTP/SQLite **10**, Playwright masaüstü/mobil **31**, indirilen JSON sonuçları için bağımsız NumPy hesapları **17**, önceki drift endpoint regresyonu **9** kontrol geçti. Web ve önizleme derlemesi uyarısız/hatasız. PDF iki sayfa; yalnız seçilen sonuç ve kanıt bilgisi var. Yayın/dağıtım yapılmadı.

```powershell
dotnet build src/Alpheon.Web/Alpheon.Web.csproj --no-restore
$env:ALPHEON_RUN_LOCAL_SQL_TESTS='1'
$env:ALPHEON_PORTFOLIO_E2E_OUTPUT='C:/full/output/path/sql-http-results.json'
dotnet test tests-dotnet/Alpheon.Tests/Alpheon.Tests.csproj --no-restore --filter FullyQualifiedName~PortfolioEvidenceHttpSqlTests --logger 'trx;LogFileName=portfolio-sql.trx'
python tools/verify_portfolio_evidence.py --output 'C:/full/output/path/python-http-sqlite-results.json'
python tools/verify_portfolio_exports.py --directory 'C:/full/output/path'
```

SQL testi yaklaşık 15–20 saniye; derleme ayrıca sürer. Python kontrolleri kısa ve yereldir. Playwright script'i `tools/verify_portfolio_ui.cjs`, localhost:5199 üzerindeki `tools/Alpheon.UiPreview` hostunu kullanır. Script'in çıktı dizinini yeni artifact klasörüne göre ayarlayın. Önce Web'i, sonra önizlemeyi derleyin; eski önizleme süreci DLL kilidi bırakmasın. `Alpheon.Web.csproj` `web/site.js` ve `web/styles.css` kaynaklarını `wwwroot` altına kopyalar; ortak script/stil değişikliklerini asıl `web` kaynaklarına yapın.

Kayıtlı doğrulama paketi: `C:/Users/User/.codex/visualizations/2026/10/11/01a12af9-96eb-7490-83e0-837d15c28cdf/alpheon-portfolio-risk-uncertainty`. Ekran görüntüleri, iki JSON export, PDF, SQL TRX ve doğrulama JSON dosyaları bu klasördedir.
