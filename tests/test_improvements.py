from __future__ import annotations

import json
import os
import sqlite3
import tempfile
import threading
import unittest
from pathlib import Path
from unittest.mock import Mock

import numpy as np
import pandas as pd

from alpheon_core import (
    BotHealth,
    MarketDataProvider,
    SQLiteLedger,
    SignalEvaluation,
    StrategyConfig,
    UniverseSnapshot,
    build_point_in_time_universe,
    prepare_symbol_frame,
)
from alpheon_operations import InstanceLock, TelegramNotifier
from http.server import ThreadingHTTPServer
from urllib.error import HTTPError
from urllib.request import Request, urlopen

from dashboard import DashboardStore, PAGE_ROUTES, WEB_ROOT, make_handler
from PaperReplay import _base_acceptance
from readiness import evaluate_readiness
from StrategyCompare import exact_cut_end


def candles(start: str, periods: int, frequency: str, base: float = 100.0, volume: float = 1_000.0) -> pd.DataFrame:
    pandas_frequency = f"{frequency[:-1]}D" if frequency.endswith("d") else frequency
    timestamp = pd.date_range(start, periods=periods, freq=pandas_frequency, tz="UTC")
    delta = pd.Timedelta(pandas_frequency)
    close = base + np.linspace(0, 10, periods)
    return pd.DataFrame(
        {
            "timestamp": timestamp,
            "open": close - 0.1,
            "high": close + 0.5,
            "low": close - 0.5,
            "close": close,
            "volume": volume,
            "quote_volume": close * volume,
            "close_time": timestamp + delta - pd.Timedelta(milliseconds=1),
        }
    )


