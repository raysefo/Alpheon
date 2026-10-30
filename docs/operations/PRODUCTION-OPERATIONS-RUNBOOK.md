# Alpheon Üretim Operasyon Runbook'u

Son güncelleme: 8 Eylül 2026

## 1. Amaç ve sınır

Bu runbook, Alpheon web uygulaması, SQL Server veritabanı, workspace'e özel paper motorları, Binance testnet bağlantısı, Telegram teslimatları ve backtest kanıt dosyaları için yayın, olay müdahalesi, yedekleme ve geri yükleme adımlarını tanımlar.

Alpheon'un bu sürümünde canlı/gerçek para emri gönderen executor veya endpoint yoktur. Bu belge canlı modu açmaz. Hukuk, güvenlik, paper/testnet süreleri ve operasyon kanıtları tamamlanmadan live özelliği kapalı kalmalıdır.

## 2. Operasyon sorumlulukları

| Rol | Sorumluluk |
|---|---|
| Yayın sorumlusu | Sürüm, migration, yapılandırma ve geri alma kararını kaydeder |
| Operasyon nöbetçisi | Alarmı sınıflandırır, trafiği ve motorları güvenli duruma alır, olay kaydını tutar |
| Veritabanı sorumlusu | Yedek, bütünlük kontrolü, migration ve geri yükleme işlemlerini yürütür |
| Güvenlik sorumlusu | Anahtar sızıntısı, yetkisiz erişim ve credential rotasyonunu yönetir |
| Ürün/hukuk onayı | Canlı mod kapılarının yazılı olarak geçilip geçilmediğine karar verir |

Tek kişi birden fazla rolü üstlenebilir; ancak üretim geri yükleme ve live etkinleştirme kararları ikinci kişi kontrolü olmadan yapılmamalıdır.

## 3. İzlenecek yüzeyler

| Kontrol | Beklenen sonuç | Anlamı |
|---|---|---|
| `GET /health/live` | HTTP 200 | Yalnız web süreci ayakta |
| `GET /health/ready` | HTTP 200 | Web süreci SQL Server'a erişebiliyor ve trafik alabilir |
| `/uygulama/sistem-sagligi` | İlgili workspace kartları sağlıklı | Katalog, paper heartbeat, backtest, Telegram ve testnet görünümü |
| Uygulama logları | Tekrarlayan kalıcı hata veya secret yok | Worker backoff ve güvenli hata kodları izlenir |

`/health/live=200`, veritabanı veya workspace motorlarının sağlıklı olduğunu kanıtlamaz. Readiness 503 veren instance yeni trafikten çıkarılmalıdır; süreç yalnız liveness da başarısızsa orkestratör tarafından yeniden başlatılmalıdır.

## 4. Yayın öncesi kapı

1. Yayın sürümü ve migration listesi kayda alınır.
2. Aşağıdaki kontroller temiz geçer:

   ```powershell
   dotnet restore Alpheon.slnx
   dotnet test Alpheon.slnx --no-restore
   python -m pytest -q
   dotnet build Alpheon.slnx --no-restore
   dotnet ef migrations has-pending-model-changes --project src/Alpheon.Infrastructure --startup-project src/Alpheon.Web --no-build
   git diff --check
   ```

3. Üretimde kullanılan SQL Server için tam yedek alınır ve yedeğin okunabildiği doğrulanır.
4. `App_Data/DataProtectionKeys`, `App_Data/Backtests`, `App_Data/Deployments` ve `App_Data/PythonEngine/api-key` aynı yayın kesitinde yedeklenir. Birden çok host varsa bütün hostların ortak kalıcı depoyu gördüğü doğrulanır.
5. Secret deposunda en az şu değerlerin bulunduğu doğrulanır; değerler komut çıktısına veya olay kaydına yazılmaz:
   - `ConnectionStrings:DefaultConnection`
   - `PythonEngine:Telegram:BotToken`, `BotUsername`, `WebhookSecret`
   - ödeme sağlayıcısı ve SMTP kimlik bilgileri
   - testnet credential kayıtlarını açabilen Data Protection anahtarları
