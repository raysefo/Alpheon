# Sandbox abonelik yaşam döngüsü senaryoları — 10 Ekim 2026

Bu senaryolar uygulama kodundan önce yazıldı. Doğrulama izole SQL veritabanı, gerçek servisler, HTTP üzerinden iyzico sözleşmesi fixture'ı ve gerçek Razor bileşeni ile yapılacak. Sandbox sağlayıcısına erişim ayrı kanıttır.

| Senaryo | Beklenen sonuç |
| --- | --- |
| Owner/Admin aylık veya yıllık yenilemeyi durdurur | Sağlayıcı cancel çağrısı onaylanır; ödenmiş dönem sonuna kadar erişim korunur; sonraki tahsilat kapatılır. |
| Viewer/başka workspace iptal veya dönem değişimi ister | Yetki reddi; sağlayıcıya çağrı yok. |
| İptal sırasında iki eşzamanlı istek | Tek sağlayıcı mutasyonu; diğer istek pending/idempotent sonuç alır. |
| Sağlayıcı iptali reddeder | Yerel abonelik değişmez; hata ve audit kaydedilir. |
| İptal yanıtı ağda kaybolur | Yerelde başarı uydurulmaz; durum sorgusuyla onaylanmadan yeni ödeme açılmaz. |
| Aylıktan yıllığa/yıllıktan aylığa geçiş | Mevcut yenileme durdurulur; erişim dönem sonuna kadar korunur; yeni dönem için ayrı checkout ancak eski dönem bitip eski sağlayıcı yenilemesi durdurulduğunda açılır. |
| Mevcut ücretli abonelikte doğrudan ikinci checkout denenir | Çifte yinelenen tahsilata yol açacak ikinci abonelik reddedilir. Aynı dönemde plan değişimi sağlayıcı upgrade yoluyla yapılır. |
| Ödenmiş dönem sonu | İptal edilmiş yerel erişim sona erer; geçerli yeni checkout seçilebilir. |
| İlk ödeme bildirimi bir ay geç ulaşır | Sağlayıcının orderReferenceCode/startPeriod/endPeriod bilgisiyle eski dönem olduğu görülür; ücretsiz ek ay oluşmaz. |
| Başarılı aylık/yıllık yenileme | İlgili başarılı order'ın kesin dönem sınırları uygulanır; tutar, para birimi, plan ve abonelik referansı uyuşmalı. |
| Aynı order farklı event ID ile tekrar bildirilir | Süre iki kez uzamaz. |
| Bildirimin imzası geçersiz | HTTP 401; SQL/sağlayıcı yan etkisi yok. |
| İmzalı bildirimde provider order bulunmaz veya sağlayıcı erişilemez | HTTP 503, tekrar gönderilebilir; ödeme/tarih tahmin edilmez. |
| Başarısız order ardından başarılı retry | Grace ilk başarısızlıkta başlar; tekrar bildirim grace'i sürekli uzatmaz; doğrulanmış başarılı order erişimi geri açar. |
| İptal onayından sonra geç yenileme bildirimi | Yeni dönem erişimi açılmaz. |
| Dönem sonu plan yükseltme yeni subscription ref döndürür | Referans eşleşmesi korunur, hedef fiyat/dönem doğrulanmadan plan uygulanmaz. |
| Checkout sonucu PENDING veya beklenenden başka pricingPlanReferenceCode taşır | Ödeme başarılı sayılmaz; yanlış plan etkinleşmez. |
| 14 günlük denemeli ACTIVE checkout | Trial tarihleri sağlayıcıdan alınır; ilk tahsilat doğrulanmadan ücretli dönem tahmin edilmez. |
| Deneme ve ilk ücretli checkout muhasebesi | Deneme kart doğrulaması fiyat tutarında tahsilat gibi gösterilmez; ilk ücretli sipariş tutarı/para birimi seçilen fiyatla eşleşmezse hak açılmaz. |
| Mobil/masaüstü abonelik ekranı | Aylık/yıllık seçimi, iptal/geçiş onayı, sonucu ve dönem sonu açıklaması okunur; yatay taşma yok. |
| Sandbox checkout müşteri sözleşmesi | Zorunlu GSM ve kimlik/adres alanları sentetik sandbox verisiyle gönderilir; fixture initialize isteğini denetler. Canlı endpoint bu sentetik varsayılanları kullanamaz. |

Sağlayıcı erişim kontrolü: ürün listesi 10 Ekim'de HTTP 422 / 100001 verdi. Ürün/fiyat planı referansları ve gerçek sandbox checkout/webhook kabulü erişim düzelene kadar açık kalır.
