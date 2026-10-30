using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class StrategyConfigDiffTests
{
    [Fact]
    public void Compare_ReturnsOnlyChangedValuesWithTurkishEffectContext()
    {
        var differences = StrategyConfigDiff.Compare([
            new("Denge v1", """{"risk_per_trade":0.01,"max_positions":2,"selected_instruments":["BTC/TRY","ETH/TRY"]}"""),
            new("Denge v2", """{"max_positions":2,"selected_instruments":["BTC/TRY","SOL/TRY"],"risk_per_trade":0.015}""")
        ]);

        Assert.Equal(2, differences.Count);
        var risk = Assert.Single(differences, item => item.Key == "risk_per_trade");
        Assert.Equal("İşlem başına risk", risk.Label);
        Assert.Equal("Risk", risk.Category);
        Assert.Equal(["0.01", "0.015"], risk.Values.Select(x => x.Value));
        var universe = Assert.Single(differences, item => item.Key == "selected_instruments");
        Assert.Equal("Coin evreni", universe.Category);
        Assert.Contains("BTC/TRY, SOL/TRY", universe.Values[1].Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_TracksMissingAndNestedValuesWithoutTreatingPropertyOrderAsAChange()
    {
        var differences = StrategyConfigDiff.Compare([
            new("v1", """{"nested":{"b":2,"a":1},"same":true}"""),
            new("v2", """{"same":true,"nested":{"a":1,"b":3},"new_filter":false}""")
        ]);

        Assert.Equal(2, differences.Count);
        Assert.Contains(differences, x => x.Key == "nested.b" && x.Values[1].Value == "3");
        Assert.Contains(differences, x => x.Key == "new_filter" && x.Values[0].Value == "—" && x.Values[1].Value == "Kapalı");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Compare_RequiresTwoOrThreeVersions(int count)
    {
        var snapshots = Enumerable.Range(1, count).Select(index => new StrategyConfigSnapshot($"v{index}", "{}")).ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => StrategyConfigDiff.Compare(snapshots));
    }
}
