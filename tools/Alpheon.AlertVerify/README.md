# Kalıcı alarm uçtan uca kabul hostu

Ana `Alpheon.Web` uygulaması, gerçek Identity SQL deposu ve giriş formu, Data Protection, `PriceAlertWorker` ve `TelegramDeliveryWorker` kullanılır. Diğer Alpheon işçileri bu hostta kaldırılır. Birim test çerçevesi içermez.

Yerel SQL Server'a Windows bütünleşik kimliğiyle bağlanır. Her koşu `AlpheonAlerts_<GUID>` adında ayrı veritabanı oluşturur. Önce önceki migration'a geçer, veri ekler, yeni migration'ı uygular ve korunmasını doğrular. SQL test sertifikasına güvenilir; public HTTPS TLS doğrulaması değiştirilmez. Gerçek Telegram hesabına mesaj göndermez; bot/kimlik değerleri sentetiktir ve HTTP hedefi yalnız loopback'tir.

Projeyi .NET 10 ile derleyin. `MvcTestingAppManifest.json` bulunduğu için derleme çıktısının bulunduğu dizinde çalıştırın:

```powershell
dotnet Alpheon.AlertVerify.dll <mutlak-kanit-dizini> <mutlak-repo-dizini>
```

- Ana uygulama: `http://127.0.0.1:5224`; kontrol ve HTTP kaynakları: `http://127.0.0.1:5225`.
- `POST /provision`: A/B hesapları; 32+ karakter parola yalnız tarayıcı belleğinde üretilip gerçek UserManager ile hashlenir. Parola/cookie kanıtlara yazılmaz. A'nın iki alanı ve onaylı yerel Telegram hedefi, B'nin ayrı alanı ve A alanında Analist üyeliği vardır.
- `POST /source`, `/telegram`: kontrollü fiyat/yanıt senaryoları. Telegram yanıtları `ok`, `429`, `500`, `403`, `invalid`, `bad-retry`.
- `POST /act`: üretim alarm servisinden oluştur/listele/iptal/okundu/düzenle/yeniden kur. `update` eylemi `revision`, `price`, `direction`, `telegram`; `rearm` eylemi kaynak `id` alır. Kontrol çağrısı fixture aktörünü seçer; tarayıcı kabulü gerçek giriş çereziyle ayrıca yapılır.
- `POST /poll`, `/deliver`: üretim gözlem/gönderim işlemlerini beklemeden çalıştırır. Normal bir saniyelik alarm listesi ve mevcut Telegram işçisi ayrıca aktiftir; fiyatlar gerçek yerel WebSocket'ten gelir.
- `POST /race-init`, `/race`: aynı SQL üzerinde iki bağımsız gözlemciyle yarış kontrolü.
- `POST /frozen-init`, `GET /frozen-state`: ikinci gözlemcinin SQL snapshot'ı bilerek yenilenmezken gerçek WebSocket akışı devam eder. Yalnız bu kabul aracındaki reflection, üretimin internal akış metodunu çağırır; eski ayarlı başka bir işçinin düzenlenmiş kaydı tetikleyemediğini kanıtlar. `/race-stop` ek gözlemciyi kapatır.
- `POST /mutate`: yalnız geçici fixture kayıtlarında üyelik/plan/bağlantı/tercih/gecikme/çıkış kaydı senaryoları.
- `POST /restart`: ana Kestrel/DI/işçileri kapatıp aynı SQL ve anahtarlarla yeniden açar; gözlem başlangıçları korunmaz.
- `POST /public`: ana hostu normal TLS ile gerçek public Binance HTTPS kaynağına geçirir. Telegram hedefi yerel kalır.
- `GET /state`: fixture SQL durumları ve yerel kaynak kanıtları; şifreli kimlik/payload, parola ve oturum çerezi içermez.
- `POST /stop`: hostları kapatır; yalnız oluşturduğu GUID adlı veritabanını adını doğrulayarak siler ve `cleanup.json` üretir.

