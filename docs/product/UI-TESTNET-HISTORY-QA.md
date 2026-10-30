# Testnet emir geçmişi — tarayıcı kontrolü

Tarih: 4 Eylül 2026. Ortam: yerel izole `Alpheon.UiPreview`, Codex uygulama içi tarayıcı. Gerçek `ExchangeConnections` bileşeni, gerçek derlenmiş CSS ve sentetik servisler kullanıldı. Bu sonuçlar kimlik doğrulamalı uygulama testi değildir.

## Ölçülen sonuçlar

Her boyutta yükseklik 900 CSS piksel; birinci sayfada 10 kart:

| Görünüm genişliği | Belge genişliği | Kart sütunu | Taşan kart | Geri/İleri düğme yüksekliği |
| --- | --- | --- | --- | --- |
| 375 | 360 | 1 | 0 | 44 / 44 |
| 414 | 399 | 1 | 0 | 44 / 44 |
| 768 | 753 | 2 | 0 | 44 / 44 |
| 1024 | 1009 | 2 | 0 | 44 / 44 |
| 1440 | 1425 | 2 | 0 | 44 / 44 |

Belge genişliği dikey kaydırma çubuğu nedeniyle görünümden 15 piksel küçük. Kart taşması `scrollWidth > clientWidth` ile ölçüldü. Düğme genişlikleri yaklaşık 63 ve 58 piksel. Yatay belge taşması gözlenmedi. 375 ve 1440 ekran görüntülerinde başlık, açıklama ve görünen kart bölümleri incelendi; tüm kartların tüm ekran görüntüleri veya erişilebilirlik uygunluğu doğrulanmış sayılmaz.

## Etkileşim

- “Emir geçmişini incele”: 10 kart, `Sayfa 1 · 12 kayıt`; Geri pasif, İleri aktif.
- İleri: 2 kart, `Sayfa 2 · 12 kayıt`; Geri aktif, İleri pasif.
- Geri: yeniden 10 kart ve birinci sayfa etiketi.
- Bu oturumda sorgulanan tarayıcı hata/uyarı konsolu boş döndü.
- Gerçek hesap bilgisi girilmedi, gerçek emir gönderilmedi, müşteri veritabanı kullanılmadı.

## Bulgu ve sınırlar

İlk yükleme hata akışı tamamlandı: `ExchangeConnections` yükleniyor/yüklenemedi/hazır durumlarını ayırır. İlk okuma veya workspace çözümleme hatasında ham exception gösterilmez; bağlantı formu ve diğer işlem kontrolleri hazır olana kadar oluşturulmaz. “Yeniden yükle” yalnız workspace ve listeleri yeniden okur. Önizlemede ilk liste okuması `synthetic-private-load-error` ile reddedildi; tarayıcı yalnız güvenli alert ve yeniden yükleme düğmesini gösterdi. Düğme sonrası hata bölümü kayboldu, form (üç input), bağlama düğmesi ve testnet özeti göründü; ham fixture hata metni görünmedi, konsol hata/uyarı listesi boştu. Web derlemesi sıfır hata/uyarı ile geçti. Bu tur tam .NET/SQL paketi yeniden çalıştırılmadı; gerçek giriş/sağlayıcı testi değildir. İlk yükleme hatası için önceki açık not bu sentetik gerçek-bileşen kapsamıyla güncellenmiştir.

Kodlu servis hatası takip düzeltmesi: önceki genel hata açıklaması, bağlantı doğrulamasının yedi belirli nedeni için `ExchangeConnectionFailureCode` ile ayrıştırıldı. `ExchangeFeedback` bu kodları sabit Türkçe metinlere çevirir. Vadeli pozisyon modu yanıtı eksik veya boolean değilse bağlantı kabul edilmez; yalnız açık `false` Tek Yönlü Mod kabulüdür. 418/429/5xx erişim/sınır hatası kimlik reddinden ayrıdır. Yeniden doğrulama sağlık sınıflandırması geçici ağ/süre hatasını `Degraded`, bozuk/belirsiz yanıtı `Error` yapar. 16 yeni servis/etiket/sınıflandırma testiyle varsayılan paket 274 başarılı, dört SQL testi atlandı. Önceki tarayıcı sonucu güvenli genel hata/alan temizliği kapsamındadır; bu yedi kodun her birinin tarayıcıda gösterimi ve gerçek borsa doğrulaması yapılmış sayılmaz.

Hata güvenliği takip düzeltmesi: `ExchangeConnections.RunAsync` artık ham `Exception.Message` göstermez; `ExchangeFeedback` sabit Türkçe hata kategorileri üretir. Bağlantı denemesinde `finally` ile API/gizli anahtar alanları başarıdan bağımsız temizlenir; `busy` kontrolü aynı bileşende örtüşen işlem başlatmayı engeller (sunucu çapında idempotency değildir). Dokuz hata türünde iç hata/anahtar/URL/parametre sızıntısı ve belirsiz sonuçta kör yeniden gönderme yönlendirmesi toplam **10 testle** doğrulandı; Razor dahil derleme geçti. Tam .NET/SQL paketi bu turda yeniden çalıştırılmadı.

Tarayıcıda yalnız sentetik anahtarlarla önizlemenin bağlantı işlemini reddeden servisi çağrıldı: ham fixture hata metni görünmedi, güvenli Türkçe hata gösterildi, iki parola alanının uzunluğu **0/0**, bağlama düğmesi yeniden aktif oldu. Gerçek borsa, kimlik doğrulama veya log sızıntısı testi değildir. İlk sayfa yükleme hatası halen ayrı kapsam; genel `InvalidOperationException` mesajı ayrıntılı nedenleri birleştirir, sonraki aşamada güvenli tipli iş-hatası kodlarıyla izin/mod/kanıt nedenlerinin tek tek açıklanması gerekir.

