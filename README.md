# Alpheon

> **Dil / Language:** Türkçe | [English README](README.en.md)

Alpheon Binance USDⓈ-M perpetual futures verisiyle 1x long/short paper trading ve tarihsel backtest kullanır. Bu proje gerçek emir göndermez. Henüz onaylanmamış `mtf-liquid-v2` aday profil kapanmış `1H` breakout/geri-alım tetiklerini yalnızca kapanmış son `4H` BTC ve coin rejimiyle birleştirir. Stop ölçeği 1H gürültüsüne daralmaması için 1H ve 4H ATR'nin güvenli üst sınırından türetilir. Aktif ve yeterince eski sözleşmeler arasından önceki 30 günlük quote volume'a göre günlük en likit 20 coin seçilir.

Profil en fazla iki pozisyon taşır; işlem başına stop riski `%1`, toplam açık risk `%2`, coin başına nominal tahsis `%50` ve toplam nominal tahsis `%90` ile sınırlıdır. Bu sınırlar ve geçmiş sonuçlar kâr garantisi değildir.

## Kurulum

```powershell
python -m pip install requests pandas numpy websocket-client
```

## Test

```powershell
python -m unittest discover -s tests -v
```

## Tarihsel backtest ve stres suite

Aynı 1H arşivinden türetilen 4H kontrolüyle birebir veri-kesiti karşılaştırması:

```powershell
python .\StrategyCompare.py --days 1095 --output-dir .\reports\strategy_comparison
```

Komut `candidate_v2_1h_4h` ile `control_4h` profillerini aynı bitiş zamanında çalıştırır. Tanısal olarak önceki reddedilmiş profili de görmek için `--include-rejected-v1` eklenebilir. Delist olmuş bir sözleşmenin son mumu bütün test aralığını kesmez; sözleşme kendi verisi bittikten sonra nokta-zaman evreninden çıkar. Sonuçlar sürümlü bir klasöre yazılır; `latest.json` yalnızca son tamamlanmış çalışmayı işaret eder. Aday pozitif net getiri, pozitif beklenti, en az `1,20` profit factor ve diğer temel kapıları geçmedikçe sağlamlık suite'ine terfi etmez.

```powershell
python TradeBot.py --days 1095 --timeframe 1h --regime-timeframe 4h
```

4H artık stratejinin zorunlu iş kuralı değildir. Tek bir zaman aralığını sınamak için `--timeframe 1h`; birden fazla zaman aralığı ve parametre profilini bütün kabul kapılarıyla karşılaştırmak için aşağıdaki uzun seçim komutu kullanılır:

```powershell
python TradeBot.py --days 1095 --select-timeframes 1h,4h
```

Seçim ham kârı tek başına büyütmez. Muhasebe uzlaşması, sıfır risk ihlali, en fazla `%10` drawdown, yeterli işlem, sembol/dönem yoğunlaşması, walk-forward, yükseltilmiş maliyet ve fiyat gürültüsü kapılarının tamamından kalan aday elenir. Geçen adaylar maliyet sonrası getiri/drawdown oranı, net getiri ve profit factor ile sıralanır. Bu komut çok sayıda replay çalıştırdığı için uzun sürebilir ve kullanıcı tarafından manuel başlatılmalıdır; geçmişte seçilen profil gelecekte kâr garantisi değildir.

Funding verisi alınamazsa futures performansı güvenilir kabul edilmez ve suite sonuç üretmez.

Suite artık birleşik, long-only ve short-only sonuçları ayrı raporlar. `Closed net` kapanmış işlemlerin giriş/çıkış ücretleri ve funding dahil net sonucudur. `Portfolio MTM`, açık pozisyonların maliyet sonrası mark-to-market sonucunu da kapsar. `Reconcile` değerinin sıfıra çok yakın olması gerekir.

Çıkış kodları:

- `0`: Bütün otomatik kabul kontrolleri geçti, 90 günlük paper trading adayı.
- `1`: Backtest tamamlandı fakat en az bir kabul kontrolü kaldı.
- `2`: Veri veya çalışma hatası nedeniyle güvenilir sonuç üretilemedi.

