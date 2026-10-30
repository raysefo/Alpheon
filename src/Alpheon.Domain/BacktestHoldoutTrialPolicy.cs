using System.Security.Cryptography;
using System.Text;

namespace Alpheon.Domain;

public static class BacktestHoldoutTrialPolicy
{
    public const int Version = 3;
    public const int EarliestCountedVersion = 1;
    public const int MaximumAttemptsPerCohort = 3;
    public const double EquivalentWindowJaccardThreshold = 0.80;
    public const double EquivalentInstrumentJaccardThreshold = 0.80;
    private const int CohortHashVersion = 2;

    public static string CalculateCohortHash(
        Guid workspaceId,
        string marketType,
        string quoteAsset,
        string settlementAsset,
        string signalTimeframe,
        string regimeTimeframe,
        IEnumerable<string> selectedInstruments,
        string benchmarkSymbol,
        DateTimeOffset startAt,
        DateTimeOffset endAt)
        => CalculateCohortHashForVersion(
            CohortHashVersion, workspaceId, marketType, quoteAsset, settlementAsset, signalTimeframe,
            regimeTimeframe, selectedInstruments, benchmarkSymbol, startAt, endAt);

    public static string CalculateLegacyV1CohortHash(
        Guid workspaceId,
        string marketType,
        string quoteAsset,
        string settlementAsset,
        string signalTimeframe,
        string regimeTimeframe,
        IEnumerable<string> selectedInstruments,
        string benchmarkSymbol,
        DateTimeOffset startAt,
        DateTimeOffset endAt)
        => CalculateCohortHashForVersion(
            1, workspaceId, marketType, quoteAsset, settlementAsset, signalTimeframe,
            regimeTimeframe, selectedInstruments, benchmarkSymbol, startAt, endAt);

    private static string CalculateCohortHashForVersion(
        int policyVersion,
        Guid workspaceId,
        string marketType,
        string quoteAsset,
        string settlementAsset,
        string signalTimeframe,
        string regimeTimeframe,
        IEnumerable<string> selectedInstruments,
        string benchmarkSymbol,
        DateTimeOffset startAt,
        DateTimeOffset endAt)
    {
        var instruments = selectedInstruments
            .Select(value => Required(value, "selected_instruments"))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (instruments.Length == 0)
            throw new InvalidOperationException("Holdout kohortu için selected_instruments eksik.");
        if (endAt <= startAt)
            throw new ArgumentException("Holdout kohortu için bitiş tarihi başlangıçtan sonra olmalıdır.");

        var canonical = CanonicalFamily(
            policyVersion,
            workspaceId, marketType, quoteAsset, settlementAsset, signalTimeframe,
            regimeTimeframe, instruments, benchmarkSymbol) + string.Join('|',
            string.Empty,
            startAt.UtcDateTime.ToString("yyyy-MM-dd"),
            endAt.UtcDateTime.ToString("yyyy-MM-dd"));
        return Hash(canonical);
    }

    public static string CalculateFamilyHash(
        Guid workspaceId,
        string marketType,
        string quoteAsset,
        string settlementAsset,
        string signalTimeframe,
        string regimeTimeframe,
        IEnumerable<string> selectedInstruments,
        string benchmarkSymbol)
    {
        var instruments = selectedInstruments
            .Select(value => Required(value, "selected_instruments"))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (instruments.Length == 0)
            throw new InvalidOperationException("Holdout ailesi için selected_instruments eksik.");
        return Hash(CanonicalFamily(
            CohortHashVersion,
            workspaceId, marketType, quoteAsset, settlementAsset, signalTimeframe,
            regimeTimeframe, instruments, benchmarkSymbol));
    }

    public static string CalculateScopeHash(
        Guid workspaceId,
        string marketType,
        string quoteAsset,
        string settlementAsset,
        string signalTimeframe,
        string regimeTimeframe,
        string benchmarkSymbol) => Hash(string.Join('|',
            $"v{CohortHashVersion}",
            workspaceId.ToString("N"),
            Required(marketType, "market_type"),
            Required(quoteAsset, "quote_asset"),
            Required(settlementAsset, "settlement_asset"),
            Required(signalTimeframe, "signal_timeframe"),
            Required(regimeTimeframe, "regime_timeframe"),
            Required(benchmarkSymbol, "benchmark_symbol")));

    public static string CalculateBoundaryKey(
        string provider,
        string marketType,
        string quoteAsset,
        string settlementAsset) => string.Join('|',
            Required(provider, "provider"),
            Required(marketType, "market_type"),
            Required(quoteAsset, "quote_asset"),
            Required(settlementAsset, "settlement_asset"));

    public static string CanonicalInstrumentSet(IEnumerable<string> instruments)
    {
        var canonical = instruments.Select(value => Required(value, "selected_instruments"))
            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (canonical.Length == 0)
            throw new InvalidOperationException("Holdout evreni için selected_instruments eksik.");
        return string.Join(',', canonical);
    }

