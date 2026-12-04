# Alpheon

> **Dil / Language:** Türkçe | [English README](README.en.md)

Alpheon, Binance kataloğunda aktif olan spot veya perpetual işlem çiftleriyle sürümlü strateji, tarihsel backtest ve izole paper trading sunan bir SaaS uygulamasıdır. Web kullanıcısı USDT ile sınırlı değildir; stratejisinde desteklenen BTC, ETH, SOL gibi baz varlıkları ve TRY, USDC, FDUSD, BTC, ETH veya USDT gibi quote/settlement seçeneklerini arayıp çoklu seçebilir. Her sürüm, seçilen enstrümanların değişmez katalog snapshotını taşır. Askıya alınmış veya listeden kaldırılmış çiftler pasif ve Türkçe gerekçeli görünür; minimum emir filtresini geçmeyen ya da yeterli verisi bulunmayan çiftler seçime açılmaz.

Coin kotası Strateji Stüdyosu'nda aktif plan adıyla görünür; kota dolduğunda yeni seçim UI'da kapanır ve snapshot/strateji servisleri aynı sınırı side effect'ten önce yeniden doğrular. Benchmark da katalogda gerçekten aktif bir paritedir ve snapshot'a dahil edilir; BTC/quote paritesi yoksa `BTCBTC` gibi sahte bir sembol üretmek yerine seçilen geçerli paritelerden biri kullanılır.

Bu proje canlı/gerçek para emri göndermez. Yalnız Binance Spot veya USDⓈ-M Futures Testnet'e; başarılı backtest, aynı sürümle en az 90 günlük çalışan ve en az 30 kapanmış işlem üreten paper kanıtı, sağlıklı testnet bağlantısı ve Pro plan hakkı birlikte doğrulandıktan sonra test emri gönderebilir. Paper işlemleri benzersiz client-order kimliğiyle ileri yönlü aynalanır; timeout sonrası yeniden göndermeden önce borsada aynı emir aranır ve miktar/fiyat farkları mutabakat ledger'ına yazılır. Live açılışı; hukuk görüşü, en az 14 günlük sıfır kritik fark testnet kanıtı, güvenlik ve operasyon onayı gerektirir.

Mutabakat gereken testnet emrinde Owner/Admin, 2FA ve plan hakkı doğrulandıktan sonra ekrandan “Borsadan yeniden doğrula” işlemini kullanabilir. Bu işlem yeni emir göndermez; yalnız mevcut client-order kimliğini sorgular. Yalnız tam gerçekleşme veya hiç gerçekleşmeden sonlandığı kesinleşen pozisyon açılışı otomatik çözülebilir. Kısmi/çelişkili/bulunamayan sonuçta motor duraklatılmış kalır. Tüm farklar çözüldüğünde güvenli devam kontrolü bağlantı ve emir defterini transaction içinde yeniden doğrular; 14 günlük temiz testnet kanıt süresi son farktan itibaren yeniden başlar.

Terminal durumda kısmen gerçekleşen testnet emri, ekrandaki iki aşamalı “Kalan maruziyeti kapat” onayıyla düzeltilebilir. Servis önce borsadaki aynı emri yeniden sorgular; girişte gerçekleşen miktarın tersini, çıkışta yalnız eksik kalan miktarı yeni ve deterministik bir testnet client-order kimliğiyle ledger'a yazar. Dış emir yalnız worker tarafından, önce lookup ve kalıcı gönderim rezervasyonu yapıldıktan sonra gönderilir. Düzeltme de kısmi kalırsa yalnız onun bakiyesi için yeni bir düzeltme zinciri kurulabilir; önceki kök ve düzeltme kayıtları ancak son kapatma tam doğrulanınca çözümlenir. Kısmi giriş tamamen kapatıldıktan sonra paper kapanışı tekrar testnet'e gönderilmez. Motor tüm süreçte duraklatılmış kalır ve kullanıcı ayrıca güvenli devam kontrolünü çalıştırır. Bu kod gerçek Binance testnet, spot bakiye/komisyon ayrıştırması veya çoklu fill E2E kanıtı yerine geçmez.

Binance testnet `429` istek sınırı veya `418` geçici IP engeli döndürdüğünde bağlantı `Degraded` durumuna alınır; worker sağlayıcının `Retry-After` süresini korur ve kendi sınırlı üstel gecikmesinden daha erken yeniden denemez. Sınır zaman endpoint'inde oluşursa order endpoint'ine hiç gidilmez. Sağlayıcı yanıt gövdesi hata veya audit kaydına taşınmaz. Bu davranış fake-provider testleriyle doğrulanmıştır; gerçek testnet rate-limit fault injection ve restart/soak kanıtı ayrıca gereklidir.

Gerçekleşen testnet emirleri yalnız toplam miktar ve ortalama fiyatla kabul edilmez. Gateway spot için emir kimliğine bağlı `/api/v3/myTrades`, USDⓈ-M için `/fapi/v1/userTrades` kanıtını alır; her fill'in sağlayıcı işlem kimliği, miktarı, fiyatı, quote tutarı, komisyon tutarı/varlığı ve varsa gerçekleşen PnL'si kanonik ve SHA-256 özetli olarak intent'e yazılır. Komisyon BNB, baz varlık veya settlement varlığı olabileceğinden tek para birimine zorlanmaz ve arayüzde varlık bazında gösterilir. Fill toplamı emir miktarı/ortalama fiyatıyla uyuşmazsa, kanıt alınamazsa veya kayıt sonradan değişirse motor duraklatılır ve güvenli devam engellenir. Eski dolmuş intent'ler de yeniden doğrulama yapılmadan kanıtlı sayılmaz.

