"""Bounded HTTP + SQLite E2E for the actual read-only risk endpoint; no exchange orders."""
from __future__ import annotations
import argparse
import hashlib
import json
import os
import sqlite3
import sys
import tempfile
import threading
from contextlib import closing
from datetime import datetime, timezone, timedelta
from http.server import ThreadingHTTPServer
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request, urlopen

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from dashboard import DashboardStore, make_handler


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    checks = []
    with tempfile.TemporaryDirectory(prefix="alpheon-risk-http-") as directory:
        path = Path(directory) / "fixture.db"
        now = datetime.now(timezone.utc)
        latest_open = now.replace(minute=0, second=0, microsecond=0) - timedelta(hours=1)
        with closing(sqlite3.connect(path)) as db, db:
            db.executescript("""
                CREATE TABLE wallet(id INTEGER PRIMARY KEY,equity REAL,updated_at TEXT);
                CREATE TABLE bot_heartbeat(id INTEGER PRIMARY KEY,updated_at TEXT);
                CREATE TABLE strategy_runs(generated_at TEXT,config TEXT);
                CREATE TABLE positions(position_id TEXT PRIMARY KEY,symbol TEXT,direction TEXT,remaining_qty REAL,entry_price REAL,current_stop REAL,status TEXT);
                CREATE TABLE market_candles(symbol TEXT,timestamp TEXT,close REAL,PRIMARY KEY(symbol,timestamp));
            """)
            db.execute("INSERT INTO wallet VALUES(1,10000,?)", (now.isoformat(),))
            db.execute("INSERT INTO bot_heartbeat VALUES(1,?)", (now.isoformat(),))
            db.execute("INSERT INTO strategy_runs VALUES(?,?)", (now.isoformat(), json.dumps({"settlement_asset": "USDT", "signal_timeframe": "1h"})))
            db.executemany("INSERT INTO positions VALUES(?,?,?,?,?,?,?)", [("long", "BTCUSDT", "LONG", .1,62000,60000,"OPEN"), ("short","ETHUSDT","SHORT",2,2600,2800,"OPEN"), ("closed","SOLUSDT","LONG",20,130,120,"CLOSED")])
            for symbol, price in [("BTCUSDT",60000), ("ETHUSDT",2500)]:
                db.executemany("INSERT INTO market_candles VALUES(?,?,?)", [(symbol,(latest_open-timedelta(hours=50-i)).isoformat(),price+i) for i in range(51)])
                db.execute("INSERT INTO market_candles VALUES(?,?,?)", (symbol,(latest_open+timedelta(hours=1)).isoformat(),999999))
        key="isolated-portfolio-fixture-key-only"; workspace="isolated-fixture"
        server=ThreadingHTTPServer(("127.0.0.1",0),make_handler(DashboardStore(path),key,None,workspace))
        thread=threading.Thread(target=server.serve_forever,daemon=True); thread.start()
        def request(days=30,headers=None):
            req=Request(f"http://127.0.0.1:{server.server_port}/internal/v1/risk-evidence?days={days}",headers=headers if headers is not None else {"X-Alpheon-Internal-Key":key,"X-Alpheon-Workspace-Id":workspace})
            try:
                with urlopen(req,timeout=5) as response: return response.status,json.load(response)
            except HTTPError as error: return error.code,json.load(error)
        def check(name,passed,**detail):
            assert passed,name
            checks.append({"scenario":name,"passed":True,**detail})
        try:
            before=hashlib.sha256(path.read_bytes()).hexdigest()
            status,body=request()
            check("real-readonly-http-sqlite-open-position-snapshot",status==200 and len(body["positions"])==2 and body["equity"]==10000,evidence=body)
            check("closed-price-only-in-progress-candle-excluded",body["positions"][0]["mark_price"]==60050 and body["positions"][1]["mark_price"]==2550 and all(len(m["prices"])==51 for m in body["markets"]))
            check("readonly-database-hash-preserved",before==hashlib.sha256(path.read_bytes()).hexdigest())
            check("ledger-identity-does-not-expose-path",body["ledger_id"]==hashlib.sha256(os.path.normcase(str(path.resolve())).encode()).hexdigest() and str(path) not in json.dumps(body))
            check("unauthorized-internal-key",request(headers={})[0]==401)
            check("foreign-workspace",request(headers={"X-Alpheon-Internal-Key":key,"X-Alpheon-Workspace-Id":"other"})[0]==403)
            check("lookback-bound",request(days=7)[0]==503)
            with closing(sqlite3.connect(path)) as db,db: db.execute("UPDATE wallet SET updated_at=?",((now-timedelta(hours=6)).isoformat(),))
            status,old=request(); check("wallet-age-not-hidden-by-fresh-heartbeat",status==200 and datetime.fromisoformat(old["observed_at"])==now-timedelta(hours=6))
            with closing(sqlite3.connect(path)) as db,db:
                db.execute("UPDATE wallet SET updated_at=?",(now.isoformat(),)); db.execute("DELETE FROM market_candles WHERE symbol='BTCUSDT'")
            check("missing-mark-is-null-not-zero",request()[1]["positions"][0]["mark_price"] is None)
            with closing(sqlite3.connect(path)) as db,db: db.execute("UPDATE positions SET remaining_qty=-1 WHERE position_id='long'")
            check("invalid-position-rejected",request()[0]==503)
        finally:
            server.shutdown(); server.server_close(); thread.join(timeout=5)
    args.output.parent.mkdir(parents=True,exist_ok=True)
    args.output.write_text(json.dumps({"passed":len(checks),"checks":checks},ensure_ascii=False,indent=2),encoding="utf-8")
    print(f"PASS: {len(checks)} HTTP/SQLite risk checks; artifact: {args.output}")


if __name__=="__main__": main()
