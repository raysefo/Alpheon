"""Dependency-free, localhost-only, read-only Alpheon operations dashboard."""

from __future__ import annotations

import argparse
import json
import mimetypes
import os
import secrets
import socket
import sqlite3
import subprocess
import sys
import threading
import time
from contextlib import closing
from datetime import datetime, timezone
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlparse

from readiness import evaluate_readiness


WEB_ROOT = Path(__file__).resolve().parent / "web"
PAGE_ROUTES = {
    "/": "landing.html",
    "/giris": "auth.html",
    "/kayit": "auth.html",
    "/fiyatlandirma": "pricing.html",
    "/uygulama": "app.html",
    "/uygulama/baslangic": "app.html",
    "/uygulama/strateji": "app.html",
    "/uygulama/islemler": "app.html",
    "/uygulama/raporlar": "app.html",
    "/uygulama/bildirimler": "app.html",
    "/uygulama/abonelik": "app.html",
    "/uygulama/ayarlar": "app.html",
}


def safe_console_log(message: str) -> None:
    """Keep the API alive if its parent process closes redirected stdio pipes."""
    try:
        print(message)
    except (BrokenPipeError, OSError):
        pass


HTML = r"""<!doctype html>
<html lang="tr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Alpheon Operasyon Paneli</title>
<style>
:root{color-scheme:dark;--bg:#07111f;--panel:#0d1b2d;--line:#203653;--text:#ecf4ff;--muted:#94a9c4;--good:#42d392;--warn:#ffc857;--bad:#ff6b7a;--accent:#57a8ff}
*{box-sizing:border-box}body{margin:0;background:radial-gradient(circle at top,#102a49 0,var(--bg) 34rem);color:var(--text);font:1rem/1.5 system-ui,-apple-system,"Segoe UI",sans-serif}
main{width:100%;max-width:90rem;margin:auto;padding:1rem}.top{display:flex;flex-direction:column;gap:.75rem;margin:1rem 0 1.5rem}.eyebrow{color:var(--accent);font-weight:700;letter-spacing:.08em;text-transform:uppercase;font-size:.875rem}h1{margin:0;font-size:clamp(2rem,7vw,3.5rem);line-height:1.05}.sub{color:var(--muted);max-width:65ch;margin:0}.grid{display:grid;grid-template-columns:1fr;gap:1rem}.card{background:color-mix(in srgb,var(--panel) 92%,transparent);border:1px solid var(--line);border-radius:1rem;padding:1rem;box-shadow:0 1rem 2.5rem #0004;min-width:0}.metric{font-size:clamp(1.5rem,6vw,2.25rem);font-weight:750}.label,.muted{color:var(--muted);font-size:.875rem}.good{color:var(--good)}.warn{color:var(--warn)}.bad{color:var(--bad)}section{margin-top:1rem}h2{font-size:1.125rem;margin:0 0 .75rem}.table-wrap{overflow:auto;max-width:100%}table{width:100%;border-collapse:collapse;min-width:42rem}th,td{text-align:left;padding:.75rem;border-bottom:1px solid var(--line);white-space:nowrap}th{color:var(--muted);font-size:.8rem;text-transform:uppercase}.chips{display:flex;gap:.5rem;flex-wrap:wrap}.chip{border:1px solid var(--line);background:#122743;border-radius:999px;padding:.35rem .7rem;font-size:.875rem}button{min-height:44px;padding:.65rem 1rem;border:1px solid var(--line);border-radius:.75rem;background:#17365d;color:var(--text);font:inherit;cursor:pointer}button:hover{background:#214b7e}.split{display:grid;grid-template-columns:1fr;gap:1rem}.empty{color:var(--muted);padding:1rem 0}
@media (min-width:768px){main{padding:1.5rem}.top{flex-direction:row;justify-content:space-between;align-items:end}.grid{grid-template-columns:repeat(2,minmax(0,1fr))}.card{padding:1.25rem}.split{grid-template-columns:repeat(2,minmax(0,1fr))}}
@media (min-width:1024px){.grid{grid-template-columns:repeat(4,minmax(0,1fr))}}
</style></head><body><main>
<header class="top"><div><div class="eyebrow">Paper trading kontrol merkezi</div><h1>Alpheon</h1><p class="sub">Bot sağlığı, sinyal engelleri ve maliyet sonrası portföy durumu. Panel yalnızca bu bilgisayardan okunur.</p></div><button id="refresh">Yenile</button></header>
<div class="grid" id="metrics"></div>
<div class="split"><section class="card"><h2>Güncel coin evreni</h2><div class="chips" id="universe"></div></section><section class="card"><h2>Sinyal hunisi</h2><div id="funnel"></div></section></div>
<section class="card"><h2>Açık pozisyonlar</h2><div class="table-wrap" id="positions"></div></section>
<section class="card"><h2>Son sinyal değerlendirmeleri</h2><div class="table-wrap" id="signals"></div></section>
<section class="card"><h2>İşlem geçmişi</h2><div class="table-wrap" id="trades"></div></section>
<p class="muted" id="updated"></p>
</main><script>
const esc=v=>String(v??'-').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const n=(v,d=2)=>Number(v??0).toFixed(d); const pct=v=>n(Number(v??0)*100)+'%';
function table(rows,cols){if(!rows.length)return '<div class="empty">Kayıt yok.</div>';return '<table><thead><tr>'+cols.map(c=>'<th>'+esc(c[0])+'</th>').join('')+'</tr></thead><tbody>'+rows.map(r=>'<tr>'+cols.map(c=>'<td>'+esc(c[1](r))+'</td>').join('')+'</tr>').join('')+'</tbody></table>'}
async function get(path){const r=await fetch(path,{cache:'no-store'});if(!r.ok)throw new Error(await r.text());return r.json()}
async function load(){try{const [s,u,g,p,t,perf]=await Promise.all(['/api/status','/api/universe','/api/signals?limit=80','/api/positions','/api/trades?limit=80','/api/performance'].map(get));
 const hb=s.heartbeat||{},w=s.wallet||{};const age=hb.age_seconds;const cls=hb.status==='HEALTHY'&&age<180?'good':age>600?'bad':'warn';
 document.querySelector('#metrics').innerHTML=[['Bot durumu',hb.status||'KAYIT YOK',cls],['Equity',n(w.equity)+' USDT',''],['Net PnL',n(perf.net_pnl)+' USDT',perf.net_pnl>=0?'good':'bad'],['Drawdown',pct(w.drawdown),'warn']].map(x=>`<div class="card"><div class="label">${x[0]}</div><div class="metric ${x[2]}">${esc(x[1])}</div></div>`).join('');
 document.querySelector('#universe').innerHTML=(u.symbols||[]).map(x=>`<span class="chip">${esc(x)}</span>`).join('')||'<div class="empty">Evren snapshotı yok.</div>';
 const counts={};g.forEach(x=>(x.reasons||['GEÇTİ']).forEach(y=>counts[y]=(counts[y]||0)+1));document.querySelector('#funnel').innerHTML=Object.entries(counts).sort((a,b)=>b[1]-a[1]).map(x=>`<div>${esc(x[0])}: <b>${x[1]}</b></div>`).join('')||'<div class="empty">Değerlendirme yok.</div>';
 document.querySelector('#positions').innerHTML=table(p,[['Coin',r=>r.symbol],['Yön',r=>r.direction],['Giriş',r=>n(r.entry_price,6)],['Stop',r=>n(r.current_stop,6)],['Miktar',r=>n(r.remaining_qty,6)]]);
 document.querySelector('#signals').innerHTML=table(g,[['Zaman',r=>r.timestamp],['Coin',r=>r.symbol],['Sonuç',r=>r.passed?'GEÇTİ':'BEKLİYOR'],['Neden',r=>(r.reasons||[]).join(', ')],['Skor',r=>r.score]]);
 document.querySelector('#trades').innerHTML=table(t,[['Zaman',r=>r.timestamp],['Coin',r=>r.symbol],['İşlem',r=>r.action],['Yön',r=>r.direction],['Net',r=>n(r.net_pnl)],['Neden',r=>r.reason]]);
 document.querySelector('#updated').textContent='Son yenileme: '+new Date().toLocaleString('tr-TR');
 }catch(e){document.querySelector('#metrics').innerHTML=`<div class="card bad">Panel verisi okunamadı: ${esc(e.message)}</div>`}}
document.querySelector('#refresh').addEventListener('click',load);load();setInterval(load,30000);
</script></body></html>"""


