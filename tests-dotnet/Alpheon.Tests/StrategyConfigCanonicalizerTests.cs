using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class StrategyConfigCanonicalizerTests
{
    [Fact]
    public void Property_order_does_not_change_config_hash()
    {
        var first = StrategyConfigCanonicalizer.Canonicalize(
            """{"risk_per_trade":0.01,"allowed_directions":["LONG","SHORT"],"nested":{"b":2,"a":1}}""",
            1,
            "candidate-v2");
        var second = StrategyConfigCanonicalizer.Canonicalize(
            """{"nested":{"a":1,"b":2},"allowed_directions":["LONG","SHORT"],"risk_per_trade":0.010}""",
            1,
            "candidate-v2");

        Assert.Equal(first.Json, second.Json);
        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(64, first.Hash.Length);
    }

    [Fact]
    public void Behavioral_snapshot_inputs_change_hash()
    {
        const string config = """{"risk_per_trade":0.01}""";

        var baseline = StrategyConfigCanonicalizer.Canonicalize(config, 1, "candidate-v2", "snapshot-a");
        var schemaChanged = StrategyConfigCanonicalizer.Canonicalize(config, 2, "candidate-v2", "snapshot-a");
        var engineChanged = StrategyConfigCanonicalizer.Canonicalize(config, 1, "candidate-v3", "snapshot-a");
        var instrumentsChanged = StrategyConfigCanonicalizer.Canonicalize(config, 1, "candidate-v2", "snapshot-b");

        Assert.NotEqual(baseline.Hash, schemaChanged.Hash);
        Assert.NotEqual(baseline.Hash, engineChanged.Hash);
        Assert.NotEqual(baseline.Hash, instrumentsChanged.Hash);
    }

    [Fact]
    public void Array_order_remains_behavioral()
    {
        var first = StrategyConfigCanonicalizer.Canonicalize("""{"symbols":["BTCUSDT","ETHUSDT"]}""", 1, "v1");
        var second = StrategyConfigCanonicalizer.Canonicalize("""{"symbols":["ETHUSDT","BTCUSDT"]}""", 1, "v1");

        Assert.NotEqual(first.Hash, second.Hash);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("1")]
    public void Root_must_be_an_object(string config)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            StrategyConfigCanonicalizer.Canonicalize(config, 1, "v1"));

        Assert.Contains("JSON nesnesi", error.Message, StringComparison.Ordinal);
    }
}
