using System.Text.Json;

namespace Alpheon.Application;

public enum BacktestEvidenceRisk { High, Medium, Low }

public sealed record BacktestEvidenceCheck(string Label, bool Passed, string Detail);

public sealed record BacktestEvidenceAssessment(
    BacktestEvidenceRisk Risk,
    string Title,
    string Summary,
    IReadOnlyList<BacktestEvidenceCheck> Checks)
{
    public bool IsDecisionReady => Risk == BacktestEvidenceRisk.Low;
}

public static class BacktestEvidenceAssessor
{
    public const int MinimumDays = 90;
    public const int MinimumTrades = 150;
    private static readonly string[] RequiredWalkForwardGates =
    [
        "walk_forward_minimum_windows",
        "walk_forward_positive_window_ratio",
        "walk_forward_minimum_30_trades",
        "walk_forward_accounting_reconciled",
        "walk_forward_zero_risk_violations",
        "walk_forward_period_contribution_at_most_60_percent"
    ];
    private static readonly string[] RequiredHoldoutGates =
    [
        "holdout_minimum_20_trades",
        "holdout_positive_net_pnl",
        "holdout_positive_expectancy",
        "holdout_profit_factor_at_least_1_10",
        "holdout_max_drawdown_at_most_10_percent",
        "holdout_accounting_error_at_most_0_01",
        "holdout_zero_risk_violations"
    ];
    private static readonly string[] RequiredStressGates =
    [
        "stress_required_4_scenarios",
        "stress_same_evaluation_data",
        "stress_all_accounting_reconciled",
        "stress_zero_risk_violations",
        "stress_worst_case_net_pnl_positive",
        "stress_worst_case_drawdown_at_most_15_percent"
    ];

    public static BacktestEvidenceAssessment Assess(
        IReadOnlyList<BacktestSummary> runs)
    {
        var succeeded = runs.Count is >= 2 and <= 3 && runs.All(run => run.State == Domain.BacktestState.Succeeded);
        var sameData = succeeded && runs.All(run => IsHash(run.DataHash)) &&
                       runs.Select(run => run.DataHash).Distinct(StringComparer.Ordinal).Count() == 1;
        var ledgerIntegrity = succeeded && runs.All(run => IsHash(run.TradeLedgerHash) && IsHash(run.SignalLedgerHash));
        var sufficientWindow = succeeded && runs.All(run => run.EndAt > run.StartAt &&
            run.EndAt - run.StartAt >= TimeSpan.FromDays(MinimumDays));
        var tradeCounts = runs.Select(ReadTrades).ToArray();
        var sufficientTrades = succeeded && tradeCounts.Length > 0 && tradeCounts.All(count => count >= MinimumTrades);
        var hasOutOfSampleEvidence = succeeded && runs.All(HasPassedWalkForwardEvidence);
        var hasHoldoutEvidence = succeeded && runs.All(HasPassedHoldoutEvidence);
        var hasStressEvidence = succeeded && runs.All(HasPassedStressEvidence);

        var checks = new[]
        {
            new BacktestEvidenceCheck("Aynı veri kesiti", sameData,
                sameData ? "Sürümler aynı doğrulanmış veri hash'iyle karşılaştırıldı." : "Sürümler aynı doğrulanmış veri kesitinde değil."),
            new BacktestEvidenceCheck("Kanıt defterleri", ledgerIntegrity,
                ledgerIntegrity ? "Trade ve sinyal defteri hashleri mevcut." : "Trade veya sinyal defteri hash kanıtı eksik."),
            new BacktestEvidenceCheck($"En az {MinimumDays} gün", sufficientWindow,
                sufficientWindow ? "Tüm sürümler asgari tarih penceresini karşılıyor." : "Kısa tarih penceresi rejim çeşitliliğini temsil etmeyebilir."),
            new BacktestEvidenceCheck($"Her sürümde en az {MinimumTrades} işlem", sufficientTrades,
                sufficientTrades ? "Tüm sürümlerde asgari işlem örneklemi var." : "İşlem örneklemi istatistiksel yorum için yetersiz veya okunamadı."),
            new BacktestEvidenceCheck("Dört pencereli walk-forward", hasOutOfSampleEvidence,
                hasOutOfSampleEvidence ? "Sürüm dondurulduktan sonra ayrılmış zaman pencereleri gerekli örneklem, dağılım, risk ve muhasebe kapılarını geçti." : "Ayrılmış zaman pencereleri eksik veya walk-forward kapılarından en az biri geçmedi."),
            new BacktestEvidenceCheck("Son dönem holdout", hasHoldoutEvidence,
                hasHoldoutEvidence ? "Son zaman bölümü yalnız ısınma bağlamı kullanılarak ayrı çalıştırıldı; işlem, risk, muhasebe ve defter kanıtları geçti." : "Sürüme bağlı son dönem holdout kanıtı eksik veya kapılardan en az biri geçmedi."),
            new BacktestEvidenceCheck("Maliyet ve parametre stresleri", hasStressEvidence,
                hasStressEvidence ? "Aynı holdout kesitinde seed'li maliyet, giriş/stop ve gecikmeli partial-fill hassasiyetleri en kötü durum kârlılık, risk ve muhasebe kapılarını geçti." : "Aynı holdout kesitinde zorunlu maliyet, parametre veya yürütme streslerinden en az biri eksik ya da başarısız."),
        };

        var failed = checks.Count(check => !check.Passed);
        var risk = failed == 0 ? BacktestEvidenceRisk.Low : failed == 1
            ? BacktestEvidenceRisk.Medium
            : BacktestEvidenceRisk.High;
        return risk switch
        {
            BacktestEvidenceRisk.Low => new(risk, "Aşırı uyum riski düşük", "Aynı-kesit backtest, walk-forward, sürüme bağlı son dönem holdout ve stres hassasiyetleri birlikte doğrulandı; bu sonuç gelecek getiri garantisi değildir.", checks),
            BacktestEvidenceRisk.Medium => new(risk, "Aşırı uyum riski orta", "Ana geçmiş veri kanıtı yeterli görünüyor; eksik kalan bağımsız zaman kanıtı geçmeden paper kararı kesinleştirilmemeli.", checks),
            _ => new(risk, "Aşırı uyum riski yüksek", "Örneklem veya kanıt bütünlüğü eksik. Sonuçlar strateji başarısı olarak yorumlanmamalı.", checks),
        };
    }

