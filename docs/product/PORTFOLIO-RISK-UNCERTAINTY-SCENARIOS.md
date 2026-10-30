# Toplam risk ve belirsizlik: uygulama öncesi E2E senaryoları

## Toplam risk
- Üye olmayan/başka çalışma alanındaki kullanıcı veri okuyamaz; her motor kendi kimliği ve çalışma alanı anahtarıyla çağrılır.
- Aynı ledger/endpoint birden çok deployment tarafından işaretlenirse pozisyon ve paper sermayesi çift sayılmaz. Ortak veya yabancı endpoint/ledger belirsizse eksik kapsam olarak gösterilir.
- Paper ve testnet karıştırılmaz. TRY/USDT ayrı bölümler; paper toplamları bağımsız sanal bakiyelerin toplamı olarak etiketlenir.
- Çalışan ve duraklatılmış motorların açık pozisyonları sayılır. Erişilemeyen/eski/farklı para birimli/verisi bozuk motor risk=0 gibi gösterilmez.
- Giriş/stop ve güncel fiyat/stop riski ayrıdır. Long/short net büyüklükte birbirini azaltır; brüt ve pozitif stop riskleri korunur. Fiyat ve kaynak zamanı görünür.
- Coin/motor kırılımı, kullanıcı limitleri, coin yoğunlaşması, aynı coin/yön uyarısı ve motoru analizden çıkarma çalışır; motorun durumuna yazma yapılmaz.
- Aynı dönemli kapanmış mum getirilerinden ilişki hesaplanır; eksik, sırasız, sabit veya yetersiz seri ilişki=0 sayılmaz.
- Mobil/masaüstü tablo, motor filtresi, limit değişikliği, yenileme, boş/kısmi/hata durumları ve JSON indirme doğrulanır.

## Belirsizlik
- Başarılı çalışma alanı backtesti ve mevcut Profesyonel rapor yetkisi gerekir. Retention/hash/manifest/strateji kimliği doğrulanır.
- Kapanmış pozisyon CSV'si tekil, sıralı, timezone içeren tam yaşam döngüleridir; net sonuçtan maliyet ikinci kez düşülmez.
- Equity kaydı hash doğrulanmış, sıralı, kesite uygun, sonlu/pozitif ve sermaye/muhasebe toplamıyla tutarlı olmalıdır. Bozuk equity varsa sessiz kapanmış işlem alternatifi kullanılmaz.
- Equity yoksa kapanmış pozisyon neti yolu açıkça etiketlenir; açık pozisyon/intratrade MTM kapsamı iddia edilmez.
- Az veri (ilk sürüm: 30'dan az kapanmış pozisyon veya 10'dan az blokluk gözlem) sonuç aralığı üretmez. Bu eşikler yeterliliğin garantisi değildir.
- Blok örnekleme aynı kaynak, blok uzunluğu, seed ve senaryo sayısında tekrarlanır. Kaynak yolu ve varsayımlar değiştirilmez. Sabit tutarlı net adımlar yeniden seçilir; bileşik getiri veya strateji motorunun yeniden çalıştırıldığı iddia edilmez.
- %5/%50/%95 yüzdelikler, zarar ve seçilen gerileme limitini aşan senaryo payları doğru ve sonludur. Sıfır/negatif sermaye, geçersiz seed/sayı/blok ve aşan hesaplama bütçesi reddedilir. İflas yolu sıfır sermayede durur.
- Maliyet stresinde kaynak nete yalnız kullanıcı tarafından belirtilen ek sürtünme eklenir; mevcut komisyon/funding yeniden düşülmez. Baz ve stres aynı çekilişleri kullanır.
- Histogram/gerileme dağılımı/bant, kaynak hash'i ve yöntem görünür. Seçim değişince eski rapor silinir. JSON ve yazdırılabilir rapor tekrar üretme parametrelerini taşır.
- Sentetik önizleme gerçek hizmet ve hesaplayıcılarla çalışır; SQL/HTTP/SQLite ve retained dosya E2E kanıtı ayrıca üretilir. Birim testi yazılmaz; kısa ve sınırlı doğrulama yapılır.
