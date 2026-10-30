using Alpheon.Domain;

namespace Alpheon.Application;

/// <summary>Customer labels only; never used to decide execution permissions.</summary>
public static class TradingPresentation
{
    public static string Deployment(DeploymentState state) => state switch
    {
        DeploymentState.Draft => "Taslak",
        DeploymentState.AwaitingEvidence => "Doğrulama kanıtı bekleniyor",
        DeploymentState.Ready => "Hazır",
        DeploymentState.Starting => "Başlatılıyor",
        DeploymentState.Running => "Çalışıyor",
        DeploymentState.Paused => "Duraklatıldı",
        DeploymentState.Stopping => "Durduruluyor",
        DeploymentState.Stopped => "Durduruldu",
        DeploymentState.Blocked => "Başlatma engellendi",
        DeploymentState.Failed => "Hata oluştu",
        DeploymentState.Archived => "Arşivlendi",
        _ => "Durum doğrulanamadı"
    };

    public static string Market(MarketType market) => market switch
    {
        MarketType.Spot => "Spot",
        MarketType.Perpetual => "Süresiz vadeli",
        _ => "Piyasa doğrulanamadı"
    };

    public static string Environment(ExchangeEnvironment environment) => environment switch
    {
        ExchangeEnvironment.Testnet => "Test ortamı",
        ExchangeEnvironment.Live => "Canlı ortam",
        _ => "Ortam doğrulanamadı"
    };

    public static string Health(ExchangeHealthState state) => state switch
    {
        ExchangeHealthState.Pending => "Doğrulama bekleniyor",
        ExchangeHealthState.Healthy => "Sağlıklı",
        ExchangeHealthState.Degraded => "Bağlantı sorunlu",
        ExchangeHealthState.InvalidPermissions => "İzin hatası",
        ExchangeHealthState.Revoked => "Kaldırıldı",
        ExchangeHealthState.Error => "Bağlantı hatası",
        _ => "Bağlantı durumu doğrulanamadı"
    };
}