`PAPER ADAYI` sonucu gerçek para onayı değildir. Gerçek zamanlı ilk kapı 90 takvim günü ve en az 30 kapanmış paper işlemidir. Ardından en az 14 günlük testnet doğrulaması gerekir. Bu sürümde testnet ve canlı executor bilinçli olarak etkin değildir.

## Hızlandırılmış tarihsel paper replay

50 işlemi gerçek zamanı beklemeden aynı sinyal, risk, execution, ücret, funding ve muhasebe motoruyla yeniden oynatmak için:

```powershell
python .\PaperReplay.py --days 1095 --timeframe 1h --regime-timeframe 4h
```

Her çalışma `reports/paper_replay/<run_id>/` altında ayrı `summary.json`, `trades.csv` ve `equity.csv` üretir. `latest.json` son çalışmanın kimliğini gösterir. Raporda üretim zamanı, veri aralığı, strateji sürümü, 1H/4H aralıkları ve tam config bulunur; eski ve yeni sonuçlar birbirine karışmaz.

## Paper trading

Tek cycle:

```powershell
python bot_dry_run.py --once
```

İzole bir smoke test için:

```powershell
$alpheonSmoke = Join-Path $env:TEMP "AlpheonPaperSmoke"
New-Item -ItemType Directory -Force -Path $alpheonSmoke | Out-Null
python bot_dry_run.py --once --timeframe 1h --db (Join-Path $alpheonSmoke "state.db") --log (Join-Path $alpheonSmoke "paper.log")
```

Mevcut 4H kontrol profilinin scheduler'ı:

```powershell
python bot_dry_run.py
```

Kabul kapılarını henüz geçmemiş 1H+4H aday yalnızca ayrı bir shadow ledger ile açıkça seçilmelidir:

```powershell
python bot_dry_run.py --profile candidate --db .\candidate_shadow.db --log .\candidate_shadow.log
```

Varsayılan SQLite ledger ve log dosyaları script klasöründe oluşturulur. Farklı yollar için `--db`, `--log` veya `ALPHEON_DB_FILE` / `ALPHEON_LOG_FILE` kullanılabilir.

Paper bot yalnızca public market-data ve funding endpoint'lerini okur; API key, order endpoint, leverage değişikliği veya gerçek para işlemi yoktur.

### İzole 2 veya 3 günlük paper test

Her test için farklı bir klasör kullanılır; böylece ana paper veritabanı ve başka denemeler birbirine karışmaz. Bot seçilen mum aralığını takip eder ve süre dolunca kendiliğinden güvenli biçimde kapanır.

```powershell
$paperTest = Join-Path $env:TEMP "AlpheonPaper-2Gun"
New-Item -ItemType Directory -Force -Path $paperTest | Out-Null

python .\bot_dry_run.py `
  --duration-days 2 `
  --timeframe 1h `
  --db (Join-Path $paperTest "state.db") `
  --log (Join-Path $paperTest "paper.log")
```

Üç günlük deneme için klasör adını ve `--duration-days 3` değerini kullanın. Test sürerken pencereyi kapatmayın; erken bitirmek gerekirse `Ctrl+C` mevcut cycle tamamlandıktan sonra güvenli kapanış ister. Sonuç incelemesi için test klasöründeki `state.db` ve `paper.log` dosyalarını paylaşın.

### Tick seviyesinde canlı paper test

`bot_tick_dry_run.py` komut satırında varsayılan olarak `closed` modunda başlar. `forming` modu yalnızca ayrı bir shadow-paper veritabanında karşılaştırma için açılmalıdır; mum kapanmadan sinyal yeniden çizilebilir. Tick akışı açık pozisyonların stop/TP1/trailing ve mark-to-market hesabını her işlem verisinde günceller.

`forming` modu `--signal-mode forming` ile açıkça seçilir. Tick akışı ayrı bir 1 dakikalık strateji oluşturmaz; seçilen oluşan mumun fiyatını, hacmini ve göstergelerini canlı izler. `SQUEEZE_BREAKOUT` ve `TREND_CONTINUATION` aynı maliyet, stop, TP1 ve risk kapılarını kullanır; yine de forming sonuçları kapanmış-mum backtestiyle eşdeğer sayılmaz.

