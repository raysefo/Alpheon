using Alpheon.Web;
using System.Text.Json;
using Alpheon.Contracts;

namespace Alpheon.Tests;

public sealed class SettlementPresentationTests
{
    [Fact]
    public void MoneyDoesNotInventUsdtWhenSettlementIsUnknown()
    {
        Assert.Equal("12,50 —", Formatters.Money(12.5m));
        Assert.Equal("12,50 TRY", Formatters.Money(12.5m, " try "));
        Assert.Equal("USDC", Formatters.Asset(" usdc "));
        Assert.Equal("—", Formatters.Asset("TRY<script>"));
    }

    [Fact]
    public void EngineContractsDoNotInventUsdtWhenSettlementFieldIsAbsent()
    {
        var wallet = JsonSerializer.Deserialize<WalletDto>(
            """{"initial_capital":1000,"cash":1000,"equity":1000,"drawdown":0}""");
        var performance = JsonSerializer.Deserialize<PerformanceDto>(
            """{"trades":0,"closed_trades":0,"net_pnl":0,"fees":0,"funding":0,"latest_run":null}""");

        Assert.Equal("—", wallet?.SettlementAsset);
        Assert.Equal("—", performance?.SettlementAsset);
    }

    [Fact]
    public void CustomerPagesDoNotUseUsdtAsAnUnknownSettlementFallback()
    {
        var root = FindRepositoryRoot();
        var dashboard = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "Dashboard.razor"));
        var trades = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "Trades.razor"));
        var chart = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "EquityChart.razor"));

        Assert.DoesNotContain("?? \"USDT\"", dashboard, StringComparison.Ordinal);
        Assert.DoesNotContain("?? \"USDT\"", trades, StringComparison.Ordinal);
        Assert.DoesNotContain("Asset { get; set; } = \"USDT\"", chart, StringComparison.Ordinal);
        Assert.Contains("universe?.SettlementAsset", dashboard, StringComparison.Ordinal);
        Assert.Contains("SettlementAsset == \"—\" ? string.Empty", dashboard, StringComparison.Ordinal);
        Assert.Contains("string.IsNullOrWhiteSpace(BenchmarkSymbol) ? [] : await benchmarkTask", dashboard, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferenceComparisonCardsUseEachProfilesActualSettlement()
    {
        var root = FindRepositoryRoot();
        var card = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "StrategyProfileCard.razor"));
        var lab = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "StrategyLab.razor"));

        Assert.Contains("Formatters.Money(NetPnl, Asset)", card, StringComparison.Ordinal);
        Assert.Contains("Asset='@ProfileSettlement(\"candidate_v2_1h_4h\")'", lab, StringComparison.Ordinal);
        Assert.Contains("Asset='@ProfileSettlement(\"control_4h\")'", lab, StringComparison.Ordinal);
        Assert.Contains("TryGetProperty(\"settlement_asset\", out var asset)", lab, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Alpheon.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Alpheon repo kökü bulunamadı.");
    }
}
