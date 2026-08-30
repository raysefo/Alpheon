"""Report evidence gates before testnet or real-money work is considered."""

from __future__ import annotations

import argparse
import json
import sqlite3
import sys
from contextlib import closing
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


def _table_exists(connection: sqlite3.Connection, table: str) -> bool:
    return connection.execute(
        "SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (table,)
    ).fetchone() is not None


def evaluate_readiness(db_file: str | Path, *, now: datetime | None = None) -> dict[str, Any]:
    path = Path(db_file).resolve()
    current = now or datetime.now(timezone.utc)
    if not path.is_file():
        return _readiness_result(current, None, 0, 0, database_status="MISSING")
    with closing(sqlite3.connect(f"file:{path.as_posix()}?mode=ro", uri=True)) as connection:
        first_row = (
            connection.execute("SELECT MIN(generated_at) FROM strategy_runs WHERE mode LIKE '%paper%'").fetchone()
            if _table_exists(connection, "strategy_runs")
            else None
        )
        first_started = datetime.fromisoformat(first_row[0]) if first_row and first_row[0] else None
        closed_trades = (
            int(connection.execute("SELECT COUNT(*) FROM positions WHERE status='CLOSED'").fetchone()[0])
            if _table_exists(connection, "positions")
            else 0
        )
        errors = (
            int(connection.execute("SELECT COUNT(*) FROM bot_heartbeat WHERE status='ERROR'").fetchone()[0])
            if _table_exists(connection, "bot_heartbeat")
            else 0
        )
    return _readiness_result(current, first_started, closed_trades, errors, database_status="READY")


def _readiness_result(
    current: datetime,
    first_started: datetime | None,
    closed_trades: int,
    errors: int,
    *,
    database_status: str,
) -> dict[str, Any]:
    calendar_days = (current - first_started).days if first_started else 0
    paper_gate = calendar_days >= 90 and closed_trades >= 30
    return {
        "database_status": database_status,
        "paper": {
            "started_at": None if first_started is None else first_started.isoformat(),
            "calendar_days": calendar_days,
            "closed_trades": closed_trades,
            "required_days": 90,
            "required_closed_trades": 30,
            "passed": paper_gate,
            "heartbeat_error_rows": errors,
        },
        "testnet": {
            "required_days": 14,
            "implemented": False,
            "passed": False,
            "reason": "Testnet gateway paper kapısı geçilmeden etkinleştirilmez.",
        },
        "live": {
            "enabled": False,
            "passed": False,
            "micro_cap_usdt": 100,
            "reason": "Canlı executor bu sürümde bilinçli olarak yoktur; ayrıca açık kullanıcı onayı gerekir.",
        },
    }


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description="Alpheon paper/testnet/canlı hazırlık kapıları")
    parser.add_argument("--db", default="trade_state.db")
    args = parser.parse_args()
    print(json.dumps(evaluate_readiness(args.db), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