WebSocket bağlantısı koparsa istemci 60 saniyelik ping ve 30 saniyelik timeout ile daha toleranslı keepalive kullanır, otomatik bağlanır ve loga `bağlantı_no`, `reconnect` ve kopma nedenini yazar. `forming` modunda reconnect sonrasında her sembolün seçilen güncel mumu REST'ten tekrar alınarak kaçırılan high/low/volume hareketleri mevcut canlı frame'e işlenir; mum sınırı aşılmışsa tam strateji yenilemesi istenir. Bu nedenle logda `Reconnect REST mum senkronizasyonu tamamlandı` satırı görülmelidir.

Akışın gerçekten tick aldığını görmek için yaklaşık 30 saniyede bir `TICK HEARTBEAT` satırı yazılır. Tick geliyor fakat koşullar oluşmuyorsa `FORMING bekliyor` satırı durum değiştiğinde hemen, aynı durum sürerse en fazla beş dakikada bir yazılır. Satır; `NO_ENTRY_REGIME`, `CONTINUATION_ADX`, `CONTINUATION_EFFICIENCY`, `CONTINUATION_EMA_STACK`, `CONTINUATION_MOMENTUM`, `BETA`, `LOW_VOLUME` veya `LONG/SHORT_TREND` gibi gerçek engel nedenleriyle birlikte `intrabar_seen` ve `release=NONE/CLOSED_BAR/INTRABAR` bilgisini gösterir. Squeeze release olmaması, devam rejimi uygunsa artık tek başına engel değildir. `INTRABAR SQUEEZE ALGILANDI` ve `INTRABAR SQUEEZE RELEASE` satırları aynı oluşan mum içindeki gerçek geçişi belirtir. Heartbeat yoksa sorun strateji filtresinden önce veri akışındadır.

Bu katman da tamamen paper'dır: API anahtarı, order endpoint'i, kaldıraç değişikliği veya gerçek para işlemi yoktur. Tick botu ile kapanmış-mum botunu aynı SQLite dosyasında eşzamanlı çalıştırmayın.

Önce bağımlılığı kurun:

```powershell
python -m pip install websocket-client
```

İki günlük tick testi:

```powershell
$tickTest = Join-Path $env:TEMP "AlpheonTickPaper-2Gun"
New-Item -ItemType Directory -Force -Path $tickTest | Out-Null

python .\bot_tick_dry_run.py `
  --duration-days 2 `
  --profile candidate `
  --timeframe 1h `
  --signal-mode forming `
  --db (Join-Path $tickTest "state.db") `
  --log (Join-Path $tickTest "tick-paper.log")
```

Üç günlük test için klasör adını `AlpheonTickPaper-3Gun`, süreyi `--duration-days 3` yapın. Daha az WebSocket trafiği için sembol seçilebilir; BTCUSDT otomatik eklenir:

```powershell
python .\bot_tick_dry_run.py `
  --duration-days 2 `
  --timeframe 1h `
  --symbols BTCUSDT,ETHUSDT,SOLUSDT `
  --db (Join-Path $tickTest "state.db") `
  --log (Join-Path $tickTest "tick-paper.log")