6. Üretim secret'ları `appsettings*.json`, kaynak kontrolü veya normal loglarda bulunmamalıdır.
7. İdempotent migration scripti inceleme için üretilir; migration uygulamayı otomatik başlatmanın yan etkisi olarak çalıştırılmaz:

   ```powershell
   New-Item -ItemType Directory -Path .\artifacts -Force
   dotnet ef migrations script --idempotent --project src/Alpheon.Infrastructure --startup-project src/Alpheon.Web --output .\artifacts\alpheon-migration.sql
   ```

8. Migration'ın ileri ve geri uyumluluk sınırı kayda alınır. Veri silen/dönüştüren bir adım varsa yayın bu runbook'un dışında ayrıca onaylanır.

## 5. Kontrollü yayın

1. Önce tek canary instance trafikten çıkarılır, yeni sürüm ve onaylı migration uygulanır.
2. Canary başlatılır; `/health/live` ve `/health/ready` 200 olmadan trafik verilmez.
3. Giriş yapılmış test hesabıyla yalnız yetkili workspace'in Sistem Sağlığı, Strateji Stüdyosu ve Ayarlar ekranları okunur. Bu kontrolde testnet veya dış bildirim yan etkisi üretilmez.
4. Katalog tazeliği, takılmış backtest, paper heartbeat, Telegram kalıcı hata ve testnet bağlantı durumu kontrol edilir.
5. Gözlem penceresinde yeni 5xx, readiness dalgalanması, migration hatası veya workspace karışması yoksa kalan instance'lar tek tek yayınlanır.
6. Yayın sürümü, zaman, uygulayan kişi, migration, sağlık sonuçları ve geri alma eşiği audit/operasyon kaydına yazılır.

## 6. Olay sınıflandırması ve ilk müdahale

| Seviye | Örnek | İlk işlem |
|---|---|---|
| P0 | Workspace'ler arası veri erişimi, credential sızıntısı, açıklanamayan testnet emri/bakiye farkı | Etkilenen trafiği kes, deployment'ları duraklat, güvenlik ve veritabanı sorumlusunu çağır |
| P1 | Readiness sürekli 503, yaygın motor/backtest kesintisi, veri bütünlüğü şüphesi | Yeni trafiği durdur, yazma etkilerini sınırla, son sağlıklı kesiti belirle |
| P2 | Tek workspace paper/Telegram/katalog sorunu | Workspace'i izole et; diğer müşterileri durdurmadan ilgili kart ve audit'i incele |
| P3 | Görsel hata veya gecikmiş, tekrar denenebilir bildirim | Kayıt aç, kullanıcı etkisini izle; motoru gereksiz yere durdurma |

Her olayda UTC başlangıç zamanı, etkilenen workspace kimlikleri, correlation ID'ler, sürüm, ilk belirti, alınan kararlar ve kapanış kanıtı kaydedilir. Loglara bot tokenı, API anahtarı, chat kimliği, ödeme cevabı, ham webhook gövdesi veya mesaj içeriği kopyalanmaz.

## 7. Senaryo runbook'ları

### 7.1 SQL/readiness arızası

1. `/health/live` ve `/health/ready` ayrı kontrol edilir.
2. Readiness 503 ise instance yeni trafikten çıkarılır. Worker'ların sınırlı backoff uygulaması veri tabanını zorlamamak için korunur.
3. Bağlantı, sertifika/şifreleme, yetki, kapasite ve son migration DBA tarafından kontrol edilir.
4. Doğrudan tablo düzeltmesi yapılmaz. Düzeltme gerekirse önce olay-anı yedeği alınır ve incelemeli script kullanılır.
5. Readiness kararlı 200 olduktan sonra workspace sağlık kartları ve kuyruklar kontrol edilir; ardından trafik kademeli açılır.

### 7.2 Paper motoru veya backtest takılması

1. Sistem Sağlığı ekranından etkilenen workspace/deployment veya backtest belirlenir.
2. Kullanıcı etkisi varsa Strateji Stüdyosu'ndaki iki aşamalı **Acil durdurma** ile workspace'in aktif paper deployment'ları durdurulur.
3. Deployment'a özel `App_Data/Deployments` dizini, config hash'i, heartbeat ve audit correlation ID birlikte incelenir. Başka workspace'in dosyası veya route'u kullanılmaz.
4. Backtest sonucu elle “başarılı” yapılmaz; aynı değişmez sürümle yeniden kuyruğa alınır. Eksik/bozuk artefakt karar kapısını geçemez.
5. Motor yalnız sağlık ve veri bütünlüğü kanıtı geri geldikten sonra kullanıcı kontrollü akıştan yeniden başlatılır.

