using System.Text.Json;
using Alpheon.Application;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class StrategyEditorModeTests
{
    [Theory]
    [InlineData(StrategyEditorMode.Simple)]
    [InlineData(StrategyEditorMode.Expert)]
    public void FractionalQuoteLiquidityAndCapital_ArePreservedAndAccepted(StrategyEditorMode mode)
    {
        using var document = JsonDocument.Parse(StrategyCatalogService.EnforceEditorMode(
            "{\"initial_capital\":0.1,\"min_quote_volume\":0.05,\"quote_asset\":\"BTC\"}", mode));
        Assert.Equal(0.05m, document.RootElement.GetProperty("min_quote_volume").GetDecimal());
        Assert.Equal(0.1m, document.RootElement.GetProperty("initial_capital").GetDecimal());
        StrategyCatalogService.ValidateExpertRanges(document.RootElement);
    }

    [Theory]
    [InlineData("{\"min_quote_volume\":0}")]
    [InlineData("{\"initial_capital\":0}")]
    public void QuoteDenominatedAmounts_CannotDisablePositiveMinimum(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        Assert.Throws<ArgumentOutOfRangeException>(() => StrategyCatalogService.ValidateExpertRanges(document.RootElement));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(91)]
    public void ExpertModeRejectsUniverseLookbackOutsideSafeBounds(int days)
    {
        using var document = JsonDocument.Parse($"{{\"universe_lookback_days\":{days}}}");

        Assert.Throws<ArgumentOutOfRangeException>(() => StrategyCatalogService.ValidateExpertRanges(document.RootElement));
    }

    [Theory]
    [InlineData(14)]
    [InlineData(90)]
    public void ExpertModeAcceptsUniverseLookbackSafeBounds(int days)
    {
        using var document = JsonDocument.Parse($"{{\"universe_lookback_days\":{days}}}");

        StrategyCatalogService.ValidateExpertRanges(document.RootElement);
    }

    [Theory]
    [InlineData("max_positions")]
    [InlineData("max_hold_hours")]
    [InlineData("daily_loss_halt_hours")]
    [InlineData("universe_size")]
    [InlineData("universe_lookback_days")]
    [InlineData("atr_period")]
    [InlineData("adx_period")]
    [InlineData("breakout_lookback")]
    [InlineData("cooldown_bars")]
    [InlineData("max_cluster_positions")]
    [InlineData("max_consecutive_losses")]
    public void IntegerParametersRejectFractionalValues(string key)
    {
        using var document = JsonDocument.Parse($"{{\"{key}\":14.5}}");

        Assert.Throws<ArgumentException>(() => StrategyCatalogService.ValidateExpertRanges(document.RootElement));
    }

    [Fact]
    public void SimpleModeRejectsFractionalPositionCountWithCustomerSafeMessage()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            StrategyCatalogService.EnforceEditorMode("{\"max_positions\":2.5}", StrategyEditorMode.Simple));

        Assert.Contains("Pozisyon sayısı tam sayı olmalıdır.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SimpleModeOverwritesExpertFieldsAndDerivesTotalRisk()
    {
        var hostile = JsonSerializer.Serialize(new
        {
            risk_per_trade = 0.02m,
            max_positions = 3,
            stop_atr_multiplier = 9m,
            slippage_bps = 0m,
            taker_fee_rate = 0m,
            max_total_risk = 0.001m,
            universe_size = 1
        });

        using var result = JsonDocument.Parse(
            StrategyCatalogService.EnforceEditorMode(hostile, StrategyEditorMode.Simple));
        var root = result.RootElement;

        Assert.Equal(1.5m, root.GetProperty("stop_atr_multiplier").GetDecimal());
        Assert.Equal(5m, root.GetProperty("slippage_bps").GetDecimal());
        Assert.Equal(0.00075m, root.GetProperty("taker_fee_rate").GetDecimal());
        Assert.Equal(0.06m, root.GetProperty("max_total_risk").GetDecimal());
        Assert.Equal(30, root.GetProperty("universe_lookback_days").GetInt32());
        Assert.Equal(1, root.GetProperty("universe_size").GetInt32());
        Assert.Equal("Simple", root.GetProperty("editor_mode").GetString());
    }

    [Fact]
    public void ExpertModePreservesTheSubmittedExpertValueForValidation()
    {
        const string source = "{\"stop_atr_multiplier\":2.7,\"max_total_risk\":0.035}";

        using var result = JsonDocument.Parse(StrategyCatalogService.EnforceEditorMode(source, StrategyEditorMode.Expert));

        Assert.Equal(2.7m, result.RootElement.GetProperty("stop_atr_multiplier").GetDecimal());
        Assert.Equal(0.035m, result.RootElement.GetProperty("max_total_risk").GetDecimal());
    }

    [Fact]
    public void Expert_mode_preserves_expert_signal_values_but_never_accepts_client_fee_overrides()
    {
        var payload = JsonSerializer.Serialize(new
        {
            stop_atr_multiplier = 2.7m,
            trailing_atr_multiplier = 3.5m,
            taker_fee_rate = 0m,
            spread_bps = 0m,
            funding_interval_hours = 999
        });

        using var document = JsonDocument.Parse(StrategyCatalogService.EnforceEditorMode(payload, StrategyEditorMode.Expert));
        var root = document.RootElement;
        Assert.Equal(2.7m, root.GetProperty("stop_atr_multiplier").GetDecimal());
        Assert.Equal(3.5m, root.GetProperty("trailing_atr_multiplier").GetDecimal());
        Assert.Equal(0.00075m, root.GetProperty("taker_fee_rate").GetDecimal());
        Assert.Equal(2m, root.GetProperty("spread_bps").GetDecimal());
        Assert.Equal(8, root.GetProperty("funding_interval_hours").GetInt32());
        Assert.Equal("Expert", root.GetProperty("editor_mode").GetString());
    }

    [Fact]
    public void Simple_mode_keeps_only_curated_risk_and_exit_choices()
    {
        var payload = JsonSerializer.Serialize(new
        {
            risk_per_trade = 0.01m,
            max_positions = 3,
            stop_atr_multiplier = 2m,
            trailing_atr_multiplier = 3m,
            tp1_r_multiple = 2m,
            tp1_fraction = 0.50m,
            target_position_allocation = 0.30m,
            max_drawdown = 0.075m,
            daily_loss_limit = 0.015m,
            max_hold_hours = 48m,
            max_consecutive_losses = 5
        });

        using var document = JsonDocument.Parse(StrategyCatalogService.EnforceEditorMode(payload, StrategyEditorMode.Simple));
        var root = document.RootElement;
        Assert.Equal(2m, root.GetProperty("stop_atr_multiplier").GetDecimal());
        Assert.Equal(3m, root.GetProperty("trailing_atr_multiplier").GetDecimal());
        Assert.Equal(0.50m, root.GetProperty("tp1_fraction").GetDecimal());
        Assert.Equal(0.30m, root.GetProperty("target_position_allocation").GetDecimal());
        Assert.Equal(0.35m, root.GetProperty("max_symbol_notional").GetDecimal());
        Assert.Equal(0.075m, root.GetProperty("max_drawdown").GetDecimal());
        Assert.Equal(48m, root.GetProperty("max_hold_hours").GetDecimal());
        Assert.Equal(5, root.GetProperty("max_consecutive_losses").GetInt32());
    }

    [Fact]
    public void StrategyLabBindsExpertParametersToCanonicalConfigAndReloadsThem()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root, "src", "Alpheon.Web", "Components", "Pages", "StrategyLab.razor"));

        Assert.Contains("min=\"14\" max=\"90\" step=\"1\" @bind=\"universeLookbackDays\"", source, StringComparison.Ordinal);
        Assert.Contains("universe_lookback_days = universeLookbackDays", source, StringComparison.Ordinal);
        Assert.Contains("universeLookbackDays = Integer(root, \"universe_lookback_days\", 30);", source, StringComparison.Ordinal);
        Assert.Contains("min=\"0.5\" max=\"10\" step=\"0.5\" @bind=\"maxTotalRiskPercent\"", source, StringComparison.Ordinal);
        Assert.Contains(": maxTotalRiskPercent / 100m", source, StringComparison.Ordinal);
        Assert.Contains("maxTotalRiskPercent = Decimal(root, \"max_total_risk\", 0.02m) * 100m;", source, StringComparison.Ordinal);
        Assert.Contains("@bind=\"universeSize\"", source, StringComparison.Ordinal);
        Assert.Contains("universe_size = EffectiveUniverseSize", source, StringComparison.Ordinal);
        Assert.Contains("universeSize = Integer(root, \"universe_size\", 20);", source, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !Directory.Exists(Path.Combine(current.FullName, "src")))
            current = current.Parent;
        return current?.FullName ?? throw new DirectoryNotFoundException("Repository root bulunamadı.");
    }
}
