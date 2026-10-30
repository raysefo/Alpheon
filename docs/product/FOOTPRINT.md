# Temel footprint

## Koddan önce belirlenen E2E senaryoları

- Her mumun fiyat seviyeleri mevcut ham aggTrade p/q/m alanlarından üretilmeli. Bir fiyatın alış/satış USDT toplamı ve deltası bağımsız Decimal hesapla eşleşmeli.
- Seviye toplamları mumun MarketFlowBar alış/satış/delta toplamına eşit olmalı; yinelenen işlemler seviye toplamlarını da şişirmemeli.
- Kaydı açmak fiyat seviyelerini aynen yeniden üretmeli; eski JSONL kayıtları için dosya biçimi değişikliği gerekmemeli.
- Fiyat adımı 0,01 / 0,05 / 0,10 / 0,50 USDT ile gruplama toplamları korumalı; tam sınır fiyatları yanlış satıra düşmemeli.
- Footprint tablo/ısı haritasında zaman sütunları, fiyat satırları, satış/alış hacimleri, delta, yoğunluk rengi ve kısmi veri görünmeli; fare ve klavye aynı hücre ayrıntılarını göstermeli.
- Replay seçiminin sonrasındaki sütun ve toplamlar görünmemeli; adım/oynat/duraklat/sıfırla, önceki/sonraki footprint pencereleri sınırlar içinde kalmalı.
- Grafik crosshair'i görünür footprint zaman/fiyat hücresini vurgulamalı. Sembol değişimi, boş/geçersiz/eksik seviyeler eski hücre bırakmamalı.
- Canlı snapshot aynı 5 saniyelik mumun fiyat seviyelerini ve toplamlarını güncellemeli; durdurma/yeniden açma eşitliği korunmalı.
- Mobilde yatay kaydırma yalnız footprint alanında kalmalı; sayfa taşmamalı, kontroller/hücreler en az 44px ve klavye odakları görünür olmalı.

Bu görünüm kaydedilen agresif işlem hacmini gösterir. Fiyat satırları seçilen adımın alt sınırına gruplanır; tutarlar USDT'dir. Başlangıç/son/kesinti kısmi işaretleri korunur.

## Kullanım ve kapsam

`/uygulama/akis` ekranında canlı kaydı başlatın veya kayıtlı oturumu açın. Mevcut SOLUSDT pilotunun 5 saniyelik mumları altında Footprint otomatik görünür. Her hücre solda satış, sağda alış USDT tutarını; alttaki sabit özet satırı dilim toplamlarını ve deltayı gösterir. Hücreye fareyle gelmek veya Tab ile odaklanmak kesin zaman, fiyat aralığı ve tutarları açar. Ana grafik crosshair'i görünür tablodaki zaman/fiyatı vurgular.

Fiyat adımı 0,01 / 0,05 / 0,10 / 0,50; pencere 4 / 6 / 8 / 12 sütundur. Önceki, Sonraki ve Son dilimler yalnız Replay'in izin verdiği kayıt aralığında gezinir. Replay seçimi ilerlediğinde pencere son gösterilen dilimi takip eder. Renklendirme, görünen penceredeki en büyük alış veya satış hücresine göre ölçeklenir; farklı pencere ve adımlardaki renkler mutlak ölçekte karşılaştırılamaz. Sadece işlem gerçekleşen fiyat grupları satır oluşturur. 120'den fazla satırda kullanıcıdan fiyat adımını büyütmesi istenir; satırlar sessizce atılmaz. Küçük ekranda tablo kendi içinde yatay kayar.

Hesap sunucuda `decimal` ile, ham `p × q` tutarını `m` yönüne göre fiyat seviyesine ekleyerek yapılır. Seviye listesi snapshot'a eklenmiştir; JSONL kayıt biçimi sürüm 1 olarak kalır, eski kayıtların ham satırları yeniden işlenir. Tarayıcı fiyat adımını 1e8 sabit ölçekle gruplar; gösterimi iki ondalığa yuvarlar. Geçersiz veya toplamı tutmayan seviyelerde eski hücreler temizlenir ve hata açıklanır. Seviyesi bulunmayan eski snapshot'larda görünüm gizlidir.

Bu temel footprint yalnız mevcut halka açık SOLUSDT işlem kaynağına bağlıdır. Emir defteri/DOM, bekleyen limit emirleri, borsa hesabındaki alım satım veya başka sembollere ait tick metadata'sı bu kapsama dahil değildir. Kaynak, kota ve kısmi veri sınırları için `MARKET-FLOW.md` geçerlidir.