Yeni testnet deployment doğrudan başlamaz: Owner/Admin ve 2FA doğrulamasından sonra Binance test hesabının bakiyesi imzalı hesap endpoint'inden alınır, kanonik JSON ve SHA-256 özetiyle workspace/deployment/bağlantıya bağlanır; ancak bundan sonra `Ready` olur. Spot testnet'te worker bakiyeyi periyodik olarak başlangıç + doğrulanmış fill hareketleriyle karşılaştırır. Alış/satışın baz ve quote etkisi ile BNB, baz veya quote varlığında kesilen komisyon ayrı uygulanır; açıklanamayan yatırma, çekme veya manuel işlem kâr/zarar sayılmaz, fark olarak motoru duraklatır. USDⓈ-M Futures Tek Varlık Modu'nda pozisyon miktarı, gerçekleşen PnL, komisyon ve `/fapi/v1/income` funding kayıtları birlikte doğrulanır; funding kanıtı işlem kimliğiyle tekilleştirilip cursor'la artımlı saklanır. Çoklu Varlık Modu sessizce tek para gibi toplanmaz ve deployment başlangıcında Türkçe yönlendirmeyle reddedilir. Her yeni submit için claim ve kalıcı rezervasyon anında son iki dakikaya ait, geleceğe kaymamış, sıfır farklı ve hash bütünlüğü geçerli hesap kanıtı yeniden zorunludur. Motor bu sırada duraklasa bile daha önce gönderilmiş/belirsiz emirler yeniden gönderilmeden yalnız client-order kimliğiyle sorgulanmaya devam eder. Kullanıcı aynı ekrandan bakiyeyi yeniden doğrular ve ancak sıfır farktan sonra ayrı güvenli devam kontrolünü çalıştırır. Gerçek Binance testnet E2E, çok-instance restart/fault injection ve 14 günlük soak hâlâ zorunludur.

Kök dizindeki eski komut satırı araştırma araçlarının bazı örnekleri USDⓈ-M/USDT varsayılanıyla çalışır. Müşteriye sunulan web akışı **USDT ile sınırlı değildir**: kullanıcı bağlı borsanın güncel kataloğunda işleme açık olan istediği coin/pariteyi (ör. `ETH/USDC` veya uygun bir `TRY` spot paritesi) seçebilir. Kaynak doğrusu strateji sürümündeki `market_type`, `quote_asset`, `settlement_asset`, `benchmark_symbol`, `selected_instruments`, `excluded_instruments` ve `InstrumentSnapshot` alanlarıdır. Dinamik evren seçili listenin dışına çıkamaz; denylist her zaman önceliklidir. “İstediği coin” borsada listelenmeyen veya emir filtresini karşılamayan sembole serbest metinle emir verme anlamına gelmez.

Paper dashboard benchmark'ı settlement varlığından tahmin etmez; çalışan değişmez strateji sürümündeki `benchmark_symbol` değerini motor API'sinden alır ve seçili coin grafiğine başlangıcı `%0` olan normalize seri olarak bindirir. Deployment motorlarının iç API anahtarları ana secret'tan workspace + engine kimliğine bağlı HMAC ile türetilir; aynı anahtar başka workspace veya motor route'unda geçerli değildir.

Mum grafiği açık pozisyonun girişini, TP1 hedefini, TP1 sonrası trailing stop durumunu ve kapanmış işlem işaretlerini motor ledger'ındaki değerlerle gösterir. API 10.000 muma kadar geçmiş sunar; istemci yalnız seçilen 20–500 noktalı pencereyi SVG'ye çizerek eski/yeni yönünde gezinti ve yakınlık seçimi sağlar. Viewer rolü bu kanıtları okuyabilir fakat UI ve motor/strateji servislerinde yeni sürüm, backtest, deployment veya motor komutu üretemez.

Eski CLI araştırma profilinin varsayılanı en fazla iki pozisyon, işlem başına `%1` stop riski, `%2` toplam açık risk, coin başına `%50` ve toplam `%90` nominal tavandır. Web Strateji Stüdyosu bu değerleri Basit/Uzman modunda güvenli aralıklarla sürümler; UI sınırları servis katmanında da doğrulanır. Bu sınırlar ve geçmiş sonuçlar kâr garantisi değildir.

Web uygulamasında kullanıcı Binance kataloğunda aktif coin/pariteleri settlement ve minimum emir bilgisiyle arayıp seçebilir; 51 kontrollü parametre tanımı üzerinden sürümlü strateji oluşturabilir, aynı tarih kesitinde iki veya üç sürümü karşılaştırabilir ve kabul kapılarını geçen sürüm için izole paper deployment hazırlayabilir. Karşılaştırma, metriklerin yanında değişen risk, coin evreni, çıkış, sinyal, likidite ve maliyet parametrelerini sürüm değerleri ve Türkçe etki notuyla gösterir; bu not nedensellik kanıtı olarak sunulmaz. Sinyaller ekranı da sürüm/coin bağlamında “neden girdi, girmedi veya çıktı?” zaman çizgisini indikatör kanıtlarıyla açıklar; her olay ilgili coin ve zamanı ortalayan grafiğe bağlanır. Rapor merkezi gerçek workspace backtest/deployment kayıtlarını; brüt PnL’den fee, funding ve spread/slippage düşümünü, funding kredilerini, muhasebe tutarlılığını, net PnL’yi ve data/trade/signal-ledger hashlerini gösterir. Ekip rolleri, aktif workspace seçimi ve kullanıcı tarafından okunabilen faaliyet geçmişi SaaS sınırına dahildir.

Strateji Stüdyosu'ndaki “Yazarak taslak oluştur” alanı Türkçe günlük dilde belirtilen spot/perpetual, LONG/SHORT, zaman dilimi, güvenli risk/çıkış seçenekleri ve `BTC/TRY` veya `ETH/USDC` gibi çiftleri önce incelenebilir Basit Mod önerisine çevirir. Bu akış serbest karar veren bir yapay zekâ veya emir kanalı değildir: desteklemediği değeri tahmin etmez, kullanıcı onayı olmadan forma uygulamaz, otomatik kaydetmez ve coinleri güncel aktif borsa kataloğunda aynı quote/settlement ile topluca doğrulamadan seçmez. Bir doğrulama dahi başarısızsa mevcut form kısmen değiştirilmez.

Stüdyo ayrıca en yeni değişmez strateji sürümünün kendi backtest ve paper durumundan tek bir “Sıradaki güvenli adım” üretir. Eski bir sürümün geçen sonucu yeni sürümü paper'a taşımaz. Backtest kuyruktaysa yalnız durum yenilenir; hata veya geçmeyen kapıda sürüm incelemesine, geçen kanıtta paper hazırlamaya, sorunlu paper durumunda yeni yan etki oluşturmadan Sistem Sağlığı'na yönlendirilir. Paper başladıktan sonra gerçek plan hakkı ve workspace sağlık özetiyle Telegram bağlantısı, 90 gün/30 kapanış paper kanıtı, testnet borsa bağlantısı ve testnet izleme adımları aynı tek-CTA yolculuğuna katılır. Sağlık özeti alınamazsa entegrasyon adımı önerilmez. Bu kart görünür bir rehberdir; servis ve worker güvenlik kapılarının yerine geçmez ve canlı emir açmaz.

