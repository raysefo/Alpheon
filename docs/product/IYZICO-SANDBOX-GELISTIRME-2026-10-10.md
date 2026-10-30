# Aylık ve yıllık sandbox abonelik geliştirmesi — 10 Ekim 2026

## Tamamlanan işler

- Abonelik ekranına otomatik yenilemeyi durdurma ve onay penceresi eklendi. Sağlayıcı iptali onayladığında mevcut dönemin erişimi korunur; dönem sonunda sona erer.
- Aylık↔yıllık geçiş, eski yenilemeyi durdurup dönem sonunda yeni checkout açma akışına bağlandı. Şimdi ikinci abonelik/tahsilat açılmaz. Aynı ödeme aralığında plan değişimi mevcut sağlayıcı upgrade işlemini kullanır.
- İptal isteği SQL'de workspace kilidiyle sahiplenilir. Eşzamanlı ikinci istek sağlayıcıyı tekrar çağırmaz. Yanıt kaybolursa yerelde başarı yazılmaz; yeniden denemede önce sağlayıcıdaki durum sorgulanır.
- Yenilemede olay zamanından ay/yıl ekleme kaldırıldı. İmzalı bildirimdeki sipariş sağlayıcıdan sorgulanır; abonelik, fiyat planı, tutar, para birimi ve kesin dönem sınırları doğrulanır. Sipariş özeti hash ve dönem tarihleriyle saklanır. Gecikmiş ilk ödeme veya yinelenen sipariş fazladan dönem vermez.
- Plan değişiminde sağlayıcının yeni abonelik referansı korunur. Hedef fiyatı doğrulayan başarılı sipariş gelince plan ve referans birlikte uygulanır. Mutabakat çalışanı yalnız olay zamanından hedef plan/dönem üretmez.
- Geçersiz imza HTTP 401; geçerli imzada sağlayıcı kanıtı alınamaması HTTP 503 döndürür. Belirsiz iptal sırasında gelen yenileme de tekrar gönderilebilir bırakılır.
- Checkout sonucu yalnız ACTIVE ve beklenen fiyat planıyla kabul edilir. İlk ücretli siparişin tutarı/para birimi de seçilen fiyatla eşleşmelidir. Deneme tarihleri sağlayıcıdan alınır; kart doğrulaması ödeme geçmişinde tam plan tahsilatı gibi gösterilmez. PENDING veya yanlış plan başarılı sayılmaz.
- Sandbox checkout isteğinin zorunlu GSM alanı tamamlandı. Sentetik telefon/kimlik/adres varsayılanları yalnız resmi HTTPS sandbox endpointinde kullanılır. Canlı endpoint eksik müşteri bilgilerinde işlem başlatmaz.
- `AddSubscriptionLifecycleEvidence` migration'ı altı nullable alan ekler; testte gerçek migration zinciri uygulandı.

## Doğrulama

**Release derlemesi: 0 hata / 0 uyarı.** Kod öncesi [senaryolar](IYZICO-SANDBOX-LIFECYCLE-SCENARIOS-2026-10-10.md) yazıldı; yeni birim testi eklenmedi.

Seçilen HTTP/SQL kabul paketinin son sonucu **6 geçti / 0 başarısız / 0 atlandı**. Gerçek Kestrel, geçici SQL Server veritabanları, üretim servisleri ve gerçek iyzico gateway'i kullanıldı; sağlayıcı HTTP yanıtları kontrollü fixture ile üretildi. Test veritabanları sonunda silindi. Bu sonuç gerçek iyzico abonelik tahsilatı değildir.

Kapsanan adımlar: dört aylık/yıllık fiyatla checkout ve callback, doğru SQL plan/dönemi, aktif abonelikte ikinci checkout reddi, imza reddi, sağlayıcı erişim hatası, yenileme, aynı siparişin tekrarı, gecikmiş ilk sipariş, failure/grace/recovery, yıllık dönem, yeni sağlayıcı referansıyla plan değişimi, Viewer yetki reddi, eşzamanlı iptal, sağlayıcı iptal reddi, kayıp yanıt sonrası durum sorgusu, dönem sonuna kadar erişim, iptal sonrası geç bildirim, expiration ve yeni yıllık checkout/callback. ACTIVE denemesi ve sıfır tahsilat kaydı, PENDING, yanlış fiyat planı ve eksik tutar reddi de doğrulandı.

- [SQL TRX](../../output/verification/iyzico-sandbox-20261010/sql/sandbox-lifecycle.trx)
- [Kanıt dosyalarının SHA-256 manifesti](../../output/verification/iyzico-sandbox-20261010/manifest.json)
- [UI sonuçları](../../output/verification/iyzico-sandbox-20261010/ui/results.json)
- [Mobil geçiş onayı](../../output/verification/iyzico-sandbox-20261010/ui/mobile-confirmation.jpg)
- [Mobil iptal sonucu](../../output/verification/iyzico-sandbox-20261010/ui/mobile-stopped.jpg)
- [Masaüstü sonucu](../../output/verification/iyzico-sandbox-20261010/ui/desktop-stopped.jpg)

