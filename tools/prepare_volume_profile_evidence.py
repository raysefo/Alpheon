"""Independent Decimal oracle over the existing genuine public aggTrade response; no fetch."""
from pathlib import Path
from decimal import Decimal
import hashlib
import json

root = Path(__file__).resolve().parents[1]
source = root / '.playwright-mcp/market-flow-evidence/source-aggtrades.json'
meta = json.loads(source.with_name('source.json').read_text(encoding='utf-8'))
assert hashlib.sha256(source.read_bytes()).hexdigest() == meta['sha256']
trades = json.loads(source.read_bytes())
times = sorted({t['T'] // 5000 * 5 for t in trades})
ranges = {(0, i) for i in range(2, len(times))} | {(0, 44), (18, 62), (7, 21), (22, 22), (50, 55), (50, 62)}
cases = []
for step in map(Decimal, ['0.01', '0.05', '0.1', '0.5']):
    for first, last in sorted(ranges):
        grouped = {}
        for t in trades:
            if times[first] <= t['T'] // 5000 * 5 <= times[last]:
                price = Decimal(t['p']); key = int(price // step)
                row = grouped.setdefault(key, {'buy': Decimal(0), 'sell': Decimal(0)})
                row['sell' if t['m'] else 'buy'] += price * Decimal(t['q'])
        lo_key, hi_key = min(grouped), max(grouped)
        rows = [dict(price=k * step, upper=(k+1)*step, **grouped.get(k, {'buy':Decimal(0),'sell':Decimal(0)})) for k in range(lo_key, hi_key+1)]
        for r in rows: r['total'] = r['buy'] + r['sell']; r['delta'] = r['buy'] - r['sell']
        buy = sum(r['buy'] for r in rows); sell = sum(r['sell'] for r in rows); total = buy + sell
        poc = max(range(len(rows)), key=lambda i: (rows[i]['total'], -i))
        lower = upper = poc; volume = rows[poc]['total']
        while volume < total * Decimal('.7'):
            down = rows[lower-1]['total'] if lower > 0 else Decimal(-1)
            up = rows[upper+1]['total'] if upper < len(rows)-1 else Decimal(-1)
            if down >= up: lower -= 1; volume += rows[lower]['total']
            else: upper += 1; volume += rows[upper]['total']
        for i, r in enumerate(rows): r.update(poc=i == poc, area=lower <= i <= upper)
        cases.append(dict(step=str(step), first=first, last=last, fromTime=times[first], toTime=times[last], count=last-first+1,
                          buy=str(buy), sell=str(sell), total=str(total), delta=str(buy-sell), poc=str(rows[poc]['price']),
                          val=str(rows[lower]['price']), vah=str(rows[upper]['upper']), areaVolume=str(volume), coverage=str(volume/total),
                          rows=[{k: str(v) if isinstance(v,Decimal) else v for k,v in r.items()} for r in rows]))
out = root / '.playwright-mcp/volume-profile-evidence'
out.mkdir(parents=True, exist_ok=True)
reference = dict(sourceSha256=meta['sha256'], sourceEvents=len(trades), sourceBuckets=len(times), cases=cases)
(out/'reference.json').write_text(json.dumps(reference,indent=2),encoding='utf-8')
print(json.dumps(dict(events=len(trades),cases=len(cases),rows=sum(len(c['rows']) for c in cases))))
