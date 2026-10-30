from __future__ import annotations

import json
import os
import sqlite3
import tempfile
import threading
import unittest
from contextlib import closing
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from unittest.mock import Mock, patch

import numpy as np
import pandas as pd
import requests

from alpheon_core import (
    BotHealth,
    MarketDataProvider,
    SQLiteLedger,
    SignalEvaluation,
    StrategyConfig,
    normalize_exchange_symbol,
    UniverseSnapshot,
    build_point_in_time_universe,
    prepare_symbol_frame,
)
from alpheon_operations import InstanceLock, TelegramNotifier
from bot_dry_run import PaperTradingBot
from http.server import ThreadingHTTPServer
from urllib.error import HTTPError
from urllib.parse import urlencode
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
    def test_strategy_config_accepts_non_usdt_settlement_and_normalizes_pairs(self) -> None:
        config = StrategyConfig(
            market_type="spot",
            quote_asset="try",
            settlement_asset="try",
            benchmark_symbol="btc/try",
            selected_instruments=("eth/try", "ETH-TRY", "btc_try"),
            allowed_directions=("LONG",),
        )

        self.assertEqual(config.quote_asset, "TRY")
        self.assertEqual(config.settlement_asset, "TRY")
        self.assertEqual(config.benchmark_symbol, "BTCTRY")
        self.assertEqual(config.selected_instruments, ("ETHTRY", "BTCTRY"))

    def test_spot_configuration_rejects_short_direction(self) -> None:
        with self.assertRaisesRegex(ValueError, "spot paper modunda SHORT"):
            StrategyConfig(market_type="spot", quote_asset="TRY", settlement_asset="TRY")

    def test_non_usdt_static_universe_requires_selected_instruments(self) -> None:
        with self.assertRaisesRegex(ValueError, "USDT dışı statik evren için işlem çifti seçilmeli"):
            StrategyConfig(
                market_type="spot",
                quote_asset="TRY",
                settlement_asset="TRY",
                allowed_directions=("LONG",),
            )
        self.assertEqual(StrategyConfig().selected_instruments, ())
        self.assertEqual(
            StrategyConfig(
                market_type="spot",
                quote_asset="TRY",
                settlement_asset="TRY",
                dynamic_universe=True,
                allowed_directions=("LONG",),
            ).selected_instruments,
            (),
        )

    def test_strategy_rejects_mixed_quote_assets(self) -> None:
        with self.assertRaisesRegex(ValueError, "aynı quote_asset"):
            StrategyConfig(
                market_type="spot",
                quote_asset="TRY",
                settlement_asset="TRY",
                selected_instruments=("ETH/TRY", "BTC/USDC"),
                allowed_directions=("LONG",),
            )

    def test_exchange_symbol_normalizer_has_no_usdt_suffix_assumption(self) -> None:
        self.assertEqual(normalize_exchange_symbol("eth/usdc"), "ETHUSDC")

    def test_spot_catalog_filters_requested_quote_asset(self) -> None:
        class Provider(MarketDataProvider):
            def _get_json(self, url, params):
                self.requested_url = url
                return {"symbols": [
                    {"symbol": "BTCTRY", "status": "TRADING", "baseAsset": "BTC", "quoteAsset": "TRY"},
                    {"symbol": "ETHUSDT", "status": "TRADING", "baseAsset": "ETH", "quoteAsset": "USDT"},
                    {"symbol": "OLDTRY", "status": "BREAK", "baseAsset": "OLD", "quoteAsset": "TRY"},
                ]}

        provider = Provider(market_type="spot")
        instruments = provider.fetch_active_instruments(quote_assets=("TRY",))

        self.assertEqual([item["symbol"] for item in instruments], ["BTCTRY"])
        self.assertEqual(provider.requested_url, provider.SPOT_EXCHANGE_INFO_URL)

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
            def fetch_active_instruments(self, *, quote_assets=None):
                return [
                    {"symbol": "BTCUSDT", "onboardDate": int(pd.Timestamp("2020-01-01T00:00:00Z").timestamp() * 1000)},
                    {"symbol": "ETHUSDT", "onboardDate": int(pd.Timestamp("2020-01-01T00:00:00Z").timestamp() * 1000)},
                    {"symbol": "NEWUSDT", "onboardDate": int(pd.Timestamp("2026-08-20T00:00:00Z").timestamp() * 1000)},
                ]

            def fetch_24h_quote_volumes(self):
                return {"BTCUSDT": 2_000.0, "ETHUSDT": 10.0, "NEWUSDT": 1_000.0}

            def fetch_klines(self, symbol, *, interval="4h", limit=500, end_time_ms=None):
                self.assert_symbol = symbol
                return candles("2026-07-01", 60, "1d", base=2_000, volume=1_000)

        snapshot = Provider().select_liquid_universe(top_n=20, lookback_days=30, now=now)
        self.assertEqual(snapshot.symbols, ("ETHUSDT",))

        allowlisted = Provider().select_liquid_universe(
            top_n=20,
            lookback_days=30,
            now=now,
            allowed_symbols=("ETHUSDT",),
        )
        self.assertEqual(allowlisted.symbols, ("ETHUSDT",))

        selected_btc = Provider().select_liquid_universe(
            top_n=20,
            lookback_days=30,
            now=now,
            quote_assets=("USDT",),
            excluded_symbols=(),
            allowed_symbols=("BTCUSDT",),
        )
        self.assertEqual(selected_btc.symbols, ("BTCUSDT",))

    def test_denylist_must_be_inside_strategy_snapshot_and_filters_backtest_universe(self) -> None:
        config = StrategyConfig(
            selected_instruments=("ETHUSDT", "SOLUSDT"),
            excluded_instruments=("SOLUSDT",),
            signal_timeframe="1h",
            universe_min_history_bars=2,
            universe_lookback_days=1,
        )
        frame = candles("2026-01-01", 72, "1h", volume=100_000.0)
        universe = build_point_in_time_universe({"ETHUSDT": frame, "SOLUSDT": frame}, config)
        self.assertTrue(universe)
        self.assertTrue(all("SOLUSDT" not in members for members in universe.values()))
        with self.assertRaisesRegex(ValueError, "alt kümesi"):
            StrategyConfig(selected_instruments=("ETHUSDT",), excluded_instruments=("SOLUSDT",))