Kalıcı JSON, tarayıcı senaryo dosyaları ve ekran görüntülerini kanıt dizininde tutun. Geçici runtime kopyaları ve `keys/` sonrasında temizlenmelidir. Bu kontrol uç noktaları üretim uygulamasına eklenmez.

Alarm yönetimi senaryoları `tools/verify_alarm_management.cjs`, `verify_alarm_management_ui.cjs`, `verify_alarm_edit_races.cjs` dosyalarındadır. Regresyonlar `verify_price_alert_stream.cjs` ve `verify_chart_price_alerts.cjs` dosyalarındadır. Playwright `browser_run_code_unsafe` aracında dosyayı çalıştırıp dönen JSON sonucu saklayın; görseller `.playwright-mcp/alarm-management-20261028` altında oluşur. Paketleri aynı kabul hostunda sıralı çalıştırın; her paket kendi verisini hazırlar. Anahtar, parola ve kimlik çerezi sonuçlara yazılmaz.

Grafikten düzenleme için `tools/verify_chart_alarm_edit.cjs` ve `tools/verify_chart_alarm_edit_edges.cjs` kullanılır. Bu paketler kabul hesaplarını da hazırlar; yeni hostta önce temel grafikten düzenleme paketini çalıştırın. Her iki dosyanın başındaki `out` dizinini kendi kanıt dizininize ayarlayın. Edge paketi yalnız kabul tarayıcısında modüle tanı kancası ekler: gerçek girişe bağlı DotNet köprüsüne geçersiz argümanlar yollar ve gerçek başarılı SQL güncellemesinin bir yanıtını istemciden saklar. Böylece tekrar gönderim kilidi ve güncel kayıttan kurtarma denetlenir; üretim kaynaklarına tanı uç noktası eklenmez.

Akış başlangıcı için `tools/verify_flow_start.cjs` aynı hostta gerçek Identity girişi, SQL, HTTP hata kaynağı ve dosya günlüğünü birlikte kullanır. Önce dosyanın `out` yolunu kanıt dizinine ayarlayın; Playwright `browser_run_code_unsafe` aracında `filename` ile çalıştırın. 30 kontrol; ilk 503 ve gerçek HTTP zaman aşımından toparlanma, toplam 20 saniyelik sınır, tek dosya/çift tık, bozuk veri, 403/yönlendirme, 429 beklemesi, disk hatası, sayfadan ayrılma ve 390/1440 px görünümü kapsar. Sonuç JSON'unu saklayın; `verify_chart_price_alerts.cjs` ve `Alpheon.MultiFlowVerify` regresyonları ayrıca çalıştırılabilir.

Yalnız bu kabul hostundaki `POST /flow/setup` `{ mode, blockStorage }` alır. Modlar: `ok`, `once-503`, `always-503`, `once-timeout`, `always-timeout`, `slow`, `malformed`, `wrong-symbol`, `forbidden`, `rate-limit`, `redirect`, `oversize`. `GET /flow/state` gerçek metadata istek sayısını, iptal durumlarını, görev dosyalarını ve güvenli aşama loglarını döndürür. `blockStorage` yalnız görev klasöründe dosya/dizin çakışması oluşturur. Yeni modu uygulamak için yeni sayfa devresi açın. Bu uç noktalar normal uygulamada bulunmaz.

`tools/verify_flow_start_live.cjs` ayrı bir gerçek kullanım kontrolüdür: 5210 portundaki normal uygulamayı, Chrome'da zaten giriş yapılmış bağlamı ve public Binance HTTPS kaynağını kullanır. Üç sembol için birer yerel kayıt oluşturup durdurur ve yeniden açar. Gerçek hesap kontrolünü yapmak amacıyla açıkça yetkilendirildiğinde çalıştırılmalıdır; alarm, Telegram mesajı veya emir oluşturmaz. Fixture paketinden sonra geçici hostu `/stop` ile kapatıp `cleanup.json` sonucunu doğrulayın ve yalnız o hostun `keys/` dizinini temizleyin.