class DashboardStore:
    def __init__(self, db_file: str | Path) -> None:
        self.db_file = Path(db_file).resolve()

    def connect(self) -> sqlite3.Connection:
        if not self.db_file.exists():
            raise FileNotFoundError(self.db_file)
        connection = sqlite3.connect(f"file:{self.db_file.as_posix()}?mode=ro", uri=True, timeout=5.0)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA query_only=ON")
        return connection

    @staticmethod
    def _rows(connection: sqlite3.Connection, sql: str, args: tuple[Any, ...] = ()) -> list[dict[str, Any]]:
        return [dict(row) for row in connection.execute(sql, args).fetchall()]

    @staticmethod
    def _table_exists(connection: sqlite3.Connection, table: str) -> bool:
        return connection.execute(
            "SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (table,)
        ).fetchone() is not None

    def latest_strategy_comparison(self) -> dict[str, Any]:
        latest_file = Path(__file__).resolve().parent / "reports" / "strategy_comparison" / "latest.json"
        if not latest_file.is_file():
            return {"available": False, "status": "Henüz aynı-kesit strateji karşılaştırması yok."}
        latest = json.loads(latest_file.read_text(encoding="utf-8"))
        comparison_file = Path(str(latest["path"])) / "comparison.json"
        if not comparison_file.is_file():
            return {"available": False, "status": "Karşılaştırma özeti bulunamadı."}
        return {"available": True, **json.loads(comparison_file.read_text(encoding="utf-8"))}

    def query(self, endpoint: str, params: dict[str, list[str]]) -> Any:
        limit = min(500, max(1, int(params.get("limit", ["100"])[0])))
        with closing(self.connect()) as connection:
            if endpoint == "/api/status":
                heartbeat = self._rows(connection, "SELECT * FROM bot_heartbeat WHERE id=1") if self._table_exists(connection, "bot_heartbeat") else []
                wallet = self._rows(connection, "SELECT * FROM wallet WHERE id=1") if self._table_exists(connection, "wallet") else []
                hb = heartbeat[0] if heartbeat else None
                if hb:
                    updated = datetime.fromisoformat(hb["updated_at"])
                    hb["age_seconds"] = max(0.0, (datetime.now(timezone.utc) - updated).total_seconds())
                w = wallet[0] if wallet else None
                if w:
                    initial = float(w.get("initial_capital") or 0)
                    equity = float(w.get("equity") or w.get("cash") or 0)
                    w["equity"] = equity
                    w["drawdown"] = max(0.0, (initial - equity) / initial) if initial else 0.0
                return {"heartbeat": hb, "wallet": w}
            if endpoint == "/api/universe":
                if not self._table_exists(connection, "universe_snapshots"):
                    return {"symbols": [], "status": "Bot yeni sürümle henüz başlatılmadı."}
                rows = self._rows(connection, "SELECT * FROM universe_snapshots ORDER BY as_of DESC LIMIT 1")
                if not rows:
                    return {"symbols": []}
                rows[0]["symbols"] = json.loads(rows[0]["symbols"])
                return rows[0]
            if endpoint == "/api/signals":
                if not self._table_exists(connection, "signal_evaluations"):
                    return []
                rows = self._rows(connection, "SELECT * FROM signal_evaluations ORDER BY timestamp DESC,id DESC LIMIT ?", (limit,))
                for row in rows:
                    row["passed"] = bool(row["passed"])
                    row["reasons"] = json.loads(row["reasons"])
                    row["metrics"] = json.loads(row["metrics"])
                return rows
            if endpoint == "/api/positions":
                if not self._table_exists(connection, "positions"):
                    return []
                return self._rows(connection, "SELECT * FROM positions WHERE status='OPEN' ORDER BY entry_time DESC")
            if endpoint == "/api/trades":
                if not self._table_exists(connection, "trade_history"):
                    return []
                return self._rows(connection, "SELECT * FROM trade_history ORDER BY timestamp DESC,id DESC LIMIT ?", (limit,))
            if endpoint == "/api/performance":
                if not self._table_exists(connection, "trade_history"):
                    return {"trades": 0, "net_pnl": 0.0, "fees": 0.0, "funding": 0.0, "latest_run": None}
                row = connection.execute(
                    "SELECT COUNT(*) trades,COALESCE(SUM(net_pnl),0) net_pnl,COALESCE(SUM(fees),0) fees,COALESCE(SUM(funding),0) funding FROM trade_history"
                ).fetchone()
                latest = self._rows(connection, "SELECT * FROM strategy_runs ORDER BY generated_at DESC LIMIT 1") if self._table_exists(connection, "strategy_runs") else []
                return {**dict(row), "latest_run": latest[0] if latest else None}
        raise KeyError(endpoint)