Profesyonel plan, backtest `result.json`, ana koşuya ait `trades.csv`, `equity.csv`, `signals.csv` ve ayrılmış holdout koşusuna ait `holdout-trades.csv`, `holdout-equity.csv`, `holdout-signals.csv` kanıtlarını Rapor Merkezi'nden indirilebilir yapar. İndirme yalnız aktif workspace üyeliği ve plan hakkıyla çalışır; dosya manifest, güvenli yol ve boyutla doğrulanır. Manifest v2 çalıştırmalarında yedi dosyanın da SHA-256 özeti, ana ve holdout trade/signal ledger hashleri kontrol edilir; indirme audit edilir ve kullanıcı bazında hız sınırına tabidir. Sonuç ayrıca kuyruktaki deterministik seed ve motor sürümüyle fail-closed eşleşmelidir. Worker yalnız 26 kapının eksiksiz ve boolean olduğu sonucu kabul eder; ana metriklerden hesaplanan kapılar ile walk-forward/holdout/stres iç kapılarının üst sonuçtaki kopyaları çelişirse çalışma `invalid_result_contract` olur. Kapıyı gerçekten geçemeyen fakat metriğiyle tutarlı `false` sonuç saklanır ve incelenebilir. Aynı plan hakkı, başarılı koşunun strateji sürümü, seçilen coin/pariteleri, USDT ile sınırlı olmayan settlement varlığı, izinli performans ve maliyet metrikleri, karar kapısı sonucu ve SHA-256 referanslarını taşıyan Türkçe PDF kanıt raporunu da açar. PDF ayrı workspace/üyelik/plan kontrolünden geçer, rate limit ve audit uygular; ham artefaktlar silinse bile korunan özet ve hashlerden yeniden üretilebilir. İlk üretimde PDF'ye beş yıl geçerli, yüksek entropili bir doğrulama kodu ve `/rapor-dogrula/{kod}` yolu eklenir. Kodun yalnız SHA-256 özeti ve Data Protection ile korunan kopyası saklanır; anonim doğrulama sayfası müşteri/workspace kimliği açmadan değişmez strateji sürümü, seçili pariteler, settlement ve hash snapshot'ını gösterir. Plan sonradan düşse bile daha önce yayımlanmış kanıt doğrulanabilir. Bu sunucu kaydı eşleştirmesi PAdES veya nitelikli elektronik imza değildir. Object storage henüz bu sözleşmenin parçası değildir; salt-okunur dış API ve TradingView gözlem girişi ayrı güvenlik sözleşmeleriyle sunulur.

Rapor Merkezi karşılaştırmalı backtestleri aynı veri kesiti, trade/sinyal defteri hashleri, en az 90 günlük pencere ve sürüm başına en az 150 işlem bakımından değerlendirir. SaaS worker aynı değişmez sürümü dört ayrılmış zaman penceresinde yeniden çalıştırır; ısınma mumlarında işlem üretmez ve pozitif pencere oranı, toplam işlem, dönem yoğunlaşması, muhasebe ile risk kapılarını sonuç JSON'una ekler. Son %20 holdout kesiti ayrıca aynı deterministik seed ile yükseltilmiş fee/spread/slippage/gap maliyeti, daha seçici giriş eşikleri, daha geniş stop/trailing hassasiyeti ve 1–3 bar gecikmeyle %55–80 kısmi giriş gerçekleşmesi altında dört kez sınanır. Bu yürütme varsayımları müşteri strateji parametresi değildir. Dört senaryo aynı evaluation hash'ini, pozitif en-kötü net PnL'yi, en fazla %15 drawdown'ı, sıfır risk ihlalini ve muhasebe uzlaşmasını kanıtlamadan sonuç “karara hazır” gösterilmez.

Aynı workspace, borsa sağlayıcısı, piyasa ve quote/settlement varlığı geniş holdout sınırıdır. Başlangıç/bitiş tarihleri ile coin kümelerinin Jaccard örtüşmeleri ayrı ayrı `%80` veya üzerindeyse kuyrukta, çalışan ve başarılı sonuçlar ortak üç görüntüleme bütçesini tüketir; başarısız/iptal işler tüketmez. Böylece büyük bir evrende yalnız bir coini, benchmark'ı veya zaman dilimini değiştirerek limit sıfırlanamaz. Politika v3, v2 kohort hashlerini değiştirmez; eski v1 kaydını tam aynı kohort hash'iyle, mevcut v1/v2 kayıtlarını da migration ile geniş sınır anahtarına taşıyarak geçiş bütçesine dahil eder. Tarih veya coin örtüşmesinin `%80` altına düşmesi ya da sağlayıcı, piyasa veya quote/settlement kapsamının gerçekten değişmesi ayrı bütçe oluşturur.

Ekip yöneticisi e-posta ve rolü seçerek tek adımda yedi günlük, tek kullanımlık davet gönderebilir. Markalı Türkçe HTML ve düz metin e-posta mevcut SMTP altyapısını kullanır; sağlayıcı kullanılamazsa davet kaydı bozulmaz ve arayüz güvenli bağlantı paylaşma seçeneğini gösterir.

İlk kez strateji oluşturan kullanıcı Strateji Stüdyosu'nda sermaye koruma, dengeli trend veya aktif fırsat hedefini seçebilir. Seçilen şablon yalnız güvenli Basit mod alanlarını doldurur; coin/parite seçimi, değişmez sürüm kaydı, backtest ve paper kabul kapıları atlanmaz. Kullanıcı şablondan sonra USDT ile sınırlı kalmadan güncel borsa kataloğundaki uygun kotasyon varlıklarını seçebilir. Seçilen coinde ATR periyodu için yeterli kapanmış mum yoksa Stüdyo yalnız gerçekten hesaplanabilen daha sık zaman dilimlerini yakın olandan başlayarak önerir; tek tıkla geçiş bakiye/hacim onayını sıfırlar ve yeni sürümün yeniden backtest gerektirdiğini açıkça belirtir.