Kayıt yönetimi kabulü `tools/verify_recording_management.cjs` dosyasındadır. `out` yolunu ayarlayıp yeni, boş kayıt dizini ve geçici SQL ile başlatılmış hostta Playwright `browser_run_code_unsafe` / `filename` aracında çalıştırın. Paket gerçek giriş, HTTP piyasa kaydı, tam dosya denetimi, isim/not saklama, filtreler, eski revizyon, yetki/alan ayrımı, aktif dosya kilitleri, salt okunur dosyada geri alma, onaylı silme ve tarayıcı ZIP indirmesini kapsar. 375/390/414/768/1024/1440 px ve yeniden başlatma da dahildir. ZIP'in içeriği ve hash'i dönen `exportEvidence` ile ayrıca karşılaştırılmalıdır.

Yalnız bu hosttaki `POST /recording-act` denetimi `{ action, tag, workspace, id, revision, name, note }` alır. `list/update/delete/export/load` üretim servisini fixture aktörüyle çağırır; `files` görev dosyalarının ad/boyut/hash özetini verir. `select/revoke/restore` geçici SQL üyeliği/alanı, `readonly/writable/metadata-readonly/metadata-writable` yalnız görev dosyalarının yazma durumunu değiştirir. `copy-corrupt/copy-partial/copy-legacy/copy-yesterday/copy-gap` görev kaydından ayrı test kopyaları üretir. Normal uygulamada bu uç nokta yoktur; gerçek kullanıcı dosyaları için kullanılmaz.

Kayıt paketi sonrasında `tools/verify_date_display.cjs` tarih biçimini İngilizce Chrome'da 30 kontrolle doğrular. gg/aa/yyyy yer tutucusu/değeri, gün/ay ayrımı, artık gün, geçersiz tarih, takvim seçimi/temizleme, 44 px hedefler, stratejide DateTime ve demoda DateOnly sınırları, kart/akış/grafik tarihleri kapsanır. Paket piyasa demosunu veya karşılaştırma kuyruğunu çalıştırmaz. `tools/verify_recording_management_live.cjs` yalnız gerçek kullanım açıkça yetkilendirildiğinde giriş yapılmış normal Chrome hesabında çalıştırılır; kendi oluşturduğu tek deneme kaydını onaylı silmeyle kaldırır, önceki kayıtları değiştirmez.

Replay yer imleri için yeni boş hostta önce `tools/verify_replay_bookmarks.cjs`, ardından `tools/verify_replay_bookmark_edges.cjs` çalıştırılır. Dosyaların `out` yolunu ayarlayın ve dönen JSON'ları saklayın. 36 temel ve 46 sınır kontrolü; tam kaynak zamanı, iki periyotta bağlı Replay, ad/not koruması, yeniden açma/başlatma, kapasite, revizyon yarışı, dosya kilidi, salt okunur metadata, üyelik/kayıt/köprü ayrımı, yanıt kaybı, klavye, fullscreen ve 375/390/768/1440 px içerir. Edge dosyası yalnız kabul tarayıcısında modül yanıtını keser; üretime tanı kancası eklenmez. İndirilen `bookmarks-export.zip` ham hash ve `expectedExport.bookmarks` ile ayrıca denetlenmelidir. `POST /recording-act` artık `bookmarks`, `bookmark-save`, `bookmark-delete` eylemlerini de destekler; yazma için `bookmarkId` (yenide null), `time` (UTC saniyesi), `name`, `note`, `revision` alınır.

Başarısız bir test canlı kaydı açık bıraktıysa yeni boş host için `/stop` ile işlemi bütünüyle kapatın. Kopmuş SignalR devresi atılana kadar dosya kilidi korunabilir; yalnız test fabrikanın `/restart` işlemi bekleyen devrelerin kapanmasını garanti etmez. Normal uygulamada bu kontrol uç noktaları bulunmaz.