    public static bool AreEquivalentInstrumentSets(string? firstCanonicalSet, string? secondCanonicalSet)
    {
        if (string.IsNullOrWhiteSpace(firstCanonicalSet) || string.IsNullOrWhiteSpace(secondCanonicalSet))
            return false;
        var first = firstCanonicalSet.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Required(value, "selected_instruments")).ToHashSet(StringComparer.Ordinal);
        var second = secondCanonicalSet.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Required(value, "selected_instruments")).ToHashSet(StringComparer.Ordinal);
        if (first.Count == 0 || second.Count == 0)
            return false;
        var intersection = first.Count(second.Contains);
        var union = first.Union(second, StringComparer.Ordinal).Count();
        return union > 0 && (double)intersection / union >= EquivalentInstrumentJaccardThreshold;
    }

    public static bool AreEquivalentWindows(
        DateTimeOffset firstStart,
        DateTimeOffset firstEnd,
        DateTimeOffset secondStart,
        DateTimeOffset secondEnd)
    {
        var firstStartDay = firstStart.UtcDateTime.Date;
        var firstEndDay = firstEnd.UtcDateTime.Date;
        var secondStartDay = secondStart.UtcDateTime.Date;
        var secondEndDay = secondEnd.UtcDateTime.Date;
        if (firstEndDay <= firstStartDay || secondEndDay <= secondStartDay)
            return false;
        var intersectionStart = firstStartDay > secondStartDay ? firstStartDay : secondStartDay;
        var intersectionEnd = firstEndDay < secondEndDay ? firstEndDay : secondEndDay;
        if (intersectionEnd <= intersectionStart)
            return false;
        var unionStart = firstStartDay < secondStartDay ? firstStartDay : secondStartDay;
        var unionEnd = firstEndDay > secondEndDay ? firstEndDay : secondEndDay;
        var overlapDays = (intersectionEnd - intersectionStart).TotalDays;
        var unionDays = (unionEnd - unionStart).TotalDays;
        return unionDays > 0 && overlapDays / unionDays >= EquivalentWindowJaccardThreshold;
    }

    public static bool CountsAgainstCandidate(
        string? priorCohortHash,
        string? priorFamilyHash,
        string? priorScopeHash,
        string? priorBoundaryKey,
        string? priorInstrumentSet,
        DateTimeOffset priorStart,
        DateTimeOffset priorEnd,
        string currentCohortHash,
        string legacyV1CohortHash,
        string currentFamilyHash,
        string currentScopeHash,
        string currentBoundaryKey,
        string currentInstrumentSet,
        DateTimeOffset currentStart,
        DateTimeOffset currentEnd)
    {
        if (string.IsNullOrWhiteSpace(currentCohortHash) || string.IsNullOrWhiteSpace(legacyV1CohortHash) ||
            string.IsNullOrWhiteSpace(currentFamilyHash) || string.IsNullOrWhiteSpace(currentScopeHash) ||
            string.IsNullOrWhiteSpace(currentBoundaryKey) || string.IsNullOrWhiteSpace(currentInstrumentSet))
            throw new ArgumentException("Holdout aday kimlikleri eksik.");
        var exact = string.Equals(priorCohortHash, currentCohortHash, StringComparison.Ordinal) ||
                    string.Equals(priorCohortHash, legacyV1CohortHash, StringComparison.Ordinal);
        var equivalentWindow = AreEquivalentWindows(priorStart, priorEnd, currentStart, currentEnd);
        return exact || equivalentWindow && (
            string.Equals(priorFamilyHash, currentFamilyHash, StringComparison.Ordinal) ||
            string.Equals(priorScopeHash, currentScopeHash, StringComparison.Ordinal) &&
            AreEquivalentInstrumentSets(priorInstrumentSet, currentInstrumentSet) ||
            string.Equals(priorBoundaryKey, currentBoundaryKey, StringComparison.Ordinal) &&
            AreEquivalentInstrumentSets(priorInstrumentSet, currentInstrumentSet));
    }

    private static string CanonicalFamily(
        int policyVersion,
        Guid workspaceId,
        string marketType,
        string quoteAsset,
        string settlementAsset,
        string signalTimeframe,
        string regimeTimeframe,
        IReadOnlyList<string> instruments,
        string benchmarkSymbol) => string.Join('|',
            $"v{policyVersion}",
            workspaceId.ToString("N"),
            Required(marketType, "market_type"),
            Required(quoteAsset, "quote_asset"),
            Required(settlementAsset, "settlement_asset"),
            Required(signalTimeframe, "signal_timeframe"),
            Required(regimeTimeframe, "regime_timeframe"),
            string.Join(',', instruments),
            Required(benchmarkSymbol, "benchmark_symbol"));

    private static string Required(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Holdout kohortu için {name} eksik.");
        return value.Trim().ToUpperInvariant();
    }

    private static string Hash(string canonical) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();

    public static void RequireCapacity(int existingAttempts, int requestedAttempts)
    {
        if (existingAttempts < 0) throw new ArgumentOutOfRangeException(nameof(existingAttempts));
        if (requestedAttempts < 1) throw new ArgumentOutOfRangeException(nameof(requestedAttempts));
        if (existingAttempts + requestedAttempts <= MaximumAttemptsPerCohort) return;

        throw new InvalidOperationException(
            $"Büyük ölçüde aynı coin ve tarih kapsamı için {MaximumAttemptsPerCohort} görüntüleme hakkı doldu. " +
            "Bu sonucu yeniden ayarlamak yerine gerçekten yeni ve ileri tarihli, görülmemiş bir dönemle doğrulama yapın.");
    }
}
