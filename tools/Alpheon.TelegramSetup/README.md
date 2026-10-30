# Yerel Telegram kurulum yardımcısı

BotFather'ın verdiği yeni bot anahtarını sohbet/komut satırı/log çıktısına taşımadan yerel forma girmek ve gerçek Alpheon hesabıyla eşleştirmek içindir. Anahtar GET adresine veya durum yanıtına eklenmez. Mevcut User Secrets korunur; yalnız Telegram bot anahtarı, doğrulanmış kullanıcı adı ve rastgele webhook sırrı güncellenir.

Derleyip çıktı dizininde çalıştırın (`MvcTestingAppManifest.json` gereklidir):

```powershell
dotnet Alpheon.TelegramSetup.dll <repo-mutlak-yolu> <kanit-mutlak-yolu>
```

1. `http://127.0.0.1:5227/` yalnız bu bilgisayarda açılır. Token alanı maskelidir; CSRF ve Origin/Host denetimleri uygulanır.
2. `getMe` ve `getWebhookInfo` ile doğrulanır. Başka webhook varsa kaldırılmaz ve kayıt yapılmaz.
3. Anahtar kullanıcının normal User Secrets deposuna yazılır. Gerçek ana Alpheon uygulaması Development ortamında `http://127.0.0.1:5210` adresinde açılır. Kimlik doğrulama ve normal Data Protection anahtarları korunur. Yalnız fiyat alarmı ve Telegram gönderim işçileri çalışır; diğer emir/ödeme/Python işçileri bu geçici hostta kaldırılır.
4. Kullanıcı Alpheon'da giriş yapar; Telegram hakkı olan kendi çalışma alanını seçer. Ayarlar → Telegram'a bağlan → Telegram'da Başlat → web ekranında hesabı onayla adımları izlenir.
5. Geçici `getUpdates` alıcısı özel `/start <kod>` mesajlarını aynı üretim `ProcessWebhookAsync` işlemine taşır. Kullanıcının web onayı, tek kullanımlık kod, üyelik ve plan denetimleri atlanmaz. Mevcut webhook/başka alıcı çatışmasında müdahale edilmez.

`/status` yalnız bot kullanıcı adı ve hazırlık durumunu döner. Anahtar veya gelen Telegram mesajları kanıt dosyasına yazılmaz. Kurulum ekranındaki kapat düğmesi hem yardımcıyı hem bu hostta açılan Alpheon'u kapatır. Daha sonraki normal F5/uygulama başlangıcında kayıtlı Telegram bağlantısı ve anahtarlar kullanılır; mevcut eşleştirmeye alarm göndermek için polling alıcısı gerekmez. Yeni eşleştirme için bu yardımcı veya gerçek dağıtımın HTTPS webhook'u gerekir.

`--fixture` seçeneği `5229` adresinde ayrı HTTP testidir. Gerçek SQL/Telegram çağrısı yapmaz ve normal User Secrets deposuna yazmaz; yalnız sabit, sentetik test anahtarını kabul eder. Gerçek Telegram anahtarıyla test modu kullanılmaz.

Telegram API yolları `./bot<anahtar>/...` olarak oluşturulur. Gerçek biçimdeki anahtar `:` içerdiğinden başlangıçtaki `./` atlanırsa .NET bunu HTTP dışı bir URI şeması sanabilir. Mesaj gönderim kabul kaynağı da bu biçimi kapsar.
