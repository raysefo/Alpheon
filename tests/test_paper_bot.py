from __future__ import annotations

import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
from tempfile import TemporaryDirectory

import pandas as pd

from alpheon_core import MarketDataProvider, StrategyConfig, UniverseSnapshot
from bot_dry_run import PaperTradingBot, paper_test_deadline


class TimedPaperTestTests(unittest.TestCase):
    def test_dynamic_paper_refreshes_other_quote_snapshot(self) -> None:
        class Provider(MarketDataProvider):
            def __init__(self):
                super().__init__(market_type="spot")
                self.selections = 0

            def select_liquid_universe(self, **kwargs):
                self.selections += 1
                self.asserted_quotes = tuple(kwargs["quote_assets"])
                return UniverseSnapshot(as_of=pd.Timestamp.now(tz="UTC"), symbols=("ETHTRY",))

            def fetch_klines(self, symbol, *, interval="4h", limit=500, end_time_ms=None):
                return pd.DataFrame({
                    "timestamp": [pd.Timestamp.now(tz="UTC").floor("4h") - pd.Timedelta(hours=4)]
                })

        config = StrategyConfig(
            market_type="spot",
            quote_asset="TRY",
            settlement_asset="TRY",
            benchmark_symbol="BTCTRY",
            selected_instruments=("ETHTRY",),
            allowed_directions=("LONG",),
            dynamic_universe=True,
        )
        provider = Provider()
        with TemporaryDirectory() as directory:
            bot = PaperTradingBot(config=config, db_file=Path(directory) / "dynamic-try.db", provider=provider)
            bot.ledger.save_universe_snapshot(
                UniverseSnapshot(as_of=pd.Timestamp.now(tz="UTC"), symbols=("ETHUSDT",))
            )
            _benchmark, assets, _funding = bot._fetch_frames()

            self.assertEqual(provider.selections, 1)
            self.assertEqual(provider.asserted_quotes, ("TRY",))
            self.assertEqual(tuple(assets), ("ETHTRY",))
            self.assertEqual(bot.ledger.latest_universe_snapshot().symbols, ("ETHTRY",))

    def test_dynamic_paper_fetches_explicitly_selected_btc_usdt(self) -> None:
        class Provider(MarketDataProvider):
            def fetch_active_instruments(self, *, quote_assets=None):
                self.asserted_quotes = set(quote_assets or ())
                return [{"symbol": "BTCUSDT", "onboardDate": 1_577_836_800_000}]

            def fetch_24h_quote_volumes(self):
                return {"BTCUSDT": 1_000_000.0}

            def fetch_klines(self, symbol, *, interval="4h", limit=500, end_time_ms=None):
                if interval == "1d":
                    dates = pd.date_range(end=pd.Timestamp.now(tz="UTC").floor("D") - pd.Timedelta(days=1), periods=31, freq="D")
                    return pd.DataFrame({
                        "timestamp": dates,
                        "close_time": dates + pd.Timedelta(days=1) - pd.Timedelta(milliseconds=1),
                        "quote_volume": [100_000.0] * len(dates),
                    })
                return pd.DataFrame({
                    "timestamp": [pd.Timestamp.now(tz="UTC").floor("4h") - pd.Timedelta(hours=4)]
                })

        config = StrategyConfig(
            selected_instruments=("BTCUSDT",),
            excluded_instruments=(),
            benchmark_symbol="BTCUSDT",
            dynamic_universe=True,
            universe_size=1,
        )
        provider = Provider(market_type="perpetual")
        with TemporaryDirectory() as directory:
            bot = PaperTradingBot(config=config, db_file=Path(directory) / "btc-paper.db", provider=provider)
            _benchmark, assets, _funding = bot._fetch_frames()

            self.assertEqual(provider.asserted_quotes, {"USDT"})
            self.assertEqual(tuple(assets), ("BTCUSDT",))
            self.assertEqual(bot.ledger.latest_universe_snapshot().symbols, ("BTCUSDT",))

    def test_closed_bar_paper_bot_accepts_spot_try_strategy(self) -> None:
        class Provider(MarketDataProvider):
            def __init__(self):
                super().__init__(market_type="spot")
                self.fetched_symbols = []

            def fetch_klines(self, symbol, *, interval="4h", limit=500, end_time_ms=None):
                self.fetched_symbols.append(symbol)
                return pd.DataFrame({
                    "timestamp": [pd.Timestamp.now(tz="UTC").floor("4h") - pd.Timedelta(hours=4)]
                })

        config = StrategyConfig(
            market_type="spot",
            quote_asset="TRY",
            settlement_asset="TRY",
            benchmark_symbol="BTC/TRY",
            selected_instruments=("ETH/TRY",),
            allowed_directions=("LONG",),
        )
        provider = Provider()
        with TemporaryDirectory() as directory:
            bot = PaperTradingBot(
                config=config,
                db_file=Path(directory) / "spot-try.db",
                provider=provider,
            )
            _benchmark, assets, _funding = bot._fetch_frames()

            self.assertEqual(bot.config.settlement_asset, "TRY")
            self.assertEqual(bot.config.selected_instruments, ("ETHTRY",))
            self.assertEqual(provider.fetched_symbols, ["BTCTRY", "ETHTRY"])
            self.assertEqual(tuple(assets), ("ETHTRY",))

    def test_duration_days_builds_utc_deadline(self) -> None:
        started_at = datetime(2026, 8, 22, 9, 30, tzinfo=timezone.utc)
        self.assertEqual(
            paper_test_deadline(2, now=started_at),
            started_at + timedelta(days=2),
        )
        self.assertEqual(
            paper_test_deadline(3, now=started_at),
            started_at + timedelta(days=3),
        )

    def test_missing_duration_keeps_continuous_mode(self) -> None:
        self.assertIsNone(paper_test_deadline(None))

    def test_non_positive_duration_is_rejected(self) -> None:
        with self.assertRaises(ValueError):
            paper_test_deadline(0)


if __name__ == "__main__":
    unittest.main()
