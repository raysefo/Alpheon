from __future__ import annotations

import json
import tempfile
import unittest
from contextlib import closing
from pathlib import Path
from unittest.mock import patch

import pandas as pd

from alpheon_core import Position, SQLiteLedger, StrategyConfig
from bot_tick_dry_run import BinanceAggTradeStream, TickPaperTradingBot, parse_symbols


def make_position(direction: str = "LONG") -> Position:
    return Position(
        position_id=f"tick-test-{direction.lower()}",
        symbol="ETHUSDT",
        direction=direction,
        cluster="ALT_LARGE_CAP",
        entry_time=pd.Timestamp("2026-01-01", tz="UTC"),
        entry_price=100.0,
        original_qty=1.0,
        remaining_qty=1.0,
        initial_stop=98.0 if direction == "LONG" else 102.0,
        current_stop=98.0 if direction == "LONG" else 102.0,
        tp1_price=103.0 if direction == "LONG" else 97.0,
        favorable_price=100.0,
    )


class TickStreamTests(unittest.TestCase):
    def test_stream_uses_tolerant_ping_defaults(self) -> None:
        stream = BinanceAggTradeStream(("ethusdt",))
        self.assertEqual(stream.ping_interval_seconds, 60.0)
        self.assertEqual(stream.ping_timeout_seconds, 30.0)
        self.assertEqual(stream.url, "wss://fstream.binance.com/public/stream?streams=ethusdt@trade")
        with self.assertRaises(ValueError):
            BinanceAggTradeStream(("ETHUSDT",), ping_interval_seconds=10, ping_timeout_seconds=10)

    def test_raw_trade_message_is_parsed(self) -> None:
        parsed = BinanceAggTradeStream.parse_message(
            json.dumps(
                {
                    "e": "trade",
                    "E": 1_756_000_000_000,
                    "s": "ETHUSDT",
                    "t": 987,
                    "p": "3456.78",
                    "q": "0.1",
                    "T": 1_756_000_000_001,
                }
            )
        )
        self.assertIsNotNone(parsed)
        self.assertEqual(parsed[-1], "987")

    def test_combined_agg_trade_message_is_parsed(self) -> None:
        raw = json.dumps(
            {
                "stream": "ethusdt@aggTrade",
                "data": {
                    "e": "aggTrade",
                    "E": 1_756_000_000_000,
                    "s": "ETHUSDT",
                    "a": 12345,
                    "p": "3456.78",
                    "q": "0.1",
                    "T": 1_756_000_000_001,
                },
            }
        )
        parsed = BinanceAggTradeStream.parse_message(raw)
        self.assertIsNotNone(parsed)
        symbol, price, quantity, timestamp, trade_id = parsed
        self.assertEqual(symbol, "ETHUSDT")
        self.assertEqual(price, 3456.78)
        self.assertEqual(quantity, 0.1)
        self.assertEqual(timestamp, pd.Timestamp("2025-08-24T01:46:40.001Z"))
        self.assertEqual(trade_id, "12345")

    def test_non_trade_message_is_ignored(self) -> None:
        self.assertIsNone(BinanceAggTradeStream.parse_message('{"stream":"x","data":{"e":"bookTicker"}}'))

    def test_symbols_are_normalized_and_btc_is_required(self) -> None:
        self.assertEqual(parse_symbols("ethusdt,solusdt"), ("BTCUSDT", "ETHUSDT", "SOLUSDT"))
        with self.assertRaises(ValueError):
            parse_symbols("NOTREALUSDT")


