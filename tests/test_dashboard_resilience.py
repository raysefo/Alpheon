import json
import sqlite3
from contextlib import closing
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch

import pytest

from dashboard import DashboardStore, EngineSupervisor, ExclusiveThreadingHTTPServer, safe_console_log


def test_server_backlog_covers_parallel_blazor_dashboard_requests() -> None:
    # Dashboard.razor fetches status, performance, universe, signals,
    # positions and trades in one Task.WhenAll burst.
    assert ExclusiveThreadingHTTPServer.request_queue_size >= 6


def test_console_log_ignores_closed_parent_pipe() -> None:
    with patch("builtins.print", side_effect=BrokenPipeError):
        safe_console_log("parent pipe is closed")


def test_console_log_ignores_closed_console_handle() -> None:
    with patch("builtins.print", side_effect=OSError("closed handle")):
        safe_console_log("console handle is closed")


def test_saas_engine_does_not_claim_an_outbox_test_was_sent_to_telegram() -> None:
    with TemporaryDirectory() as directory, patch.dict(
        "os.environ",
        {
            "ALPHEON_NOTIFICATION_OUTBOX_ONLY": "1",
            "ALPHEON_TELEGRAM_BOT_TOKEN": "test-inherited-token",
            "ALPHEON_TELEGRAM_CHAT_ID": "123",
        },
    ):
        root = Path(directory)
        supervisor = EngineSupervisor(root, root / "paper.db", root / "paper.log")

        result = supervisor.test_telegram()

        assert result["succeeded"] is False
        assert "Ayarlar ekranından" in result["message"]
        with closing(sqlite3.connect(root / "paper.db")) as connection:
            assert connection.execute("SELECT COUNT(*) FROM notification_outbox").fetchone()[0] == 0


def test_risk_profile_is_persisted_and_added_to_worker_command() -> None:
    with TemporaryDirectory() as directory:
        root = Path(directory)
        supervisor = EngineSupervisor(root, root / "paper.db", root / "paper.log")

        result = supervisor.set_risk(0.0075)

        assert result["succeeded"] is True
        assert supervisor.risk_per_trade == 0.0075
        assert json.loads(supervisor.settings_file.read_text(encoding="utf-8"))["risk_per_trade"] == 0.0075
        with patch("dashboard.subprocess.Popen") as popen:
            supervisor._spawn_locked()
        command = popen.call_args.args[0]
        assert command[command.index("--risk-per-trade") + 1] == "0.0075"


def test_risk_profile_rejects_values_outside_safe_options() -> None:
    with TemporaryDirectory() as directory:
        root = Path(directory)
        supervisor = EngineSupervisor(root, root / "paper.db", root / "paper.log")
        with pytest.raises(ValueError, match="güvenli profillerden"):
            supervisor.set_risk(0.03)


def test_versioned_deployment_config_is_immutable_and_forwarded_to_worker() -> None:
    with TemporaryDirectory() as directory:
        root = Path(directory)
        config_file = root / "config.json"
        config_file.write_text(json.dumps({"risk_per_trade": 0.015}), encoding="utf-8")
        supervisor = EngineSupervisor(
            root,
            root / "paper.db",
            root / "paper.log",
            config_file=config_file,
        )

        assert supervisor.risk_per_trade == 0.015
        with pytest.raises(ValueError, match="Yeni strateji sürümü"):
            supervisor.set_risk(0.01)

        with patch("dashboard.subprocess.Popen") as popen:
            supervisor._spawn_locked()
        command = popen.call_args.args[0]
        assert command[command.index("--config") + 1] == str(config_file.resolve())
        assert "--risk-per-trade" not in command