Fiyat/ATR önizlemesinin kısa ömürlü mum cache'i web node'una özel değildir. Önce süreç içi cache, sonra SQL'deki hash-doğrulamalı ortak cache kullanılır. Ortak cache miss'inde 25 saniyelik, tokenı yalnız SHA-256 özetiyle saklanan dağıtık fetch lease'i alınır; yalnız lease sahibi Binance'i çağırır ve ortak dakikalık kotayı tüketir. Diğer node'lar en fazla iki saniye ortak sonucu bekler, sağlayıcıyı veya kotayı çoğaltmaz ve sonuç henüz hazır değilse kullanıcıya yeniden deneme süresi verir. Tamamlama aktif lease tokenıyla transaction içinde doğrulanır; eski veya başka node'a ait token ortak sonucu değiştiremez. Sağlayıcı/kota hatasında lease serbest bırakılır, çökmede ise süre sonu devralmayı mümkün kılar. Kota kaydı açık kullanıcı kimliği yerine workspace'e bağlı SHA-256 kullanıcı anahtarı taşır. Paylaşılan store ulaşılamıyorsa kota sessizce node-içi moda düşmez; önizleme fail-closed hata verir. Bu mekanizma emir veya canlı işlem yolu değildir.

Operasyonel probe'lar ikiye ayrılır: `/health/live` yalnız web sürecinin ayakta olduğunu, `/health/ready` ise veritabanının trafik almaya hazır olduğunu bildirir. Giriş yapan kullanıcı `/uygulama/sistem-sagligi` ekranında yalnız kendi workspace'inin katalog tazeliğini, paper heartbeat'lerini, backtest kuyruğunu, Telegram teslimatını, testnet bağlantısını ve canlı emir güvenlik kilidini görür. Bu ekranın sağlıklı olması canlı işlem izni anlamına gelmez.

## Kurulum

```powershell
python -m pip install requests pandas numpy websocket-client
```

## Test