    private static int ReadTrades(BacktestSummary run)
    {
        if (string.IsNullOrWhiteSpace(run.MetricsJson)) return -1;
        try
        {
            using var document = JsonDocument.Parse(run.MetricsJson);
            return document.RootElement.TryGetProperty("trades", out var value) && value.TryGetInt32(out var count)
                ? count
                : -1;
        }
        catch (JsonException)
        {
            return -1;
        }
    }

    private static bool HasPassedWalkForwardEvidence(BacktestSummary run)
    {
        if (string.IsNullOrWhiteSpace(run.MetricsJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(run.MetricsJson);
            if (!document.RootElement.TryGetProperty("walk_forward", out var validation) ||
                validation.ValueKind != JsonValueKind.Object ||
                !validation.TryGetProperty("available", out var available) || available.ValueKind != JsonValueKind.True ||
                !validation.TryGetProperty("passed", out var passed) || passed.ValueKind != JsonValueKind.True ||
                !validation.TryGetProperty("window_count", out var windowCount) || !windowCount.TryGetInt32(out var count) || count < 3 ||
                !validation.TryGetProperty("windows", out var windows) || windows.ValueKind != JsonValueKind.Array || windows.GetArrayLength() != count ||
                !validation.TryGetProperty("gates", out var gates) || gates.ValueKind != JsonValueKind.Object)
                return false;
            return RequiredWalkForwardGates.All(key =>
                gates.TryGetProperty(key, out var check) && check.ValueKind == JsonValueKind.True);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool HasPassedHoldoutEvidence(BacktestSummary run)
    {
        if (string.IsNullOrWhiteSpace(run.MetricsJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(run.MetricsJson);
            if (!document.RootElement.TryGetProperty("holdout", out var validation) ||
                validation.ValueKind != JsonValueKind.Object ||
                !validation.TryGetProperty("available", out var available) || available.ValueKind != JsonValueKind.True ||
                !validation.TryGetProperty("passed", out var passed) || passed.ValueKind != JsonValueKind.True ||
                !validation.TryGetProperty("evaluation_bars", out var bars) || !bars.TryGetInt32(out var barCount) || barCount < 40 ||
                !validation.TryGetProperty("context_data_hash", out var contextHash) || !IsHash(contextHash.GetString()) ||
                !validation.TryGetProperty("evaluation_data_hash", out var evaluationHash) || !IsHash(evaluationHash.GetString()) ||
                !validation.TryGetProperty("trade_ledger_hash", out var tradeHash) || !IsHash(tradeHash.GetString()) ||
                !validation.TryGetProperty("signal_ledger_hash", out var signalHash) || !IsHash(signalHash.GetString()) ||
                !validation.TryGetProperty("gates", out var gates) || gates.ValueKind != JsonValueKind.Object)
                return false;
            return RequiredHoldoutGates.All(key =>
                gates.TryGetProperty(key, out var check) && check.ValueKind == JsonValueKind.True);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool HasPassedStressEvidence(BacktestSummary run)
    {
        if (string.IsNullOrWhiteSpace(run.MetricsJson)) return false;
        try
        {
            using var document = JsonDocument.Parse(run.MetricsJson);
            return HasValidStressEvidence(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool HasValidStressEvidence(JsonElement metricsRoot)
    {
        try
        {
            if (!metricsRoot.TryGetProperty("stress", out var validation) ||
                validation.ValueKind != JsonValueKind.Object ||
                !validation.TryGetProperty("available", out var available) || available.ValueKind != JsonValueKind.True ||
                !validation.TryGetProperty("passed", out var passed) || passed.ValueKind != JsonValueKind.True ||
                !validation.TryGetProperty("random_seed", out var seed) || !seed.TryGetInt32(out var seedValue) || seedValue < 1 ||
                !validation.TryGetProperty("scenario_count", out var scenarioCount) || !scenarioCount.TryGetInt32(out var count) || count != 4 ||
                !validation.TryGetProperty("expected_evaluation_data_hash", out var hash) || !IsHash(hash.GetString()) ||
                !validation.TryGetProperty("scenarios", out var scenarios) || !HasRequiredStressScenarios(scenarios, hash.GetString(), count) ||
                !validation.TryGetProperty("gates", out var gates) || gates.ValueKind != JsonValueKind.Object)
                return false;
            return RequiredStressGates.All(key =>
                gates.TryGetProperty(key, out var check) && check.ValueKind == JsonValueKind.True);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool HasRequiredStressScenarioSet(JsonElement metricsRoot)
    {
        try
        {
            return metricsRoot.ValueKind == JsonValueKind.Object &&
                   metricsRoot.TryGetProperty("stress", out var stress) && stress.ValueKind == JsonValueKind.Object &&
                   stress.TryGetProperty("scenario_count", out var scenarioCount) && scenarioCount.TryGetInt32(out var count) &&
                   stress.TryGetProperty("scenarios", out var scenarios) &&
                   HasRequiredStressScenarioNamesAndOverrides(scenarios, count);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasRequiredStressScenarios(JsonElement scenarios, string? expectedHash, int count)
    {
        if (!HasRequiredStressScenarioNamesAndOverrides(scenarios, count) || !IsHash(expectedHash))
            return false;
        foreach (var scenario in scenarios.EnumerateArray())
        {
            if (!scenario.TryGetProperty("available", out var available) || available.ValueKind != JsonValueKind.True ||
                !scenario.TryGetProperty("evaluation_data_hash", out var hash) || hash.ValueKind != JsonValueKind.String ||
                !string.Equals(hash.GetString(), expectedHash, StringComparison.Ordinal) ||
                !scenario.TryGetProperty("metrics", out var metrics) || metrics.ValueKind != JsonValueKind.Object)
                return false;
        }
        return true;
    }

    private static bool HasRequiredStressScenarioNamesAndOverrides(JsonElement scenarios, int count)
    {
        if (scenarios.ValueKind != JsonValueKind.Array || count != 4 || scenarios.GetArrayLength() != count)
            return false;
        var required = new HashSet<string>(StringComparer.Ordinal)
        {
            "seeded_execution_cost_shock", "stricter_entry_thresholds", "wider_stop_sensitivity",
            "latency_partial_fill_stress"
        };
        foreach (var scenario in scenarios.EnumerateArray())
        {
            if (scenario.ValueKind != JsonValueKind.Object ||
                !scenario.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
                return false;
            var name = nameElement.GetString()!;
            if (!required.Remove(name) ||
                name == "latency_partial_fill_stress" && !HasValidLatencyOverrides(scenario))
                return false;
        }
        return required.Count == 0;
    }

    private static bool HasValidLatencyOverrides(JsonElement scenario) =>
        scenario.TryGetProperty("overrides", out var overrides) && overrides.ValueKind == JsonValueKind.Object &&
        overrides.TryGetProperty("entry_delay_bars", out var delay) && delay.TryGetInt32(out var delayValue) && delayValue is >= 1 and <= 3 &&
        overrides.TryGetProperty("entry_fill_ratio", out var fill) && fill.TryGetDouble(out var fillValue) && fillValue is >= 0.55 and <= 0.80;

    private static bool IsHash(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length == 64 && value.All(Uri.IsHexDigit);
}
