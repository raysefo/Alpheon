using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record InstrumentAlternativeSuggestion(
    InstrumentCatalogItem Instrument,
    bool CanUseInCurrentStrategy,
    string ActionLabel);

public sealed record InstrumentSearchGuidance(
    string Title,
    string Description,
    IReadOnlyList<InstrumentAlternativeSuggestion> Alternatives);

public static class InstrumentSearchGuidancePolicy
{
    public static InstrumentSearchGuidance Create(
        string baseAsset,
        string quoteAsset,
        string? currentStrategyQuoteAsset,
        string? currentStrategySettlementAsset,
        IReadOnlyCollection<InstrumentCatalogItem> candidates,
        int limit = 6)
    {
        if (limit is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(limit), "Alternatif sayısı 1 ile 20 arasında olmalıdır.");

        var requestedPair = TradingPairNormalizer.Normalize($"{baseAsset}/{quoteAsset}");
        TradingPairNormalizer.TrySplit(requestedPair, out var normalizedBase, out var normalizedQuote);
        var normalizedStrategyQuote = string.IsNullOrWhiteSpace(currentStrategyQuoteAsset)
            ? null
            : currentStrategyQuoteAsset.Trim().ToUpperInvariant();
        var normalizedStrategySettlement = string.IsNullOrWhiteSpace(currentStrategySettlementAsset)
            ? null
            : currentStrategySettlementAsset.Trim().ToUpperInvariant();

        var alternatives = candidates
            .Where(item =>
                item.Status == InstrumentStatus.Active &&
                string.Equals(item.BaseAsset, normalizedBase, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(item.QuoteAsset, normalizedQuote, StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => item.QuoteAsset, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.ObservedAt).First())
            .OrderBy(item => item.QuoteAsset, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(item =>
            {
                var canUse = normalizedStrategyQuote is null ||
                    string.Equals(normalizedStrategyQuote, item.QuoteAsset, StringComparison.OrdinalIgnoreCase);
                canUse = canUse && (normalizedStrategySettlement is null ||
                    string.Equals(normalizedStrategySettlement, item.SettlementAsset, StringComparison.OrdinalIgnoreCase));
                var label = canUse
                    ? "Bu pariteyi seç"
                    : $"{item.SettlementAsset} için ayrı strateji gerekir";
                return new InstrumentAlternativeSuggestion(item, canUse, label);
            })
            .ToArray();

        if (alternatives.Length == 0)
        {
            return new InstrumentSearchGuidance(
                $"{requestedPair} bulunamadı",
                $"{normalizedBase} için seçili piyasada başka aktif Binance paritesi de bulunamadı. Coin veya piyasa türünü değiştirip yeniden arayın.",
                alternatives);
        }

        var compatibleCount = alternatives.Count(item => item.CanUseInCurrentStrategy);
        var description = compatibleCount > 0
            ? $"{requestedPair} güncel katalogda yok; {normalizedBase} için işlem yapılabilen alternatif pariteler aşağıda. Seçim yaptığınızda bakiye ve hacim değerlerini yeni kotasyon biriminde yeniden gözden geçirin."
            : $"{requestedPair} güncel katalogda yok. {normalizedBase} için aktif alternatifler var; ancak bu stratejide {normalizedStrategyQuote} kotasyonu ve {normalizedStrategySettlement ?? normalizedStrategyQuote} settlement varlığı seçildiği için farklı çiftler ayrı bir stratejide kullanılmalıdır.";

        return new InstrumentSearchGuidance(
            $"{normalizedBase} için alternatif pariteler",
            description,
            alternatives);
    }
}
