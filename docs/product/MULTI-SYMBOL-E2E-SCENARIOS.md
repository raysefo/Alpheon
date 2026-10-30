# Çok sembollü piyasa akışı: başarısızlık ve E2E senaryoları

Bu senaryolar test kodundan önce, ikinci aşamanın uygulama sınırı olarak yazıldı. Gerçek `MarketFlowService`, bir HTTP taşıma fixture'ı ve gerçek yerel JSONL dosyaları birlikte çalıştırılır. Birim testi eklenmez. Fixture paketleri sentetiktir; borsa, hesap, emir veya üretim kabulü kanıtı değildir.

## Önce başarısız olabilecek durumlar

1. BTCUSDT, ETHUSDT ve SOLUSDT dışında bir seçim URL'ye geçebilir veya eski kaydı silebilir. Desteklenmeyen sembol HTTP/kayıt başlamadan reddedilmeli; incelenen snapshot ve JSONL dosyaları aynı kalmalı.
2. `exchangeInfo` yanıtı bozuk, başarısız, seçili sembolü içermeyen veya uygun olmayan bir pazar olabilir. Yalnız `TRADING`, `PERPETUAL`, `USDT` metadata kabul edilmeli. Eksik, sıfır, negatif veya metin `PRICE_FILTER.tickSize` reddedilmeli. `pricePrecision` fiyat adımı yerine kullanılamaz. Başarısız hazırlık eski kaydı korumalı ve aggTrades çağrısı başlatmamalı.
3. Aynı işlem kimlikleri başka sembolde önceki işlemlerle birleşebilir. Tek servis üzerinde ardışık üç sembol başlatıldığında sayaç, mum sembolleri ve fiyat seviyeleri yalnız yeni oturuma ait olmalı.
4. Açık aggTrades yanıtında `s` bulunmayabilir; bu normal paket kabul edilmeli. `s` varsa seçilen sembolle eşleşmeli. Başka sembollü ilk paket sayaç artmadan güvenli hata vermeli.
5. Yeni kayıt başlığı sembol veya fiyat adımını kaybedebilir. Sürüm 2 başlık, liste ve yeniden açılmış snapshot aynı sembol/fiyat adımını taşımalı; mumlar, OHLCV, alış/satış tutarları ve footprint seviyeleri disk turunda aynı kalmalı.
6. Eski sürüm 1 SOLUSDT dosyaları okunamaz hale gelebilir. Eksik tickSize için eski `.01` varsayımıyla açılmalı; ETHUSDT gibi farklı sembollü sürüm 1 dosyaları eski SOL kaydı olarak kabul edilmemeli.
7. Bozuk sürüm 2 başlıkları (bilinmeyen sürüm, yanlış kaynak, yanlış süre, desteklenmeyen sembol, eksik/sıfır/negatif tickSize) güvenilir kayıt gibi açılmamalı. Mevcut incelenen oturum korunmalı.
8. Kullanıcı veya çalışma alanı değişiminde kayıtlar sızabilir. Liste boşalmalı, eski snapshot temizlenmeli ve önceki sahibin dosyası ID bilinse de açılamamalı. Yol kaçışı reddedilmeli.
9. Eski imzalı parametresiz `StartAsync()` SOLUSDT davranışını korumalı; metadata yine doğrulanmalı.

## Tekrarlanabilir servis E2E akışı

`dotnet run --project tools/Alpheon.MultiFlowVerify/Alpheon.MultiFlowVerify.csproj`

- Her sembol için metadata GET → aggTrades GET → 72 adet 5 saniyelik mum → durdur → JSONL listele → yeniden aç zinciri çalışır.
- İlk mum bağımsız sabit OHLCV/alış/satış/footprint beklentileriyle kontrol edilir; sonraki HTTP çağrısında `fromId` sürekliliği doğrulanır.
- Her turda aynı işlem ID aralığı kullanılarak semboller arası birikim sızıntısı kontrol edilir.
- Metadata hata matrisi, yanlış sembollü paket, sürüm 1 uyumluluğu, bozuk başlıklar ve sahiplik ayrımı aynı gerçek servis üzerinden çalıştırılır.

Çıktılar `.playwright-mcp/multi-symbol-evidence/` altındadır: `service-results.json`, `btc-recorded-snapshot.json`, `eth-recorded-snapshot.json`, `sol-recorded-snapshot.json`, `fixture-exchange-info.json`, her sembolün `*-source-aggtrades.json` paketi ve benzersiz `service-*/` klasöründeki gerçek JSONL kayıtlar. JSON sonuçları her kontrolün adını ve sonucunu içerir; hata durumunda kısmi sonuç ve hata metni yazılır.

## Tarayıcı aşamasında tamamlanacak kontroller

Sembol seçimi gerçek üretim bileşeninde snapshot, mumlar, footprint/profil adımı ve kayıt seçimiyle eşleşmeli. Çalışan kayıtta seçim devre dışı olmalı; kayıt açmak seçimi güncellemeli. Desteklenmeyen seçim ve metadata hatası önceki grafiği korumalı. BTC/ETH/SOL fixture snapshot'larıyla masaüstü ve 375/414/768/1024/1440 px genişliklerde seçim, kayıt, yeniden açma ve okunabilirlik ekran görüntüleri alınmalı. Mevcut terminal, çizim, Replay, AVWAP, zaman dilimi ve footprint hizalama regresyonları ayrıca çalıştırılmalı.
