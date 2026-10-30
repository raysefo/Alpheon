from __future__ import annotations

import tempfile
import unittest
import sqlite3
from contextlib import closing
from pathlib import Path
from unittest.mock import patch

import numpy as np
import pandas as pd

from alpheon_core import (
    BacktestExecutionAssumptions,
    BacktestRunner,
    DataQualityError,
    ExecutionSimulator,
    Fill,
    PortfolioState,
    Position,
    RiskManager,
    Signal,
    SignalEvaluation,
    SQLiteLedger,
    StrategyConfig,
    _bar_exit_and_update,
    _cluster_for_symbol,
    apply_entry_fee,
    apply_execution_cost,
    apply_funding,
    calculate_indicators,
    calculate_report,
    interval_to_timedelta,
    rank_signals,
    signed_gross_pnl,
    signal_at,
    tick_exit_and_update,
    validate_candles,
)


class TimeframeTests(unittest.TestCase):
    def test_fixed_binance_intervals_have_precise_duration(self) -> None:
        self.assertEqual(interval_to_timedelta("15m"), pd.Timedelta(minutes=15))
        self.assertEqual(StrategyConfig(timeframe="1h").timeframe_hours, 1.0)
        self.assertEqual(StrategyConfig(timeframe="4h").bars_for_hours(72), 18)

    def test_non_fixed_interval_is_rejected(self) -> None:
        with self.assertRaises(ValueError):
            StrategyConfig(timeframe="1M")
        with self.assertRaises(ValueError):
            StrategyConfig(timeframe="7h")

    def test_single_best_profile_targets_high_allocation_with_time_stable_hold(self) -> None:
        config = StrategyConfig(timeframe="1h")
        self.assertEqual(config.max_positions, 1)
        self.assertEqual(config.max_hold_bars, 0)
        self.assertEqual(config.effective_max_hold_bars, 72)
        self.assertEqual(config.target_position_allocation, 0.90)

        state = PortfolioState(1_000.0, 1_000.0)
        signal = Signal(
            symbol="ETHUSDT",
            direction="LONG",
            timestamp=pd.Timestamp("2026-01-01", tz="UTC"),
            reference_price=100.0,
            atr=1.0,
            stop_price=98.5,
            tp1_price=102.25,
            beta=1.0,
            cluster="MARKET_BETA",
        )
        qty = RiskManager(config).size_position(state, signal)
        self.assertGreater(qty * signal.reference_price, 800.0)
        self.assertLessEqual(qty * signal.reference_price, 900.0)
        self.assertLessEqual(qty * (signal.reference_price - signal.stop_price), 20.0)

    def test_rank_signals_prefers_highest_score_deterministically(self) -> None:
        base = dict(
            direction="LONG",
            timestamp=pd.Timestamp("2026-01-01", tz="UTC"),
            reference_price=100.0,
            atr=1.0,
            stop_price=98.5,
            tp1_price=102.25,
            beta=1.0,
            cluster="MARKET_BETA",
        )
        ranked = rank_signals(
            [Signal(symbol="ETHUSDT", score=61.0, **base), Signal(symbol="SOLUSDT", score=84.0, **base)]
        )
        self.assertEqual([signal.symbol for signal in ranked], ["SOLUSDT", "ETHUSDT"])


