"""Save one bounded public response and independent Decimal bucket reference for E2E."""
import argparse
import hashlib
import json
import urllib.request
from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--refresh', action='store_true', help='Fetch a new 1000-event response; rerun FlowVerify afterwards')
args = parser.parse_args()
out = Path(__file__).resolve().parents[1] / '.playwright-mcp/market-flow-evidence'
out.mkdir(parents=True, exist_ok=True)
url = 'https://fapi.binance.com/fapi/v1/aggTrades?symbol=SOLUSDT&limit=1000'
raw_file, meta_file = out/'source-aggtrades.json', out/'source.json'
if args.refresh or not raw_file.exists():
    with urllib.request.urlopen(url, timeout=20) as response:
        raw = response.read(512001)
    if len(raw) > 512000:
        raise ValueError('Source response too large')
    raw_file.write_bytes(raw)
    meta_file.write_text(json.dumps(dict(url=url,fetchedAt=datetime.now(timezone.utc).isoformat(),
                                         sha256=hashlib.sha256(raw).hexdigest()),indent=2),encoding='utf-8')
raw = raw_file.read_bytes()
meta = json.loads(meta_file.read_text(encoding='utf-8'))
assert meta['url'] == url and meta['sha256'] == hashlib.sha256(raw).hexdigest()
rows = json.loads(raw)
assert len(rows) == 1000 and all(b['a'] == a['a']+1 and b['T'] >= a['T'] for a,b in zip(rows, rows[1:]))
buckets = {}
levels = {}
for row in rows:
    time = row['T']//5000*5
    price, quantity = Decimal(row['p']), Decimal(row['q'])
    assert price > 0 and quantity > 0 and isinstance(row['m'], bool)
    bucket = buckets.setdefault(time,dict(open=price,high=price,low=price,close=price,volume=Decimal(0),buy=Decimal(0),sell=Decimal(0)))
    bucket['high'], bucket['low'], bucket['close'] = max(bucket['high'],price), min(bucket['low'],price), price
    bucket['volume'] += quantity
    bucket['sell' if row['m'] else 'buy'] += price*quantity
    level = levels.setdefault(time, {}).setdefault(price, dict(buy=Decimal(0),sell=Decimal(0)))
    level['sell' if row['m'] else 'buy'] += price*quantity
expected = [dict(time=time,**{key:str(value) for key,value in bucket.items()},delta=str(bucket['buy']-bucket['sell'])) for time,bucket in buckets.items()]
for bucket in expected:
    bucket['levels'] = [dict(price=str(price),buy=str(value['buy']),sell=str(value['sell']),delta=str(value['buy']-value['sell']))
                        for price,value in sorted(levels[bucket['time']].items(),reverse=True)]
(out/'expected.json').write_text(json.dumps(expected,indent=2),encoding='utf-8')
print(json.dumps(dict(events=len(rows),buckets=len(buckets),sha256=meta['sha256'])))