## 15.10.2026 doğrulaması

- Servis/dosya E2E: **22/22**. Kaydedilmiş gerçek 1.000 işlemin 63 dilimindeki her fiyat seviyesi bağımsız Python Decimal hesabıyla eşleşti; toplamlar, tekrar saymama ve kayıt açma da doğrulandı.
- Footprint tarayıcı E2E: **25/25**. Dört fiyat adımında bütün Replay kesitleri için **5.567 hücre** ve **1.440 sütun toplamı** eşleşti. Oynatma/duraklatma/adım, pencere sınırları, crosshair zaman/fiyat eşleşmesi, fare/klavye, 390px mobil, 44px hedefler, hatalı veri, fiyat grubu sınırı ve yoğun satır koruması doğrulandı. Kenar durumlar açıkça belirtilmiş tarayıcı veri mutasyonlarıyla sınandı.
- Gerçek canlı public API + Blazor + kayıt E2E: **6/6**. Aynı 5 saniyelik mumda yeni işlem seviye toplamını güncelledi; durdurma ve yeniden açmada bütün hücre/toplamlar aynı kaldı. Önceki sürümde oluşturulan kayıt yeniden seviyelere ayrıldı. Replay üç dilimle sınırlı kaldı. Ham kaydın ID sürekliliği ve sağlıklı kapanışı ayrıca denetlendi.
- Regresyon: akış **14/14**, göstergeler **29/29**, etkileşimli grafik **37/37**, gerçek mum/işlem **36/36**. Toplam **169 kontrol**, tarayıcı çalışma hatası yok. Web ve UiPreview: 0 uyarı / 0 hata. Üretim statik varlık manifestinde yeni modül mevcut.

Özet sonuç: `.playwright-mcp/market-flow-evidence/footprint-results.json`. Ayrı servis, tarayıcı, gerçek canlı ve regresyon JSON dosyaları aynı dizindedir. Görseller: `footprint-desktop.png`, `footprint-mobile.png`, `footprint-live-replay.png`. Bunlar loopback önizlemesinde gerçek üretim bileşenlerinin kanıtlarıdır; üretim yayını veya paper/gerçek emir doğrulaması değildir.

Tekrar çalıştırmak için `MARKET-FLOW.md` içindeki kaynak hazırlama, FlowVerify ve Web → UiPreview derleme sırasını kullanın. Önizleme açıkken Playwright `browser_run_code_unsafe` aracına sırasıyla `tools/verify_footprint.cjs` ve `tools/verify_footprint_live.cjs` dosyalarını verin; dönen JSON sonuçlarını yukarıdaki sonuç dosyalarına kaydedin. Canlı betik kısa bir public GET oturumu açar ve sonunda kapatır; eski kayıt kontrolü önceki pilot kayıt kimliğini kullanır. Sonuçları toplamak ve ham kaydı denetlemek için `python tools/finalize_footprint_evidence.py` çalıştırın. Bu betik test çalıştırmaz; tamamlanmış sonuçların hepsinin geçtiğini doğrular ve kanıt paketini kopyalar.

## 15.10.2026 kolon hizası düzeltmesi

Kolon vurgusu başlık/toplamda tablo hücresine, gövdede iç düğmeye çizildiği için kenarlar iki yandan 3,1875px kayıyordu. Gövdenin zaman vurgusu da dış `td` hücresine taşındı. Fare/klavye odağının çerçevesi aynı dış hücre sınırında çizilir; içeride ikinci bir çerçeve oluşmaz. Artık çizgiler satır aralıklarında kesilmeden aynı kolon sınırını izler.

`tools/verify_footprint_alignment.cjs` ile 4/6/8/12 sütunda, 390/768/1440/1920px genişlikte ve yatay/dikey kaydırma sonrasında başlık/gövde/toplam kenar farkı **0px** ölçüldü; görünür klavye odağı ve 44px hedefler korundu: **11/11**. Mevcut footprint E2E **25/25**, Web/UiPreview derlemeleri 0 uyarı / 0 hata. Sonuçlar `footprint-alignment-results.json` ve `footprint-alignment-regression.json`; görseller `footprint-alignment-desktop.png`, `footprint-alignment-mobile.png` dosyalarıyla `.playwright-mcp/market-flow-evidence/` altında tutulur. Bu düzeltme kayıtlı gerçek veriyle yerel arayüzde doğrulandı; yeni canlı veri kaydı başlatılmadı.
