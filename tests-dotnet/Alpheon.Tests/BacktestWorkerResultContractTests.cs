using System.Text.Json;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class BacktestWorkerResultContractTests
{
    private const string TradeHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string SignalHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public void HoldoutHashesMatch_AcceptsSingleMatchingHashPair()
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            holdout = new { trade_ledger_hash = TradeHash, signal_ledger_hash = SignalHash }
        }));

        Assert.True(BacktestJobWorker.HoldoutHashesMatch(document.RootElement, TradeHash, SignalHash));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"holdout\":null}")]
    [InlineData("{\"holdout\":{\"trade_ledger_hash\":\"bad\"}}")]
    public void HoldoutHashesMatch_RejectsMissingOrMalformedEvidence(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.False(BacktestJobWorker.HoldoutHashesMatch(document.RootElement, TradeHash, SignalHash));
    }

    [Fact]
    public void HoldoutHashesMatch_RejectsMismatchAndDuplicateFields()
    {
        using var mismatch = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            holdout = new { trade_ledger_hash = TradeHash, signal_ledger_hash = TradeHash }
        }));
        using var duplicate = JsonDocument.Parse(
            $"{{\"holdout\":{{\"trade_ledger_hash\":\"{TradeHash}\",\"trade_ledger_hash\":\"{TradeHash}\",\"signal_ledger_hash\":\"{SignalHash}\"}}}}");

        Assert.False(BacktestJobWorker.HoldoutHashesMatch(mismatch.RootElement, TradeHash, SignalHash));
        Assert.False(BacktestJobWorker.HoldoutHashesMatch(duplicate.RootElement, TradeHash, SignalHash));
    }

    [Fact]
    public void RandomSeedMatches_RequiresOneExactPositiveInteger()
    {
        using var valid = JsonDocument.Parse("{\"random_seed\":42}");
        using var duplicate = JsonDocument.Parse("{\"random_seed\":42,\"random_seed\":42}");
        using var text = JsonDocument.Parse("{\"random_seed\":\"42\"}");
        using var missing = JsonDocument.Parse("{}");

        Assert.True(BacktestJobWorker.RandomSeedMatches(valid.RootElement, 42));
        Assert.False(BacktestJobWorker.RandomSeedMatches(valid.RootElement, 41));
        Assert.False(BacktestJobWorker.RandomSeedMatches(valid.RootElement, 0));
        Assert.False(BacktestJobWorker.RandomSeedMatches(duplicate.RootElement, 42));
        Assert.False(BacktestJobWorker.RandomSeedMatches(text.RootElement, 42));
        Assert.False(BacktestJobWorker.RandomSeedMatches(missing.RootElement, 42));
    }

    [Fact]
    public void StringFieldMatches_RequiresOneExactEngineVersion()
    {
        using var valid = JsonDocument.Parse("{\"engine_version\":\"alpheon-core-v1\"}");
        using var duplicate = JsonDocument.Parse("{\"engine_version\":\"alpheon-core-v1\",\"engine_version\":\"alpheon-core-v1\"}");

        Assert.True(BacktestJobWorker.StringFieldMatches(valid.RootElement, "engine_version", "alpheon-core-v1"));
        Assert.False(BacktestJobWorker.StringFieldMatches(valid.RootElement, "engine_version", "alpheon-core-v2"));
        Assert.False(BacktestJobWorker.StringFieldMatches(duplicate.RootElement, "engine_version", "alpheon-core-v1"));
    }

    [Fact]
    public void ParseResultContract_ReturnsOnlyValidatedImmutableEvidence()
    {
        var contract = BacktestJobWorker.ParseResultContract(ValidResultJson(), "alpheon-core-v1", 42);

        Assert.Equal(TradeHash, contract.TradeHash);
        Assert.Equal(SignalHash, contract.SignalHash);
        Assert.Contains("holdout", contract.MetricsJson);
        Assert.Contains("stress_required_4_scenarios", contract.GatesJson);
    }

    [Theory]
    [InlineData("engine_version", "alpheon-core-v2", "engine_version_mismatch")]
    [InlineData("random_seed", "41", "random_seed_mismatch")]
    public void ParseResultContract_RejectsQueueEvidenceMismatch(string field, string replacement, string expectedCode)
    {
        var json = field == "engine_version"
            ? ValidResultJson().Replace("alpheon-core-v1", replacement, StringComparison.Ordinal)
            : ValidResultJson().Replace("\"random_seed\":42", $"\"random_seed\":{replacement}", StringComparison.Ordinal);

        var error = Assert.Throws<BacktestJobWorker.BacktestResultContractException>(() =>
            BacktestJobWorker.ParseResultContract(json, "alpheon-core-v1", 42));
        Assert.Equal(expectedCode, error.Code);
    }

    [Fact]
    public void ParseResultContract_RejectsDuplicateMetricsAndMalformedHash()
    {
        var duplicateMetrics = ValidResultJson().Replace("\"metrics\":", "\"metrics\":{},\"metrics\":", StringComparison.Ordinal);
        var badHash = ValidResultJson().Replace(TradeHash, "bad", StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() =>
            BacktestJobWorker.ParseResultContract(duplicateMetrics, "alpheon-core-v1", 42));
        Assert.Throws<InvalidDataException>(() =>
            BacktestJobWorker.ParseResultContract(badHash, "alpheon-core-v1", 42));
    }

    [Fact]
    public void ParseResultContract_RejectsGateMetricOrNestedEvidenceMismatch()
    {
        var primaryMismatch = ValidResultJson().Replace("\"net_pnl\":10", "\"net_pnl\":-10", StringComparison.Ordinal);
        var nestedMismatch = ValidResultJson().Replace(
            "\"holdout_positive_net_pnl\":true,\"holdout_positive_expectancy\"",
            "\"holdout_positive_net_pnl\":false,\"holdout_positive_expectancy\"",
            StringComparison.Ordinal);

        Assert.Equal("invalid_result_contract", Assert.Throws<BacktestJobWorker.BacktestResultContractException>(() =>
            BacktestJobWorker.ParseResultContract(primaryMismatch, "alpheon-core-v1", 42)).Code);
        Assert.Equal("invalid_result_contract", Assert.Throws<BacktestJobWorker.BacktestResultContractException>(() =>
            BacktestJobWorker.ParseResultContract(nestedMismatch, "alpheon-core-v1", 42)).Code);
    }

    [Fact]
    public void ParseResultContract_RejectsMissingLatencyStressEvidenceEvenWhenGatesClaimSuccess()
    {
        var missingLatency = ValidResultJson().Replace("latency_partial_fill_stress", "unknown_stress", StringComparison.Ordinal);

        Assert.Equal("invalid_result_contract", Assert.Throws<BacktestJobWorker.BacktestResultContractException>(() =>
            BacktestJobWorker.ParseResultContract(missingLatency, "alpheon-core-v1", 42)).Code);
    }

    [Fact]
    public void ParseResultContract_AcceptsCompleteEvidenceWithConsistentFailedGate()
    {
        var failedButValid = ValidResultJson()
            .Replace("\"net_pnl\":10", "\"net_pnl\":-10", StringComparison.Ordinal)
            .Replace("\"positive_net_pnl\":true", "\"positive_net_pnl\":false", StringComparison.Ordinal);

        var contract = BacktestJobWorker.ParseResultContract(failedButValid, "alpheon-core-v1", 42);

        Assert.Contains("\"positive_net_pnl\":false", contract.GatesJson);
    }

    [Fact]
    public void ParseResultContract_AcceptsStructurallyValidFailedStressEvidence()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(ValidResultJson())!.AsObject();
        root["metrics"]!["stress"]!["passed"] = false;
        root["metrics"]!["stress"]!["gates"]!["stress_worst_case_net_pnl_positive"] = false;
        root["gates"]!["stress_worst_case_net_pnl_positive"] = false;

        var contract = BacktestJobWorker.ParseResultContract(root.ToJsonString(), "alpheon-core-v1", 42);

        Assert.Contains("\"stress_worst_case_net_pnl_positive\":false", contract.GatesJson);
    }

    private static string ValidResultJson()
    {
        var gates = JsonSerializer.Deserialize<Dictionary<string, bool>>(BacktestGatePolicyTests.AllPassedFixture)!;
        Dictionary<string, bool> Nested(string prefix) => gates
            .Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return JsonSerializer.Serialize(new
        {
            engine_version = "alpheon-core-v1",
            random_seed = 42,
            data_hash = new string('c', 64),
            trade_ledger_hash = TradeHash,
            signal_ledger_hash = SignalHash,
            holdout_trade_ledger_hash = TradeHash,
            holdout_signal_ledger_hash = SignalHash,
            metrics = new
            {
                trades = 150,
                net_pnl = 10,
                expectancy = 1,
                profit_factor = 1.2,
                max_drawdown = 0.1,
                accounting_error = 0.0,
                risk_limit_violations = 0,
                walk_forward = new { passed = true, gates = Nested("walk_forward_") },
                holdout = new
                {
                    passed = true,
                    trade_ledger_hash = TradeHash,
                    signal_ledger_hash = SignalHash,
                    gates = Nested("holdout_")
                },
                stress = new
                {
                    available = true,
                    passed = true,
                    random_seed = 42,
                    scenario_count = 4,
                    expected_evaluation_data_hash = new string('e', 64),
                    scenarios = new object[]
                    {
                        new { name = "seeded_execution_cost_shock", available = true, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } },
                        new { name = "stricter_entry_thresholds", available = true, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } },
                        new { name = "wider_stop_sensitivity", available = true, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } },
                        new { name = "latency_partial_fill_stress", available = true, overrides = new { entry_delay_bars = 2, entry_fill_ratio = 0.65 }, evaluation_data_hash = new string('e', 64), metrics = new { net_pnl = 1 } }
                    },
                    gates = Nested("stress_")
                }
            },
            gates
        });
    }
}
