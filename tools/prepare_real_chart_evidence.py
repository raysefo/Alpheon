"""Bounded, read-only chart evidence. No engine import, replay run or order endpoint."""
import argparse
import csv
import hashlib
import json
import math
import sqlite3
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / '.playwright-mcp/real-chart-evidence'
STEP = 4 * 3600


def stamp(value):
    return datetime.fromisoformat(value).astimezone(timezone.utc)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--refresh', action='store_true', help='Fetch three public historical kline windows again')
    args = parser.parse_args()
    OUT.mkdir(parents=True, exist_ok=True)
    archive = ROOT / 'reports/paper_replay/trades.csv'
    rows = list(csv.DictReader(archive.open(encoding='utf-8-sig')))
    # Fixed existing archive records: profitable long, losing short, low-price short.
    selections = [('SOLUSDT', '2026-05-06T04:00:00+00:00'),
                  ('SOLUSDT', '2026-08-01T20:00:00+00:00'),
                  ('XRPUSDT', '2026-05-27T12:00:00+00:00')]
    ledger = ROOT / 'paper_v2.db'
    with sqlite3.connect(ledger.as_uri() + '?mode=ro', uri=True) as db:
        db.execute('PRAGMA query_only=ON')
        db.execute('BEGIN')
        tables = {r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        audit = {t: db.execute('SELECT COUNT(*) FROM ' + t).fetchone()[0] if t in tables else None
                 for t in ['trade_history', 'positions', 'market_candles', 'strategy_runs']}
    result = {'capturedAt': datetime.now(timezone.utc).isoformat(), 'ledger': audit,
              'archive': str(archive.relative_to(ROOT)), 'archiveSha256': digest(archive.read_bytes()),
              'tradeProvenance': 'historical_paper_replay_position_summary', 'cases': []}
    for n, (symbol, entry_at) in enumerate(selections):
        trade = next(t for t in rows if t['symbol'] == symbol and t['entry_time'] == entry_at)
        start = stamp(entry_at) - timedelta(days=10)
        end = stamp(trade['exit_time']) + timedelta(days=3)
        query = urllib.parse.urlencode({'symbol': symbol, 'interval': '4h', 'startTime': int(start.timestamp()*1000),
                                        'endTime': int(end.timestamp()*1000)-1, 'limit': 499})
        url = 'https://fapi.binance.com/fapi/v1/klines?' + query
        raw_file = OUT / f'{n}-klines.json'
        source_file = OUT / f'{n}-source.json'
        if args.refresh or not raw_file.exists():
            with urllib.request.urlopen(url, timeout=20) as response:
                raw = response.read()
            source = {'url': url, 'fetchedAt': datetime.now(timezone.utc).isoformat(), 'sha256': digest(raw)}
            raw_file.write_bytes(raw)
            source_file.write_text(json.dumps(source, indent=2), encoding='utf-8')
        raw = raw_file.read_bytes()
        source = json.loads(source_file.read_text(encoding='utf-8'))
        assert source['url'] == url and source['sha256'] == digest(raw), 'Source provenance mismatch'
        klines = json.loads(raw)
        expected = int((end-start).total_seconds()/STEP)
        assert len(klines) == expected, 'Incomplete historical window'
        candles = []
        for i, k in enumerate(klines):
            assert k[0] == int(start.timestamp()*1000) + i*STEP*1000, 'Missing/duplicate/unordered candle'
            assert k[6] == k[0]+STEP*1000-1 and k[6] < datetime.now(timezone.utc).timestamp()*1000, 'Open/invalid candle'
            o, h, l, c, v = map(float, k[1:6])
            assert all(math.isfinite(x) for x in (o,h,l,c,v)) and 0 < l <= min(o,c) <= max(o,c) <= h and v >= 0, 'Invalid OHLCV'
            candles.append({'symbol':symbol, 'timestamp':datetime.fromtimestamp(k[0]/1000,timezone.utc).isoformat(),
                            'open':o, 'high':h, 'low':l, 'close':c, 'volume':v})
        trades = []
        for action, time, price, net in [('OPEN',entry_at,trade['entry_price'],0),
                                        ('CLOSE',trade['exit_time'],trade['exit_price'],trade['net_pnl'])]:
            assert any(c['timestamp'] == time for c in candles), 'Archive timestamp missing in source candles'
            trades.append({'symbol':symbol,'timestamp':time,'action':action,'direction':trade['direction'],
                           'price':float(price),'net_pnl':float(net),'qty':float(trade['original_qty']),
                           'fees':0,'funding':0,'reason':'Arşiv pozisyon özeti'})
        result['cases'].append({'id':str(n), 'label':f"{symbol} · {trade['direction']} · {entry_at[:10]}",
                                'symbol':symbol, 'source':source, 'candles':candles, 'trades':trades,
                                'archiveRow':trade, 'entryIndex':60,
                                'exitIndex':int((stamp(trade['exit_time'])-start).total_seconds()/STEP)})
    (OUT/'snapshot.json').write_text(json.dumps(result,ensure_ascii=False,indent=2,allow_nan=False),encoding='utf-8')
    print(json.dumps({'ledger':audit,'cases':[{'label':c['label'],'candles':len(c['candles']), 'markers':len(c['trades'])} for c in result['cases']],
                      'snapshot':str(OUT/'snapshot.json')},ensure_ascii=False))


if __name__ == '__main__':
    main()
