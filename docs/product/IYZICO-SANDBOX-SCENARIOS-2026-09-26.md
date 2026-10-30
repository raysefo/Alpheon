# iyzico sandbox sağlayıcı senaryoları — 2026-09-26

Bu çalışma yalnızca `https://sandbox-api.iyzipay.com` sağlayıcısını doğrudan sınar. Non3D ödeme çağrıları Alpheon abonelik akışının uçtan uca kanıtı değildir. Gerçek kart, üretim anahtarı, ürün/abonelik oluşturma, iptal veya silme işlemi kullanılmaz.

## Çalıştırmadan önce beklenen sonuçlar

| Aşama | Beklenen sonuç | Başarısızlık yorumu |
| --- | --- | --- |
| Ortam sınırı | Her iki süreç ortam anahtarı da `sandbox-` ile başlar; sabit sandbox adresi kullanılır; yönlendirme izlenmez. | Eksik/uygunsuz anahtarda hiçbir HTTP isteği gönderilmez. |
| `GET /v2/subscription/products` | HTTP ve sağlayıcı `status` değeri kaydedilir; mümkünse `success`. | Ürün bulunmaması abonelik fiyat planının hazır olduğunu kanıtlamaz; ham ürün listesi saklanmaz. |
| `POST /payment/bin/check` (`552879`) | Yetki imzası ve BIN erişimi denenir; mümkünse `success`. | Hata kodu/grubu/mesajı yalnızca güvenli alanlardan kaydedilir. |
| Non3D `5528790000000008` | 1 TRY, tek `VIRTUAL` kalem ile `success`; `paymentId` alınır. | `paymentId` yoksa detay doğrulaması yapılmaz. |
| Başarılı ödeme detayı | `POST /payment/detail` sonucunda `success`, `fraudStatus`, `paidPrice=1`, `currency=TRY` karşılaştırılır. | Sağlayıcı durum veya tutar/para birimi farklıysa senaryo başarısız sayılır. |
| `4111111111111129` | Resmi “Not sufficient funds” hata kartı; ödeme reddi beklenir. | `success` beklenmedik sonuçtur. |
| Kullanıcının `4111111111111128/1127/1126/1125` olarak etiketlediği kartlar | Reddetme veya doğrulama hatası beklenir; özel “do not honour / invalid / lost-stolen / expired” kodları **beklenmez**. | Bu dört numara resmi test kartı listesindeki senaryolarla eşleşmez; gelen sağlayıcı kodu gözlem olarak raporlanır. |
| Resmi `4129111111111111` | “Do not honour” reddi beklenir. | `success` beklenmedik sonuçtur. |
| Resmi `4128111111111112` | “Invalid transaction” reddi beklenir. | `success` beklenmedik sonuçtur. |
| Resmi `4127111111111113` | “Lost card” reddi beklenir. | `success` beklenmedik sonuçtur. |
| Resmi `4126111111111114` | “Stolen card” reddi beklenir. | `success` beklenmedik sonuçtur. |
| Resmi `4125111111111115` | “Expired card” reddi beklenir. | `success` beklenmedik sonuçtur. |

Her çağrı için üst sınır 20 saniyedir. Mutasyon çağrıları otomatik tekrar edilmez. Kartlar raporda yalnızca son dört haneyle gösterilir; istek/yanıt gövdesi ve yetki başlıkları rapora girmez. Doğrulama çıktısı yalnızca seçilmiş alanlardan oluşan `output/verification/iyzico-sandbox-20260926/provider-results.json` dosyasına yazılır.

Sentetik alıcı e-postası `test@example.com` olarak kullanılır. İlk denemede `test@example.test` için sağlayıcı `errorCode=5` (e-posta formatı) döndürdü; bu denemenin raporu `provider-results-initial-email-rejected.json` adıyla korundu. İlk denemedeki hiçbir kart sonucu ödeme kabulü veya hedeflenen banka ret nedeni kanıtı sayılmaz.

Kaynaklar: [iyzico test kartları](https://docs.iyzico.com/ek-bilgiler/test-kartlari), [iyzico Non3D API](https://docs.iyzico.com/en/getting-started/preliminaries/api-reference-beta/payment-methods/api-non3d).