def make_position(direction: str = "LONG") -> Position:
    return Position(
        position_id=f"test-{direction.lower()}",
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


def make_bar(*, high: float, low: float, close: float = 100.0, opening: float = 100.0) -> pd.Series:
    return pd.Series(
        {
            "timestamp": pd.Timestamp("2026-01-02", tz="UTC"),
            "open": opening,
            "high": high,
            "low": low,
            "close": close,
            "atr": 1.0,
        }
    )


class ExecutionTests(unittest.TestCase):
    def test_long_and_short_pnl_are_symmetric(self) -> None:
        self.assertEqual(signed_gross_pnl(make_position("LONG"), 110.0, 1.0), 10.0)
        self.assertEqual(signed_gross_pnl(make_position("SHORT"), 90.0, 1.0), 10.0)

    def test_stop_has_priority_when_tp_and_stop_touch_same_bar(self) -> None:
        config = StrategyConfig(max_hold_bars=42)
        state = PortfolioState(1_000.0, 1_000.0)
        position = make_position("LONG")
        state.positions[position.position_id] = position
        _bar_exit_and_update(
            state,
            position,
            make_bar(high=104.0, low=97.0),
            1,
            ExecutionSimulator(config),
            RiskManager(config),
            config,
        )
        self.assertNotIn(position.position_id, state.positions)
        self.assertEqual(state.closed_trades[0]["exit_reason"], "STOP_LOSS_EXIT")
        self.assertLess(state.closed_trades[0]["net_pnl"], 0)

    def test_short_stop_has_priority(self) -> None:
        config = StrategyConfig()
        state = PortfolioState(1_000.0, 1_000.0)
        position = make_position("SHORT")
        state.positions[position.position_id] = position
        _bar_exit_and_update(
            state,
            position,
            make_bar(high=103.0, low=96.0),
            1,
            ExecutionSimulator(config),
            RiskManager(config),
            config,
        )
        self.assertEqual(state.closed_trades[0]["exit_reason"], "STOP_LOSS_EXIT")
        self.assertLess(state.closed_trades[0]["net_pnl"], 0)

    def test_gap_is_worse_than_stop_level(self) -> None:
        config = StrategyConfig(gap_slippage_pct=0.01)
        execution = ExecutionSimulator(config)
        position = make_position("LONG")
        raw = execution.gap_or_level_price(position, make_bar(high=100.0, low=95.0, opening=95.0))
        self.assertEqual(raw, 95.0)
        raw_without_open_gap = execution.gap_or_level_price(position, make_bar(high=100.0, low=97.0, opening=100.0))
        self.assertLess(raw_without_open_gap, position.current_stop)

    def test_fee_is_not_embedded_in_execution_price_twice(self) -> None:
        config = StrategyConfig(taker_fee_rate=0.001, spread_bps=2.0, slippage_bps=3.0)
        fill = ExecutionSimulator(config).fill("BUY", 100.0, 1.0)
        self.assertAlmostEqual(fill.execution_price, 100.05, places=8)
        self.assertAlmostEqual(fill.fee, 0.10005, places=8)

    def test_tp1_then_breakeven_then_trailing_exit_lifecycle(self) -> None:
        config = StrategyConfig(
            taker_fee_rate=0.0,
            spread_bps=0.0,
            slippage_bps=0.0,
            trailing_atr_multiplier=2.2,
            max_hold_bars=42,
        )
        state = PortfolioState(1_000.0, 1_000.0)
        position = make_position("LONG")
        position.original_qty = 10.0
        position.remaining_qty = 10.0
        state.positions[position.position_id] = position
        execution = ExecutionSimulator(config)
        risk = RiskManager(config)

        _bar_exit_and_update(
            state,
            position,
            make_bar(high=103.5, low=99.0, close=103.0),
            1,
            execution,
            risk,
            config,
        )
        self.assertTrue(position.tp1_hit)
        self.assertAlmostEqual(position.remaining_qty, 6.0)
        self.assertAlmostEqual(position.current_stop, 100.0)

        _bar_exit_and_update(
            state,
            position,
            make_bar(high=110.0, low=102.0, close=109.0),
            2,
            execution,
            risk,
            config,
        )
        self.assertAlmostEqual(position.current_stop, 107.8)

        _bar_exit_and_update(
            state,
            position,
            make_bar(high=109.0, low=107.0, close=107.5, opening=109.0),
            3,
            execution,
            risk,
            config,
        )
        self.assertNotIn(position.position_id, state.positions)
        self.assertEqual(state.closed_trades[0]["exit_reason"], "TRAILING_STOP_EXIT")
        self.assertAlmostEqual(state.closed_trades[0]["net_pnl"], 58.8)

    def test_tick_tp1_then_trailing_exit_uses_latest_closed_atr(self) -> None:
        config = StrategyConfig(trailing_atr_multiplier=2.0)
        state = PortfolioState(1_000.0, 1_000.0)
        position = make_position("LONG")
        state.positions[position.position_id] = position
        execution = ExecutionSimulator(config)
        risk = RiskManager(config)

        result = tick_exit_and_update(
            state,
            position,
            104.0,
            pd.Timestamp("2026-01-02T00:00:01Z"),
            execution,
            risk,
            config,
            atr=1.0,
            event_key="trade-1",
        )
        self.assertEqual(result, "PARTIAL_TP1")
        self.assertTrue(position.tp1_hit)
        self.assertAlmostEqual(position.remaining_qty, 0.60)
        breakeven_stop = position.current_stop

        # The first post-TP1 tick is allowed to move the ATR trail.
        result = tick_exit_and_update(
            state,
            position,
            106.0,
            pd.Timestamp("2026-01-02T00:00:02Z"),
            execution,
            risk,
            config,
            atr=1.0,
            event_key="trade-2",
        )
        self.assertIsNone(result)
        self.assertGreater(position.current_stop, breakeven_stop)

        result = tick_exit_and_update(
            state,
            position,
            position.current_stop - 0.01,
            pd.Timestamp("2026-01-02T00:00:03Z"),
            execution,
            risk,
            config,
            atr=1.0,
            event_key="trade-3",
        )
        self.assertEqual(result, "TRAILING_STOP_EXIT")
        self.assertNotIn(position.position_id, state.positions)

    def test_tick_stop_is_checked_before_target(self) -> None:
        config = StrategyConfig()
        state = PortfolioState(1_000.0, 1_000.0)
        position = make_position("LONG")
        state.positions[position.position_id] = position
        result = tick_exit_and_update(
            state,
            position,
            97.0,
            pd.Timestamp("2026-01-02T00:00:01Z"),
            ExecutionSimulator(config),
            RiskManager(config),
            config,
            atr=1.0,
            event_key="trade-stop",
        )
        self.assertEqual(result, "STOP_LOSS_EXIT")
        self.assertEqual(state.closed_trades[0]["exit_reason"], "STOP_LOSS_EXIT")

    def test_entry_fee_and_funding_reconcile_with_closed_trade(self) -> None:
        config = StrategyConfig(
            taker_fee_rate=0.001,
            spread_bps=0.0,
            slippage_bps=0.0,
            max_hold_bars=1,
        )
        state = PortfolioState(1_000.0, 1_000.0)
        position = make_position("LONG")
        position.tp1_price = 200.0
        state.positions[position.position_id] = position
        entry_fill = ExecutionSimulator(config).fill("BUY", 100.0, 1.0)
        apply_entry_fee(state, position, entry_fill.fee)
        apply_funding(state, position, 0.01)

        _bar_exit_and_update(
            state,
            position,
            make_bar(high=111.0, low=99.0, close=110.0),
            1,
            ExecutionSimulator(config),
            RiskManager(config),
            config,
        )
        equity = pd.DataFrame(
            [
                {
                    "equity": state.cash,
                    "drawdown": 0.0,
                    "open_positions": 0,
                    "gross_notional": 0.0,
                    "open_risk": 0.0,
                }
            ]
        )
        state.record_equity(state.cash)
        report = calculate_report(state, equity, config)

        self.assertAlmostEqual(state.closed_trades[0]["fees"], 0.21, places=8)
        self.assertAlmostEqual(state.closed_trades[0]["funding"], 1.0, places=8)
        self.assertAlmostEqual(report["net_pnl"], 8.79, places=8)
        self.assertAlmostEqual(report["portfolio_net_pnl"], 8.79, places=8)
        self.assertAlmostEqual(report["accounting_error"], 0.0, places=8)

    def test_execution_friction_is_reported_separately_from_fees(self) -> None:
        config = StrategyConfig(spread_bps=2.0, slippage_bps=3.0, taker_fee_rate=0.001)
        state = PortfolioState(1_000.0, 1_000.0)
        fill = ExecutionSimulator(config).fill("BUY", 100.0, 2.0)

        apply_execution_cost(state, fill)
        report = calculate_report(state, pd.DataFrame(), config)

        self.assertAlmostEqual(report["execution_costs"], 0.1, places=8)
        self.assertEqual(report["settlement_asset"], "USDT")


class StrategyTests(unittest.TestCase):
    def test_execution_assumptions_reject_invalid_values(self) -> None:
        for delay in (True, -1, 11, 1.5):
            with self.subTest(delay=delay), self.assertRaises(ValueError):
                BacktestExecutionAssumptions(entry_delay_bars=delay)  # type: ignore[arg-type]
        for fill_ratio in (True, 0.0, 1.01, float("nan")):
            with self.subTest(fill_ratio=fill_ratio), self.assertRaises(ValueError):
                BacktestExecutionAssumptions(entry_fill_ratio=fill_ratio)

    def test_execution_stress_delays_and_partially_fills_entry(self) -> None:
        timestamps = pd.date_range("2025-01-01", periods=90, freq="4h", tz="UTC")
        close = np.full(len(timestamps), 100.0)
        frame = pd.DataFrame({
            "timestamp": timestamps,
            "open": close,
            "high": close + 0.5,
            "low": close - 0.5,
            "close": close,
            "volume": np.full(len(timestamps), 100_000.0),
        })
        config = StrategyConfig(warmup_bars=20, min_quote_volume=1.0, max_hold_bars=100)
        trade_start = timestamps[60]

        def always_signal(prepared: pd.DataFrame, index: int, symbol: str, _config: StrategyConfig):
            timestamp = prepared.iloc[index]["timestamp"]
            signal = Signal(symbol, "LONG", timestamp, 100.0, 1.0, 90.0, 200.0, 1.0, "L1")
            return signal, SignalEvaluation(timestamp, symbol, True, (), {}, score=1.0)

        with patch("alpheon_core.signal_evaluation_at", side_effect=always_signal):
            normal, _ = BacktestRunner(config).run({"ETHUSDT": frame}, frame, trade_start_at=trade_start)
        with patch("alpheon_core.signal_evaluation_at", side_effect=always_signal):
            stressed, _ = BacktestRunner(
                config,
                BacktestExecutionAssumptions(entry_delay_bars=2, entry_fill_ratio=0.60),
            ).run({"ETHUSDT": frame}, frame, trade_start_at=trade_start)

        normal_entry = next(event for event in normal.events if event.get("event") == "ENTRY")
        stressed_entry = next(event for event in stressed.events if event.get("event") == "ENTRY")
        self.assertEqual(
            pd.Timestamp(stressed_entry["timestamp"]),
            pd.Timestamp(normal_entry["timestamp"]) + 2 * config.timeframe_delta,
        )
        self.assertAlmostEqual(stressed_entry["qty"], normal_entry["qty"] * 0.60, places=8)
        self.assertAlmostEqual(stressed_entry["qty"], stressed_entry["requested_qty"] * 0.60, places=8)
        self.assertEqual(stressed_entry["fill_ratio"], 0.60)
        self.assertEqual(stressed_entry["entry_delay_bars"], 2)

    def test_backtest_trade_start_uses_prior_bars_only_as_warmup(self) -> None:
        timestamps = pd.date_range("2025-01-01", periods=90, freq="4h", tz="UTC")
        close = np.full(len(timestamps), 100.0)
        frame = pd.DataFrame({
            "timestamp": timestamps,
            "open": close,
            "high": close + 0.5,
            "low": close - 0.5,
            "close": close,
            "volume": np.full(len(timestamps), 100_000.0),
        })
        config = StrategyConfig(warmup_bars=20, min_quote_volume=1.0, max_hold_bars=100)
        trade_start = timestamps[60]

        def always_signal(prepared: pd.DataFrame, index: int, symbol: str, _config: StrategyConfig):
            timestamp = prepared.iloc[index]["timestamp"]
            signal = Signal(symbol, "LONG", timestamp, 100.0, 1.0, 90.0, 200.0, 1.0, "L1")
            return signal, SignalEvaluation(timestamp, symbol, True, (), {}, score=1.0)

        with patch("alpheon_core.signal_evaluation_at", side_effect=always_signal):
            state, equity = BacktestRunner(config).run(
                {"ETHUSDT": frame},
                frame,
                trade_start_at=trade_start,
            )

        self.assertFalse(equity.empty)
        self.assertGreaterEqual(equity["timestamp"].min(), trade_start)
        entries = [event for event in state.events if event.get("event") == "ENTRY"]
        self.assertTrue(entries)
        self.assertTrue(all(pd.Timestamp(event["timestamp"]) >= trade_start for event in entries))

    def test_backtest_runner_produces_equity_curve_without_open_candle(self) -> None:
        count = 260
        timestamps = pd.date_range("2025-01-01", periods=count, freq="4h", tz="UTC")
        close = 100.0 + np.sin(np.arange(count) / 7.0) * 2.0 + np.arange(count) * 0.03
        frame = pd.DataFrame(
            {
                "timestamp": timestamps,
                "open": close,
                "high": close + 1.0,
                "low": close - 1.0,
                "close": close,
                "volume": np.full(count, 100_000.0),
            }
        )
        config = StrategyConfig(warmup_bars=200, min_quote_volume=1.0)
        state, equity = BacktestRunner(config).run({"ETHUSDT": frame}, frame)
        self.assertFalse(equity.empty)
        self.assertIn("drawdown", equity.columns)
        self.assertGreaterEqual(state.equity, 0.0)

    def test_indicator_warmup_and_nan(self) -> None:
        timestamps = pd.date_range("2025-01-01", periods=520, freq="4h", tz="UTC")
        close = np.linspace(100.0, 150.0, len(timestamps))
        frame = pd.DataFrame(
            {
                "timestamp": timestamps,
                "open": close,
                "high": close + 1,
                "low": close - 1,
                "close": close,
                "volume": np.full(len(timestamps), 100_000.0),
            }
        )
        indicators = calculate_indicators(frame, StrategyConfig())
        self.assertTrue(np.isfinite(indicators.iloc[-1]["ema200"]))
        self.assertTrue(np.isfinite(indicators.iloc[-1]["atr"]))
        self.assertTrue(pd.isna(indicators.iloc[10]["atr"]))

    def test_signal_is_symmetric_for_long_and_short(self) -> None:
        config = StrategyConfig(warmup_bars=3, min_quote_volume=1.0)

        def rows(direction: str) -> pd.DataFrame:
            long_side = direction == "LONG"
            values = []
            for index in range(3):
                values.append(
                    {
                        "timestamp": pd.Timestamp("2026-01-01", tz="UTC") + pd.Timedelta(hours=4 * index),
                        "open": 100.0,
                        "high": 101.0,
                        "low": 99.0,
                        "close": (110.0 if long_side else 90.0) if index == 2 else 100.0,
                        "quote_volume": 10_000_000.0,
                        "avg_quote_volume_20": 10_000_000.0,
                        "atr": 1.0,
                        "adx": 30.0,
                        "efficiency_ratio": 0.5,
                        "atr_pct": 1.0,
                        "beta": 1.0,
                        "btc_close": 110.0 if long_side else 90.0,
                        "btc_ema50": 100.0,
                        "btc_ema200": 100.0,
                        "btc_perf_72h": 0.01,
                        "btc_perf_14d": 0.02,
                        "ema50": 100.0,
                        "ema200": 100.0,
                        "perf_72h": 0.03 if long_side else -0.03,
                        "perf_14d": 0.04 if long_side else -0.04,
                        "momentum": (2.0 if long_side else -2.0) if index == 2 else (1.0 if long_side else -1.0),
                        "squeeze_on": index == 1,
                    }
                )
            return pd.DataFrame(values)

        long_signal = signal_at(rows("LONG"), 2, "ETHUSDT", config)
        short_signal = signal_at(rows("SHORT"), 2, "ETHUSDT", config)
        self.assertIsNotNone(long_signal)
        self.assertIsNotNone(short_signal)
        self.assertEqual(long_signal.direction, "LONG")
        self.assertEqual(short_signal.direction, "SHORT")
        self.assertLess(short_signal.tp1_price, short_signal.reference_price)

        long_only_short_signal = signal_at(
            rows("SHORT"),
            2,
            "ETHUSDT",
            StrategyConfig(warmup_bars=3, min_quote_volume=1.0, allowed_directions=("LONG",)),
        )
        self.assertIsNone(long_only_short_signal)

        intrabar_rows = rows("LONG")
        intrabar_rows["squeeze_on"] = False
        self.assertIsNone(signal_at(intrabar_rows, 2, "ETHUSDT", config))
        intrabar_signal = signal_at(
            intrabar_rows,
            2,
            "ETHUSDT",
            config,
            additional_squeeze_release=True,
        )
        self.assertIsNotNone(intrabar_signal)
        self.assertEqual(intrabar_signal.direction, "LONG")
        self.assertEqual(intrabar_signal.reason, "SQUEEZE_BREAKOUT")

        intrabar_rows.loc[2, "squeeze_on"] = True
        self.assertIsNone(
            signal_at(
                intrabar_rows,
                2,
                "ETHUSDT",
                config,
                additional_squeeze_release=True,
            )
        )

        continuation_long = rows("LONG")
        continuation_long["squeeze_on"] = False
        continuation_long.loc[:, "ema50"] = 105.0
        continuation_long.loc[:, "ema200"] = 100.0
        continuation_long.loc[:, "btc_ema50"] = 105.0
        continuation_long.loc[:, "btc_ema200"] = 100.0
        continuation_signal = signal_at(continuation_long, 2, "ETHUSDT", config)
        self.assertIsNotNone(continuation_signal)
        self.assertEqual(continuation_signal.direction, "LONG")
        self.assertEqual(continuation_signal.reason, "TREND_CONTINUATION")

        continuation_short = rows("SHORT")
        continuation_short["squeeze_on"] = False
        continuation_short.loc[:, "ema50"] = 95.0
        continuation_short.loc[:, "ema200"] = 100.0
        continuation_short.loc[:, "btc_ema50"] = 95.0
        continuation_short.loc[:, "btc_ema200"] = 100.0
        continuation_signal = signal_at(continuation_short, 2, "ETHUSDT", config)
        self.assertIsNotNone(continuation_signal)
        self.assertEqual(continuation_signal.direction, "SHORT")
        self.assertEqual(continuation_signal.reason, "TREND_CONTINUATION")

        continuation_long.loc[2, "efficiency_ratio"] = 0.39
        self.assertIsNone(signal_at(continuation_long, 2, "ETHUSDT", config))

    def test_invalid_candles_fail_closed(self) -> None:
        timestamps = pd.date_range("2026-01-01", periods=3, freq="4h", tz="UTC").delete(1)
        frame = pd.DataFrame(
            {
                "timestamp": timestamps,
                "open": [100.0, 100.0],
                "high": [101.0, 101.0],
                "low": [99.0, 99.0],
                "close": [100.0, 100.0],
                "volume": [1000.0, 1000.0],
            }
        )
        with self.assertRaises(DataQualityError):
            validate_candles(frame, timeframe_hours=4)

    def test_validated_datetime_close_time_can_be_validated_again(self) -> None:
        timestamps = pd.date_range("2026-01-01", periods=2, freq="4h", tz="UTC")
        frame = pd.DataFrame(
            {
                "timestamp": timestamps,
                "close_time": timestamps + pd.Timedelta(hours=4) - pd.Timedelta(milliseconds=1),
                "open": [100.0, 100.0],
                "high": [101.0, 101.0],
                "low": [99.0, 99.0],
                "close": [100.0, 100.0],
                "volume": [1000.0, 1000.0],
            }
        )
        validated = validate_candles(frame, timeframe_hours=4)
        self.assertEqual(len(validate_candles(validated, timeframe_hours=4)), 2)


class RiskAndLedgerTests(unittest.TestCase):
    def test_profitable_stop_is_not_counted_as_open_risk(self) -> None:
        state = PortfolioState(1_000.0, 1_000.0)
        long_position = make_position("LONG")
        long_position.current_stop = 105.0
        short_position = make_position("SHORT")
        short_position.position_id = "test-short-profitable"
        short_position.current_stop = 95.0
        state.positions[long_position.position_id] = long_position
        state.positions[short_position.position_id] = short_position

        self.assertEqual(long_position.stop_risk, 0.0)
        self.assertEqual(short_position.stop_risk, 0.0)
        self.assertEqual(state.open_risk, 0.0)

    def test_beta_clusters_are_dynamic_with_legacy_fallback(self) -> None:
        self.assertEqual(_cluster_for_symbol("SOLUSDT", 0.80), "LOW_BETA")
        self.assertEqual(_cluster_for_symbol("SOLUSDT", 1.10), "MARKET_BETA")
        self.assertEqual(_cluster_for_symbol("SOLUSDT", 1.50), "HIGH_BETA")
        self.assertEqual(_cluster_for_symbol("SOLUSDT"), "HIGH_BETA_L1")

    def test_position_size_respects_risk_and_gross_caps(self) -> None:
        config = StrategyConfig()
        state = PortfolioState(1_000.0, 1_000.0)
        signal = Signal(
            symbol="ETHUSDT",
            direction="LONG",
            timestamp=pd.Timestamp("2026-01-01", tz="UTC"),
            reference_price=100.0,
            atr=1.0,
            stop_price=98.5,
            tp1_price=102.25,
            beta=1.0,
            cluster="ALT_LARGE_CAP",
        )
        qty = RiskManager(config).size_position(state, signal)
        estimated_loss = qty * (signal.reference_price - signal.stop_price)
        self.assertLessEqual(estimated_loss, 1_000.0 * config.risk_per_trade)
        self.assertLessEqual(qty * signal.reference_price, 1_000.0 * config.max_symbol_notional)

    def test_position_size_reserves_gross_capacity_for_stop_risk(self) -> None:
        config = StrategyConfig(max_symbol_notional=1.0, max_cluster_risk=0.03)
        state = PortfolioState(1_000.0, 1_000.0)
        signal = Signal(
            symbol="ETHUSDT",
            direction="LONG",
            timestamp=pd.Timestamp("2026-01-01", tz="UTC"),
            reference_price=100.0,
            atr=1.0,
            stop_price=98.5,
            tp1_price=102.25,
            beta=1.0,
            cluster="MARKET_BETA",
        )

        qty = RiskManager(config).size_position(state, signal, entry_price=101.0)
        gross = qty * 101.0
        stop_floor = state.equity - state.equity * config.risk_per_trade
        self.assertLessEqual(gross, stop_floor * config.max_gross_notional + 1e-8)

    def test_same_symbol_is_rejected_and_loss_halt_lasts_24_hours(self) -> None:
        config = StrategyConfig(max_consecutive_losses=4)
        state = PortfolioState(1_000.0, 1_000.0)
        existing = make_position("LONG")
        state.positions[existing.position_id] = existing
        signal = Signal(
            symbol="ETHUSDT",
            direction="SHORT",
            timestamp=pd.Timestamp("2026-01-01", tz="UTC"),
            reference_price=100.0,
            atr=1.0,
            stop_price=101.5,
            tp1_price=97.75,
            beta=1.0,
            cluster="ALT_LARGE_CAP",
        )
        allowed, reason = RiskManager(config).can_open(state, signal, timestamp=signal.timestamp)
        self.assertFalse(allowed)
        self.assertEqual(reason, "SYMBOL_ALREADY_OPEN")

        state.positions.clear()
        risk = RiskManager(config)
        fourth_loss_time = pd.Timestamp("2026-01-01T23:00:00Z")
        for _ in range(4):
            risk.register_close(state, -1.0, fourth_loss_time)
        allowed, reason = risk.can_open(state, signal, timestamp=pd.Timestamp("2026-01-02T00:00:00Z"))
        self.assertFalse(allowed)
        self.assertEqual(reason, "CONSECUTIVE_LOSSES")
        allowed, reason = risk.can_open(state, signal, timestamp=pd.Timestamp("2026-01-02T23:00:01Z"))
        self.assertTrue(allowed)
        self.assertEqual(reason, "OK")

    def test_daily_loss_halt_is_24_hours_and_pending_entries_can_be_cleared(self) -> None:
        config = StrategyConfig(daily_loss_limit=0.025, daily_loss_halt_hours=24)
        state = PortfolioState(1_000.0, 1_000.0)
        state.current_day = "2026-01-01"
        state.daily_start_equity = 1_000.0
        state.record_equity(974.0)
        risk = RiskManager(config)
        detected_at = pd.Timestamp("2026-01-01T12:00:00Z")

        self.assertEqual(risk.evaluate_halts(state, detected_at), "DAILY_LOSS_LIMIT")
        self.assertEqual(state.halted_until, pd.Timestamp("2026-01-02T12:00:00Z"))
        self.assertEqual(risk.evaluate_halts(state, pd.Timestamp("2026-01-02T11:59:59Z")), "DAILY_LOSS_LIMIT")

        state.record_equity(1_000.0)
        self.assertIsNone(risk.evaluate_halts(state, pd.Timestamp("2026-01-02T12:00:00Z")))

        signal = Signal(
            symbol="SOLUSDT",
            direction="LONG",
            timestamp=detected_at,
            reference_price=100.0,
            atr=1.0,
            stop_price=98.5,
            tp1_price=102.25,
            beta=1.1,
            cluster="MARKET_BETA",
        )
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            ledger.save_pending(signal, detected_at + pd.Timedelta(hours=4))
            self.assertEqual(len(ledger.pending_entries()), 1)
            self.assertEqual(ledger.delete_all_pending(), 1)
            self.assertEqual(ledger.pending_entries(), [])

    def test_sqlite_event_is_idempotent_and_allows_reentry(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            position = make_position("LONG")
            position.status = "OPEN"
            added = ledger.apply_event(
                "entry-1",
                "ENTRY",
                "2026-01-01T00:00:00+00:00",
                {"position_id": position.position_id},
                position=position,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "ENTRY",
                    "price": 100.0,
                    "qty": 1.0,
                    "timestamp": "2026-01-01T00:00:00+00:00",
                    "reason": "TEST",
                    "signal_score": 82.5,
                    "allocation_pct": 88.0,
                    "cash_after": 999.8,
                    "equity_after": 1000.2,
                    "unrealized_pnl_after": 0.4,
                    "realized_pnl_after": -0.2,
                    "fees_after": 0.2,
                    "funding_after": 0.0,
                    "open_positions_after": 1,
                },
            )
            self.assertTrue(added)
            with closing(ledger.connect()) as connection:
                row = connection.execute(
                    "SELECT signal_score, allocation_pct, cash_after, equity_after, open_positions_after "
                    "FROM trade_history WHERE id = 1"
                ).fetchone()
            self.assertEqual(tuple(row), (82.5, 88.0, 999.8, 1000.2, 1))
            self.assertFalse(ledger.apply_event("entry-1", "ENTRY", "2026-01-01T00:00:00+00:00", {}, position=position))

            snapshot = ledger.load_state()
            snapshot.cash = 999.8
            snapshot.equity = 1000.2
            snapshot.unrealized_pnl = 0.4
            snapshot.realized_pnl = -0.2
            snapshot.fees = 0.2
            ledger.update_account_snapshot(snapshot, "2026-01-01T00:00:01+00:00")
            with closing(ledger.connect()) as connection:
                wallet = connection.execute(
                    "SELECT cash, equity, unrealized_pnl, open_positions FROM wallet WHERE id = 1"
                ).fetchone()
            self.assertEqual(tuple(wallet), (999.8, 1000.2, 0.4, 1))

            position.status = "CLOSED"
            position.remaining_qty = 0.0
            ledger.apply_event("exit-1", "EXIT", "2026-01-02T00:00:00+00:00", {}, position=position)

            replacement = make_position("SHORT")
            replacement.position_id = "test-short-reentry"
            ledger.apply_event("entry-2", "ENTRY", "2026-01-03T00:00:00+00:00", {}, position=replacement)
            self.assertEqual(len(ledger.open_positions()), 1)
            self.assertEqual(ledger.open_positions()[0]["direction"], "SHORT")

    def test_legacy_pre_entry_funding_is_reversed_auditably(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db_file = Path(directory) / "state.db"
            ledger = SQLiteLedger(db_file)
            position = make_position("LONG")
            payment = 0.1
            position.funding = payment
            position.realized_pnl = -payment
            funding_time = position.entry_time - pd.Timedelta(hours=1)
            ledger.apply_event(
                "legacy-pre-entry-funding",
                "FUNDING",
                funding_time.isoformat(),
                {"position_id": position.position_id, "amount": payment},
                cash_delta=-payment,
                position=position,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "FUNDING",
                    "price": position.entry_price,
                    "qty": position.remaining_qty,
                    "net_pnl": -payment,
                    "funding": payment,
                    "timestamp": funding_time.isoformat(),
                    "reason": "PERPETUAL_FUNDING_TICK",
                },
            )

            restored_ledger = SQLiteLedger(db_file)
            restored = restored_ledger.load_state()
            with closing(restored_ledger.connect()) as connection:
                events = connection.execute(
                    "SELECT event_type FROM ledger_events ORDER BY rowid"
                ).fetchall()
                correction = connection.execute(
                    """
                    SELECT action, net_pnl, funding, cash_after, equity_after
                    FROM trade_history WHERE action = 'FUNDING_CORRECTION'
                    """
                ).fetchone()

            self.assertEqual([row[0] for row in events], ["FUNDING", "FUNDING_CORRECTION"])
            self.assertEqual(correction[0], "FUNDING_CORRECTION")
            self.assertAlmostEqual(correction[1], payment, places=8)
            self.assertAlmostEqual(correction[2], -payment, places=8)
            self.assertAlmostEqual(correction[3], 1_000.0, places=8)
            self.assertAlmostEqual(correction[4], 1_000.0, places=8)
            self.assertAlmostEqual(restored.cash, 1_000.0, places=8)
            self.assertAlmostEqual(restored.funding, 0.0, places=8)
            self.assertAlmostEqual(restored.open_positions[0].funding, 0.0, places=8)
            self.assertAlmostEqual(restored.realized_total, 0.0, places=8)

    def test_legacy_schema_is_preserved_and_open_position_is_imported(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db_path = Path(directory) / "legacy.db"
            with closing(sqlite3.connect(db_path)) as connection:
                connection.executescript(
                    """
                    CREATE TABLE wallet(id INTEGER PRIMARY KEY, balance REAL, initial_capital REAL, updated_at TEXT);
                    INSERT INTO wallet VALUES(1, 975.0, 1000.0, '2026-01-01T00:00:00+00:00');
                    CREATE TABLE positions(
                        id INTEGER PRIMARY KEY AUTOINCREMENT, symbol TEXT UNIQUE, entry_time TEXT,
                        entry_price REAL, qty REAL, initial_sl REAL, current_sl REAL,
                        tp1_price REAL, highest_price REAL, tp1_hit INTEGER, status TEXT
                    );
                    INSERT INTO positions(symbol,entry_time,entry_price,qty,initial_sl,current_sl,tp1_price,highest_price,tp1_hit,status)
                    VALUES('ETHUSDT','2026-01-01T00:00:00+00:00',100.0,1.0,98.0,98.0,103.0,101.0,0,'OPEN');
                    CREATE TABLE trade_history(
                        id INTEGER PRIMARY KEY AUTOINCREMENT, symbol TEXT, action TEXT, price REAL,
                        qty REAL, net_pnl REAL, fees REAL, timestamp TEXT, reason TEXT
                    );
                    """
                )
                connection.commit()
            ledger = SQLiteLedger(db_path)
            self.assertEqual(ledger.cash(), 975.0)
            self.assertEqual(ledger.open_positions()[0]["symbol"], "ETHUSDT")
            with closing(sqlite3.connect(db_path)) as connection:
                tables = {row[0] for row in connection.execute("SELECT name FROM sqlite_master WHERE type='table'")}
            self.assertTrue(any(name.startswith("positions_legacy_") for name in tables))


if __name__ == "__main__":
    unittest.main()