### 7.3 Binance testnet belirsiz veya kısmi emir

1. İlgili deployment duraklatılır; yeni emir üretilmez.
2. Aynı client-order kimliğiyle sorgulama tamamlanmadan emir yeniden gönderilmez.
3. Ekrandaki lookup/doğrulama sonucu incelenir. Kısmi gerçekleşme varsa yalnız iki aşamalı **Kalan maruziyeti kapat** akışı kullanılır.
4. Bakiye/pozisyon/funding farkı sıfır olmadan ve ayrı **Güvenli devam kontrolü** geçmeden motor açılmaz.
5. Ham sağlayıcı yanıtı veya credential olay kaydına eklenmez. Bu süreç yalnız testnet içindir.

### 7.4 Telegram arızası

1. Ayarlar ekranında bağlantı, son başarılı gönderim ve güvenli hata kodu kontrol edilir.
2. **Test mesajı gönder** ile teslimat yolu sınanır; başarısız mesajlar worker'ın sınırlı retry/backoff'una bırakılır.
3. Telegram arızası paper/testnet motorunu durdurmamalıdır. İşlem güvenliği olayı ayrıca mevcutsa deployment bağımsız olarak duraklatılır.
4. Bot tokenı şüpheliyse merkezi secret deposunda döndürülür, webhook doğrulaması yenilenir ve test mesajı ile doğrulanır. Müşteriden BotFather tokenı veya chat ID istenmez.

### 7.5 Credential veya Data Protection anahtarı olayı

1. Etkilenen testnet bağlantısı Ayarlar ekranından kaldırılır; bu işlem yeni gönderimleri durdurur.
2. İlgili secret sağlayıcı tarafında iptal/döndürülür. Para çekme yetkisi hiçbir testnet/canlı anahtarda kabul edilmez.
3. `App_Data/DataProtectionKeys` silinmez veya boş anahtar diziniyle servis başlatılmaz. Bu anahtarlar olmadan korunan bağlantı verileri ve rapor doğrulama kodları açılamaz.
4. Anahtar kaybında yeni anahtar üretip eski veriyi okunabilir sayma yoluna gidilmez; doğrulanmış yedek geri yüklenir.

### 7.6 Workspace izolasyonu şüphesi

1. Olay P0 sayılır; etkilenen endpoint/instance trafikten çıkarılır.
2. Workspace, kullanıcı, engine route, deployment ve correlation ID eşleşmeleri salt-okunur incelenir.
3. Kayıt silinmez; audit ve ilgili log kesiti korunur.
4. IDOR/route izolasyon testi ve etkilenen veri kapsamı tamamlanmadan trafik açılmaz.

## 8. Yedekleme sözleşmesi

| Varlık | Neden gerekli | Asgari doğrulama |
|---|---|---|
| SQL Server tam + log yedeği | Workspace, üyelik, sürüm, audit, kuyruk ve ledger kayıtları | `RESTORE VERIFYONLY` veya yönetilen hizmet eşdeğeri; düzenli geri yükleme tatbikatı |
| `App_Data/DataProtectionKeys` | Şifreli testnet secret'ları, korunan Telegram yükleri ve doğrulama kodları | Yedek şifreli, erişim sınırlı; SQL kesitiyle aynı geri dönüş noktasına ait |
| `App_Data/Backtests` | İndirilebilir sonuç ve kanıt artefaktları | Manifestteki SHA-256 değerleriyle örnek dosya doğrulaması |
| `App_Data/Deployments` | Workspace'e özel paper config, SQLite ledger ve loglar | Dizin/deployment eşleşmesi ve dosya okunabilirliği |
| `App_Data/PythonEngine/api-key` | Web–motor iç kimlik doğrulaması | İçerik gösterilmeden dosya varlığı/izin kontrolü |
| Harici secret deposu yapılandırması | Telegram, ödeme, SMTP ve altyapı kimlik bilgileri | Secret değerini dışa dökmeden sürüm/erişim politikası kontrolü |

