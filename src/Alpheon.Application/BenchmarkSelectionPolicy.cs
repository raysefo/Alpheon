using Alpheon.Domain;

namespace Alpheon.Application;

public static class BenchmarkSelectionPolicy
{
    public static InstrumentCatalogItem Resolve(
        MarketType marketType,
        string quoteAsset,
        IReadOnlyCollection<InstrumentCatalogItem> selected,
        IEnumerable<InstrumentCatalogItem> candidates)
    {
        if (selected.Count == 0)
            throw new ArgumentException("Benchmark için en az bir işlem çifti seçilmelidir.", nameof(selected));
        var quote = quoteAsset.Trim().ToUpperInvariant();
        var eligible = selected.Concat(candidates)
            .Where(item => item.Status == InstrumentStatus.Active && item.MarketType == marketType &&
                           string.Equals(item.QuoteAsset, quote, StringComparison.Ordinal))
            .GroupBy(item => item.Symbol, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();

        var benchmark = eligible.FirstOrDefault(item => string.Equals(item.BaseAsset, "BTC", StringComparison.Ordinal))
            ?? selected.FirstOrDefault(item => eligible.Any(candidate => candidate.Id == item.Id));
        return benchmark ?? throw new InvalidOperationException("Seçilen piyasa ve kotasyon için geçerli benchmark paritesi bulunamadı.");
    }
}