class EngineSupervisor:
    """Owns one paper worker process; never enables a live execution gateway."""

    def __init__(self, root: Path, db_file: Path, log_file: Path, restart_delay: int = 15) -> None:
        self.root = root.resolve()
        self.db_file = db_file.resolve()
        self.log_file = log_file.resolve()
        self.restart_delay = max(3, restart_delay)
        self._process: subprocess.Popen[str] | None = None
        self._stop_requested = threading.Event()
        self._lock = threading.Lock()
        self._monitor: threading.Thread | None = None

    @property
    def state(self) -> str:
        with self._lock:
            if self._process is None:
                return "stopped"
            return "healthy" if self._process.poll() is None else "offline"

    def start(self) -> dict[str, Any]:
        with self._lock:
            if self._process is not None and self._process.poll() is None:
                return {"succeeded": True, "message": "Paper motoru zaten çalışıyor.", "state": "healthy"}
            self._stop_requested.clear()
            self._spawn_locked()
            if self._monitor is None or not self._monitor.is_alive():
                self._monitor = threading.Thread(target=self._monitor_loop, name="alpheon-worker-monitor", daemon=True)
                self._monitor.start()
        return {"succeeded": True, "message": "Paper motoru başlatıldı.", "state": "starting"}

    def stop(self) -> dict[str, Any]:
        self._stop_requested.set()
        with self._lock:
            process = self._process
            if process is not None and process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    process.kill()
            self._process = None
        return {"succeeded": True, "message": "Paper motoru durduruldu.", "state": "stopped"}

    def restart(self) -> dict[str, Any]:
        self.stop()
        return self.start()

    def _spawn_locked(self) -> None:
        command = [
            sys.executable, str(self.root / "bot_dry_run.py"),
            "--db", str(self.db_file), "--log", str(self.log_file),
            "--timeframe", "1h", "--regime-timeframe", "4h",
        ]
        self._process = subprocess.Popen(command, cwd=self.root, text=True)

    def _monitor_loop(self) -> None:
        while not self._stop_requested.is_set():
            with self._lock:
                process = self._process
            if process is not None and process.poll() is not None and not self._stop_requested.is_set():
                time.sleep(self.restart_delay)
                with self._lock:
                    if not self._stop_requested.is_set():
                        self._spawn_locked()
            time.sleep(1)