```powershell
python -m pytest -q
dotnet test .\tests-dotnet\Alpheon.Tests\Alpheon.Tests.csproj --no-restore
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

- `0`: Bütün otomatik kabul kontrolleri geçti, 90 gün ve 30 kapanmış işlem paper adayı.
- `1`: Backtest tamamlandı fakat en az bir kabul kontrolü kaldı.
- `2`: Veri veya çalışma hatası nedeniyle güvenilir sonuç üretilemedi.

`PAPER ADAYI` sonucu gerçek para onayı değildir. Testnet'e geçişin ilk kapısı 90 takvim günü ve en az 30 kapanmış paper işlemidir. Testnet executor yalnız bu kanıt, sağlıklı testnet bağlantısı ve plan hakkı birlikte doğrulandığında çalışır. Canlı executor bu sürümde yoktur; en az 14 günlük sıfır kritik fark testnet kanıtı da canlı modu kendiliğinden açmaz.

## Hızlandırılmış tarihsel paper replay

50 işlemi gerçek zamanı beklemeden aynı sinyal, risk, execution, ücret, funding ve muhasebe motoruyla yeniden oynatmak için:

```powershell
python .\PaperReplay.py --days 1095 --timeframe 1h --regime-timeframe 4h
```

Her çalışma `reports/paper_replay/<run_id>/` altında ayrı `summary.json`, `trades.csv` ve `equity.csv` üretir. `latest.json` son çalışmanın kimliğini gösterir. Raporda üretim zamanı, veri aralığı, strateji sürümü, 1H/4H aralıkları ve tam config bulunur; eski ve yeni sonuçlar birbirine karışmaz.

## Paper trading

Binance Spot Test Network bağlantısında `/api/v3/account` yanıtındaki `canWithdraw`, hesabın durum alanıdır; API anahtarının `enableWithdrawals` izni değildir. Resmî Spot Test Network yalnız sanal varlıklar ve `/api` uçları sunar; dışarı varlık aktarma ve `/sapi` yoktur. Sabit `https://testnet.binance.vision` adresinde `canWithdraw=true` bağlantıyı reddetmez. Gözlenen hesap bayrağı ile ortamın dış transfer desteklememesi ayrı capability değerlerinde tutulur; anahtarın çekim izni sorgulanmış gibi gösterilmez. Eksik/geçersiz izin alanları ve işlem yapılamayan hesaplar reddedilir. Bu uyumluluk canlı hesap veya Futures güvenlik kapılarını açmaz.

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
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project .\src\Alpheon.Web
```

Geliştirme ortamında global/ortak Python motoru otomatik başlatılmaz. Kabul kapılarını geçen her paper deployment için `PaperDeploymentWorker`, yalnız loopback üzerinde dinleyen ayrı bir `dashboard.py` süreci, ayrı SQLite ledger, ayrı log, değişmez config dosyası ve benzersiz iç API anahtarı bağlamı oluşturur. Workspace'in aktif motor yönlendirmesi yalnız kendi sağlıklı deployment instance'ına gider; bir deployment'ın dosya veya route'u başka workspace tarafından kullanılamaz.

Yerel kullanım için dahili anahtar uygulama belleğinde güvenli biçimde üretilebilir. Sabit bir anahtar kullanmak isterseniz `dotnet run` öncesinde tanımlayın; kaynak koda veya komut satırı argümanlarına yazmayın:

```powershell
$env:ALPHEON_INTERNAL_API_KEY = "yerel-uzun-rastgele-bir-anahtar"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project .\src\Alpheon.Web
```

Kullanıcı arayüzü ASP.NET Core Identity ve SQL Server kullanan `.NET 10 Blazor Web App` içindedir. Python servisi kullanıcı arayüzü sunmaz; yalnızca `/internal/v1/*` uçlarını açar ve her istekte `X-Alpheon-Internal-Key` ile doğru `X-Alpheon-Workspace-Id` bağlamını bekler. `PythonEngine:AutoStart=false` kalmalıdır; ortak motor yalnız eski CLI/yerel tanı senaryoları içindir. Üretimde deployment süreçleri container/servis yöneticisiyle taşınmalı, aynı workspace ve secret bağlama kuralları korunmalıdır. SQL, ödeme, SMTP, Telegram ve exchange sırları kaynak dosyalarda tutulmaz; User Secrets veya üretim secret store'u üzerinden verilmelidir.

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
$env:Payments__Iyzico__ApiKey = "..."
$env:Payments__Iyzico__SecretKey = "..."
$env:Payments__Iyzico__WebhookSecret = "..."
$env:Payments__Iyzico__BaseUrl = "https://sandbox-api.iyzipay.com"
```

Planların sağlayıcı ürün ve fiyat-planı kimlikleri SQL kataloğundaki `ProviderProductReference` ve `ProviderPricingPlanReference` alanlarından okunur. Bu kimlikler tanımlanmadan üretim aboneliği başlatılmaz. Kart verisi Alpheon sunucusuna gelmez; hosted iyzico formu kullanılır. Yerel geliştirmede `SandboxAutoActivate` yalnızca uçtan uca arayüz akışını ödeme anahtarı olmadan doğrulamak içindir.

Public fiyatlandırma, SQL plan seed'leri, abonelik ekranındaki limitler ve servis/worker hak kontrolleri aynı `PlanCatalog` sözleşmesinden türetilir. Hiçbir plan canlı emir hakkı vermez. Süresi biten dönem, deneme veya ödeme gecikmesi erişimi servis katmanında fail-closed kapatır; UI'daki görünürlük tek başına yetkilendirme sayılmaz.

Müşteriye gösterilen plan maddeleri de `PlanPromisePresentation` üzerinden tek yerde üretilir. Public fiyatlandırma ve oturum içi abonelik kartları böylece coin/parite kotası, backtest ve artefakt saklama süresi, ekip, Strateji Stüdyosu, Telegram, PDF/CSV/JSON export ve Binance testnet vaatlerinde aynı sözlüğü kullanır; özellik bitmask'i değişip metin değişmezse sözleşme testi başarısız olur.

Hesap güvenliği `/uygulama/ayarlar` ekranından izlenir. Binance testnet anahtarı bağlamak veya mevcut anahtarı yeniden doğrulamak için kullanıcı hesabında doğrulama uygulaması tabanlı 2FA etkin olmalıdır; bu kontrol yalnız ekranda değil exchange servisinde de uygulanır. Acil durumda bağlantıyı ve şifreli secret kaydını kaldırma işlemi 2FA kapısından bağımsız kalır.

Faaliyet kayıtları workspace, kullanıcı, aksiyon, konu ve zamanın yanında açık sonuç kodu ile HTTP/worker trace kimliğini taşır. Aktif trace bulunmadığında benzersiz ve opak bir correlation kimliği oluşturulur. Müşteri faaliyet ekranında kısa iz kodunu görebilir; secret ve Telegram mesaj gövdeleri audit ayrıntısına yazılmaz.

Faaliyet ekranı sabit bir “son 100” dilimi kullanmaz. Workspace üyeliği doğrulandıktan sonra toplam kayıt sayısı SQL'de hesaplanır; kayıtlar `(CreatedAt, Id)` sırasıyla 25'lik sunucu sayfalarında `Count/Skip/Take` üzerinden getirilir. Kullanıcı tamamlandı, bekliyor, inceleme gerekli, engellendi, reddedildi ve başarısız sonuçlarını ayrı filtreleyebilir. İstenen sayfa veya boyut güvenli aralığa alınır; boş ya da küçülen sonuç kümesinde geçersiz sayfada kalınmaz. `20260907170426_AddAuditTrailPagingIndex` migration'ı yalnız `AuditLogs(WorkspaceId, CreatedAt, Id)` sorgu indeksini ekler.

Bot her coin için `signal_evaluations` tablosuna ADX, efficiency, beta, hacim, volatilite, trend ve risk reddi kanıtını yazar. `bot_heartbeat` tablosu botun gerçekten çalışıp çalışmadığını gösterir; yalnızca terminal penceresine bakmak gerekmez.

## Telegram bildirimleri

Müşteri `/uygulama/ayarlar` ekranında **Telegram’a bağlan** düğmesine basar, Alpheon botunda Başlat’a dokunur ve web ekranında görünen hesabı onaylar. Müşteriden bot tokenı, chat ID, webhook veya ortam değişkeni istenmez. Eşleştirme kodu on dakika geçerli, tek kullanımlı ve çalışma alanına bağlıdır.

Ortak Alpheon botunun kimlik bilgileri yalnızca sistem yöneticisi tarafından sunucu secret store’unda tutulur:

```powershell
dotnet user-secrets set "PythonEngine:Telegram:BotToken" "BOT_TOKEN" --project .\src\Alpheon.Web
dotnet user-secrets set "PythonEngine:Telegram:BotUsername" "ALPHEON_BOT_KULLANICI_ADI" --project .\src\Alpheon.Web
dotnet user-secrets set "PythonEngine:Telegram:WebhookSecret" "UZUN_RASTGELE_WEBHOOK_SECRET" --project .\src\Alpheon.Web
```

Telegram webhook’u `/api/webhooks/telegram` adresine ve Telegram’ın `X-Telegram-Bot-Api-Secret-Token` başlığı aynı secret olacak biçimde sunucu yöneticisi tarafından bir kez tanımlanır. Bot tokenı veritabanına veya kullanıcı arayüzüne yazılmaz; bağlı Telegram kimlikleri ve bekleyen mesaj içerikleri Data Protection ile korunur. Production ortamında aynı ayarlar `PythonEngine__Telegram__BotToken`, `PythonEngine__Telegram__BotUsername` ve `PythonEngine__Telegram__WebhookSecret` ortam değişkenleriyle güvenli secret store’dan sağlanmalıdır.

Eski Python worker doğrudan ve SaaS eşleştirme katmanından bağımsız çalıştırılıyorsa aşağıdaki ortam değişkenleri yalnız sistem yöneticisi tarafından kullanılabilir:

```powershell
$env:ALPHEON_TELEGRAM_BOT_TOKEN = "..."
$env:ALPHEON_TELEGRAM_CHAT_ID = "..."
python .\bot_dry_run.py
```

Bildirimler aynı olay anahtarı için yalnızca bir kez gönderilir. Kimlik bilgileri yoksa bot çalışmaya devam eder ve Telegram sessizce devre dışı kalır.

Aktif paper deployment için gerçek dönemsel performans özeti üretimi de web worker'ına bağlıdır. Günlük özet, workspace saat diliminde her gün 09.00'dan sonra önceki tamamlanmış takvim gününü; haftalık özet pazartesi 09.00'dan sonra önceki pazartesi–pazar dönemini kapsar. Günlük tercih varsayılan olarak kapalı, haftalık tercih açıktır. Motorun salt okunur `/internal/v1/performance-period` sözleşmesi pozitif ve en fazla sekiz günlük zaman aralığını kabul eder ve net sonuç, ücret, funding, dönem içi drawdown, açık pozisyon sayısı ve coin katkısını stratejinin gerçek settlement varlığıyla döndürür. Yalnız workspace'in seçili aktif motoru özet üretir; dönem anahtarı outbox'ta benzersiz olduğundan worker veya node tekrarı ikinci mesaj oluşturmaz. Performans özeti zaten toplu içerik olduğundan başka bir digest içine sarılmaz; sessiz saat kuralı yine uygulanır. Plan düşüşünde bağlantı silinmeden `MutedByPlan` olur. Telegram hakkı geri geldiğinde durum sorgusu, test mesajı veya ilk uygun outbox teslimatı aynı bağlantıyı otomatik etkinleştirir; kullanıcının Ayarlar ekranını önceden açması gerekmez. Plansız dönemde engellenen eski olaylar sonradan topluca gönderilmez. Motor/veri/Telegram hatası yalnız güvenli hata türüyle loglanır ve paper işlem döngüsünü durdurmaz.

SaaS outbox modunda Python motorun eski anlık günlük/haftalık mesajları kapalıdır; dönem özetlerinin tek üreticisi web worker'ıdır ve kullanıcı aynı dönem için iki farklı özet almaz. Paper çevrim/veri hatası başladığında olay kimliği SQLite'da arıza dönemi boyunca korunur. Aynı kesinti tekrarlarında yeni Telegram kaydı oluşmaz; başarılı bir çevrim olayı kapatır ve sonraki bağımsız kesinti yeni kimlik alır. Telegram mesajı ve kalıcı sağlık ayrıntısı ham istisna, URL veya sağlayıcı cevabı taşımaz. Yerel, doğrudan Telegram kullanımında eski günlük/haftalık özet davranışı geriye uyumluluk için korunur; HTTP istisnasındaki bot-tokenlı URL ve Telegram'ın serbest metin hata gövdesi modül dışına yalnız `telegram_delivery_failed` veya `telegram_delivery_rejected` güvenli kodlarıyla çıkar.

Paper SQLite outbox aktarımı, eklenme sırasını temsil eden kalıcı `AUTOINCREMENT outbox_sequence` cursor'ı kullanır. Web worker checkpoint'i `Deployment.NotificationCursorSequence` alanında saklar ve yeniden başladığında son merkezi commit'ten devam eder. 500 kayıtlık sayfa ve ACK işlemleri aynı sıra numarasını kullanır; olay okunduktan sonra daha eski timestamp veya daha küçük anahtarla eklenen yeni kayıt daha yüksek sıra aldığı için yanlışlıkla silinmez. Runtime cursor yalnız merkezi Telegram teslimatları ve deployment checkpoint'i başarıyla commit edildikten sonra ilerletilir; ardından Python outbox'ında bu sıraya kadar olan prefix silinir. Commit veya ACK öncesi süreç durursa olay yeniden okunabilir, merkezi `(WorkspaceId, EventKey)` tekilliği bunu ikinci mesaja dönüştürmez. Eski timestamp tabanlı SQLite outbox şeması motor başlangıcında kayıtları koruyarak sıralı şemaya taşınır. `20260907121948_AddPaperNotificationSequenceCursor` migration'ı merkezi veritabanında yalnız varsayılanı `0` olan tek `bigint` checkpoint alanı ekler.

## TradingView sinyal bağlantısı

Profesyonel plandaki workspace yöneticisi `/uygulama/ayarlar` ekranında değişmez bir strateji sürümü seçip bağlantı oluşturur. Alpheon, müşteriye kopyalanabilir HTTPS webhook adresi ve hazır JSON mesaj şablonu verir; kullanıcı token veya imza secret'ı üretmez. Uyarıdaki sembol yalnız bağlı stratejinin `selected_instruments` listesinde tam ve tekil eşleşiyorsa kaydedilir; `BTC/TRY`, `ETH/USDC` gibi USDT dışı çiftler desteklenir. BUY/SELL/EXIT kayıtları yalnız dış sinyal gözlemidir ve hiçbir emir, deployment veya Telegram gönderimi tetiklemez.

Webhook en fazla 16 KB gövde kabul eder, TradingView'in doğrulanmış HTTPS istemci sertifikası yoksa 401 ile kapalı kalır ve kaynak IP'yi tek başına kimlik saymaz. Olay kimliğinin yalnız SHA-256 özeti saklanır; ham gövde ve olay kimliği log/audit kaydına yazılmaz. Tekil `(TradingViewConnectionId, EventKeyHash)` indeksi sağlayıcının tekrar teslimlerini ikinci sinyale dönüştürmez. Plan düşüşünde bağlantı korunup `MutedByPlan` olur ve sinyal saklanmaz; hak geri gelince ilk geçerli çağrıda etkinleşir. Üretim ters proxy/Kestrel katmanı istemci sertifikasını uygulamaya güvenilir biçimde aktarmadan entegrasyon canlı doğrulanmış sayılmaz.

## Salt okunur dış API

Profesyonel plan yöneticisi Ayarlar ekranında 1–365 gün geçerli, en fazla beş etkin anahtar oluşturabilir. Strateji, backtest/PDF, deployment ve dış sinyal kapsamları ayrı seçilir. Anahtar yalnız oluşturulduğu anda gösterilir; veritabanında yalnız SHA-256 özeti ve gizli parça içermeyen görüntüleme öneki saklanır. Anahtar iptal edildiğinde, süresi dolduğunda, oluşturan kullanıcının üyeliği kapandığında, workspace pasifleştiğinde veya plan hakkı düştüğünde istekler 401 ile reddedilir.

İstemci anahtarı yalnız HTTPS üzerinden `Authorization: Bearer <anahtar>` başlığında göndermelidir; URL/query kabul edilmez. Tüm yanıtlar `no-store` ve `nosniff` taşır. Genel okumalar anahtar başına dakikada 120, PDF üretimi dakikada 10 istekle sınırlandırılır. Mevcut uçlar: `GET /api/v1/strategies`, `/api/v1/deployments`, `/api/v1/backtests`, `/api/v1/external-signals` ve `/api/v1/backtests/{runId}/report.pdf`. Bu yüzeyde yazma, emir, deployment başlatma veya canlı mod işlemi yoktur.

Paper motor ekranındaki işlem başına risk profili `%0,50`, `%0,75`, `%1,00`, `%1,50` veya `%2,00` olarak seçilebilir. Seçim `paper_engine_settings.json` runtime dosyasına yazılır; çalışan worker güvenli biçimde yeniden başlatılır ve değer `--risk-per-trade` üzerinden ortak `StrategyConfig` nesnesine uygulanır. Gerçek emir sınırı bu ayardan etkilenmez.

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

Komut 90 gün/30 kapanmış paper işlem kapısını raporlar. Web testnet gateway'i aynı kapıyı sunucuda yeniden uygular ve yalnız Binance test ortamına emir gönderir. Canlı executor ve canlı order endpoint kodu bu sürümde yoktur; tarihsel veya testnet sonucu tek başına gerçek para izni sayılmaz.

## Backtest dosyalarının saklanması

Paper/Analiz/Profesyonel dosya saklama süreleri 7/90/365 gündür; kuyruk anında kaydedilir ve plan düşürülünce geçmiş koşuların süresi kısalmaz. Süresi dolan terminal koşuların yalnız kendi workspace/run dizini temizlenir; sonuç özeti, hashler ve audit korunur. Bağlantılı dizin/dosya tespitinde temizlik durur. Artefakt ağacı yalnız uygulama hesabınca yazılabilir olmalıdır; dosya sistemi ön kontrolü atomik bir kilit değildir.

`20260902190514_AddBacktestArtifactRetentionSnapshot` migration'ı 4 Eylül'de yerel `Alpheon` veritabanına uygulandı. Önce/sonra backtest sayısı 0; iki yeni sütun ve migration geçmişi bağımsız SQL sorgusuyla doğrulandı. Dosya silinmedi. Eski kayıt bulunan diğer ortamlarda en az migration tarihinden 30 günlük geçiş süresi vardır; dağıtımdan önce yedek ve etkilenecek dosya envanteri alınmalı, kullanıcılar bilgilendirilmelidir. Üretim ve dağıtık depo temizleme doğrulaması beklemektedir.

Çoklu host kullanılırsa bütün backtest/indirme/temizlik servisleri aynı kalıcı artefakt deposunu görmelidir; host başına farklı yerel disk desteklenmez. Depo kökü yoksa temizlik durur. Koşullu SQL güncellemesi, silme işaretini ve audit kaydını aynı transaction içinde tutar; ikinci host tamamlanmış kaydı atlar. Gerçek yerel SQL'de iki bağlantılı yarış ve Windows dosya kilidinde rollback/yeniden deneme testi geçti. Commit kaybı ve ayrı sunucularda paylaşımlı depo yük testi beklemektedir.

İsteğe bağlı Windows/yerel SQL testi (localhost üzerinde test DB oluşturma yetkisi gerektirir; yalnız benzersiz `AlpheonRetentionTest_*` veritabanını oluşturup kaldırır):

```powershell
$env:ALPHEON_RUN_LOCAL_SQL_TESTS = '1'
dotnet test tests-dotnet/Alpheon.Tests/Alpheon.Tests.csproj --filter FullyQualifiedName~BacktestRetentionSqlTests
Remove-Item Env:ALPHEON_RUN_LOCAL_SQL_TESTS
```

4 Eylül doğrulaması: iki SQL testi açık tam paket **178/178** geçti. Eşzamanlılık testi `EnsureCreated` kullanır. Ayrı migration testi gerçek önceki şemadan yükselterek 800/340/2 günlük kayıtların geçiş sürelerini, hash/sonuç korunmasını ve tekrar çalıştırma tutarlılığını doğrular. İki test de uygulamanın Identity v3 ayarını kullanır. Yerel uygulama DB'sine migration uygulandı; EF bekleyen model farkı yok ve Web derlemesi 0 hata/uyarı. EF CLI 10.0.1/runtime 10.0.11 sürüm uyarısı devam ediyor. Bu sonuçlar üretim yükü/dağıtık depo doğrulaması değildir.

## USDT dışı katalog doğrulaması

Deployment oluşturma (paper/testnet) ve paper worker başlangıcında ortak snapshot güncellik kapısı vardır. Eski/askıya alınmış katalog kaydı ile başlangıç reddedilir; eski backtest/sürümler korunur. Gerçek servis + SQL testi deployment kaydı oluşmadığını doğrular; **221/221** test geçti. Çalışan motor ve testnet gönderim anındaki katalog değişimi bu başlangıç kontrolünden ayrı, açık işlerdir.

Katalog snapshot'ından gerçek strateji/sürüm servisine uzanan SQL testi eksik/eski tutar onayının reddini, geçerli onayla kaydı ve geçmiş sürümün değişmezliğini doğrular. Sonradan askıya alınmış veya metadata'sı değişmiş paritenin eski snapshot'ı yeni kayıt için kullanılamaz; katalogdan yeniden seçim gerekir. Dört izole SQL senaryosu dahil **221/221** test geçti; müşteri veritabanı değiştirilmedi. Çalışan deployment'ta katalog değişimi ve authenticated tarayıcı akışı ayrı doğrulama işleridir.

Güncel .NET sonucu **221/221**. Yeni strateji/sürüm kaydında `quote_amounts_review_hash`, kotasyon, sinyal zaman dilimi, paper bakiyesi ve minimum hacimle eşleşmelidir. UI bu tutarları gösterip onay ister; değişen değer onayı geçersizleştirir. Bu tutarlılık kontrolü kimlik doğrulama yerine geçmez. Eski sürümler korunur; otomatik kur dönüşümü yapılmaz. Authenticated responsive tarayıcı doğrulaması açık iştir.

Güncel doğrulama **215 .NET + 96 Python**. Paper bakiyesi ve minimum ortalama mum hacmi kesirli kotasyon değerlerini destekler; Basit mod girilen hacmi üzerine yazmaz. Hacim eşiği, son 20 sinyal mumunun kotasyon cinsinden ortalamasıdır; 24 saatlik toplam değildir. Para birimi değişince kullanıcı bakiye/eşiği yeniden belirlemelidir, otomatik FX dönüşümü yoktur. İki parametre metadata kaydını güncelleyen `AlignQuoteDenominatedParameterBounds` yerel DB'ye uygulandı; geçmiş stratejiler değiştirilmedi. Formun farklı ekran boyutlarında authenticated görsel testi henüz yapılmadı.

Katalogdan kaybolan aktif çiftler yeni askıda gözlemiyle pasifleştirilir; geçmiş snapshot kayıtları değiştirilmez. Yeniden listelenme aynı metadata'yı taşısa da yeni kimlikle saklanır; benzersiz indeks çakışmaz. Boş/hatalı spot veya perpetual yanıtında katalog güncellemesi yapılmaz. Aktif→kayboldu→yeniden aktif SQL senaryosu dahil **211/211** test geçti; gerçek borsa lifecycle/çok-host yarış testi değildir.

Güncel tam paket **211/211** (dört SQL testi açık). Katalog araması SQL'de önce parite başına son sürümü seçer; geçmiş sürümler başka coinlerin sonuçlardan düşmesine neden olmaz. Yeni snapshot, eski aktif kayıt kimliğiyle sonradan askıya alınmış pariteyi seçemez. 2.004 kayıtlı `InstrumentCatalogSqlTests`, benzersiz `AlpheonCatalogTest_*` veritabanını oluşturup kaldırarak bu davranışları doğrular. Geçmiş snapshot/katalog kayıtları silinmez. Aşağıdaki sayılar önceki kontrol noktalarıdır.

Katalog takip doğrulamasıyla güncel tam paket **210/210**. Binance halka açık spot API'sinde ETHBTC/ETHUSDC/BTCTRY aktif gözlendi; hesap/emir erişimi yapılmadı. Spot `MIN_NOTIONAL.minNotional` parser düzeltmesi ve dört USDT dışı varlık/filtre fixture testi eklendi. Bu kaynak/parsing kontrolü, canlı işlem veya tam UI/paper E2E doğrulaması değildir.

## Telegram servis kabul testi

En güncel tam paket **206/206**. Gönderim başarısı yalnız HTTP 200 ile değil `ok: true` ve geçerli `message_id` ile doğrulanır; bozuk yanıt başarı sayılmaz. Sağlayıcı açıklamaları yerine yalnız güvenli hata kodları tutulur. Gerçek Telegram E2E ve okunma doğrulaması değildir; aşağıdaki sayılar önceki kontrol noktalarıdır.

Webhook giriş testleriyle güncel tam paket **197/197**. Gövde, `Content-Length` başlığından bağımsız 64 KB ile sınırlıdır; aşımda 413 verilir. Bozuk JSON ve yanlış türde alanlar kontrollü sonuçla karşılanır. `TelegramWebhookHttpTests` ayrı loopback Kestrel'de gerçek endpoint/authenticator ile 401 ve normal/chunked gövde 413/200 sınırlarını doğrular; iş servisi test double'dır, uygulama DB'si kullanılmaz. Gerçek Telegram ağı, ters proxy ve uygulama pipeline'ının tamamı E2E doğrulanmış değildir. Aşağıdaki test sayıları önceki kontrol noktalarıdır.

Son doğrulama: **187/187** test geçti (üç SQL testi açık). Kaydedilmemiş tercihlerde gönderim servisi ürün varsayılanlarını uygular; örneğin günlük özet kullanıcı açmadıkça gönderilmez. Açıkça kaydedilen tercih önceliklidir, bilinmeyen türler engellenir. Aşağıdaki 179-test değeri önceki kontrol noktasıdır.

Bağlantıyı kaldırma, kullanılmamış eşleştirme kodlarını da iptal eder; eski Telegram bağlantısı tekrar kullanılarak onay bekleyen bağlantı oluşturulamaz. Bu işlem bağlantı kaydı henüz oluşmadan da geçerlidir. Yeniden bağlanmak için yeni kod ve web onayı gerekir. Ağa zaten gönderilmiş mesajın geri alınması garanti edilmez.

`TelegramIntegrationSqlTests`, `ALPHEON_RUN_LOCAL_SQL_TESTS=1` ile yerel SQL üzerinde çalışır ve yalnız benzersiz `AlpheonTelegramTest_*` veritabanını oluşturup kaldırır. Dış Telegram çağrısı sahte HTTP yanıtıdır; gerçek bot bilgisi gerekmez. Süresi dolan/tekrar kullanılan kod, workspace/oluşturan kullanıcı yetkisi, onay, test/olay mesajı, plan engeli, tercih/sessiz saat ve bağlantı kaldırma doğrulanır. Güncel tam paket: **179/179** (üç SQL testi açık). Bu test gerçek webhook/Telegram E2E veya ödeme-plan entegrasyonu değildir.

## Risk ve pozisyon yaşam döngüsü

- Açık risk yönseldir: stop girişin kârlı tarafına geçtiğinde kilitlenen kâr yeni risk sayılmaz.
- Semboller rolling BTC beta değerine göre düşük, piyasa ve yüksek beta kümelerine ayrılır; cluster limitleri tek bir sabit altcoin grubuna bağlı değildir.
- Günlük equity kaybı `%2,5` sınırına ulaşınca bekleyen girişler hemen silinir ve yeni girişler 24 saat durdurulur. Açık pozisyonların koruyucu stop mantığı çalışmaya devam eder.
- TP1 (`1,5R`) gerçekleşince `%40` kapanır ve kalan stop maliyet-düzeltilmiş breakeven'a taşınır. Tick `forming` modunda `2,2 ATR` trailing bir sonraki tick'ten, kapalı mum akışında ise bir sonraki kapanmış mumdan itibaren devreye girer.
- Varsayılan aday profil en fazla iki pozisyon taşır; coin başına `%50`, toplamda `%90` nominal tahsis ve işlem başına `%1` stop riski uygular.
- Pozisyonun maksimum taşıma süresi 72 saattir; mum aralığı değişse bile süre saat bazında korunur.

## Etkileşimli eğitim ve sapma analizi

`/demo` giriş gerektirmeyen, dolu ve sentetik dört adımlı eğitim akışıdır: strateji → backtest → paper → sapma raporu. `/uygulama/raporlar` içinde aynı sürümün ortak dönemindeki kapanmış pozisyonların net PnL, komisyon, funding ve sembol farklarını doğrulanmış kanıtlarla karşılaştırabilirsiniz (Profesyonel rapor hakkı). Kullanım, kapsam sınırları ve kısa E2E komutları: [Sapma analizi ve eğitim demosu](docs/product/DRIFT-AND-TRAINING-DEMO.md).

## Çalışma alanı toplam riski ve belirsizlik

`/uygulama/toplam-risk` tüm başlamış paper motorlarını tek görünümde birleştirir: ortak ledger'lar bir kez sayılır, settlement varlıkları ayrıdır, eksik/eski kanıt sıfır risk kabul edilmez. Coin/yön yoğunlaşması, giriş ve fiyat–stop kaybı, ortak mum korelasyonu ve motoru analizden çıkarma senaryosu bulunur. `/uygulama/raporlar` altında doğrulanmış backtest equity/işlem kayıtlarıyla blok senaryo dağılımı, ek maliyet etkisi, JSON ve PDF çıktısı hazırlanır. Kapsam ve kısa E2E komutları: [Toplam risk ve belirsizlik](docs/product/PORTFOLIO-RISK-UNCERTAINTY.md).
