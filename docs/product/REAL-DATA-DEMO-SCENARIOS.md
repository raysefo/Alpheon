# Gerçek piyasa verili eğitim: uygulama öncesi senaryolar

- Hazır sentetik mod mevcut akışını korur; gerçek mod açıkça seçilir.
- Kullanıcı BTCUSDT, ETHUSDT veya SOLUSDT ve UTC başlangıç günü, 7/14/30 günlük dönem seçer. Gelecek/erken tarih, yanlış sembol veya risk reddedilir.
- Yalnız kapanmış Binance Spot 4h mumları; 500 ön hazırlık mumu ve BTC benchmark ile ortak motor çalışır. Eksik, tekrarlı, açık, sürekliliği bozuk veya hatalı OHLCV reddedilir.
- Sağlayıcı/motor hatası görünür; sentetik veya önceki sonuç gerçek sonuç gibi gösterilmez. Yeniden deneme mümkündür.
- Backtest ve iki tarihsel yürütme senaryosu aynı veri kesitini kullanır. Bunlar gerçek emir veya gözlenmiş paper performansı değildir. Sıfır işlem ve açık pozisyonlar doğru gösterilir.
- Risk, enstrüman, dönem veya mod değişince önceki sonuç ve ilerleme geçersiz olur. Çalışırken tekrar başlatma ve alan değişiklikleri engellenir; iptal/sayfa kapanması süreci sonlandırır.
- Veri kaynağı, çekilme zamanı, dönem, mum sayısı, veri hash'i ve maliyet varsayımları görünür. İndirilen JSON ham mumları ve sonuçları taşır, motor çevrimdışı tekrar çalıştırılabilir.
- Kaynak istekleri ve motor süresi sınırlıdır; aynı veri/senaryo kısa süre önbelleğe alınır. Aşırı eşzamanlı istek bekleyen sınırsız iş oluşturmaz.
- Masaüstü/mobil seçim, veri yükleme, işlem/karar tabloları, senaryo farkı, indirme, sürüm koruması, sıfırlama ve sentetik akış Playwright ile doğrulanır; çıktılar saklanır.