Okunabilirlik ve tema takip düzeltmesi: Borsa Bağlantıları güvenlik açıklamaları, girişler ve özet değerleri 16 px; yardımcı açıklamalar, form ve özet etiketleri 14 px olacak şekilde ekranın scoped CSS'i güncellendi. Bağlı hesap aksiyonları en az 44 px yüksekliğe çıkarıldı; başlık/durum satırları kırılabilir, adım etiketleri bölünmez oldu. Özet etiketleri daha koyu `--app-muted` rengine geçti. Frontend Responsive Design Standards becerisinin mobil öncelikli yazı/dokunma ölçütleri kullanıldı; mevcut 48rem/68rem kırılımları korundu.

Önizleme doğruluk düzeltmesi: önceki host `app-shell` tema sınıfını taşımıyordu. Önceki koyu görseller uygulamanın gerçek renk/kontrast kanıtı değildir. Önizleme gerçek `app-shell` renk değişkenlerini şimdi kullanıyor; yalnız sidebar/topbar olmadan tek kolon kapsayıcı ve görünür taşma ile çalışıyor. Bu, gerçek AppLayout testi yerine geçmez.

Son stiller derlendikten sonra 375/414/768/1024/1440 genişliklerin tümünde belge ve `.surface`/emir kartlarında yatay taşma **0** ölçüldü. Güvenlik metni/giriş/özet değerleri **16 px**, form notu/özet terimleri/bölüm alt açıklaması **14 px**; bağlama düğmesi yaklaşık **49 px** yüksekliğinde. 375 mobil güvenlik kartı ve 1440 masaüstü emir özeti tema içinde görsel incelendi. Son ek düzeltmede bölüm alt açıklaması 14 px ve adım etiketi `nowrap` olarak beş boyutta tekrar ölçüldü. Razor/Web derlemesi sıfır hata/uyarı ile geçti. Bu tur CSS ve önizleme kapsamındadır; önceki .NET test sayısı yeniden çalıştırılmış sayılmaz. Dolu bağlı hesap kartı, aktif oluşturma formu, gerçek cihaz, klavye/ekran okuyucu ve kontrast oranlarının tam denetimi hâlâ açık.

Türkçe etiket takip düzeltmesi: `TradingPresentation` motorun tüm 11 durumunu, piyasa/ortam ve bağlantı sağlığı durumlarını Türkçe sunar; bilinmeyen değerler teknik enum veya sağlıklı durum gibi gösterilmez. Borsa bağlantısı ve Raporlar ekranı ortak motor etiketini kullanır. Güncel derleme sonrası sentetik gerçek-bileşen tarayıcı kontrolünde `Duraklatıldı`, `Testnet API anahtarı`, `Testnet gizli anahtarı`, `Çalışma alanınıza özel` ve `kaynak paper motoru` görüldü. Önceki `Paused` bulgusu bu kapsamda giderildi; küçük yazı bulgusu açık. Üç yeni birim testi geçti; tam varsayılan pakette 248 başarılı, dört opt-in SQL testi atlandı (252 toplam). Gerçek bağlı hesap kartı ve Raporlar ekranının kimlik doğrulamalı görsel kontrolü yapılmadı.

Süreç ayrımı: beş boyut ve sayfalama kontrolleri önceki host sürecinde yapıldı. İlk anahtar-deposu düzeltmesi erişilemeyen framework sınıfı nedeniyle derlenmedi; bu sonuç başarılı kabul edilmedi. Bunun yerine kilitli, kopyalayarak okuyan/yazan `IXmlRepository` bellek uygulaması eklendi. Eski host kapatıldı; yeni derleme sıfır hata/uyarı ile geçti. Yeni süreçte ekranı açma ve 10 kart yükleme tekrar doğrulandı, tarayıcı konsolu boştu. Başlangıçta framework XML şifreleyici uyarısı verir; bu test aracında repository yalnız bellektedir ve dosyaya yazmaz. Bu tercih üretim secret deposuna uygulanmamalıdır.

Önizleme başlatılırken framework anahtar deposu kullanıcı profilindeki DPAPI anahtarlarına erişmeye çalışıyordu. Önizleme programına bellek içi XML anahtar deposu ve yalnız konsol log sağlayıcısı eklendi; sonraki başlatma ve etkileşim başarılı oldu. Üretim secret yönetimi bu değişiklikle değiştirilmedi.

Görsel kontrolde üst testnet özetinde `Paused` teknik durum etiketi görülüyor; Türkçeleştirme işi açık. Özet alanının küçük yazıları ile yeni geçmiş alanının daha büyük yazıları da bütün ekran ölçeğinde yeniden değerlendirilmelidir. Bunlar “tam responsive ekran kabulü” verilmemesinin ek nedenleridir.

Açık kontroller: gerçek giriş + AppLayout içinde beş boyut; gerçek servisle üyelik/plan hatası, boş liste ve yükleme hatası; klavye odak sırası/ekran okuyucu; farklı settlement örnekleri; gerçek cihaz ve müşteri görev testi. Sentetik sayfalama SQL sorgusunun doğruluğunun yerine geçmez. Önceki SQL/birim test sayıları bu tarayıcı oturumunda yeniden çalıştırılmadı.