class TickLedgerTests(unittest.TestCase):
    def test_intrabar_squeeze_transition_is_persisted_across_restart(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db_file = Path(directory) / "state.db"
            candle = pd.Timestamp("2026-01-01T00:00:00Z")
            bot = TickPaperTradingBot(
                config=StrategyConfig(warmup_bars=3),
                db_file=db_file,
                provider=object(),
            )

            self.assertFalse(bot._observe_intrabar_squeeze("ETHUSDT", candle, False))
            self.assertFalse(bot._observe_intrabar_squeeze("ETHUSDT", candle, True))
            self.assertTrue(bot._observe_intrabar_squeeze("ETHUSDT", candle, False))
            bot._save_runtime_state(bot.state, bot.cooldowns)

            restored = TickPaperTradingBot(
                config=StrategyConfig(warmup_bars=3),
                db_file=db_file,
                provider=object(),
            )
            self.assertTrue(restored._observe_intrabar_squeeze("ETHUSDT", candle, False))
            self.assertFalse(
                restored._observe_intrabar_squeeze(
                    "ETHUSDT",
                    candle + pd.Timedelta(hours=4),
                    False,
                )
            )

    def test_intrabar_release_opens_and_persists_forming_signal(self) -> None:
        config = StrategyConfig(warmup_bars=3, min_quote_volume=1.0)
        candle = pd.Timestamp("2026-01-01T08:00:00Z")
        prepared = pd.DataFrame(
            [
                {
                    "timestamp": candle - pd.Timedelta(hours=8 - 4 * index),
                    "open": 100.0,
                    "high": 111.0,
                    "low": 99.0,
                    "close": 110.0 if index == 2 else 100.0,
                    "volume": 1000.0,
                    "quote_volume": 10_000_000.0,
                    "avg_quote_volume_20": 10_000_000.0,
                    "atr": 1.0,
                    "adx": 30.0,
                    "efficiency_ratio": 0.5,
                    "atr_pct": 1.0,
                    "beta": 1.0,
                    "btc_close": 110.0,
                    "btc_ema50": 100.0,
                    "btc_ema200": 100.0,
                    "btc_perf_72h": 0.01,
                    "btc_perf_14d": 0.02,
                    "ema50": 100.0,
                    "ema200": 100.0,
                    "perf_72h": 0.03,
                    "perf_14d": 0.04,
                    "momentum": 2.0 if index == 2 else 1.0,
                    "squeeze_on": False,
                }
                for index in range(3)
            ]
        )

        with tempfile.TemporaryDirectory() as directory:
            bot = TickPaperTradingBot(
                config=config,
                db_file=Path(directory) / "state.db",
                provider=object(),
                signal_interval_seconds=0.25,
            )
            bot.live_frames = {
                "BTCUSDT": pd.DataFrame([{"timestamp": candle}]),
                "ETHUSDT": pd.DataFrame([{"timestamp": candle}]),
            }
            bot.latest_candle = candle
            tick_time = candle + pd.Timedelta(minutes=1)
            bot.state.refresh_day(tick_time)
            bot.last_prices = {"BTCUSDT": 110.0, "ETHUSDT": 110.0}
            self.assertFalse(bot._observe_intrabar_squeeze("ETHUSDT", candle, True))

            with patch("bot_tick_dry_run.prepare_symbol_frame", return_value=prepared):
                bot._evaluate_forming_signal("ETHUSDT", 110.0, tick_time, "intrabar-entry-1")

            self.assertEqual(len(bot.state.open_positions), 1)
            self.assertEqual(bot.state.open_positions[0].symbol, "ETHUSDT")
            connection = bot.ledger.connect()
            try:
                history = connection.execute(
                    "SELECT symbol, direction, action, reason, cash_after, equity_after, "
                    "unrealized_pnl_after, realized_pnl_after, open_positions_after, "
                    "signal_score, allocation_pct FROM trade_history"
                ).fetchall()
                events = connection.execute("SELECT event_type FROM ledger_events").fetchall()
            finally:
                connection.close()
            self.assertEqual(
                tuple(history[0][:4]),
                ("ETHUSDT", "LONG", "ENTRY", "LIVE_FORMING_SIGNAL:SQUEEZE_BREAKOUT"),
            )
            self.assertIsNotNone(history[0][4])
            self.assertIsNotNone(history[0][5])
            self.assertIsNotNone(history[0][6])
            self.assertIsNotNone(history[0][7])
            self.assertEqual(history[0][8], 1)
            self.assertIsNotNone(history[0][9])
            self.assertGreater(history[0][10], 80.0)
            self.assertEqual([tuple(row) for row in events], [("ENTRY",)])

    def test_trend_continuation_opens_without_squeeze_release(self) -> None:
        config = StrategyConfig(warmup_bars=3, min_quote_volume=1.0)
        candle = pd.Timestamp("2026-01-01T08:00:00Z")
        prepared = pd.DataFrame(
            [
                {
                    "timestamp": candle - pd.Timedelta(hours=8 - 4 * index),
                    "open": 100.0,
                    "high": 111.0,
                    "low": 99.0,
                    "close": 110.0 if index == 2 else 100.0,
                    "volume": 1000.0,
                    "quote_volume": 10_000_000.0,
                    "avg_quote_volume_20": 10_000_000.0,
                    "atr": 1.0,
                    "adx": 30.0,
                    "efficiency_ratio": 0.5,
                    "atr_pct": 1.0,
                    "beta": 1.0,
                    "btc_close": 110.0,
                    "btc_ema50": 105.0,
                    "btc_ema200": 100.0,
                    "btc_perf_72h": 0.01,
                    "btc_perf_14d": 0.02,
                    "ema50": 105.0,
                    "ema200": 100.0,
                    "perf_72h": 0.03,
                    "perf_14d": 0.04,
                    "momentum": 2.0 if index == 2 else 1.0,
                    "squeeze_on": False,
                }
                for index in range(3)
            ]
        )

        with tempfile.TemporaryDirectory() as directory:
            bot = TickPaperTradingBot(
                config=config,
                db_file=Path(directory) / "state.db",
                provider=object(),
                signal_interval_seconds=0.25,
            )
            bot.live_frames = {
                "BTCUSDT": pd.DataFrame([{"timestamp": candle}]),
                "ETHUSDT": pd.DataFrame([{"timestamp": candle}]),
            }
            bot.latest_candle = candle
            tick_time = candle + pd.Timedelta(minutes=1)
            bot.state.refresh_day(tick_time)
            bot.last_prices = {"BTCUSDT": 110.0, "ETHUSDT": 110.0}

            with patch("bot_tick_dry_run.prepare_symbol_frame", return_value=prepared):
                bot._evaluate_forming_signal("ETHUSDT", 110.0, tick_time, "continuation-entry-1")

            self.assertEqual(len(bot.state.open_positions), 1)
            connection = bot.ledger.connect()
            try:
                reason = connection.execute("SELECT reason FROM trade_history").fetchone()[0]
            finally:
                connection.close()
            self.assertEqual(reason, "LIVE_FORMING_SIGNAL:TREND_CONTINUATION")

    def test_funding_transaction_persists_balance_snapshot(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            bot = TickPaperTradingBot(
                config=StrategyConfig(warmup_bars=3),
                db_file=Path(directory) / "state.db",
                provider=object(),
            )
            position = make_position("LONG")
            bot.state.positions[position.position_id] = position
            bot.last_prices = {position.symbol: position.entry_price}
            bot._apply_funding(
                {
                    position.symbol: pd.DataFrame(
                        [
                            {
                                "timestamp": position.entry_time - pd.Timedelta(hours=1),
                                "funding_rate": 0.002,
                            },
                            {
                                "timestamp": position.entry_time + pd.Timedelta(hours=8),
                                "funding_rate": 0.001,
                            },
                        ]
                    )
                }
            )

            with closing(bot.ledger.connect()) as connection:
                row = connection.execute(
                    "SELECT cash_after, equity_after, unrealized_pnl_after, realized_pnl_after, "
                    "funding_after, open_positions_after FROM trade_history"
                ).fetchone()
                event_count = connection.execute("SELECT COUNT(*) FROM ledger_events").fetchone()[0]
            self.assertEqual(event_count, 1)
            self.assertAlmostEqual(row[0], 999.9, places=8)
            self.assertAlmostEqual(row[1], 999.9, places=8)
            self.assertAlmostEqual(row[2], 0.0, places=8)
            self.assertAlmostEqual(row[3], -0.1, places=8)
            self.assertAlmostEqual(row[4], 0.1, places=8)
            self.assertEqual(row[5], 1)

    def test_reconnect_resync_replaces_forming_candle_from_rest(self) -> None:
        class CurrentKlineProvider:
            def __init__(self, current: pd.DataFrame) -> None:
                self.current = current

            def fetch_current_kline(self, _symbol: str, *, interval: str = "4h") -> pd.DataFrame:
                self.assert_interval = interval
                return self.current.copy()

        with tempfile.TemporaryDirectory() as directory:
            start = pd.Timestamp("2026-01-01T00:00:00Z")
            current = pd.DataFrame(
                [
                    {
                        "timestamp": start + pd.Timedelta(hours=4),
                        "open": 110.0,
                        "high": 125.0,
                        "low": 105.0,
                        "close": 120.0,
                        "volume": 99.0,
                        "quote_volume": 11880.0,
                        "trades": 80,
                        "close_time": start + pd.Timedelta(hours=8) - pd.Timedelta(milliseconds=1),
                    }
                ]
            )
            bot = TickPaperTradingBot(
                config=StrategyConfig(warmup_bars=3),
                db_file=Path(directory) / "state.db",
                provider=CurrentKlineProvider(current),
            )
            bot.live_frames["ETHUSDT"] = pd.DataFrame(
                [
                    {
                        "timestamp": start,
                        "open": 100.0,
                        "high": 101.0,
                        "low": 99.0,
                        "close": 100.0,
                        "volume": 10.0,
                        "quote_volume": 1000.0,
                        "trades": 5,
                        "close_time": start + pd.Timedelta(hours=4) - pd.Timedelta(milliseconds=1),
                    },
                    {
                        "timestamp": start + pd.Timedelta(hours=4),
                        "open": 109.0,
                        "high": 110.0,
                        "low": 108.0,
                        "close": 109.0,
                        "volume": 11.0,
                        "quote_volume": 1199.0,
                        "trades": 6,
                        "close_time": start + pd.Timedelta(hours=8) - pd.Timedelta(milliseconds=1),
                    },
                ]
            )
            marker = start + pd.Timedelta(hours=4)
            bot._live_signal_triggered.add(("ETHUSDT", marker))

            self.assertTrue(bot.resync_live_candles())
            row = bot.live_frames["ETHUSDT"].iloc[-1]
            self.assertEqual(row["high"], 125.0)
            self.assertEqual(row["low"], 105.0)
            self.assertEqual(row["volume"], 99.0)
            self.assertIn(("ETHUSDT", marker), bot._live_signal_triggered)

    def test_forming_candle_accumulates_tick_ohlcv(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            bot = TickPaperTradingBot(
                config=StrategyConfig(warmup_bars=3),
                db_file=Path(directory) / "state.db",
                provider=object(),  # no REST call is needed for this unit test
            )
            start = pd.Timestamp("2026-01-01T00:00:00Z")
            bot.live_frames["ETHUSDT"] = pd.DataFrame(
                [
                    {
                        "timestamp": start,
                        "open": 100.0,
                        "high": 100.0,
                        "low": 99.0,
                        "close": 100.0,
                        "volume": 10.0,
                        "quote_volume": 1000.0,
                        "trades": 5,
                        "close_time": start + pd.Timedelta(hours=4) - pd.Timedelta(milliseconds=1),
                    }
                ]
            )
            candle = bot._update_live_candle("ETHUSDT", 101.0, 2.0, start + pd.Timedelta(hours=1))
            self.assertEqual(candle, start)
            row = bot.live_frames["ETHUSDT"].iloc[-1]
            self.assertEqual(row["close"], 101.0)
            self.assertEqual(row["high"], 101.0)
            self.assertEqual(row["volume"], 12.0)
            self.assertEqual(row["quote_volume"], 1202.0)

    def test_tick_bot_defaults_to_forming_signal_mode(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            bot = TickPaperTradingBot(db_file=Path(directory) / "state.db", provider=object())
            self.assertEqual(bot.signal_mode, "forming")

    def test_position_snapshot_persists_trailing_state_without_event(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            position = make_position("LONG")
            ledger.apply_event(
                event_id="entry-snapshot",
                event_type="ENTRY",
                event_time="2026-01-01T00:00:00+00:00",
                payload={"position_id": position.position_id},
                position=position,
            )
            position.current_stop = 105.0
            position.favorable_price = 110.0
            position.tp1_hit = True
            ledger.update_position_snapshot(position)
            loaded = ledger.load_state().open_positions[0]
            self.assertEqual(loaded.current_stop, 105.0)
            self.assertEqual(loaded.favorable_price, 110.0)
            self.assertTrue(loaded.tp1_hit)


if __name__ == "__main__":
    unittest.main()
