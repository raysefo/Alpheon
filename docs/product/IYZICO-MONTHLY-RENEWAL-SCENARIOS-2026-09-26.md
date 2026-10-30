# İyzico dönem yenileme: başarısızlık senaryoları

Bu senaryolar kod değişikliğinden önce yazıldı. SQL üzerinden gerçek `PaymentWebhookProcessor` ve `PaymentReconciliationService` yolları çalıştırılarak doğrulanacak; sağlayıcıdan canlı webhook kabulü anlamına gelmez.

| Senaryo | Hatalı davranış | Beklenen sonuç |
| --- | --- | --- |
| İlk başarılı ödeme bildirimi callback'ten hemen sonra gelir | İlk ayı ikinci aya uzatmak | `PeriodStart` ve `PeriodEnd` değişmez; bildirim kaydedilir. |
| Aylık yenileme, dönem bitişinde başarılı olur | Ödeme alınmasına rağmen dönem sonunda erişimi sonlandırmak | Dönem başlangıcı eski bitiş olur; bitiş bir ay ilerler; erişim aktif kalır. |
| Yıllık yenileme başarılı olur | Aylık süre vermek | Bitiş bir yıl ilerler. |
| Yenileme başarısız, ardından ödemesi başarılı olur | Grace temizlense bile süre ilerlemediği için müşteriyi düşürmek | Grace temizlenir, yeni ücretli dönem kaydedilir. |
| Mutabakat dönem sınırında üyeliği `Expired` yapar, geçerli başarı bildirimi sonra gelir | Gerçek yenileme ödenmiş olmasına rağmen bildirimi terminal durum diye reddetmek | İptal edilmiş üyelik açılmadan, mevcut sağlayıcı aboneliğine ait yeni başarı eski bitişten tek ücretli dönem açar. |
| Aynı webhook tekrar gelir veya aynı döneme ait ikinci başarı bildirimi gelir | İki kez süre eklemek | Tek dönem açılır; sağlayıcı bildirimi idempotent kaydedilir. |
| Eski zamanlı başarı, daha yeni başarısızlıktan sonra gelir | Ödemesiz dönemi aktif etmek | Eski bildirim uygulanmaz. |
| Bir sonraki döneme plan değişimi beklerken yenileme başarılı olur | Eski planı uzatmak veya yeni planı iki kez uygulamak | Mutabakat onaylanan hedef planı tek kez uygular; webhook süreyi önce ilerletmez. |
| Dönem sonunda plan değişimi bekleyen durum yenileme bildirimi alır | Eski plan dönemini webhook ile uzatıp plan değişimini atlamak | Bekleyen planın uygulanması mutabakatta yapılır; webhook tek başına dönemi uzatmaz. Bu durum sağlayıcı aboneliğini iptal etme akışı değildir. |
| Başarı bildirimi dönem sınırından çok sonra gelir | Bugünden ileri ücretsiz ek süre üretmek | Tek ödenmiş dönem eski bitişten açılır; ek süre ancak başka bir ödeme kanıtıyla doğar. |

Zaman sınırı: Bildirim zamanı, mevcut `PeriodEnd` değerinden en fazla beş dakika önceyse yenileme olarak kabul edilir. Bu tolerans mevcut plan değişimi mutabakatının kullandığı sınırla aynıdır. İlk ödeme callback'i dönemi zaten açtığından, normal ilk ödeme bildirimi bu sınıra ulaşmaz.