class OperationsTests(unittest.TestCase):
    def test_internal_api_requires_key_and_static_pages_are_not_served(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db = Path(directory) / "state.db"
            ledger = SQLiteLedger(db)
            ledger.queue_notification("signal:ack", "new_signal", "Onaylanacak")
            store = DashboardStore(db)
            queued = store.query("/api/notifications", {"after_sequence": ["0"], "limit": ["10"]})[0]
            ack_query = urlencode({"through_sequence": queued["outbox_sequence"]})
            server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(store, "a" * 24))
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
                with self.assertRaises(HTTPError) as unauthorized_ack:
                    urlopen(Request(
                        base + "/internal/v1/notifications/ack?" + ack_query,
                        method="POST",
                    ))
                self.assertEqual(unauthorized_ack.exception.code, 401)
                response = urlopen(Request(
                    base + "/internal/v1/notifications/ack?" + ack_query,
                    headers={"X-Alpheon-Internal-Key": "a" * 24},
                    method="POST",
                ))
                self.assertEqual(response.status, 200)
                self.assertEqual(store.query("/api/notifications", {"after_sequence": ["0"], "limit": ["10"]}), [])
            finally:
                server.shutdown()
                server.server_close()

    def test_internal_api_rejects_cross_workspace_requests_when_bound(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db = Path(directory) / "state.db"
            sqlite3.connect(db).close()
            workspace_id = "e9eb4a7a-c2bb-44d0-b8f1-149a3e787852"
            server = ThreadingHTTPServer(
                ("127.0.0.1", 0),
                make_handler(DashboardStore(db), "a" * 24, workspace_id=workspace_id),
            )
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            base = f"http://127.0.0.1:{server.server_port}"
            try:
                common = {"X-Alpheon-Internal-Key": "a" * 24}
                with self.assertRaises(HTTPError) as missing:
                    urlopen(Request(base + "/internal/v1/status", headers=common))
                self.assertEqual(missing.exception.code, 403)
                with self.assertRaises(HTTPError) as wrong:
                    urlopen(Request(base + "/internal/v1/status", headers={
                        **common,
                        "X-Alpheon-Workspace-Id": "3d15579b-1d04-4247-b867-c2320fe08987",
                    }))
                self.assertEqual(wrong.exception.code, 403)
                response = urlopen(Request(base + "/internal/v1/status", headers={
                    **common,
                    "X-Alpheon-Workspace-Id": workspace_id,
                }))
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
            heartbeat = store.query("/api/status", {})["heartbeat"]
            self.assertEqual(heartbeat["status"], "HEALTHY")
            self.assertEqual(heartbeat["bot_version"], "v1")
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

    def test_direct_telegram_failures_do_not_expose_token_or_provider_payload(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            session = Mock()
            session.post.side_effect = requests.RequestException(
                "https://api.telegram.org/botTOP-SECRET/sendMessage chat=123456"
            )
            notifier = TelegramNotifier(
                ledger, token="TOP-SECRET", chat_id="123456", session=session
            )

            with self.assertRaisesRegex(RuntimeError, "^telegram_delivery_failed$") as failure:
                notifier.send("failure:1", "Hassas olmayan mesaj")
            self.assertTrue(failure.exception.__suppress_context__)
            self.assertNotIn("TOP-SECRET", str(failure.exception))
            self.assertNotIn("123456", str(failure.exception))

            response = Mock()
            response.raise_for_status.return_value = None
            response.json.return_value = {
                "ok": False,
                "description": "provider body TOP-SECRET chat 123456",
            }
            session.post.side_effect = None
            session.post.return_value = response
            with self.assertRaisesRegex(RuntimeError, "^telegram_delivery_rejected$") as rejected:
                notifier.send("failure:2", "Hassas olmayan mesaj")
            self.assertNotIn("TOP-SECRET", str(rejected.exception))
            self.assertNotIn("123456", str(rejected.exception))

    def test_saas_notification_uses_local_outbox_without_telegram_credentials(self) -> None:
        with tempfile.TemporaryDirectory() as directory, patch.dict(
            os.environ, {"ALPHEON_NOTIFICATION_OUTBOX_ONLY": "1"}, clear=False
        ):
            ledger = SQLiteLedger(Path(directory) / "state.db")
            notifier = TelegramNotifier(ledger)

            self.assertTrue(notifier.send("signal:1", "Yeni sinyal", "new_signal"))
            self.assertFalse(notifier.send("signal:1", "Yeni sinyal", "new_signal"))
            rows = DashboardStore(ledger.db_file).query(
                "/api/notifications", {"after_sequence": ["0"], "limit": ["10"]}
            )

            self.assertEqual(len(rows), 1)
            self.assertEqual(rows[0]["event_key"], "signal:1")
            self.assertEqual(rows[0]["notification_kind"], "new_signal")

    def test_notification_cursor_paginates_by_monotonic_sequence_and_acknowledges_prefix(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            created_at = "2026-09-07T12:00:00+00:00"
            with ledger.connection_scope() as connection:
                connection.executemany(
                    "INSERT INTO notification_outbox(event_key,notification_kind,message,created_at) VALUES(?,?,?,?)",
                    [
                        ("event-c", "new_signal", "C", created_at),
                        ("event-a", "new_signal", "A", created_at),
                        ("event-b", "new_signal", "B", created_at),
                    ],
                )
            store = DashboardStore(ledger.db_file)

            first = store.query(
                "/api/notifications", {"after_sequence": ["0"], "limit": ["2"]}
            )
            with ledger.connection_scope() as connection:
                connection.execute(
                    "INSERT INTO notification_outbox(event_key,notification_kind,message,created_at) VALUES(?,?,?,?)",
                    ("event-0", "new_signal", "Geç eklendi", "2026-09-06T12:00:00+00:00"),
                )
            second = store.query(
                "/api/notifications",
                {"after_sequence": [str(first[-1]["outbox_sequence"])], "limit": ["2"]},
            )

            self.assertEqual([row["event_key"] for row in first], ["event-c", "event-a"])
            self.assertEqual([row["event_key"] for row in second], ["event-b", "event-0"])
            self.assertLess(first[0]["outbox_sequence"], first[1]["outbox_sequence"])
            self.assertLess(first[1]["outbox_sequence"], second[0]["outbox_sequence"])
            self.assertLess(second[0]["outbox_sequence"], second[1]["outbox_sequence"])

            self.assertEqual(store.acknowledge_notifications(first[-1]["outbox_sequence"]), 2)
            remaining = store.query(
                "/api/notifications", {"after_sequence": ["0"], "limit": ["10"]}
            )
            self.assertEqual([row["event_key"] for row in remaining], ["event-b", "event-0"])
            self.assertEqual(store.acknowledge_notifications(first[-1]["outbox_sequence"]), 0)

    def test_notification_outbox_migrates_legacy_schema_without_losing_events(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            db = Path(directory) / "state.db"
            created_at = "2026-09-07T12:00:00+00:00"
            with closing(sqlite3.connect(db)) as connection:
                connection.execute(
                    """
                    CREATE TABLE notification_outbox (
                        event_key TEXT PRIMARY KEY,
                        notification_kind TEXT NOT NULL,
                        message TEXT NOT NULL,
                        created_at TEXT NOT NULL
                    )
                    """
                )
                connection.executemany(
                    "INSERT INTO notification_outbox(event_key,notification_kind,message,created_at) VALUES(?,?,?,?)",
                    [
                        ("legacy-c", "new_signal", "C", created_at),
                        ("legacy-a", "new_signal", "A", created_at),
                        ("legacy-b", "new_signal", "B", created_at),
                    ],
                )
                connection.commit()

            ledger = SQLiteLedger(db)
            rows = DashboardStore(db).query(
                "/api/notifications", {"after_sequence": ["0"], "limit": ["10"]}
            )

            self.assertEqual([row["event_key"] for row in rows], ["legacy-a", "legacy-b", "legacy-c"])
            self.assertEqual([row["outbox_sequence"] for row in rows], [1, 2, 3])
            self.assertTrue(ledger.queue_notification("new-event", "new_signal", "Yeni"))
            new_rows = DashboardStore(db).query(
                "/api/notifications", {"after_sequence": ["3"], "limit": ["10"]}
            )
            self.assertEqual([(row["outbox_sequence"], row["event_key"]) for row in new_rows], [(4, "new-event")])

    def test_notification_incident_keeps_one_key_until_recovery(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            first = ledger.notification_incident_event_key(
                "paper_cycle_failure", pd.Timestamp("2026-09-07T08:00:00Z")
            )
            repeated = ledger.notification_incident_event_key(
                "paper_cycle_failure", pd.Timestamp("2026-09-07T12:00:00Z")
            )

            self.assertEqual(first, repeated)
            self.assertTrue(ledger.queue_notification(first, "data_connection_issue", "Güvenli mesaj"))
            self.assertFalse(ledger.queue_notification(repeated, "data_connection_issue", "Güvenli mesaj"))
            self.assertTrue(ledger.resolve_notification_incident("paper_cycle_failure"))
            with ThreadPoolExecutor(max_workers=8) as pool:
                after_recovery = set(pool.map(
                    lambda _: ledger.notification_incident_event_key(
                        "paper_cycle_failure", pd.Timestamp("2026-09-07T16:00:00Z")
                    ),
                    range(16),
                ))
            self.assertEqual(len(after_recovery), 1)
            self.assertNotIn(first, after_recovery)

    def test_saas_outbox_skips_legacy_periodic_summaries(self) -> None:
        with tempfile.TemporaryDirectory() as directory, patch.dict(
            os.environ, {"ALPHEON_NOTIFICATION_OUTBOX_ONLY": "1"}, clear=False
        ):
            bot = PaperTradingBot(
                db_file=Path(directory) / "state.db",
                provider=MarketDataProvider(market_type="perpetual"),
            )
            state = Mock(equity=10_000.0, realized_total=25.0, positions=[], drawdown=0.01)

            bot._notify_legacy_direct_summaries(pd.Timestamp("2026-09-07T12:00:00Z"), state)

            rows = DashboardStore(bot.ledger.db_file).query(
                "/api/notifications", {"after_sequence": ["0"], "limit": ["10"]}
            )
            self.assertEqual(rows, [])

    def test_dashboard_exposes_bounded_multi_asset_candles_and_equity(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            ledger = SQLiteLedger(Path(directory) / "state.db")
            frame = candles("2026-08-01", 12, "1h", base=100.0)
            ledger.save_market_candles({"ETH/USDC": frame})
            with ledger.connection_scope() as connection:
                connection.execute(
                    """
                    INSERT INTO trade_history(
                        position_id,symbol,direction,action,price,qty,net_pnl,fees,funding,
                        timestamp,reason,equity_after
                    ) VALUES('p1','ETHUSDC','LONG','EXIT',110,1,10,1,0,?,'TEST',1009)
                    """,
                    (frame.iloc[-1]["timestamp"].isoformat(),),
                )

            store = DashboardStore(ledger.db_file)
            candle_rows = store.query("/api/candles", {"symbol": ["ETH/USDC"], "limit": ["5"]})
            equity_rows = store.query("/api/equity", {"limit": ["5"]})

            self.assertEqual(len(candle_rows), 5)
            self.assertEqual({row["symbol"] for row in candle_rows}, {"ETHUSDC"})
            self.assertEqual(equity_rows[0]["equity_after"], 1009.0)


if __name__ == "__main__":
    unittest.main()