def test_execution_intents_are_forward_only_and_exclude_accounting_rows() -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute(
                """CREATE TABLE trade_history(
                    id INTEGER PRIMARY KEY, position_id TEXT, symbol TEXT, direction TEXT,
                    action TEXT, price REAL, qty REAL, timestamp TEXT, reason TEXT,
                    net_pnl REAL, fees REAL, funding REAL)"""
            )
            connection.executemany(
                "INSERT INTO trade_history VALUES(?,?,?,?,?,?,?,?,?,?,?,?)",
                [
                    (1, "p1", "BTCTRY", "LONG", "ENTRY", 100.0, 2.0, "2026-08-31T10:00:00+00:00", "SIGNAL", -0.1, 0.1, 0.0),
                    (2, "p1", "BTCTRY", "LONG", "FUNDING_CORRECTION", 100.0, 2.0, "2026-08-31T10:05:00+00:00", "FUNDING", -0.01, 0.0, -0.01),
                    (3, "p1", "BTCTRY", "LONG", "PARTIAL_TP1", 110.0, 1.0, "2026-08-31T11:00:00+00:00", "TARGET", 9.9, 0.1, 0.0),
                    (4, "p1", "BTCTRY", "LONG", "CLOSE", 120.0, 1.0, "2026-08-31T12:00:00+00:00", "TARGET", 19.9, 0.1, 0.0),
                ],
            )
            connection.commit()

        store = DashboardStore(database)
        all_rows = store.query("/api/execution-intents", {"after_id": ["0"], "limit": ["10"]})
        rows = store.query("/api/execution-intents", {"after_id": ["1"], "limit": ["10"]})
        performance = store.query("/api/performance", {})

        assert [row["id"] for row in all_rows] == [1, 3, 4]
        assert [row["id"] for row in rows] == [3, 4]
        assert [row["action"] for row in rows] == ["PARTIAL_TP1", "CLOSE"]
        assert performance["closed_trades"] == 1


def test_performance_period_is_time_bounded_settlement_aware_and_reports_drawdown() -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute("CREATE TABLE strategy_runs(config TEXT, generated_at TEXT)")
            connection.execute("INSERT INTO strategy_runs VALUES(?,?)", (
                json.dumps({"settlement_asset": "try", "benchmark_symbol": "btc/try"}),
                "2026-09-07T00:00:00+00:00",
            ))
            connection.execute("CREATE TABLE positions(status TEXT)")
            connection.executemany("INSERT INTO positions VALUES(?)", [("OPEN",), ("CLOSED",)])
            connection.execute(
                """CREATE TABLE trade_history(
                    id INTEGER PRIMARY KEY, symbol TEXT, action TEXT, timestamp TEXT,
                    net_pnl REAL, fees REAL, funding REAL, equity_after REAL)"""
            )
            connection.executemany(
                "INSERT INTO trade_history VALUES(?,?,?,?,?,?,?,?)",
                [
                    (1, "ETHTRY", "CLOSE", "2026-09-06T20:00:00+00:00", 999.0, 0.0, 0.0, 1000.0),
                    (2, "ETHTRY", "ENTRY", "2026-09-06T22:00:00+00:00", -2.0, 2.0, 0.0, 990.0),
                    (3, "ETHTRY", "CLOSE", "2026-09-07T10:00:00+00:00", 52.0, 3.0, -1.0, 1050.0),
                    (4, "SOLTRY", "CLOSE", "2026-09-07T20:30:00+00:00", -20.0, 1.0, 0.0, 1029.0),
                    (5, "SOLTRY", "CLOSE", "2026-09-07T22:00:00+00:00", 500.0, 0.0, 0.0, 1529.0),
                ],
            )
            connection.commit()

        result = DashboardStore(database).query(
            "/api/performance-period",
            {"from": ["2026-09-06T21:00:00+00:00"], "to": ["2026-09-07T21:00:00+00:00"]},
        )

        assert result["settlement_asset"] == "TRY"
        assert result["trades"] == 3
        assert result["closed_trades"] == 2
        assert result["net_pnl"] == pytest.approx(30.0)
        assert result["fees"] == pytest.approx(6.0)
        assert result["funding"] == pytest.approx(-1.0)
        assert result["max_drawdown"] == pytest.approx(0.02)
        assert result["open_positions"] == 1
        assert result["symbol_contributions"] == [
            {"symbol": "ETHTRY", "net_pnl": 50.0},
            {"symbol": "SOLTRY", "net_pnl": -20.0},
        ]