UI kontrolü gerçek Razor bileşeninin sentetik önizlemesinde yapıldı. Aylık 690/1.490 TRY, yıllık 6.900/14.900 TRY; seçim, onay, Vazgeç, Escape, ilk odak, durdurma sonucu ve dönem bitene kadar kapalı seçimler incelendi. 390 px mobil genişlikte yatay taşma yok; onay düğmeleri 44 px. Son UI koşusunda konsol hatası görülmedi; önceki konsol bağlantı hataları önizleme hostunun kontrollü yeniden başlatılmasına aittir. Üretim cookie/2FA ve sağlayıcı iframe'i bu önizlemeyle doğrulanmaz.

## Açık sandbox kapıları — önem sırası

1. **P0 — Sağlayıcı abonelik erişimi.** 10 Ekim'de imzalı ürün listesi sorgusu yine HTTP **422 / 100001 / Sistem hatası** verdi: [güncel kanıt](../../output/verification/iyzico-sandbox-20261010/subscription-access.json). Hesabın abonelik özelliği ve hata nedeni iyzico paneli/destek üzerinden kontrol edilmeli. Hatanın kesin nedeni belirlenmedi.
2. **P0 — Dört gerçek fiyat planı referansı.** Analiz ve Profesyonel için aylık/yıllık ayrı planlar, doğru TRY tutarları ve katalogdaki 14 günlük deneme süresiyle oluşturulmalı; yerel fiyat kayıtları gerçek ürün/plan referanslarıyla eşlenmeli. Erişim hatası nedeniyle referans uydurulmadı.
3. **P0 — Gerçek sağlayıcı kabulü.** Owner oturumu, sağlayıcı formu/callback, gerçek MerchantId ile imzalı webhook, aylık/yıllık başarılı ve başarısız yenileme, grace/recovery, iptal ve dönem değişimi gerçek sandbox hesabında doğrulanmalı. Kamuya erişilebilir callback/webhook adresi gerekir. Kod ve yerel kanıt bu kapıyı kapatmaz.
4. **P1 — Kayıp/çalıntı kart özel ret nedenleri.** Önceki sandbox denemesi genel 6001 güvenlik reddi verdi. Senaryoya özgü ret kodu kanıtı hâlâ yok.

Canlı ödeme kabulü kullanıcı kararıyla sonraki aşamadadır. Canlı müşteri telefon/kimlik/fatura bilgilerinin toplanması ve sağlayıcıya gerçek bilgilerle aktarılması bu aşamada ayrıca tamamlanmalıdır; sentetik sandbox bilgileri canlı endpointte kullanılamaz.

## Tekrarlama ve uygulama

```powershell
dotnet build tests-dotnet/Alpheon.Tests/Alpheon.Tests.csproj -c Release --no-restore
$env:ALPHEON_RUN_LOCAL_SQL_TESTS = '1'
try {
    dotnet test tests-dotnet/Alpheon.Tests/Alpheon.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~PaymentLifecycleHttpSqlTests|FullyQualifiedName~PaymentWebhookSqlTests|FullyQualifiedName~PaymentReconciliationSqlTests|FullyQualifiedName~SubscriptionConcurrencySqlTests|FullyQualifiedName~PaymentHttpSqlTests" --logger "trx;LogFileName=sandbox-lifecycle.trx" --results-directory output/verification/iyzico-sandbox-20261010/sql
} finally { Remove-Item Env:ALPHEON_RUN_LOCAL_SQL_TESTS }
```

Migration mevcut uygulama veritabanına bu çalışmada uygulanmadı; yalnız izole test veritabanlarında doğrulandı. Yeni uygulama sürümü başlatılmadan önce seçilen geliştirme veritabanına migration uygulanmalıdır:

```powershell
dotnet ef database update --project src/Alpheon.Infrastructure --startup-project src/Alpheon.Web --configuration Release --no-build
```

Çalışan kullanıcı uygulaması yeniden başlatılmadı. Gerçek sandbox anahtarları kaynak, rapor veya kanıt dosyalarına yazılmadı.

## Resmi sözleşmeler

- [Abonelik entegrasyonu ve sandbox etkinleştirme](https://docs.iyzico.com/urunler/abonelik/abonelik-entegrasyonu)
- [Abonelik işlemleri: iptal, upgrade ve sipariş dönemleri](https://docs.iyzico.com/urunler/abonelik/abonelik-entegrasyonu/abonelik-islemleri)
- [Checkout müşteri alanları ve sonuç sözleşmesi](https://docs.iyzico.com/on-hazirliklar/api-reference-beta/abonelik/abonelik/abonelik-baslatma)
