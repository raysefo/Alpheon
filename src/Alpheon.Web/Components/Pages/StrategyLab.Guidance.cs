using Alpheon.Application;
using Alpheon.Domain;

namespace Alpheon.Web.Components.Pages;

public partial class StrategyLab
{
    private static string WizardStepLabel(int step) => step switch
    {
        1 => "Yaklaşım", 2 => "Coin ve bakiye", 3 => "Risk ve özet", _ => "Test ve deneme"
    };

    private string WizardStepTitle => wizardStep switch
    {
        1 => "Nasıl bir yaklaşım denemek istersin?",
        2 => "Coinlerini ve sanal bakiyeni belirle.",
        3 => "Ne olacağını ve ne kadar risk alacağını incele.",
        _ => "Önce geçmişte test et, sonra sanal parayla dene."
    };

    private void NavigateWizard(int step, bool clearMessage = true)
    {
        wizardStep = Math.Clamp(step, 1, 4);
        highestWizardStep = Math.Max(highestWizardStep, wizardStep);
        wizardFocusPending = true;
        if (clearMessage) message = null;
    }

    private void ChooseTemplate(string code)
    {
        ApplyTemplate(code);
        highestWizardStep = 2;
        if (guidedMode) NavigateWizard(2, clearMessage: false);
    }

    private void ShowSavedStrategies()
    {
        guidedMode = true;
        wizardStep = 4;
        message = null;
        wizardFocusPending = true;
    }

    private void VisitWizardStep(int step)
    {
        if (step == 3 && wizardStep == 2) ReviewWizard();
        else if (step <= highestWizardStep) NavigateWizard(step);
    }

    private void ToggleGuidedMode()
    {
        guidedMode = !guidedMode;
        wizardFocusPending = guidedMode;
    }

    private void ReviewWizard()
    {
        succeeded = false;
        if (selectedPairs.Count == 0) message = "Önce bir coin ara ve arama sonucundan en az bir işlem çifti ekle.";
        else if (initialCapital <= 0 || initialCapital > 100_000_000m) message = "Sanal bakiye sıfırdan büyük, 100.000.000 veya daha küçük olmalı.";
        else if (minimumQuoteVolume <= 0 || minimumQuoteVolume > 1_000_000_000m) message = "Coin filtrelerini açıp hacim eşiğini sıfırdan büyük, 1.000.000.000 veya daha küçük bir tutar yap.";
        else if (selectedPairs.Any(pair => !pair.EndsWith("/" + quoteAsset.Trim().ToUpperInvariant(), StringComparison.Ordinal))) message = "İşlem para birimi seçtiğin coinlerle eşleşmiyor. Para birimini düzelt veya coinlerini yeniden seç.";
        else if (!AmountsReviewed) message = "Devam etmeden önce sanal bakiyeyi ve hacim filtresini kontrol ettiğini işaretle.";
        else NavigateWizard(3);
    }

    private string StrategyBehaviorSummary =>
        $"{(selectedPairs.Count == 0 ? "Seçeceğin coinler" : string.Join(", ", selectedPairs))} için {TimeframeCoverageGuidancePolicy.Label(signalTimeframe)} aralıklarla fiyat koşullarını değerlendirir. " +
        $"{(allowLong && allowShort ? "Hem yükseliş hem düşüş yönünde" : allowShort ? "Düşüş yönünde" : "Yükseliş yönünde")} işlem arar; " +
        $"aynı anda en fazla {maxPositions} işlem açık tutar. Kâr alma ve zararı durdurma kuralları aşağıdaki ayrıntılarda görülebilir.";

    private static string TemplateExplanation(StrategyTemplate template) => template.Goal switch
    {
        StrategyGoal.ProtectCapital => "Daha düşük işlem riski ve daha erken durdurma sınırlarıyla başlar. Zarar etme olasılığını ortadan kaldırmaz.",
        StrategyGoal.FollowTrend => "Fiyatın genel yönünü takip eden işlem koşullarını dener. Fiyatları her saat değerlendirir.",
        _ => "Fiyatları daha sık değerlendirir; vadeli işlemlerde yükseliş ve düşüş yönünde fırsat arar. Daha sık takip gerektirir."
    };

    private static string BeginnerActionTitle(StrategyNextAction action) => action.Kind switch
    {
        StrategyNextActionKind.QueueBacktest => "Stratejin hazır. Şimdi geçmiş verilerle test et.",
        StrategyNextActionKind.WaitForBacktest => "Test sonucu hazırlanıyor.",
        StrategyNextActionKind.CreatePaper => "Test kontrolleri geçti. Sanal deneme hazırlayabilirsin.",
        StrategyNextActionKind.ReviewStrategy => "Devam etmeden önce test sonucunu incele.",
        StrategyNextActionKind.MonitorPaper => "Sanal denemenin sonuçlarını takip et.",
        _ => PlainLanguage(action.Title)
    };

    private static string BeginnerActionDescription(StrategyNextAction action) => action.Kind switch
    {
        StrategyNextActionKind.QueueBacktest => "Kaydettiğin ayarların geçmiş fiyatlarda nasıl çalıştığını kontrol et. Bu işlem gerçek emir göndermez.",
        StrategyNextActionKind.WaitForBacktest => "Test bitmeden sanal deneme hazırlanamaz. Durumu yenileyerek sonucu kontrol edebilirsin.",
        StrategyNextActionKind.CreatePaper => "Aynı ayarlarla sanal para kullanan bir deneme hazırlanır. Geçmiş başarı, gelecekte kazanç garantisi değildir.",
        _ => PlainLanguage(action.Description)
    };

    private static string BeginnerActionLabel(StrategyNextAction action) => action.Kind switch
    {
        StrategyNextActionKind.QueueBacktest => "Geçmiş verilerle test et",
        StrategyNextActionKind.CreatePaper => "Sanal denemeyi hazırla",
        StrategyNextActionKind.MonitorPaper => "Sonuçları takip et",
        _ => PlainLanguage(action.ActionLabel)
    };

    private static string PlainLanguage(string text) => text
        .Replace("backtest", "geçmiş veri testi", StringComparison.OrdinalIgnoreCase)
        .Replace("paper", "sanal deneme", StringComparison.OrdinalIgnoreCase)
        .Replace("deployment", "çalıştırma", StringComparison.OrdinalIgnoreCase)
        .Replace("workspace", "çalışma alanı", StringComparison.OrdinalIgnoreCase);

    private static string FriendlyMessage(string text) => text.Contains("provider eksik", StringComparison.OrdinalIgnoreCase)
        ? "Bu stratejinin borsa bilgisi okunamadı. Stratejilerim bölümünden ayarlarını açıp yeni sürüm olarak kaydet ve yeniden test et."
        : PlainLanguage(text);
}
