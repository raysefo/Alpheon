# Emir defteri, WebSocket ve Replay

Alım–satım akışında **Canlı kaydı başlat**, gerçekleşmiş işlemlere ek olarak Binance USDⓈ-M standart defterini WebSocket üzerinden izler. BTCUSDT, ETHUSDT ve SOLUSDT desteklenir. Görünüm ilk **50 alış ve 50 satış kademesini** gösterir. Kaynak değişimleri yaklaşık **500 ms**, arayüz yenilemesi yaklaşık **1 saniye** aralığındadır.

Kaynak [Binance Diff. Book Depth Streams](https://developers.binance.com/en/docs/catalog/core-trading-derivatives-trading-usd-s-m-futures/api/ws-streams/public#diff-book-depth-streams), bağlantı `wss://fstream.binance.com/public/ws/<symbol>@depth@500ms` yoludur. Başlangıç için [Order Book REST API](https://developers.binance.com/en/docs/catalog/core-trading-derivatives-trading-usd-s-m-futures/api/rest-api/market-data#order-book) ile 1.000 kademe alınır. Bunlar standart defterdir; RPI emirleri dahil değildir.

## Kullanım

**Emir defteri ve likidite** paneli en iyi alış/satış fiyatını, alış–satış farkını, iki taraftaki ilk 50 kademenin USDT tutarını ve tabloları gösterir. Varsayılan 10 satır, seçicide 20 veya 50 satır gösterilebilir. Tablolar kendi içinde kaydırılır ve klavyeyle odaklanabilir. Fiyat × baz varlık miktarı USDT tutarıdır; birikimli sütun en iyi fiyattan başlayarak toplanır. Fark yüzdesi `(en iyi satış − en iyi alış) / en iyi alış × 100` yöntemini kullanır.

**Paneller → Emir defteri / Isı haritası** paneli açar veya kapatır. Eski düzen tercihlerinde diğer ayarlar korunur; yeni panel başlangıçta açıktır.

Isı haritası Replay zamanına kadar son **60 / 120 / 240 gözlemi** gösterir. Fiyat grubu kaynak fiyat adımının **1 / 5 / 10 / 50 katı** seçilebilir. Geniş fiyat aralığında gruplama en çok 120 satır için yine fiyat adımının tam katı olarak büyür. Alış ve satış ayrı toplanır; aynı hücrede varsa iki renk birlikte gösterilir. Yoğunluk görünen hücrelerdeki en yüksek USDT tutarına göredir. Bunlar bekleyen emirlerdir; gerçekleşmiş footprint hacmiyle birleştirilmez.

Hücreye dokunmak veya haritada ok tuşlarını kullanmak gözlem zamanını, fiyat grubunu, baz miktarını ve USDT tutarını gösterir. **Home / End** ilk/son örneği seçer. Gözlem bulunmayan zaman veya fiyat aralığı taralı kalır. Her sütun kaydedilmiş bir defter gözlemidir; 500 ms içindeki her tekil emir hareketi veya ilk 50 dışındaki kademeler görünmez.

## Başlangıç ve bağlantı kaybı

WebSocket önce açılır; REST başlangıcı alınırken değişimler en çok 128 mesajlık tamponda bekler. İlk değişim başlangıç kimliğini kapsamalı; sonraki değişimin `pu` değeri önceki `u` ile eşleşmelidir. Miktarlar mutlak değerdir. Sıfır miktar kademeyi siler; bilinmeyen kademeyi sıfırla silmek geçerlidir.

Sıra boşluğu, farklı sembol, bozuk/büyük/binary mesaj, sessiz kaynak, zaman gerilemesi, çapraz defter veya yetersiz bilinen ilk 50 kademe yeni başlangıç gerektirir. Son doğrulanan defter kesinti/hata etiketiyle kalır; geçersiz yeni örnek eklenmez. Yeniden bağlantı 1/2/4/8 saniyelik beklemelerle en çok beş ardışık başarısızlık dener. Başarılı değişim sayacı sıfırlar. HTTP 429/418 öğrenildikten sonra yeni HTTP ve WebSocket bağlantı denemeleri Retry-After süresini bekler.

Kaynağın derin kuyruğunda güncel fiyat adımından daha hassas fiyatlar bulunabilir. Bu ham kademeler korunur; ekranda gösterilen ilk 50 kademe güncel fiyat adımıyla ayrıca doğrulanır. Kaynak zamanı alınma/doğrulama zamanından 30 saniyeden eski veya 5 saniyeden fazla ileride olamaz. Gerçekleşmiş işlem kaydı ile defter kesintileri ayrı tutulur.

## Kayıt ve Replay

Yeni WebSocket oturumları **sürüm 4 JSONL** kaydıdır. Başlık WebSocket kaynağını, 500 ms aralığı ve 1.000 kademelik REST başlangıç kaynağını taşır.

- `depth_seed`: ham başlangıç ve alınma zamanı.
- `depth_delta`: ham değişim, ağdan alınma ve doğrulanma zamanı; görünür geçmişe eklenip eklenmediği.
- `depth_interruption`: defter kesintisi ve tanılama nedeni.
- Son satır: trade/defter/kesinti, başlangıç ve değişim sayaçları.

Tampon boşaltılırken birbirine çok yakın değişimler görünür geçmişte birleştirilebilir; ham kabul edilmiş değişimler kayıtta kalır. Dosya tek yazma kilidiyle korunur. Yeniden açma ham başlangıç/değişim zincirini yeniden kurar ve sayaçları doğrular; yarım veya uyumsuz kayıt reddedilir.

Sürüm **3** REST kayıtları yaklaşık üç saniyelik eski aralıkla açılır. Sürüm **1/2** kayıtlar işlem verisini korur ve defter bulunmadığını gösterir. Oturum en çok **1 saat / 64 MB**, kullanıcı başına **20 oturum / 256 MB** sınırındadır. Defter geçmişi en çok **7.202 gözlem**, yerel defter her tarafta en çok 10.000 bilinen kademedir. Kaynak mesajı 256 KB, başlangıç yanıtı 512 KB ile sınırlıdır.

Replay, hem kaynak hem doğrulanıp görünür olduğu zamanı keser. Gelecek defter, tablo ve hücre ayrıntısı gizlenir. İki grafiğin periyotları bağımsızdır; Replay zamanı bağlıdır. İlk yüklemede geçmiş, sonrasında yalnız yeni gözlemler tarayıcıya gönderilir. Sembol/oturum değişimi ve kapanış eski geçmişi ve dinleyicileri temizler.

## Gerçek oturum ve çalışma alanı

Ana uygulamada giriş gerçek Identity çereziyle yapılır. Kayıt dizini çalışma alanı ve kullanıcı kimliğiyle ayrılır; aynı alandaki iki kullanıcının kayıtları özel kalır. Bilinen bir başkasının kayıt kimliğini göndermek erişim sağlamaz.

Çalışma alanı seçimi masaüstünde sol üstte, mobilde **Menü** içindedir. Düzen statik sunucu çıktısı da olabildiği için seçim normal form POST'u kullanır; oturum, üyelik, yerel dönüş adresi ve CSRF denetimi sunucudadır. Değişimden sonra yeni istek doğru alanı çözer. **Çıkış yap** masaüstü yan menüsünde ve mobil menüde gerçek Identity oturumunu kapatır.

## Doğrulama araçları

- `tools/Alpheon.StreamVerify`: gerçek loopback HTTP + native WebSocket, üretim servisi ve gerçek dosyalarla bağlantı/veri/kota/kayıt senaryoları. `--public` üç sembolde anahtarsız gerçek WSS kaynağını sınar.
- `tools/Alpheon.Acceptance`: ana Web uygulamasını gerçek Kestrel, Identity ve ayrı geçici SQL veritabanıyla açar. Dış işlem işçileri yalnız bu test hostunda kaldırılır. Test parolaları tarayıcı belleğinde üretilir; kanıta yazılmaz. Mevcut hesap/veritabanı kullanılmaz.
- `tools/Alpheon.DepthVerify`, `Alpheon.FlowVerify`, `Alpheon.MultiFlowVerify`: REST/eski kayıt ve işlem akışı regresyonları.
- UiPreview'de `ALPHEON_PREVIEW_DEPTH_FIXTURE=1` açıkça kontrollü REST kaynağıdır. Bayrak yoksa kayıt dizini tercihi yalnız depolamayı değiştirir; gerçek WebSocket kullanılır.

`UseAppHost=false` ile derledikten sonra araçları derlenmiş DLL üzerinden çalıştırın. JSON, ham public kayıtlar, metrikler ve görseller proje dışındaki kanıt dizinine yazılır. Gerçek Identity test hesapları ve gerçek public veri, üretim kullanıcı/veritabanı/yayın veya fiziksel telefon kabulü değildir. Public HTTPS/WSS sertifika doğrulaması varsayılandır.