class MultiTimeframeTests(unittest.TestCase):
    def test_delisted_symbol_does_not_truncate_shared_comparison_clock(self) -> None:
        stale = candles("2023-01-01", 8, "1h")
        active = candles("2023-01-01", 24, "1h")
        stale_4h = candles("2023-01-01", 2, "4h")
        active_4h = candles("2023-01-01", 6, "4h")
        btc = candles("2023-01-01", 6, "4h")
        end = exact_cut_end(
            {"OLDUSDT": stale, "LIVEUSDT": active},
            {"OLDUSDT": stale_4h, "LIVEUSDT": active_4h},
            btc,
        )
        self.assertEqual(end, pd.Timestamp("2023-01-01T20:00:00Z"))

    def test_unpromoted_candidate_profile_locks_planned_risk_defaults(self) -> None:
        config = StrategyConfig.paper_candidate()
        self.assertEqual(config.signal_timeframe, "1h")
        self.assertEqual(config.regime_timeframe, "4h")
        self.assertEqual(config.risk_per_trade, 0.01)
        self.assertEqual(config.max_positions, 2)
        self.assertEqual(config.max_symbol_notional, 0.50)
        self.assertTrue(config.dynamic_universe)

    def test_control_profile_remains_the_constructor_default(self) -> None:
        config = StrategyConfig()
        self.assertEqual(config.signal_timeframe, "4h")
        self.assertEqual(config.strategy_version, "single-best-v3")
        self.assertFalse(config.dynamic_universe)

    def test_replay_acceptance_rejects_a_losing_low_trade_candidate(self) -> None:
        report = {
            "trades": 68,
            "portfolio_net_pnl": -50.93,
            "expectancy": -0.75,
            "profit_factor": 0.86,
            "max_drawdown": 0.1088,
            "accounting_error": 0.0,
            "risk_limit_violations": 0,
            "max_symbol_contribution": None,
        }
        acceptance = _base_acceptance(report, StrategyConfig.paper_candidate())
        self.assertFalse(acceptance["accepted"])
        self.assertFalse(acceptance["checks"]["minimum_150_closed_trades"])
        self.assertFalse(acceptance["checks"]["positive_net_pnl"])

    def test_1h_row_never_sees_unclosed_4h_regime(self) -> None:
        config = StrategyConfig.paper_candidate(dynamic_universe=False)
        asset = candles("2026-01-01", 1_000, "1h")
        btc = candles("2026-01-01", 250, "4h", base=50_000)
        prepared = prepare_symbol_frame(asset, btc, config)
        row_before_close = prepared[prepared["timestamp"] == pd.Timestamp("2026-01-10T02:00:00Z")].iloc[0]
        row_at_close = prepared[prepared["timestamp"] == pd.Timestamp("2026-01-10T03:00:00Z")].iloc[0]
        self.assertLess(row_before_close["_regime_known_at"], pd.Timestamp("2026-01-10T03:59:59.999Z"))
        self.assertEqual(row_at_close["_regime_known_at"], pd.Timestamp("2026-01-10T03:59:59.999Z"))
        self.assertLess(row_before_close["_asset_regime_known_at"], pd.Timestamp("2026-01-10T03:59:59.999Z"))
        self.assertEqual(row_at_close["_asset_regime_known_at"], pd.Timestamp("2026-01-10T03:59:59.999Z"))

    def test_daily_universe_uses_only_prior_volume(self) -> None:
        config = StrategyConfig.paper_candidate(
            universe_size=1,
            universe_lookback_days=1,
            universe_min_history_bars=2,
        )
        first = candles("2026-01-01", 96, "1h", volume=10.0)
        second = candles("2026-01-01", 96, "1h", volume=1.0)
        first.loc[first["timestamp"] >= pd.Timestamp("2026-01-03T00:00:00Z"), "quote_volume"] = 1.0
        second.loc[second["timestamp"] >= pd.Timestamp("2026-01-02T00:00:00Z"), "quote_volume"] = 1_000_000.0
        universe = build_point_in_time_universe({"AAAUSDT": first, "BBBUSDT": second}, config)
        self.assertEqual(universe["2026-01-02"], frozenset({"AAAUSDT"}))
        self.assertEqual(universe["2026-01-04"], frozenset({"BBBUSDT"}))

        delisted = candles("2026-01-01", 48, "1h", volume=100_000.0)
        active = candles("2026-01-01", 96, "1h", volume=1.0)
        after_delist = build_point_in_time_universe({"OLDUSDT": delisted, "LIVEUSDT": active}, config)
        self.assertEqual(after_delist["2026-01-04"], frozenset({"LIVEUSDT"}))

    def test_live_universe_excludes_new_and_non_trading_contracts(self) -> None:
        now = pd.Timestamp("2026-08-29T12:00:00Z")

        class Provider(MarketDataProvider):
            def fetch_active_usdt_perpetuals(self):
                return [
                    {"symbol": "ETHUSDT", "onboardDate": int(pd.Timestamp("2020-01-01T00:00:00Z").timestamp() * 1000)},
                    {"symbol": "NEWUSDT", "onboardDate": int(pd.Timestamp("2026-08-20T00:00:00Z").timestamp() * 1000)},
                ]

            def fetch_24h_quote_volumes(self):
                return {"ETHUSDT": 10.0, "NEWUSDT": 1_000.0}

            def fetch_klines(self, symbol, *, interval="4h", limit=500, end_time_ms=None):
                self.assert_symbol = symbol
                return candles("2026-07-01", 60, "1d", base=2_000, volume=1_000)

        snapshot = Provider().select_liquid_universe(top_n=20, lookback_days=30, now=now)
        self.assertEqual(snapshot.symbols, ("ETHUSDT",))


