using System.Text;
using Alpheon.Application;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class BacktestPdfReportTests
{
    private static readonly string Hash = new('a', 64);

    [Fact]
    public void ModelUsesAllowlistedEvidenceAndKeepsNonUsdtSettlement()
    {
        var source = Source(
            """{"market_type":"SPOT","quote_asset":"BTC","settlement_asset":"BTC","selected_instruments":["ETH/BTC","SOL/BTC"]}""",
            """{"trades":175,"portfolio_net_pnl":0.0025,"win_rate":0.61,"profit_factor":1.34,"expectancy":0.000014,"max_drawdown":0.072,"gross_pnl_before_costs":0.003,"fees":0.0002,"funding":0,"execution_costs":0.0003}""",
            BacktestGatePolicyTests.AllPassedFixture);

        var model = BacktestPdfReportService.BuildModel(source, new DateTimeOffset(2026, 9, 8, 10, 0, 0, TimeSpan.Zero)) with
        {
            VerificationCode = BacktestEvidenceCode.Issue(Guid.NewGuid()),
            VerificationPath = "/rapor-dogrula/ornek",
            VerificationValidUntil = new DateTimeOffset(2031, 9, 8, 10, 0, 0, TimeSpan.Zero)
        };

        Assert.Equal("BTC", model.SettlementAsset);
        Assert.Equal(["ETH/BTC", "SOL/BTC"], model.Instruments);
        Assert.True(model.AllGatesPassed);
        Assert.Contains(model.Metrics, item => item.Label == "Net PnL" && item.Value.EndsWith(" BTC", StringComparison.Ordinal));
        Assert.Contains(model.Costs, item => item.Label == "Muhasebe" && item.Value == "Tutarlı");
        Assert.All(model.Hashes, item => Assert.Equal(Hash, item.Value));
    }

    [Fact]
    public void ModelFailsClosedForMalformedValuesAndRemovesControlCharacters()
    {
        var source = Source(
            """{"settlement_asset":"USDC\nGİZLİ","selected_instruments":["ETH/USDC\rDROP",7]}""",
            "not-json",
            "{}");

        var model = BacktestPdfReportService.BuildModel(source with { ConfigHash = "bad", DataHash = "bad" }, DateTimeOffset.UtcNow);

        Assert.False(model.AllGatesPassed);
        Assert.DoesNotContain('\n', model.SettlementAsset);
        Assert.Equal("Enstrüman bilgisi kayıtta yok", Assert.Single(model.Instruments));
        Assert.Equal("Eksik / geçersiz", model.Hashes[0].Value);
        Assert.All(model.Metrics, item => Assert.DoesNotContain("GİZLİ", item.Value));
    }

    [Fact]
    public void RendererCreatesReadableMultipagePdfWithIdentityAndTurkishText()
    {
        var source = Source(
            """{"market_type":"PERPETUAL","settlement_asset":"TRY","selected_instruments":["BTC/TRY","ETH/TRY","SOL/TRY"]}""",
            """{"trades":190,"portfolio_net_pnl":1250.75,"win_rate":0.54,"profit_factor":1.28,"expectancy":6.58,"max_drawdown":0.081,"gross_pnl_before_costs":1600,"fees":120,"funding":40,"execution_costs":189.25}""",
            BacktestGatePolicyTests.AllPassedFixture);
        var model = BacktestPdfReportService.BuildModel(source, new DateTimeOffset(2026, 9, 8, 10, 0, 0, TimeSpan.Zero));

        var bytes = BacktestPdfRenderer.Render(model);

        Assert.True(bytes.Length > 5_000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Contains("%%EOF", Encoding.ASCII.GetString(bytes[^16..]), StringComparison.Ordinal);
        var previewPath = Environment.GetEnvironmentVariable("ALPHEON_PDF_PREVIEW_PATH");
        if (!string.IsNullOrWhiteSpace(previewPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(previewPath))!);
            File.WriteAllBytes(previewPath, bytes);
        }
    }

    private static BacktestPdfSource Source(string config, string metrics, string gates) => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        "Çoklu coin stratejisi\n", 4, config, Hash, "engine-1", "binance-snapshot", Hash,
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 6, 1, 0, 5, 0, TimeSpan.Zero), metrics, gates, Hash, Hash,
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), null);
}
