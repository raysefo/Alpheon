# iyzico sandbox ödeme kabulü — 26 Eylül 2026

> **10 Ekim güncellemesi:** Aşağıdaki sonuçlar tarihsel kanıttır. İptal, aylık↔yıllık geçiş ve kesin sipariş/dönem eşleştirmesi kodda tamamlandı; eski olay zamanı/beş dakika yaklaşımı kaldırıldı. Seçilen HTTP/SQL kabul paketi 6/6 geçti, UI masaüstü/mobilde incelendi. Gerçek sağlayıcı abonelik API'si hâlâ 422/100001 döndürüyor. Güncel açıklar ve uygulama adımları: [10 Ekim raporu](IYZICO-SANDBOX-GELISTIRME-2026-10-10.md).

## Sonuç

Verilen sandbox hesabında doğrudan Non3D **1 TRY ödeme ve ödeme detayı doğrulandı**. Alpheon'un gerçek abonelik checkout/callback/webhook zinciri henüz kabul edilmedi: abonelik ürün API'si HTTP 422 / `100001` / `Sistem hatası` veriyor ve yerel `Alpheon` veritabanındaki dört ücretli fiyatın `ProviderPlanReference` alanı boş.

Anahtarlar yalnız test sürecinin ortam değişkenlerinde kullanıldı. Kaynak koda veya rapora kaydedilmedi. Testler sentetik müşteri ve sandbox kartları kullandı; uygulama veritabanındaki planlar değiştirilmedi.

## Sağlayıcı sonuçları

| Senaryo | Gözlenen sonuç | Kabul |
| --- | --- | --- |
| BIN sorgusu | HTTP 200, `success` | Geçti |
| Başarılı Mastercard, son dört `0008` | `success`; detayda aynı paymentId, `fraudStatus=1`, `paidPrice=1`, `currency=TRY` | Geçti |
| Yetersiz bakiye, `1129` | `10051 / NOT_SUFFICIENT_FUNDS` | Geçti |
| Resmi işlem onaylanmadı kartı, `1111` | `10005 / DO_NOT_HONOUR` | Geçti |
| Resmi geçersiz işlem kartı, `1112` | `10012 / INVALID_TRANSACTION` | Geçti |
| Resmi kayıp kart, `1113` | `6001`, ödeme bilgisi güvenlik denetimini geçemedi; errorGroup boş | Özel ret nedeni doğrulanamadı |
| Resmi çalıntı kart, `1114` | Aynı genel güvenlik reddi | Özel ret nedeni doğrulanamadı |
| Resmi süresi dolmuş kart, `1115` | `10054 / EXPIRED_CARD` | Geçti |
| Kullanıcının verdiği `1128/1127/1126/1125` | `12`, kart numarası geçersizdir | Etiketlenen ret nedenlerinin kanıtı değil |
| Abonelik ürün listesi | HTTP 422, `100001`, sistem hatası | Engelli |

Ön incelemedeki sandbox ürün oluşturma çağrısı da aynı 422/100001 sonucunu verdi; ürün referansı alınamadı. Hatanın hesap yetkisi veya sağlayıcı arızası kaynaklı olduğu henüz belirlenmedi. BIN/Non3D başarısı abonelik ürününün hesapta kullanılabilir olduğunu kanıtlamaz.

iyzico'nun [abonelik entegrasyon açıklaması](https://docs.iyzico.com/urunler/abonelik/abonelik-entegrasyonu), abonelik servisleri için hesapta bu özelliğin etkinleştirilmesini şart koşuyor ve sandbox etkinleştirme için hesap e-postası veya üye işyeri numarasıyla destek ekibine başvurulabileceğini söylüyor. Bu, görülen `100001` hatasının kesin nedeni olarak doğrulanmadı; hesap özelliği önce panel/destek üzerinden kontrol edilmeli.

İlk çalıştırmada sağlayıcı `test@example.test` adresini biçim hatasıyla reddetti. Bu sonuç ayrı dosyada korundu; sentetik adres `test@example.com` olarak düzeltildikten sonra yukarıdaki sonuçlar alındı. Otomatik ödeme tekrarı yapılmaz.