class ExclusiveThreadingHTTPServer(ThreadingHTTPServer):
    """Prevent a second dashboard process from sharing the port on Windows."""

    allow_reuse_address = False

    def server_bind(self) -> None:
        if hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()


def make_handler(store: DashboardStore, api_key: str, supervisor: EngineSupervisor | None = None) -> type[BaseHTTPRequestHandler]:
    class Handler(BaseHTTPRequestHandler):
        def _authorized(self) -> bool:
            supplied = self.headers.get("X-Alpheon-Internal-Key", "")
            if supplied and secrets.compare_digest(supplied, api_key):
                return True
            body = json.dumps({"error": "Dahili servis anahtarı geçersiz."}, ensure_ascii=False).encode("utf-8")
            self.send_response(HTTPStatus.UNAUTHORIZED)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
            return False

        def do_GET(self) -> None:  # noqa: N802
            parsed = urlparse(self.path)
            if not parsed.path.startswith("/internal/v1/") or not self._authorized():
                if not parsed.path.startswith("/internal/v1/"):
                    self.send_error(HTTPStatus.NOT_FOUND)
                return
            try:
                internal_path = parsed.path.removeprefix("/internal/v1")
                if internal_path == "/strategy-comparison":
                    body = json.dumps(store.latest_strategy_comparison(), ensure_ascii=False, default=str).encode("utf-8")
                    content_type = "application/json; charset=utf-8"
                elif internal_path == "/readiness":
                    body = json.dumps(evaluate_readiness(store.db_file), ensure_ascii=False, default=str).encode("utf-8")
                    content_type = "application/json; charset=utf-8"
                elif internal_path in {"/status", "/universe", "/signals", "/positions", "/trades", "/performance"}:
                    payload = store.query("/api" + internal_path, parse_qs(parsed.query))
                    body = json.dumps(payload, ensure_ascii=False, default=str).encode("utf-8")
                    content_type = "application/json; charset=utf-8"
                else:
                    self.send_error(HTTPStatus.NOT_FOUND)
                    return
                self.send_response(HTTPStatus.OK)
                self.send_header("Content-Type", content_type)
                self.send_header("Cache-Control", "no-store")
                self.send_header("X-Content-Type-Options", "nosniff")
                self.send_header("Referrer-Policy", "same-origin")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)
            except (FileNotFoundError, sqlite3.Error, KeyError, ValueError) as error:
                body = json.dumps({"error": str(error)}, ensure_ascii=False).encode("utf-8")
                self.send_response(HTTPStatus.SERVICE_UNAVAILABLE)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

        def do_POST(self) -> None:  # noqa: N802
            parsed = urlparse(self.path)
            if not parsed.path.startswith("/internal/v1/engine/") or not self._authorized():
                if not parsed.path.startswith("/internal/v1/engine/"):
                    self.send_error(HTTPStatus.NOT_FOUND)
                return
            command = parsed.path.rsplit("/", 1)[-1]
            if supervisor is None:
                payload = {"succeeded": False, "message": "Worker supervisor etkin değil.", "state": "offline"}
                status = HTTPStatus.SERVICE_UNAVAILABLE
            elif command == "start":
                payload, status = supervisor.start(), HTTPStatus.OK
            elif command == "stop":
                payload, status = supervisor.stop(), HTTPStatus.OK
            elif command == "restart":
                payload, status = supervisor.restart(), HTTPStatus.OK
            else:
                payload = {"succeeded": False, "message": "Geçersiz motor komutu.", "state": supervisor.state}
                status = HTTPStatus.NOT_FOUND
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        def log_message(self, fmt: str, *args: Any) -> None:
            safe_console_log(f"[dashboard] {self.address_string()} {fmt % args}")

    return Handler