RPO ve RTO değerleri altyapı sağlayıcısı seçilmeden uydurulmaz. Üretime çıkıştan önce iş hedefi olarak yazılı belirlenmeli, yedek sıklığı ve alarm eşiği buna göre kurulmalıdır.

## 9. Geri yükleme ve geri alma

1. Boş ve izole bir geri yükleme ortamı hazırlanır; üretim trafiğine bağlı ortam üzerinde tatbikat yapılmaz.
2. Uygulama sürümü, SQL yedeği, Data Protection anahtarları ve `App_Data` kesitlerinin aynı geri dönüş noktasına ait olduğu doğrulanır.
3. Önce SQL, sonra Data Protection anahtarları, ardından backtest/deployment dosyaları geri yüklenir. Secret'lar güvenli depodan yeniden bağlanır.
4. Migration geçmişi ile binary sürümü karşılaştırılır. Yeni şema eski binary ile uyumlu değilse yalnız binary rollback yapılmaz; onaylı ileri düzeltme veya tam kesit geri yükleme uygulanır.
5. Trafik kapalıyken liveness/readiness, workspace izolasyonu, audit okunabilirliği, artefakt hashleri ve korunan secret çözümleme kontrol edilir.
6. Paper deployment'ları otomatik olarak güvenilir sayılmaz. Sağlık ve ledger bütünlüğü incelenmeden yeniden çalıştırılmaz; testnet motoru için ayrıca hesap checkpoint'i ve güvenli devam kapısı gerekir.
7. Doğrulama tamamlanınca trafik canary ile açılır. Olay kaydı yedek kimliği, geri yükleme zamanı, veri kaybı penceresi ve kontrol sonuçlarıyla kapatılır.

## 10. Yayın geri alma eşikleri

Aşağıdakilerden biri görülürse rollout durdurulur ve canary trafikten çıkarılır:

- Workspace sınırı veya yetki kontrolü ihlali.
- Readiness'in kararlı biçimde 200 olmaması.
- Migration/uygulama modeli uyuşmazlığı.
- Secret'ın log, hata ekranı veya istemci cevabında görünmesi.
- Açıklanamayan testnet emir, fill, bakiye veya pozisyon farkı.
- Backtest hash/manifest doğrulamasının bozulması.

Rollback kararı veri güvenliğini performanstan önce tutar. Geri alma, kaydı silmek veya sonucu elle değiştirmek anlamına gelmez.

## 11. Olay kapanış ölçütü

Bir olay ancak şu kanıtlarla kapatılır:

- Kök neden ve etki alanı yazılıdır.
- Liveness/readiness ve etkilenen workspace sağlık kartları kararlıdır.
- Workspace izolasyonu ve yetki sınırı ihlal edilmemiştir veya etki açıkça belgelenmiştir.
- Ledger, bakiye ve artefakt bütünlüğü gereken senaryolarda doğrulanmıştır.
- Döndürülen secret'lar ve iptal edilen bağlantılar listelenmiştir; secret değeri listelenmemiştir.
- Tekrarı önleyen düzeltme ve doğrulama sahibi/tarihi atanmıştır.

## 12. Üretim kabulünde açık kalan kanıtlar

Bu runbook'un varlığı aşağıdaki uygulamalı kanıtların yerine geçmez:

- Sağlıklı üretim benzeri SQL Server üzerinde migration, yedek ve geri yükleme tatbikatı.
- İki gerçek workspace ile IDOR/route izolasyonu ve çok-instance soak testi.
- Worker süreç öldürme, SQL/ağ kesintisi ve paylaşımlı artefakt deposu fault injection testi.
- Gerçek Telegram bot/webhook, Binance testnet ve TradingView istemci sertifikası E2E doğrulaması.
- 90 gün/30 kapanmış işlem paper ve 14 gün sıfır kritik fark testnet kanıtı.
- Üretim alarm kanalı, durum sayfası, RPO/RTO ve nöbetçi iletişim listesinin işletme tarafından doldurulması.
- Türkiye için yazılı hukuk ve KVKK değerlendirmesi.
