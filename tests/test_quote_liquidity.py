import unittest

import pandas as pd

from alpheon_core import StrategyConfig, signal_strength_score


class QuoteLiquidityTests(unittest.TestCase):
    def test_equal_volume_ratios_have_equal_scores_below_one_quote_unit(self):
        row = pd.Series({
            "btc_close": 110, "btc_ema50": 100, "btc_ema200": 90,
            "close": 110, "ema50": 100, "ema200": 90,
            "perf_72h": 0.05, "btc_perf_72h": 0.02,
            "perf_14d": 0.08, "btc_perf_14d": 0.03,
            "momentum": 1, "atr": 1, "adx": 30,
            "efficiency_ratio": 0.5, "atr_pct": 1,
            "avg_quote_volume_20": 2_000_000,
        })
        reference = signal_strength_score(row, "LONG", "TREND_CONTINUATION", StrategyConfig(min_quote_volume=1_000_000))
        row["avg_quote_volume_20"] = 0.02
        fractional = signal_strength_score(row, "LONG", "TREND_CONTINUATION", StrategyConfig(min_quote_volume=0.01))
        self.assertAlmostEqual(reference, fractional, places=12)

    def test_fractional_btc_capital_and_liquidity_are_valid_config(self):
        config = StrategyConfig(initial_capital=0.1, min_quote_volume=0.05,
                                market_type="spot", quote_asset="BTC", settlement_asset="BTC",
                                selected_instruments=("ETHBTC",), benchmark_symbol="ETHBTC",
                                allowed_directions=("LONG",))
        self.assertEqual(config.initial_capital, 0.1)
        self.assertEqual(config.min_quote_volume, 0.05)


if __name__ == "__main__":
    unittest.main()