```

`--snapshot-interval 1` varsayılanıyla trailing/favorable-price durumu saniyede bir SQLite snapshot'lanır; TP1, stop, giriş ve kapanış gibi nakit etkili işlemler event ledger'a idempotent olarak yazılır. Heartbeat satırlarında `cash`, `equity`, `unrealized`, `realized`, `fees`, `funding` ve açık nominal tahsis yüzdesi görünür. `trade_history` kayıtları da işlem sonrası cash/equity ve sinyal skorunu saklar. Test tamamlanınca `tick-paper.log` ve `state.db` dosyalarını paylaşın. Uzun canlı testi Codex başlatmaz; kullanıcı tarafından çalıştırılmalıdır.

## Blazor SaaS uygulaması

```powershell
dotnet ef database update --project .\src\Alpheon.Infrastructure --startup-project .\src\Alpheon.Web
dotnet run --project .\src\Alpheon.Web
```

Geliştirme ortamında `dotnet run`, `dashboard.py` dahili API'sini otomatik başlatır. API mevcut `paper_v2.db` dosyasını kullanır, yalnızca `127.0.0.1:8765` üzerinde dinler ve .NET uygulaması kapanırken onun başlattığı Python süreci de kapatılır. Portta zaten aynı anahtarla çalışan sağlıklı bir Alpheon API varsa ikinci süreç oluşturulmaz. Paper worker ayrı bir çalışma yüküdür ve gerekirse `PythonEngine:SuperviseWorker` ile ayrıca etkinleştirilebilir.

Yerel kullanım için dahili anahtar uygulama belleğinde güvenli biçimde üretilebilir. Sabit bir anahtar kullanmak isterseniz `dotnet run` öncesinde tanımlayın; kaynak koda veya komut satırı argümanlarına yazmayın:

```powershell
$env:ALPHEON_INTERNAL_API_KEY = "yerel-uzun-rastgele-bir-anahtar"
dotnet run --project .\src\Alpheon.Web
```

Kullanıcı arayüzü ASP.NET Core Identity ve SQL Server kullanan `.NET 10 Blazor Web App` içindedir. Python servisi kullanıcı arayüzü sunmaz; yalnızca `/internal/v1/*` uçlarını açar ve her istekte `X-Alpheon-Internal-Key` bekler. Otomatik süreç yönetimi `appsettings.Development.json` içindeki `PythonEngine:AutoStart` ayarıyla kapatılabilir. Üretimde Python sürecini web worker'ın çocuğu olarak çalıştırmak yerine işletim sisteminin süreç yöneticisiyle ayrı servis olarak yönetmek ve `AutoStart=false` kullanmak önerilir. Geliştirme SQL bağlantısı `appsettings.Development.json` içindedir; üretimde `ConnectionStrings__DefaultConnection` ortam değişkeni verilmelidir.

### SQL Server Windows kimliği ve SSPI

Geliştirme bağlantısı `Trusted_Connection=True` kullandığı için SQL Server'a uygulamayı çalıştıran Windows hesabı ile bağlanılır. `Hedef asıl adı yanlış. SSPI bağlamı üretilemiyor.` hatası uygulama formundan değil, bu hesabın SQL Server tarafından doğrulanamadığını gösterir. SQL Server hizmeti çalışıyor olsa bile uygulama farklı bir Windows hesabıyla (ör. IDE, görev zamanlayıcı veya servis hesabı) çalışıyorsa aynı hata görülebilir.

SSMS'i SQL Server yöneticisi olarak açıp uygulamayı çalıştıracağınız hesabı sunucuya ve `Alpheon` veritabanına ekleyin. Köşeli parantez içindeki hesabı makinenizdeki gerçek değerle değiştirin:

```sql
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'DESKTOP-DSBL324\User')
    CREATE LOGIN [DESKTOP-DSBL324\User] FROM WINDOWS;
GO
USE [Alpheon];
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'DESKTOP-DSBL324\User')
    CREATE USER [DESKTOP-DSBL324\User] FOR LOGIN [DESKTOP-DSBL324\User];
ALTER ROLE [db_datareader] ADD MEMBER [DESKTOP-DSBL324\User];
ALTER ROLE [db_datawriter] ADD MEMBER [DESKTOP-DSBL324\User];
GO
```

Yerel geliştirmede migration çalıştıracak hesap için ayrıca geçici `db_owner` yetkisi veya gerekli DDL izinleri verilmelidir. Üretimde en az yetki yaklaşımı kullanılmalı, uygulama hesabı ile migration hesabı ayrılmalı ve bağlantı dizesi ortam değişkeninden sağlanmalıdır. Kod tarafındaki kayıt akışı SSPI/bağlantı hatasını yakalayıp Türkçe yönlendirme verir; SQL Server yetkisi düzeltilmeden hesap oluşturma tamamlanamaz.

iyzico sandbox için sırları kaynak koda yazmadan aşağıdaki ortam değişkenlerini tanımlayın:

```powershell
$env:Iyzico__ApiKey = "..."
$env:Iyzico__SecretKey = "..."
$env:Iyzico__WebhookSecret = "..."
$env:Iyzico__BaseUrl = "https://sandbox-api.iyzipay.com"
```

Planların sağlayıcı ürün ve fiyat-planı kimlikleri SQL kataloğundaki `ProviderProductReference` ve `ProviderPricingPlanReference` alanlarından okunur. Bu kimlikler tanımlanmadan üretim aboneliği başlatılmaz. Kart verisi Alpheon sunucusuna gelmez; hosted iyzico formu kullanılır. Yerel geliştirmede `SandboxAutoActivate` yalnızca uçtan uca arayüz akışını ödeme anahtarı olmadan doğrulamak içindir.

Bot her coin için `signal_evaluations` tablosuna ADX, efficiency, beta, hacim, volatilite, trend ve risk reddi kanıtını yazar. `bot_heartbeat` tablosu botun gerçekten çalışıp çalışmadığını gösterir; yalnızca terminal penceresine bakmak gerekmez.

## Telegram bildirimleri

Kimlik bilgilerini koda veya veritabanına yazmayın:

```powershell
$env:ALPHEON_TELEGRAM_BOT_TOKEN = "..."
$env:ALPHEON_TELEGRAM_CHAT_ID = "..."
python .\bot_dry_run.py
```

Bildirimler aynı olay anahtarı için yalnızca bir kez gönderilir. Kimlik bilgileri yoksa bot çalışmaya devam eder ve Telegram sessizce devre dışı kalır.

## Windows başlangıcı ve otomatik yeniden başlatma

Runner botu hata sonrasında kontrollü biçimde yeniden başlatır ve paneli gizli yardımcı süreç olarak açar:

```powershell
.\run_alpheon.ps1 -Database trade_state.db
```

Geçerli kullanıcı için logon görevi kurmak isterseniz aşağıdaki komutu bir kez manuel çalıştırın:

```powershell
.\install_scheduled_task.ps1 -TaskName AlpheonPaper -Database trade_state.db
Start-ScheduledTask -TaskName AlpheonPaper
```

Lock dosyasındaki PID yaşıyorsa ikinci motor açılmaz. PID artık yoksa yalnızca ilgili `.lock` dosyası güvenle yenilenir; paper veritabanına dokunulmaz.

## Canlıya hazırlık kapıları

```powershell
python .\readiness.py --db .\trade_state.db
```

Komut 90 gün/30 kapanmış paper işlem kapısını raporlar. Testnet gateway henüz etkin değildir. Canlı executor ve API-key/order endpoint kodu bu sürümde yoktur; tarihsel sonuç tek başına gerçek para izni sayılmaz.

## Risk ve pozisyon yaşam döngüsü

- Açık risk yönseldir: stop girişin kârlı tarafına geçtiğinde kilitlenen kâr yeni risk sayılmaz.
- Semboller rolling BTC beta değerine göre düşük, piyasa ve yüksek beta kümelerine ayrılır; cluster limitleri tek bir sabit altcoin grubuna bağlı değildir.
- Günlük equity kaybı `%2,5` sınırına ulaşınca bekleyen girişler hemen silinir ve yeni girişler 24 saat durdurulur. Açık pozisyonların koruyucu stop mantığı çalışmaya devam eder.
- TP1 (`1,5R`) gerçekleşince `%40` kapanır ve kalan stop maliyet-düzeltilmiş breakeven'a taşınır. Tick `forming` modunda `2,2 ATR` trailing bir sonraki tick'ten, kapalı mum akışında ise bir sonraki kapanmış mumdan itibaren devreye girer.
- Varsayılan aday profil en fazla iki pozisyon taşır; coin başına `%50`, toplamda `%90` nominal tahsis ve işlem başına `%1` stop riski uygular.
- Pozisyonun maksimum taşıma süresi 72 saattir; mum aralığı değişse bile süre saat bazında korunur.
