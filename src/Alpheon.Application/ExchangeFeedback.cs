using Alpheon.Domain;

namespace Alpheon.Application;

/// <summary>Never returns exception messages, inner exceptions, URLs or credential values.</summary>
public static class ExchangeFeedback
{
    public static string Failure(Exception error) => error switch
    {
        ExchangeConnectionFailure failure => ConnectionFailure(failure.Code),
        PlanFeatureRequiredException { Feature: PlanFeature.ExchangeTestnet } => "Bu çalışma alanının planında Binance testnet bağlantısı yok. Testnet bağlantısı için Profesyonel (Pro) plan hakkı gerekir. Abonelik ekranından planınızı kontrol edin.",
        PlanFeatureRequiredException => "Bu işlem mevcut abonelik planınıza dahil değil. Abonelik ekranından plan haklarınızı kontrol edin.",
        UnauthorizedAccessException => "Bu işlem için yetkiniz veya gerekli güvenlik doğrulaması yok. Çalışma alanı rolünüzü ve iki aşamalı doğrulama ayarınızı kontrol edin.",
        ArgumentException => "Girilen bilgiler geçersiz. Hesap adının 3–96 karakter olduğunu ve testnet anahtarlarında boşluk bulunmadığını kontrol edin.",
        KeyNotFoundException => "İstenen kayıt bulunamadı veya artık erişilebilir değil. Sayfayı yenileyip çalışma alanınızı kontrol edin.",
        OperationCanceledException or TimeoutException or HttpRequestException => "İşlemin sonucu doğrulanamadı. Yeniden denemeden önce bağlı hesapları ve emir geçmişini kontrol edin; belirsiz sonucu yeni işlem oluşturarak çözmeye çalışmayın.",
        InvalidOperationException => "İşlem tamamlanamadı. Testnet bağlantı izinlerini, plan haklarını ve gerekli doğrulama kanıtlarını kontrol edin. Sorun sürerse destek alın.",
        _ => "İşlem sırasında beklenmeyen bir sorun oluştu. Sonucu bağlı hesaplar ve emir geçmişinden kontrol edin. Sorun sürerse destek alın."
    };

    public static string ConnectionFailure(ExchangeConnectionFailureCode code) => code switch
    {
        ExchangeConnectionFailureCode.MarketUnverified => "Bağlantının spot veya vadeli piyasa bilgisi doğrulanamadı. Borsaya istek gönderilmedi; doğru piyasayı seçerek hesabı yeniden bağlayın veya bağlantıyı kaldırın.",
        ExchangeConnectionFailureCode.ConnectionChanged => "Bağlantı veya erişim yetkiniz bu kontrol sırasında değişti. Eski doğrulama sonucu uygulanmadı; sayfayı yenileyip bağlantınızı, rolünüzü ve iki aşamalı doğrulamanızı kontrol edin.",
        ExchangeConnectionFailureCode.CredentialsRejected => "Testnet hesabı doğrulanamadı. Seçtiğiniz piyasaya ait testnet API anahtarını, gizli anahtarı ve IP izinlerini kontrol edin; canlı hesap anahtarı kullanmayın.",
        ExchangeConnectionFailureCode.TradePermissionMissing => "Testnet hesabı işlem yapılabilir durumda değil. Borsadaki hesap ve API işlem izinlerini kontrol edin.",
        ExchangeConnectionFailureCode.WithdrawalPermissionPresent => "Vadeli testnet hesabı dışarı transfer için açık görünüyor. Bu güvenlik koşulunda bağlantı kabul edilmez; hesap ayarlarını kontrol edin veya destek alın.",
        ExchangeConnectionFailureCode.PermissionsUnverified => "Testnet hesabının işlem ve para çekme/transfer durumu doğrulanamadı. Güvenlik gereği bağlantı kabul edilmedi; daha sonra yeniden kontrol edin.",
        ExchangeConnectionFailureCode.PositionModeUnverified => "Vadeli testnet hesabının pozisyon modu doğrulanamadı. Bağlantı kurulmadı; borsadaki hesap ayarlarını kontrol edin.",
        ExchangeConnectionFailureCode.OneWayModeRequired => "Vadeli testnet hesabını Tek Yönlü Mod'a alın. Çift yönlü pozisyon modu (Hedge Mode) desteklenmiyor.",
        ExchangeConnectionFailureCode.ProviderUnavailable => "Testnet borsasına erişilemiyor veya istek sınırına ulaşıldı. Anahtarlarınızı değiştirmeden önce bağlantı durumunu kontrol edip daha sonra yeniden deneyin.",
        ExchangeConnectionFailureCode.MarketUnsupported => "Bu piyasa desteklenmiyor. Spot veya süresiz vadeli testnet piyasasını seçin.",
        _ => "Testnet bağlantısı doğrulanamadı. Sorun sürerse destek alın."
    };
}