@pytest.mark.parametrize(
    "start,end",
    [
        ("2026-09-07T00:00:00", "2026-09-08T00:00:00+00:00"),
        ("2026-09-08T00:00:00+00:00", "2026-09-07T00:00:00+00:00"),
        ("2026-09-01T00:00:00+00:00", "2026-09-10T00:00:00+00:00"),
    ],
)
def test_performance_period_rejects_unsafe_ranges(start: str, end: str) -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute("CREATE TABLE trade_history(id INTEGER PRIMARY KEY, timestamp TEXT)")
            connection.commit()

        with pytest.raises(ValueError):
            DashboardStore(database).query(
                "/api/performance-period", {"from": [start], "to": [end]}
            )


def test_universe_exposes_versioned_non_usdt_benchmark_and_settlement() -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute("CREATE TABLE strategy_runs(config TEXT, generated_at TEXT)")
            connection.execute("CREATE TABLE universe_snapshots(as_of TEXT, symbols TEXT, status TEXT)")
            connection.execute(
                "INSERT INTO strategy_runs VALUES(?,?)",
                (json.dumps({"settlement_asset": "try", "benchmark_symbol": "btc/try"}), "2026-09-01T10:00:00+00:00"),
            )
            connection.execute(
                "INSERT INTO universe_snapshots VALUES(?,?,?)",
                ("2026-09-01T10:05:00+00:00", json.dumps(["ETHTRY", "SOLTRY"]), "READY"),
            )
            connection.commit()

        result = DashboardStore(database).query("/api/universe", {})

        assert result["symbols"] == ["ETHTRY", "SOLTRY"]
        assert result["settlement_asset"] == "TRY"
        assert result["benchmark_symbol"] == "BTCTRY"


def test_engine_does_not_invent_usdt_or_btc_benchmark_without_strategy_config() -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute("CREATE TABLE universe_snapshots(as_of TEXT, symbols TEXT, status TEXT)")
            connection.execute(
                "INSERT INTO universe_snapshots VALUES(?,?,?)",
                ("2026-09-01T10:05:00+00:00", json.dumps(["ETHBTC"]), "READY"),
            )
            connection.commit()

        result = DashboardStore(database).query("/api/universe", {})

        assert result["settlement_asset"] == ""
        assert result["benchmark_symbol"] == ""


def test_open_position_exposes_tp1_and_trailing_state_as_boolean() -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute(
                """CREATE TABLE positions(
                    symbol TEXT, direction TEXT, entry_time TEXT, entry_price REAL,
                    initial_stop REAL, current_stop REAL, tp1_price REAL,
                    favorable_price REAL, tp1_hit INTEGER, remaining_qty REAL, status TEXT)"""
            )
            connection.execute(
                "INSERT INTO positions VALUES(?,?,?,?,?,?,?,?,?,?,?)",
                ("ETHTRY", "LONG", "2026-09-01T10:00:00+00:00", 100.0, 95.0, 103.0, 105.0, 108.0, 1, 0.5, "OPEN"),
            )
            connection.commit()

        result = DashboardStore(database).query("/api/positions", {})

        assert result[0]["tp1_price"] == 105.0
        assert result[0]["current_stop"] == 103.0
        assert result[0]["tp1_hit"] is True


def test_candle_endpoint_supports_windowed_history_beyond_legacy_five_hundred_limit() -> None:
    with TemporaryDirectory() as directory:
        database = Path(directory) / "paper.db"
        with closing(sqlite3.connect(database)) as connection:
            connection.execute(
                """CREATE TABLE market_candles(
                    symbol TEXT, timestamp TEXT, open REAL, high REAL, low REAL, close REAL, volume REAL)"""
            )
            connection.executemany(
                "INSERT INTO market_candles VALUES(?,?,?,?,?,?,?)",
                [
                    ("ETHUSDC", f"2026-01-{1 + index // 24:02d}T{index % 24:02d}:00:00+00:00", 100, 101, 99, 100.5, 10)
                    for index in range(600)
                ],
            )
            connection.commit()

        result = DashboardStore(database).query("/api/candles", {"symbol": ["ETHUSDC"], "limit": ["600"]})

        assert len(result) == 600