Kart eşleştirmeleri [iyzico resmi test kartları](https://docs.iyzico.com/ek-bilgiler/test-kartlari) ile kontrol edildi. Doğrudan ödeme çağrısı [Non3D API](https://docs.iyzico.com/en/getting-started/preliminaries/api-reference-beta/payment-methods/api-non3d) üzerinden yapıldı.

## Yerel SQL kabulü

Mevcut dört SQL kabul testi izole, geçici veritabanlarında çalıştırıldı. İlk koşuda HTTP ödeme formu/durum izolasyonu, mutabakat ve webhook senaryoları geçti; eşzamanlı abonelik testi başarısız oldu (**3 geçti / 1 başarısız / 0 atlandı**).

Hata mesajıyla yapılan tek-test tanısı `billing_interval_mismatch` sonucunu doğruladı. Test verisi aylık aktif fiyat ile yıllık hedef seçiyordu; uygulamanın dönem değişimi reddi doğruydu. Mevcut `SubscriptionConcurrencySqlTests` fiyat seçimi deterministik ve aynı faturalama döneminde farklı plan olacak şekilde düzeltildi; assertion mesajına servis sonucu eklendi. Üretim politikası değiştirilmedi, yeni test yazılmadı.

Release derlemesi **0 hata / 0 uyarı** ile geçti. Yalnız düzeltilen SQL testi yeniden çalıştırıldı: **1 geçti / 0 başarısız / 0 atlandı**. Böylece seçilen dört senaryonun son sonuçları başarılıdır; sonrasında dört test birlikte yeniden çalıştırılmadı. SQL testleri sahte ödeme gateway'i kullanır; gerçek iyzico webhook veya abonelik E2E kanıtı değildir. Diğer opt-in SQL testleri bu çalışmanın dışında kaldı.

- [İlk dört SQL testi](../../output/verification/iyzico-sandbox-20260926/sql/iyzico-sandbox-sql.trx)
- [Kesin hata tanısı](../../output/verification/iyzico-sandbox-20260926/sql/subscription-concurrency-diagnostic.trx)
- [Düzeltilen testin başarılı sonucu](../../output/verification/iyzico-sandbox-20260926/sql/subscription-concurrency-fixed.trx)

Tekrarlamak için süreç ortamında `ALPHEON_RUN_LOCAL_SQL_TESTS=1` kullanılır; Release derlemesinden sonra:

```powershell
dotnet test tests-dotnet/Alpheon.Tests/Alpheon.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~PaymentHttpSqlTests|FullyQualifiedName~PaymentReconciliationSqlTests|FullyQualifiedName~PaymentWebhookSqlTests|FullyQualifiedName~SubscriptionConcurrencySqlTests" --logger "trx;LogFileName=payment-sql-repeat.trx" --results-directory output/verification/iyzico-sandbox-20260926/sql
```

### Aylık abonelik kararı sonrası kod bulgusu

Kod incelemesinde, başarılı yenileme webhook'unun `Active` durumunu güncellerken `PeriodEnd` değerini ileri taşımadığı görüldü. Böylece ödeme yapmış aylık müşteri dönem sınırında erişimini kaybedebiliyordu. Webhook işlemcisi yenileme sınırındaki başarıda, mevcut fiyatın faturalama dönemini **bir kez** ilerletecek şekilde düzeltildi; ilk ödeme bildirimi, tekrarlanan bildirim, gecikmiş başarı ve bekleyen plan değişimi ayrı tutuldu. Başarılı yenileme mutabakat çalışanından sonra ulaşmış ve abonelik `Expired` olmuşsa, aynı sağlayıcı aboneliğinin geçerli bildirimi erişimi geri açabiliyor; `Cancelled` kayıtlar açılmıyor.

[Kod öncesi yenileme senaryoları](IYZICO-MONTHLY-RENEWAL-SCENARIOS-2026-09-26.md) yazıldı. Release derlemesi geçti. Yerel SQL Server'da mevcut webhook kabul sınıfının iki senaryosu, yeni aylık yenileme ve bekleyen plan değişimi adımları dahil, son kodla **2 geçti / 0 başarısız / 0 atlandı**: [son SQL TRX](../../output/verification/iyzico-sandbox-20260926/sql/monthly-renewal-sql-final.trx). Bu, sağlayıcıdan gerçek yinelenen tahsilat bildirimi geldiği anlamına gelmez.

Sınır: Webhook `orderReferenceCode` ile gerçek ödeme dönemini kalıcı olarak eşlemiyor. İlk işlem bildirimi olağan dışı biçimde dönem bitişine yakın gecikirse, yalnız olay zamanı ve beş dakikalık dönem eşiğiyle ilk ödeme ile yenilemeyi kesin ayırmak mümkün değildir. Gerçek sağlayıcı abonelik denemesi ve dönem bilgisiyle mutabakat bu kapı için gereklidir.

## Kanıtlar ve tekrar çalıştırma

- [Çalıştırma öncesi senaryolar](IYZICO-SANDBOX-SCENARIOS-2026-09-26.md)
- [Sağlayıcı betiği](../../tools/payments/Test-IyzicoSandbox.ps1)
- [Son sağlayıcı sonuçları](../../output/verification/iyzico-sandbox-20260926/provider-results.json)
- [İlk e-posta biçim reddi](../../output/verification/iyzico-sandbox-20260926/provider-results-initial-email-rejected.json)

Süreç ortamına `ALPHEON_IYZICO_SANDBOX_API_KEY` ve `ALPHEON_IYZICO_SANDBOX_SECRET_KEY` atandıktan sonra depo kökünde `pwsh -NoProfile -File tools/payments/Test-IyzicoSandbox.ps1` çalıştırılır. Betik yeni sandbox ödeme oluşturur; mevcut `provider-results.json` dosyasını yeniler. Önceki kanıt korunacaksa çalıştırmadan önce kopyalanmalıdır. Ağ hatasında otomatik tekrar yoktur.

## Açık ödeme maddeleri — önem sırası

**Ürün kararı (26 Eylül): Aylık ve yıllık yenilenen aboneliklerin ikisi de satılacak.** Bu nedenle ilk ödeme kadar, her iki dönem için başarılı/başarısız yenilemenin erişim süresine doğru yansıması da sandbox kabul kapısıdır.

**Sandbox kapsamı:** Canlı ortam kabulü daha sonraya bırakıldı. Sandbox'ta ise gerçek abonelik ürün/planı, Alpheon checkout/callback, imzalı abonelik bildirimi, aylık/yıllık yenileme, başarısızlık ve iptal akışları halen açık.

| Alpheon planı | Aylık fiyat | Yıllık fiyat | Gerekli sandbox fiyat planı |
| --- | ---: | ---: | --- |
| Analiz | 690 TRY | 6.900 TRY | Aylık ve yıllık ayrı referans |
| Profesyonel | 1.490 TRY | 14.900 TRY | Aylık ve yıllık ayrı referans |

Fiyatlar mevcut `PlanCatalog` değerleridir; dört yerel `ProviderPlanReference` alanı da şu an boş. İki dönemin aynı sağlayıcı referansına bağlanması doğru faturalamayı kanıtlamaz.

1. **P0 — Abonelik sağlayıcı erişimi:** iyzico sandbox ürün listeleme/oluşturma `100001` hatası çözülmeli; gerçek ürün ve fiyat planı referansları alınmalı. Dört yerel fiyat doğru sandbox planına eşlenmeli. `IyzicoSubscriptionGateway` boş referansla checkout başlatmıyor.
2. **P0 — Gerçek uygulama abonelik E2E:** Aylık ve yıllık seçeneklerin her birinde oturumlu Owner checkout, sağlayıcı formu, callback, ödeme durumu, doğru tutar/dönem ve plan hakkı açılması; başarısız ödeme ve başka workspace erişim reddi birlikte doğrulanmalı. Doğrudan Non3D sonucu bu kapıyı kapatmaz.
3. **P0 — Sağlayıcı yaşam döngüsü:** Aylık ve yıllık yinelenen tahsilatın gerçek imzalı webhook'u, ödeme denemesi/dönem eşleştirmesi, başarısız yenileme ve grace, mutabakat kanıtı gerekli. MerchantId ve webhook yapılandırması gerçek entegrasyonla doğrulanmalı. Mevcut abonelik ekranında müşterinin yinelenen tahsilatı durduracağı bir iptal eylemi görünmüyor; sağlayıcı iptali ve kullanıcıya açık durdurma akışı ayrıca tamamlanmalı. Dönem sonu plan değişimi bu özellik açık tutulacaksa kabul edilmeli.
4. **P0 — Aylık/yıllık geçiş:** Mevcut abonelik ekranı farklı faturalama dönemine geçişte `SchedulePlanChangeAsync` çağırıyor; `PaymentPlanChangePolicy` bu geçişi `billing_interval_mismatch` ile reddediyor. Aylık müşterinin yıllığa, yıllık müşterinin aylığa geçişi için yeni ödeme ve eski sağlayıcı aboneliğinin çifte tahsilata yol açmayacak sonlandırma zamanlaması tanımlanıp sandbox'ta doğrulanmalı.
5. **P1 — Kayıp/çalıntı kart özel nedenleri:** Sandbox'taki `6001` güvenlik reddinin ardından senaryoya özgü ret kodları ayrıca doğrulanmalı.

Üretim ödeme kabulü, gerçek müşteri tahsilatı, authenticated tarayıcı ve sağlayıcı abonelik yaşam döngüsü bu çalışmada doğrulanmadı.