def main() -> None:
    parser = argparse.ArgumentParser(description="Alpheon dahili paper motor API'si")
    parser.add_argument("--db", default="trade_state.db", help="Salt-okunur paper SQLite yolu")
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--log", default="paper_bot.log")
    parser.add_argument("--supervise", action="store_true", help="Paper worker sürecini de yönet")
    parser.add_argument("--restart-delay", type=int, default=15)
    args = parser.parse_args()
    api_key = os.environ.get("ALPHEON_INTERNAL_API_KEY", "").strip()
    if len(api_key) < 24:
        raise SystemExit("ALPHEON_INTERNAL_API_KEY en az 24 karakter olarak tanımlanmalıdır.")
    root = Path(__file__).resolve().parent
    supervisor = EngineSupervisor(root, Path(args.db), Path(args.log), args.restart_delay) if args.supervise else None
    server = ExclusiveThreadingHTTPServer(("127.0.0.1", args.port), make_handler(DashboardStore(args.db), api_key, supervisor))
    if supervisor is not None:
        supervisor.start()
    safe_console_log(f"Alpheon internal API: http://127.0.0.1:{args.port}/internal/v1 | DB={Path(args.db).resolve()}")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        if supervisor is not None:
            supervisor.stop()
        server.server_close()


if __name__ == "__main__":
    main()
