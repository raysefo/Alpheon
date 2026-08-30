# Alpheon 1H+4H Strateji İncelemesi

Üretim tarihi: 29.08.2026  
Doğrulanan piyasa aralığı: 30.08.2023 22:00 - 29.08.2026 15:00 (Europe/Istanbul)  
Rapor: `reports/strategy_comparison/20260829T185902Z-40484174/`

## Hüküm

`mtf-liquid-v2` önceki 1H+4H yaklaşımındaki zaman ufku hatalarını düzeltti ve zararı belirgin azalttı; ancak paper adayı olmaya uygun değildir. Net sonuç ve beklenti negatif, profit factor `1,20` eşiğinin altında, drawdown `%10` sınırını az da olsa aşıyor ve kapanmış işlem sayısı yetersizdir. Varsayılan 4H kontrol de bütün kabul kapılarını geçmediği için canlı/paper terfisi yapılmadı.

## Aynı-kesit sonuçları

| Profil | İşlem | Net PnL | PF | Beklenti | Maks. DD | Son işlem |
|---|---:|---:|---:|---:|---:|---|
| Yeni 1H tetik + 4H rejim | 69 | -14,16 USDT | 0,96 | -0,21 | %10,11 | 24.11.2023 |
| 4H kontrol | 77 | +57,60 USDT | 1,13 | +0,75 | %10,15 | 15.05.2024 |

Her iki profil de kalıcı maksimum drawdown kesicisine erken ulaştı. Bu nedenle piyasa verisi üç yılı kapsasa da stratejiler üç yıl boyunca işlem üretmedi. “1095 günlük veri indirildi” ile “1095 gün çalışan kârlı strateji” aynı şey değildir.

## V1 neden sorunluydu, V2 neyi değiştirdi?

- V1 gerçek anlamda çok-zamanlı değildi: BTC rejimi 4H iken coin trendi, ADX, stop ATR'si ve giriş yapısı 1H idi. `ATR20`, 4H profilde yaklaşık 80 saatlik; 1H profilde yalnızca 20 saatlik oynaklığı ölçtüğü için stoplar farkında olmadan daralıyordu.
- V2 yönü kapanmış son 4H BTC ve coin trend yapısından alıyor. 1H yalnızca breakout veya EMA20 geri-alım tetikleyicisini zamanlıyor.
- Coinin 4H ATR'si 1H risk ölçeğine taban oluşturuyor; henüz kapanmamış 4H mum 1H kararına sızamıyor.
- Günlük coin evreni önceki 30 günlük bilinen hacimle oluşturuluyor. Delist coin kendi son verisinden sonra evrenden düşüyor; artık bütün karşılaştırmanın bitiş tarihini geriye çekmiyor.
- İşlem başına `%1`, toplam açık `%2`, sembol `%50`, brüt `%90` ve korelasyon kümesi sınırları korunuyor.

## Sonucu doğru okuma

- Yeni profil eski reddedilmiş kesitteki `-51,43 USDT` zararı `-14,16 USDT` seviyesine indirdi; bu bir iyileşmedir fakat pozitif edge değildir.
- V2'de 54 breakout işlemi `-1,70 USDT`, 15 pullback-reclaim işlemi `-12,46 USDT` üretti. Geri-alım kolu zayıf görünüyor; ancak aynı örnek üzerinde doğrudan kapatmak tek başına genellenebilir kanıt sayılmaz.
- 40 stop toplam `-384,18 USDT`; 28 trailing çıkış `+347,67 USDT` üretti. Sorun işlem sayısının azlığı değil, stoplanan girişlerin maliyet sonrası kazanan kuyruğu bastırmasıdır.
- 4H kontrol pozitif olsa da PF `1,13`, DD `%10,15` ve 77 işlemle kendi kabul kapılarında kalıyor. Dolayısıyla “4H kazandı, onu canlıya al” sonucu da yanlıştır.
- Tarihsel ham sözleşme arşivi 30 adaydan oluşuyor. Üyelik nokta-zaman olsa da bu arşiv Binance'in geçmişte var olmuş bütün perpetual sözleşmelerinin eksiksiz katalogu değildir; bu kapsam sınırlaması rapor yorumunda korunmalıdır.

## Sonraki araştırma sırası

1. Pullback-reclaim kolunu ayrı shadow profil yap; aynı veride silip sonucu parlatmak yerine bağımsız walk-forward pencerelerinde doğrula.
2. Breakout kolunda giriş kalitesini ADX/hacim eşiğini rastgele yükselterek değil, eğitim ve dokunulmamış test dönemlerini ayırarak incele.
3. Kalıcı drawdown'a giden ilk 40 stopu rejim, coin, hacim oranı ve giriş uzamasıyla kohortlara ayır; yalnızca dönemler arasında tekrarlanan bir reddetme kuralı ekle.
4. Aday temel kapıları geçmeden maliyet stresi ve 90 günlük gerçek zamanlı paper kapısına terfi etme.

Kâr garantisi yoktur. Bu çalışmanın doğru sonucu, V2'nin daha az kötü fakat hâlâ reddedilmiş bir araştırma adayı olduğudur.