class OperationsTests(unittest.TestCase):
    def test_internal_api_requires_key_and_static_pages_are_not_served(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db = Path(directory) / "state.db"
            sqlite3.connect(db).close()
            server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(DashboardStore(db), "a" * 24))
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            base = f"http://127.0.0.1:{server.server_port}"
            try:
                with self.assertRaises(HTTPError) as unauthorized:
                    urlopen(base + "/internal/v1/status")
                self.assertEqual(unauthorized.exception.code, 401)
                with self.assertRaises(HTTPError) as old_page:
                    urlopen(base + "/")
                self.assertEqual(old_page.exception.code, 404)
                response = urlopen(Request(base + "/internal/v1/status", headers={"X-Alpheon-Internal-Key": "a" * 24}))
                self.assertEqual(response.status, 200)
            finally:
                server.shutdown()
                server.server_close()

    def test_saas_routes_are_turkish_and_resolve_to_existing_pages(self) -> None:
        required = {
            "/", "/giris", "/kayit", "/fiyatlandirma", "/uygulama",
            "/uygulama/baslangic", "/uygulama/strateji", "/uygulama/islemler",
            "/uygulama/raporlar", "/uygulama/bildirimler", "/uygulama/abonelik",
            "/uygulama/ayarlar",
        }
        self.assertTrue(required.issubset(PAGE_ROUTES))
        for route in required:
            content = (WEB_ROOT / PAGE_ROUTES[route]).read_text(encoding="utf-8")
            self.assertIn('<html lang="tr">', content)

    def test_dashboard_reads_legacy_wallet_without_equity_column(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db = Path(directory) / "legacy-wallet.db"
            connection = sqlite3.connect(db)
            try:
                connection.execute(
                    "CREATE TABLE wallet (id INTEGER PRIMARY KEY,initial_capital REAL,cash REAL,updated_at TEXT)"
                )
                connection.execute(
                    "INSERT INTO wallet VALUES (1,1000,975,'2026-08-29T12:00:00+00:00')"
                )
                connection.commit()
            finally:
                connection.close()
            status = DashboardStore(db).query("/api/status", {})
            self.assertEqual(status["wallet"]["equity"], 975.0)
            self.assertAlmostEqual(status["wallet"]["drawdown"], 0.025)

    def test_readiness_fails_closed_for_missing_or_legacy_database(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            missing = Path(directory) / "missing.db"
            missing_result = evaluate_readiness(missing)
            self.assertEqual(missing_result["database_status"], "MISSING")
            self.assertFalse(missing_result["paper"]["passed"])

            legacy = Path(directory) / "legacy.db"
            connection = sqlite3.connect(legacy)
            try:
                connection.execute("CREATE TABLE legacy_state (id INTEGER PRIMARY KEY)")
                connection.commit()
            finally:
                connection.close()
            legacy_result = evaluate_readiness(legacy)
            self.assertEqual(legacy_result["database_status"], "READY")
            self.assertFalse(legacy_result["paper"]["passed"])

    def test_instance_lock_recovers_dead_pid_and_rejects_live_pid(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "state.lock"
            path.write_text("99999999", encoding="utf-8")
            with InstanceLock(path) as lock:
                self.assertEqual(lock.recovered_pid, 99999999)
                self.assertTrue(path.exists())
            self.assertFalse(path.exists())
            path.write_text(str(os.getpid()), encoding="utf-8")
            with self.assertRaises(RuntimeError):
                with InstanceLock(path):
                    pass

    def test_health_signal_universe_and_dashboard_are_persisted(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db = Path(directory) / "state.db"
            ledger = SQLiteLedger(db)
            now = pd.Timestamp("2026-08-29T12:00:00Z")
            ledger.save_bot_health(BotHealth(now, "HEALTHY", "TEST", "v1", now, "CONNECTED"))
            ledger.save_universe_snapshot(UniverseSnapshot(now, ("ETHUSDT", "SOLUSDT")))
            ledger.save_signal_evaluations(
                [SignalEvaluation(now, "ETHUSDT", False, ("BETA",), {"beta": 2.5})]
            )
            store = DashboardStore(db)
            self.assertEqual(store.query("/api/status", {})["heartbeat"]["status"], "HEALTHY")
            self.assertEqual(store.query("/api/universe", {})["symbols"], ["ETHUSDT", "SOLUSDT"])
            self.assertEqual(store.query("/api/signals", {})[0]["reasons"], ["BETA"])

    def test_telegram_notification_is_idempotent(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            response = Mock()
            response.raise_for_status.return_value = None
            response.json.return_value = {"ok": True}
            session = Mock()
            session.post.return_value = response
            notifier = TelegramNotifier(ledger, token="token", chat_id="chat", session=session)
            self.assertTrue(notifier.send("same-event", "test"))
            self.assertFalse(notifier.send("same-event", "test"))
            session.post.assert_called_once()


if __name__ == "__main__":
    unittest.main()
