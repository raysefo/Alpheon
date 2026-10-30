"""Dependency-free, localhost-only, read-only Alpheon operations dashboard."""

from __future__ import annotations

import argparse
import hashlib
import json
import math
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
from datetime import datetime, timezone, timedelta
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlparse

from alpheon_core import SQLiteLedger, normalize_asset, normalize_exchange_symbol
from alpheon_operations import TelegramNotifier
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
 const settlement=String(perf.settlement_asset||w.settlement_asset||'—').toUpperCase();
 document.querySelector('#metrics').innerHTML=[['Bot durumu',hb.status||'KAYIT YOK',cls],['Equity',n(w.equity)+' '+settlement,''],['Net PnL',n(perf.net_pnl)+' '+settlement,perf.net_pnl>=0?'good':'bad'],['Drawdown',pct(w.drawdown),'warn']].map(x=>`<div class="card"><div class="label">${x[0]}</div><div class="metric ${x[2]}">${esc(x[1])}</div></div>`).join('');
 document.querySelector('#universe').innerHTML=(u.symbols||[]).map(x=>`<span class="chip">${esc(x)}</span>`).join('')||'<div class="empty">Evren snapshotı yok.</div>';
 const counts={};g.forEach(x=>(x.reasons||['GEÇTİ']).forEach(y=>counts[y]=(counts[y]||0)+1));document.querySelector('#funnel').innerHTML=Object.entries(counts).sort((a,b)=>b[1]-a[1]).map(x=>`<div>${esc(x[0])}: <b>${x[1]}</b></div>`).join('')||'<div class="empty">Değerlendirme yok.</div>';
 document.querySelector('#positions').innerHTML=table(p,[['Coin',r=>r.symbol],['Yön',r=>r.direction],['Giriş',r=>n(r.entry_price,6)],['Stop',r=>n(r.current_stop,6)],['Miktar',r=>n(r.remaining_qty,6)]]);
 document.querySelector('#signals').innerHTML=table(g,[['Zaman',r=>r.timestamp],['Coin',r=>r.symbol],['Sonuç',r=>r.passed?'GEÇTİ':'BEKLİYOR'],['Neden',r=>(r.reasons||[]).join(', ')],['Skor',r=>r.score]]);
 document.querySelector('#trades').innerHTML=table(t,[['Zaman',r=>r.timestamp],['Coin',r=>r.symbol],['İşlem',r=>r.action],['Yön',r=>r.direction],['Net ('+settlement+')',r=>n(r.net_pnl)],['Neden',r=>r.reason]]);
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

    def _connect_mutation(self) -> sqlite3.Connection:
        if not self.db_file.exists():
            raise FileNotFoundError(self.db_file)
        connection = sqlite3.connect(self.db_file, timeout=5.0)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA foreign_keys=ON")
        return connection

    @staticmethod
    def _rows(connection: sqlite3.Connection, sql: str, args: tuple[Any, ...] = ()) -> list[dict[str, Any]]:
        return [dict(row) for row in connection.execute(sql, args).fetchall()]

    @staticmethod
    def _table_exists(connection: sqlite3.Connection, table: str) -> bool:
        return connection.execute(
            "SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (table,)
        ).fetchone() is not None

    @staticmethod
    def _utc_boundary(params: dict[str, list[str]], name: str) -> datetime:
        raw = params.get(name, [""])[0].strip()
        return DashboardStore._utc_time(raw, name)

    @staticmethod
    def _utc_time(raw: str, name: str) -> datetime:
        try:
            value = datetime.fromisoformat(raw.replace("Z", "+00:00"))
        except (TypeError, ValueError) as error:
            raise ValueError(f"{name} geçerli ISO-8601 zamanı olmalıdır") from error
        if value.tzinfo is None:
            raise ValueError(f"{name} timezone içermelidir")
        return value.astimezone(timezone.utc)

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
        maximum_limit = 10_000 if endpoint == "/api/candles" else 500
        limit = min(maximum_limit, max(1, int(params.get("limit", ["100"])[0])))
        with closing(self.connect()) as connection:
            if endpoint in {"/api/drift-evidence", "/api/risk-evidence"}:
                connection.execute("BEGIN")
            settlement_asset = ""
            benchmark_symbol = ""
            current_config: dict[str, Any] = {}
            if self._table_exists(connection, "strategy_runs"):
                latest_config = connection.execute("SELECT config FROM strategy_runs ORDER BY generated_at DESC LIMIT 1").fetchone()
                if latest_config:
                    try:
                        current_config = json.loads(latest_config[0])
                        settlement_asset = normalize_asset(current_config["settlement_asset"])
                        benchmark_symbol = normalize_exchange_symbol(
                            current_config.get("benchmark_symbol") or f"BTC{settlement_asset}"
                        )
                    except (KeyError, TypeError, ValueError, json.JSONDecodeError):
                        settlement_asset = ""
                        benchmark_symbol = ""
            if endpoint == "/api/risk-evidence":
                days = int(params.get("days", ["30"])[0])
                if days not in {30, 90}:
                    raise ValueError("Risk geçmişi 30 veya 90 gün olmalıdır")
                timeframe = str(current_config.get("signal_timeframe") or current_config.get("timeframe") or "")
                seconds = {"15m": 900, "1h": 3600, "4h": 14400, "1d": 86400}.get(timeframe)
                if not settlement_asset or seconds is None:
                    raise ValueError("Risk için strateji para birimi ve mum aralığı gerekir")
                heartbeat = connection.execute("SELECT updated_at FROM bot_heartbeat WHERE id=1").fetchone()
                wallet = connection.execute("SELECT equity,updated_at FROM wallet WHERE id=1").fetchone()
                if not heartbeat or not wallet:
                    raise ValueError("Risk cüzdanı veya gözlem zamanı eksik")
                observed = min(self._utc_time(heartbeat[0], "heartbeat"), self._utc_time(wallet[1], "wallet"))
                if not math.isfinite(float(wallet[0])) or float(wallet[0]) <= 0:
                    raise ValueError("Risk equity değeri geçersiz")
                cutoff = min(observed, datetime.now(timezone.utc))
                positions = self._rows(connection, "SELECT position_id,symbol,direction,remaining_qty,entry_price,current_stop FROM positions WHERE status='OPEN' ORDER BY position_id LIMIT 501")
                if len(positions) > 500:
                    raise ValueError("Risk açık pozisyon sınırı aşıldı")
                for position in positions:
                    if (not position["position_id"] or not position["symbol"].endswith(settlement_asset)
                            or position["direction"] not in {"LONG", "SHORT"}
                            or any(value is None or not math.isfinite(float(value)) or float(value) <= 0
                                   for value in (position["remaining_qty"], position["entry_price"], position["current_stop"]))):
                        raise ValueError("Risk pozisyon kanıtı geçersiz")
                markets = []
                for symbol in sorted({row["symbol"] for row in positions}):
                    # Only complete candles, in the engine's own recorded timeframe. No live-price claim.
                    rows = self._rows(connection, "SELECT timestamp,close FROM market_candles WHERE symbol=? ORDER BY timestamp DESC LIMIT ?", (symbol, days * 86400 // seconds + 3))
                    prices = []
                    for row in reversed(rows):
                        close_at = self._utc_time(row["timestamp"], "candle") + timedelta(seconds=seconds)
                        price = float(row["close"])
                        if not math.isfinite(price) or price <= 0:
                            raise ValueError("Risk fiyatı geçersiz")
                        if cutoff - timedelta(days=days) <= close_at <= cutoff:
                            prices.append({"at": close_at.isoformat(), "close": price})
                    markets.append({"symbol": symbol, "prices": prices})
                    mark = prices[-1] if prices else None
                    for position in positions:
                        if position["symbol"] == symbol:
                            position["mark_price"] = mark["close"] if mark else None
                            position["price_at"] = mark["at"] if mark else None
                return {"ledger_id": hashlib.sha256(os.path.normcase(str(self.db_file)).encode()).hexdigest(),
                        "settlement_asset": settlement_asset, "observed_at": observed.isoformat(),
                        "equity": wallet[0], "timeframe_seconds": seconds, "positions": positions, "markets": markets}
            if endpoint == "/api/status":
                heartbeat = self._rows(connection, "SELECT * FROM bot_heartbeat WHERE id=1") if self._table_exists(connection, "bot_heartbeat") else []
                wallet = self._rows(connection, "SELECT * FROM wallet WHERE id=1") if self._table_exists(connection, "wallet") else []
                hb = heartbeat[0] if heartbeat else None
                if hb:
                    updated = datetime.fromisoformat(hb["updated_at"])
                    hb["age_seconds"] = max(0.0, (datetime.now(timezone.utc) - updated).total_seconds())
                    hb["bot_version"] = hb.get("strategy_version")
                w = wallet[0] if wallet else None
                if w:
                    initial = float(w.get("initial_capital") or 0)
                    equity = float(w.get("equity") or w.get("cash") or 0)
                    w["equity"] = equity
                    w["drawdown"] = max(0.0, (initial - equity) / initial) if initial else 0.0
                    w["settlement_asset"] = settlement_asset
                return {"heartbeat": hb, "wallet": w}
            if endpoint == "/api/universe":
                if not self._table_exists(connection, "universe_snapshots"):
                    return {"symbols": [], "status": "Bot yeni sürümle henüz başlatılmadı."}
                rows = self._rows(connection, "SELECT * FROM universe_snapshots ORDER BY as_of DESC LIMIT 1")
                if not rows:
                    return {"symbols": [], "settlement_asset": settlement_asset, "benchmark_symbol": benchmark_symbol}
                rows[0]["symbols"] = json.loads(rows[0]["symbols"])
                rows[0]["settlement_asset"] = settlement_asset
                rows[0]["benchmark_symbol"] = benchmark_symbol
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
                rows = self._rows(connection, "SELECT * FROM positions WHERE status='OPEN' ORDER BY entry_time DESC")
                for row in rows:
                    row["tp1_hit"] = bool(row.get("tp1_hit"))
                return rows
            if endpoint == "/api/trades":
                if not self._table_exists(connection, "trade_history"):
                    return []
                return self._rows(connection, "SELECT * FROM trade_history ORDER BY timestamp DESC,id DESC LIMIT ?", (limit,))
            if endpoint == "/api/execution-intents":
                if not self._table_exists(connection, "trade_history"):
                    return []
                after_id = max(0, int(params.get("after_id", ["0"])[0]))
                return self._rows(
                    connection,
                    """
                    SELECT id,position_id,symbol,direction,action,price,qty,timestamp,reason
                    FROM trade_history
                    WHERE id > ? AND action IN (
                        'ENTRY','CLOSE','PARTIAL_TP1',
                        'EXIT','TP1','STOP','TIME_EXIT','FORCE_EXIT'
                    )
                    ORDER BY id LIMIT ?
                    """,
                    (after_id, limit),
                )
            if endpoint == "/api/notifications":
                if not self._table_exists(connection, "notification_outbox"):
                    return []
                after_sequence = int(params.get("after_sequence", ["0"])[0])
                if after_sequence < 0 or after_sequence > 9_223_372_036_854_775_807:
                    raise ValueError("Bildirim cursor sıra numarası geçerli aralıkta olmalıdır")
                return self._rows(
                    connection,
                    "SELECT outbox_sequence,event_key,notification_kind,message,created_at "
                    "FROM notification_outbox WHERE outbox_sequence > ? "
                    "ORDER BY outbox_sequence LIMIT ?",
                    (after_sequence, limit),
                )
            if endpoint == "/api/equity":
                if not self._table_exists(connection, "trade_history"):
                    return []
                return self._rows(
                    connection,
                    """
                    SELECT timestamp,equity_after FROM (
                        SELECT timestamp,equity_after,id FROM trade_history
                        WHERE equity_after IS NOT NULL ORDER BY timestamp DESC,id DESC LIMIT ?
                    ) ORDER BY timestamp,id
                    """,
                    (limit,),
                )
            if endpoint == "/api/candles":
                if not self._table_exists(connection, "market_candles"):
                    return []
                raw_symbol = params.get("symbol", [""])[0]
                symbol = normalize_exchange_symbol(raw_symbol)
                return self._rows(
                    connection,
                    """
                    SELECT symbol,timestamp,open,high,low,close,volume FROM (
                        SELECT symbol,timestamp,open,high,low,close,volume
                        FROM market_candles WHERE symbol=? ORDER BY timestamp DESC LIMIT ?
                    ) ORDER BY timestamp
                    """,
                    (symbol, limit),
                )
            if endpoint == "/api/drift-evidence":
                start = self._utc_boundary(params, "from")
                end = self._utc_boundary(params, "to")
                if not 0 < (end - start).total_seconds() <= 366 * 86400:
                    raise ValueError("Sapma kesiti pozitif olmalı ve 366 günü aşmamalıdır")
                if not all(self._table_exists(connection, name) for name in ("trade_history", "wallet", "bot_heartbeat")):
                    raise ValueError("Paper yaşam döngüsü kanıtı henüz hazır değil")
                # One SQLite snapshot for coverage, capital and full position lifecycles.
                heartbeat = connection.execute("SELECT updated_at FROM bot_heartbeat WHERE id=1").fetchone()
                wallet = connection.execute("SELECT initial_capital FROM wallet WHERE id=1").fetchone()
                if not heartbeat or not wallet or not settlement_asset:
                    raise ValueError("Paper kapsam veya para birimi kanıtı eksik")
                if connection.execute("SELECT COUNT(*) FROM trade_history WHERE julianday(timestamp) IS NULL").fetchone()[0]:
                    raise ValueError("Paper işlem zamanı doğrulanamadı")
                coverage = datetime.fromisoformat(heartbeat[0])
                if coverage.tzinfo is None or coverage.astimezone(timezone.utc) < end:
                    raise ValueError("Paper motoru seçilen kesitin sonuna henüz ulaşmadı")
                rows = self._rows(connection,
                    "SELECT position_id,symbol,action,net_pnl,fees,funding,timestamp FROM trade_history "
                    "WHERE julianday(timestamp)<julianday(?) ORDER BY julianday(timestamp),id LIMIT 50001",
                    (end.isoformat(),))
                if len(rows) > 50000:
                    raise ValueError("Paper kanıtı 50000 olay sınırını aşıyor; kesit daraltılmalıdır")
                groups: dict[str, list[dict[str, Any]]] = {}
                for row in rows:
                    event_time = datetime.fromisoformat(row["timestamp"])
                    if event_time.tzinfo is None or any(not math.isfinite(float(row[key])) for key in ("net_pnl", "fees", "funding")) or row["fees"] < 0:
                        raise ValueError("Paper olay zamanı veya muhasebe değerleri geçersiz")
                    if not row["position_id"] or row["action"] not in {"ENTRY", "PARTIAL_TP1", "CLOSE", "FUNDING", "FUNDING_CORRECTION"}:
                        raise ValueError("Paper pozisyon kimliği veya olay türü doğrulanamadı")
                    groups.setdefault(row["position_id"], []).append(row)
                trades = []
                excluded = 0
                for position_id, events in groups.items():
                    entries = [x for x in events if x["action"] == "ENTRY"]
                    closes = [x for x in events if x["action"] == "CLOSE"]
                    if len(entries) != 1 or len(closes) > 1 or events[0]["action"] != "ENTRY" or len({x["symbol"] for x in events}) != 1:
                        raise ValueError("Paper pozisyonunun tam yaşam döngüsü doğrulanamadı")
                    entry_at = datetime.fromisoformat(entries[0]["timestamp"])
                    if entry_at.tzinfo is None:
                        raise ValueError("Paper olay zamanı timezone içermelidir")
                    if not closes or entry_at.astimezone(timezone.utc) < start:
                        excluded += 1
                        continue
                    exit_at = datetime.fromisoformat(closes[0]["timestamp"])
                    if exit_at.tzinfo is None or entry_at > exit_at or events[-1]["action"] != "CLOSE":
                        raise ValueError("Paper kapanış sırası doğrulanamadı")
                    trades.append({"position_id": position_id, "symbol": entries[0]["symbol"],
                        "entry_at": entry_at.isoformat(), "exit_at": exit_at.isoformat(),
                        "net_pnl": sum(x["net_pnl"] for x in events),
                        "fees": sum(x["fees"] for x in events),
                        # CLOSE funding is a cumulative summary, not another cash event.
                        "funding": sum(x["funding"] for x in events if x["action"] in {"FUNDING", "FUNDING_CORRECTION"})})
                return {"period_start": start.isoformat(), "period_end": end.isoformat(),
                    "settlement_asset": settlement_asset, "initial_capital": wallet[0],
                    "excluded_positions": excluded, "trades": trades}
            if endpoint == "/api/performance-period":
                period_start = self._utc_boundary(params, "from")
                period_end = self._utc_boundary(params, "to")
                duration_seconds = (period_end - period_start).total_seconds()
                if duration_seconds <= 0 or duration_seconds > 8 * 24 * 60 * 60:
                    raise ValueError("Performans özeti aralığı pozitif olmalı ve sekiz günü aşmamalıdır")
                start_value = period_start.isoformat()
                end_value = period_end.isoformat()
                empty = {
                    "period_start": start_value,
                    "period_end": end_value,
                    "trades": 0,
                    "closed_trades": 0,
                    "net_pnl": 0.0,
                    "fees": 0.0,
                    "funding": 0.0,
                    "max_drawdown": 0.0,
                    "open_positions": 0,
                    "symbol_contributions": [],
                    "settlement_asset": settlement_asset,
                }
                if not self._table_exists(connection, "trade_history"):
                    return empty
                period_filter = "julianday(timestamp) >= julianday(?) AND julianday(timestamp) < julianday(?)"
                row = connection.execute(
                    "SELECT COUNT(*) trades,"
                    "COALESCE(SUM(CASE WHEN action='CLOSE' THEN 1 ELSE 0 END),0) closed_trades,"
                    "COALESCE(SUM(net_pnl),0) net_pnl,COALESCE(SUM(fees),0) fees,"
                    f"COALESCE(SUM(funding),0) funding FROM trade_history WHERE {period_filter}",
                    (start_value, end_value),
                ).fetchone()
                contributions = self._rows(
                    connection,
                    "SELECT symbol,COALESCE(SUM(net_pnl),0) net_pnl FROM trade_history "
                    f"WHERE {period_filter} GROUP BY symbol ORDER BY ABS(SUM(net_pnl)) DESC,symbol LIMIT 5",
                    (start_value, end_value),
                )
                open_positions = 0
                if self._table_exists(connection, "positions"):
                    open_positions = int(connection.execute(
                        "SELECT COUNT(*) FROM positions WHERE status='OPEN'"
                    ).fetchone()[0])
                max_drawdown = 0.0
                columns = {item[1] for item in connection.execute("PRAGMA table_info(trade_history)").fetchall()}
                if "equity_after" in columns:
                    baseline = connection.execute(
                        "SELECT equity_after FROM trade_history WHERE equity_after IS NOT NULL "
                        "AND julianday(timestamp) < julianday(?) ORDER BY julianday(timestamp) DESC,id DESC LIMIT 1",
                        (start_value,),
                    ).fetchone()
                    equity_rows = connection.execute(
                        "SELECT equity_after FROM trade_history WHERE equity_after IS NOT NULL "
                        f"AND {period_filter} ORDER BY julianday(timestamp),id",
                        (start_value, end_value),
                    ).fetchall()
                    peak = float(baseline[0]) if baseline and baseline[0] is not None else None
                    for equity_row in equity_rows:
                        equity = float(equity_row[0])
                        peak = equity if peak is None else max(peak, equity)
                        if peak > 0:
                            max_drawdown = max(max_drawdown, (peak - equity) / peak)
                return {
                    **empty,
                    **dict(row),
                    "max_drawdown": max_drawdown,
                    "open_positions": open_positions,
                    "symbol_contributions": contributions,
                }
            if endpoint == "/api/performance":
                if not self._table_exists(connection, "trade_history"):
                    return {"trades": 0, "closed_trades": 0, "net_pnl": 0.0, "fees": 0.0, "funding": 0.0, "latest_run": None, "settlement_asset": settlement_asset}
                row = connection.execute(
                    "SELECT COUNT(*) trades,COALESCE(SUM(CASE WHEN action='CLOSE' THEN 1 ELSE 0 END),0) closed_trades,"
                    "COALESCE(SUM(net_pnl),0) net_pnl,COALESCE(SUM(fees),0) fees,COALESCE(SUM(funding),0) funding FROM trade_history"
                ).fetchone()
                latest = self._rows(connection, "SELECT * FROM strategy_runs ORDER BY generated_at DESC LIMIT 1") if self._table_exists(connection, "strategy_runs") else []
                return {**dict(row), "latest_run": latest[0] if latest else None, "settlement_asset": settlement_asset}
        raise KeyError(endpoint)

    def acknowledge_notifications(self, through_sequence: int | str) -> int:
        try:
            normalized_sequence = int(through_sequence)
        except (TypeError, ValueError) as error:
            raise ValueError("Bildirim onay sıra numarası tam sayı olmalıdır") from error
        if normalized_sequence <= 0 or normalized_sequence > 9_223_372_036_854_775_807:
            raise ValueError("Bildirim onay sıra numarası geçerli aralıkta olmalıdır")
        with closing(self._connect_mutation()) as connection:
            if not self._table_exists(connection, "notification_outbox"):
                return 0
            cursor = connection.execute(
                "DELETE FROM notification_outbox WHERE outbox_sequence <= ?",
                (normalized_sequence,),
            )
            connection.commit()
            return max(0, int(cursor.rowcount))


class EngineSupervisor:
    """Owns one paper worker process; never enables a live execution gateway."""

    def __init__(
        self,
        root: Path,
        db_file: Path,
        log_file: Path,
        restart_delay: int = 15,
        config_file: Path | None = None,
    ) -> None:
        self.root = root.resolve()
        self.db_file = db_file.resolve()
        self.log_file = log_file.resolve()
        self.restart_delay = max(3, restart_delay)
        self.config_file = config_file.resolve() if config_file is not None else None
        self._process: subprocess.Popen[str] | None = None
        self._stop_requested = threading.Event()
        self._lock = threading.Lock()
        self._monitor: threading.Thread | None = None
        self.settings_file = self.root / "paper_engine_settings.json"

    @property
    def risk_per_trade(self) -> float:
        try:
            source = self.config_file if self.config_file is not None else self.settings_file
            payload = json.loads(source.read_text(encoding="utf-8"))
            value = float(payload.get("risk_per_trade", 0.01))
        except (FileNotFoundError, OSError, ValueError, TypeError, json.JSONDecodeError):
            value = 0.01
        return value if value in {0.005, 0.0075, 0.01, 0.015, 0.02} else 0.01

    def settings(self) -> dict[str, Any]:
        return {
            "risk_per_trade": self.risk_per_trade,
            "telegram_enabled": bool(
                os.environ.get("ALPHEON_TELEGRAM_BOT_TOKEN", "").strip()
                and os.environ.get("ALPHEON_TELEGRAM_CHAT_ID", "").strip()
            ),
        }

    def set_risk(self, value: float) -> dict[str, Any]:
        if self.config_file is not None:
            raise ValueError("Sürümlü deployment ayarı yerinde değiştirilemez. Yeni strateji sürümü oluşturup yeniden backtest yapın.")
        if value not in {0.005, 0.0075, 0.01, 0.015, 0.02}:
            raise ValueError("Risk oranı izin verilen güvenli profillerden biri olmalıdır.")
        temporary = self.settings_file.with_suffix(".tmp")
        temporary.write_text(json.dumps({"risk_per_trade": value}, indent=2), encoding="utf-8")
        temporary.replace(self.settings_file)
        was_running = self.state == "healthy"
        if was_running:
            self.restart()
        return {
            "succeeded": True,
            "message": "Risk profili kaydedildi ve paper motoru yeniden başlatıldı." if was_running else "Risk profili kaydedildi. Motor başladığında uygulanacak.",
            "state": self.state,
            **self.settings(),
        }

    def test_telegram(self) -> dict[str, Any]:
        notifier = TelegramNotifier(SQLiteLedger(self.db_file))
        if notifier.outbox_only:
            return {"succeeded": False, "message": "Telegram testini çalışma alanınızın Ayarlar ekranından yapın.", "state": self.state}
        if not notifier.enabled:
            return {"succeeded": False, "message": "Telegram bot token veya chat kimliği tanımlı değil.", "state": self.state}
        notifier.send(
            f"settings-test:{datetime.now(timezone.utc).isoformat()}",
            "Alpheon Telegram bağlantısı hazır. Paper motor bildirimleri bu sohbete gönderilecek.",
        )
        return {"succeeded": True, "message": "Test mesajı Telegram'a gönderildi.", "state": self.state}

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
        ]
        if self.config_file is not None:
            command.extend(["--config", str(self.config_file)])
        else:
            command.extend([
                "--timeframe", "1h", "--regime-timeframe", "4h",
                "--risk-per-trade", str(self.risk_per_trade),
            ])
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
    # The Blazor dashboard loads six engine resources concurrently. The
    # socketserver default backlog is five, which can reset the sixth loopback
    # connection on Windows before a request handler gets a chance to run.
    request_queue_size = 32

    def server_bind(self) -> None:
        if hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()


def make_handler(
    store: DashboardStore,
    api_key: str,
    supervisor: EngineSupervisor | None = None,
    workspace_id: str | None = None,
) -> type[BaseHTTPRequestHandler]:
    expected_workspace = (workspace_id or "").strip().lower()

    class Handler(BaseHTTPRequestHandler):
        def _authorized(self) -> bool:
            supplied = self.headers.get("X-Alpheon-Internal-Key", "")
            if not supplied or not secrets.compare_digest(supplied, api_key):
                return self._reject_authorization("Dahili servis anahtarı geçersiz.", HTTPStatus.UNAUTHORIZED)
            supplied_workspace = self.headers.get("X-Alpheon-Workspace-Id", "").strip().lower()
            if expected_workspace and (
                not supplied_workspace or not secrets.compare_digest(supplied_workspace, expected_workspace)
            ):
                return self._reject_authorization("Çalışma alanı motor eşleşmesi geçersiz.", HTTPStatus.FORBIDDEN)
            return True

        def _reject_authorization(self, message: str, status: HTTPStatus) -> bool:
            body = json.dumps({"error": message}, ensure_ascii=False).encode("utf-8")
            self.send_response(status)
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
                elif internal_path == "/settings" and supervisor is not None:
                    body = json.dumps(supervisor.settings(), ensure_ascii=False).encode("utf-8")
                    content_type = "application/json; charset=utf-8"
                elif internal_path in {"/status", "/universe", "/signals", "/positions", "/trades", "/execution-intents", "/performance", "/performance-period", "/drift-evidence", "/risk-evidence", "/notifications", "/equity", "/candles"}:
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
            if not parsed.path.startswith("/internal/v1/") or not self._authorized():
                if not parsed.path.startswith("/internal/v1/"):
                    self.send_error(HTTPStatus.NOT_FOUND)
                return
            if parsed.path == "/internal/v1/notifications/ack":
                try:
                    params = parse_qs(parsed.query)
                    deleted = store.acknowledge_notifications(
                        params.get("through_sequence", [""])[0],
                    )
                    payload, status = {"acknowledged": True, "deleted": deleted}, HTTPStatus.OK
                except ValueError as error:
                    payload, status = {"acknowledged": False, "error": str(error)}, HTTPStatus.BAD_REQUEST
                except (FileNotFoundError, sqlite3.Error):
                    payload, status = {"acknowledged": False, "error": "Bildirim onayı geçici olarak tamamlanamadı."}, HTTPStatus.SERVICE_UNAVAILABLE
                body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
                self.send_response(status)
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Cache-Control", "no-store")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)
                return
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
            elif command == "risk":
                try:
                    length = min(int(self.headers.get("Content-Length", "0")), 4096)
                    request_body = json.loads(self.rfile.read(length) or b"{}")
                    payload, status = supervisor.set_risk(float(request_body.get("risk_per_trade"))), HTTPStatus.OK
                except (TypeError, ValueError, json.JSONDecodeError) as error:
                    payload = {"succeeded": False, "message": str(error), "state": supervisor.state}
                    status = HTTPStatus.BAD_REQUEST
            elif command == "telegram-test":
                try:
                    payload, status = supervisor.test_telegram(), HTTPStatus.OK
                except Exception as error:
                    payload = {"succeeded": False, "message": f"Telegram testi başarısız: {error}", "state": supervisor.state}
                    status = HTTPStatus.BAD_GATEWAY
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
    parser.add_argument("--workspace-id", default=os.environ.get("ALPHEON_WORKSPACE_ID", ""))
    parser.add_argument("--config", type=Path, default=None, help="Değişmez sürümlü strateji JSON dosyası")
    args = parser.parse_args()
    api_key = os.environ.get("ALPHEON_INTERNAL_API_KEY", "").strip()
    if len(api_key) < 24:
        raise SystemExit("ALPHEON_INTERNAL_API_KEY en az 24 karakter olarak tanımlanmalıdır.")
    root = Path(__file__).resolve().parent
    supervisor = EngineSupervisor(root, Path(args.db), Path(args.log), args.restart_delay, args.config) if args.supervise else None
    server = ExclusiveThreadingHTTPServer(
        ("127.0.0.1", args.port),
        make_handler(DashboardStore(args.db), api_key, supervisor, args.workspace_id),
    )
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
