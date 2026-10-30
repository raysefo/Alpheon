# Gerçek oturum kabul hostu

Bu araç ana `Alpheon.Web` girişini, Identity SQL deposunu, gerçek oturum çerezini, çalışma alanı çözümünü ve gerçek bileşenleri Kestrel ile çalıştırır. Mock kimlik doğrulama kullanmaz.

Yerel SQL Server'a Windows bütünleşik kimliğiyle bağlanır ve her koşuda `AlpheonAcceptance_<GUID>` adlı ayrı bir veritabanı oluşturur. Yerel test SQL sertifikasına güvenilir; public HTTPS/WSS sertifika doğrulaması değiştirilmez. Üretim ayarları veya mevcut veritabanı kullanılmaz. Python, ödeme, Telegram, katalog ve emir/backtest işçileri yalnız bu hostta kaldırılır.

Önce projeyi .NET 10 ile derleyin. Derleme çıktısının bulunduğu dizinde çalıştırın; `MvcTestingAppManifest.json` bu dizinden okunur:

```powershell
dotnet Alpheon.Acceptance.dll <mutlak-kanıt-dizini> <mutlak-repo-dizini>
```

Ana uygulama `http://127.0.0.1:5220`, yalnız test kontrolü `http://127.0.0.1:5221` adresindedir.

- `POST /provision`: yalnız A/B test hesapları; parola en az 32 karakter olarak tarayıcı belleğinde üretilir ve gerçek UserManager ile hashlenir. Kanıt/log dosyasına parola veya cookie yazılmaz. A ikinci alana, B ayrıca A'nın ilk alanına üyedir.
- `GET /metrics`: süreç CPU/bellek ve görev kayıt boyutları.
- `GET /info`: yalnız test veritabanı, URL ve kaldırılan işçiler.
- `POST /stop`: hostu kapatır; yalnız oluşturduğu GUID adlı veritabanını doğrulayarak siler ve `cleanup.json` üretir.

Normal çalıştırmada test dizini özel olmalıdır. Kaynak/kayıt kanıtları korunur; geçici çerez anahtarları temizlenebilir. Bu kontrol uç noktaları ana üretim uygulamasına eklenmez. Birim test çerçevesi yoktur; gerçek tarayıcı + HTTP + SQL + dosya akışı için yardımcı hosttur.


## Başlangıç deneyimi kabulü

Hostu yukarıdaki iki mutlak yolun ardından `--beginner` ile başlatınca yalnız bu kabul hostunda `/beginner/*` kontrol yolları açılır. `tools/verify_beginner_journey.cjs`, gerçek giriş/SQL/katalog snapshot/strateji sürümü/test kuyruğu/alarm ve izleyici yetkisini tarayıcıdan doğrular. Katalog örnekleri ve başarısız test sonuç geçişleri sentetiktir; işçiler kapalıdır. Normal host çalıştırması ve üretim uygulaması bu kontrol yollarını içermez.

Ekran taraması için `tools/verify_beginner_experience.cjs`, risk ve gelişmiş raporlar için `tools/verify_portfolio_ui.cjs`, son sadeleştirmeler için `tools/verify_beginner_followup.cjs` dosyaları UiPreview üzerinde çalışır. Piyasa kaydı senaryosu için README’deki `ALPHEON_PREVIEW_DEPTH_FIXTURE` ve ayrı kanıt dizinini kullanın. Çıktı yollarını yeni koşunun yazılabilir dizinine ayarlayın. Kanıtlar ve doğrulama sınırları görevdeki `beginner-experience/QA.md` dosyasındadır.
