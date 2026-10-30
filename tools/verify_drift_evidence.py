"""Short, isolated HTTP/SQLite E2E for the production drift evidence endpoint.

Run: python tools/verify_drift_evidence.py --output .playwright-mcp/drift-python-results.json
No exchange, workers or real database. Scenarios are specified in docs/product/DRIFT-AND-TRAINING-DEMO-SCENARIOS-2026-10-11.md.
"""
from __future__ import annotations

import argparse
import json
import sqlite3
import sys
import tempfile
import threading
from contextlib import closing
from http.server import ThreadingHTTPServer
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from dashboard import DashboardStore, make_handler


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    checks = []
    with tempfile.TemporaryDirectory(prefix="alpheon-drift-http-") as directory:
        db_path = Path(directory) / "fixture.db"
        with closing(sqlite3.connect(db_path)) as db, db:
            db.executescript("""
                CREATE TABLE trade_history(id INTEGER PRIMARY KEY,position_id TEXT,symbol TEXT,action TEXT,net_pnl REAL,fees REAL,funding REAL,timestamp TEXT);
                CREATE TABLE wallet(id INTEGER PRIMARY KEY,initial_capital REAL);
                CREATE TABLE bot_heartbeat(id INTEGER PRIMARY KEY,updated_at TEXT);
                CREATE TABLE strategy_runs(generated_at TEXT,config TEXT);
                INSERT INTO wallet VALUES(1,100000);
                INSERT INTO bot_heartbeat VALUES(1,'2026-10-01T00:00:00+00:00');
                INSERT INTO strategy_runs VALUES('2026-09-01T00:00:00+00:00','{"settlement_asset":"TRY","benchmark_symbol":"BTCTRY"}');
            """)
            rows = [
                (1, "p1", "BTCTRY", "ENTRY", -10, 10, 0, "2026-09-02T00:00:00+00:00"),
                (2, "p1", "BTCTRY", "PARTIAL_TP1", 50, 5, 0, "2026-09-02T02:00:00+00:00"),
                (3, "p1", "BTCTRY", "FUNDING", -6, 0, 6, "2026-09-02T03:00:00+00:00"),
                (4, "p1", "BTCTRY", "FUNDING_CORRECTION", 2, 0, -2, "2026-09-02T04:00:00+00:00"),
                (5, "p1", "BTCTRY", "CLOSE", 70, 10, 4, "2026-09-03T00:00:00+00:00"),
                (6, "before", "ETHTRY", "ENTRY", -10, 10, 0, "2026-08-31T00:00:00+00:00"),
                (7, "before", "ETHTRY", "CLOSE", 999, 10, 0, "2026-09-03T00:00:00+00:00"),
                (8, "open", "SOLTRY", "ENTRY", -10, 10, 0, "2026-09-02T00:00:00+00:00"),
                (9, "boundary", "SOLTRY", "ENTRY", -10, 10, 0, "2026-09-29T00:00:00+00:00"),
                (10, "boundary", "SOLTRY", "CLOSE", 300, 10, 0, "2026-10-01T00:00:00+00:00"),
            ]
            db.executemany("INSERT INTO trade_history VALUES(?,?,?,?,?,?,?,?)", rows)
        key = "isolated-drift-e2e-fixture-key"
        workspace = "isolated-fixture"
        server = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(DashboardStore(db_path), key, None, workspace))
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        query = {"from": "2026-09-01T00:00:00+00:00", "to": "2026-10-01T00:00:00+00:00"}

        def request(*, headers=None, params=None):
            req = Request(f"http://127.0.0.1:{server.server_port}/internal/v1/drift-evidence?" + urlencode(params or query),
                headers=headers if headers is not None else {"X-Alpheon-Internal-Key": key, "X-Alpheon-Workspace-Id": workspace})
            try:
                with urlopen(req, timeout=5) as response:
                    return response.status, json.load(response)
            except HTTPError as error:
                return error.code, json.load(error)

        def check(name, passed, **detail):
            assert passed, name
            checks.append({"scenario": name, "passed": True, **detail})

        try:
            status, body = request()
            trade = body["trades"][0]
            check("full-lifecycle-funding-correction-no-close-double-count", status == 200 and len(body["trades"]) == 1
                and trade["net_pnl"] == 106 and trade["fees"] == 25 and trade["funding"] == 4, evidence=body)
            check("entry-cut-open-and-end-exclusive", body["excluded_positions"] == 3)
            check("unauthorized-key", request(headers={})[0] == 401)
            check("foreign-workspace", request(headers={"X-Alpheon-Internal-Key": key, "X-Alpheon-Workspace-Id": "other"})[0] == 403)
            check("timezone-required", request(params={**query, "from": "2026-09-01T00:00:00"})[0] == 503)
            check("no-coverage", request(params={**query, "to": "2026-10-02T00:00:00+00:00"})[0] == 503)
            with closing(sqlite3.connect(db_path)) as db, db:
                db.execute("INSERT INTO trade_history VALUES(11,'missing','BTCTRY','CLOSE',100,1,0,'2026-09-05T00:00:00+00:00')")
            check("missing-entry-blocked", request()[0] == 503)
            with closing(sqlite3.connect(db_path)) as db, db:
                db.execute("DELETE FROM trade_history WHERE id=11")
                rows = []
                for i in range(501):
                    rows.extend([(20 + i * 2, f"extra{i}", "ETHTRY", "ENTRY", -1, 1, 0, "2026-09-04T00:00:00+00:00"),
                        (21 + i * 2, f"extra{i}", "ETHTRY", "CLOSE", 3, 1, 0, "2026-09-05T00:00:00+00:00")])
                db.executemany("INSERT INTO trade_history VALUES(?,?,?,?,?,?,?,?)", rows)
            status, body = request()
            check("complete-evidence-beyond-500-tail", status == 200 and len(body["trades"]) == 502, closed_positions=len(body["trades"]))
            with closing(sqlite3.connect(db_path)) as db, db:
                db.execute("UPDATE trade_history SET action='UNKNOWN' WHERE id=1")
            check("unknown-event-blocked", request()[0] == 503)
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=5)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps({"checks": checks, "passed": len(checks)}, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"PASS: {len(checks)} isolated HTTP/SQLite checks; artifact: {args.output}")


if __name__ == "__main__":
    main()
