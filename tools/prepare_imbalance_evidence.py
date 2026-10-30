"""Independent Decimal diagonal imbalance oracle from saved raw public aggTrades."""
from pathlib import Path
from decimal import Decimal, ROUND_FLOOR
import hashlib
import json

root = Path(__file__).resolve().parents[1]
source = root / '.playwright-mcp/market-flow-evidence/source-aggtrades.json'
meta = json.loads(source.with_name('source.json').read_text(encoding='utf-8'))
assert hashlib.sha256(source.read_bytes()).hexdigest() == meta['sha256']
trades = json.loads(source.read_bytes())
times = sorted({t['T']//5000*5 for t in trades})
cases = []
for step in ['0.01', '0.05', '0.1', '0.5']:
    grouped = {}
    for trade in trades:
        time = trade['T']//5000*5
        price, qty = Decimal(trade['p']), Decimal(trade['q'])
        key = int((price/Decimal(step)).to_integral_value(rounding=ROUND_FLOOR))
        level = grouped.setdefault(time, {}).setdefault(key, dict(buy=Decimal(0), sell=Decimal(0)))
        level['sell' if trade['m'] else 'buy'] += price*qty
    for threshold in [3, 4]:
        rows = []
        for time, levels in sorted(grouped.items()):
            partial = time in (times[0], times[-1])
            compared = {side: {} for side in ['buy', 'sell']}
            for side, offset, opposite in [('buy', -1, 'sell'), ('sell', 1, 'buy')]:
                for key, value in levels.items():
                    denominator = levels.get(key+offset, {}).get(opposite)
                    ratio = value[side]/denominator if denominator is not None and denominator > 0 else None
                    compared[side][key] = dict(ratio=None if ratio is None else str(ratio),
                                              marked=not partial and value[side] > 0 and ratio is not None and ratio+Decimal('1e-12') >= threshold, stack=0,
                                              opposite=None if denominator is None else str(denominator))
                marked = {k for k, item in compared[side].items() if item['marked']}
                for key in marked:
                    low = high = key
                    while low-1 in marked:
                        low -= 1
                    while high+1 in marked:
                        high += 1
                    if high-low+1 >= 3:
                        compared[side][key]['stack'] = high-low+1
            rows.append(dict(time=time, partial=partial, levels=[dict(key=k, buy=str(v['buy']), sell=str(v['sell']), comparison={s: compared[s][k] for s in compared}) for k, v in sorted(levels.items())]))
        cases.append(dict(step=step, threshold=str(threshold), rows=rows))
out = root / '.playwright-mcp/imbalance-evidence'
out.mkdir(parents=True, exist_ok=True)
reference = dict(sourceSha256=meta['sha256'], events=len(trades), times=times, cases=cases)
(out / 'reference.json').write_text(json.dumps(reference, indent=2), encoding='utf-8')
print(json.dumps(dict(events=len(trades), bars=len(times), cases=len(cases), sides=sum(len(r['levels'])*2 for c in cases for r in c['rows']), marks=sum(v['marked'] for c in cases for r in c['rows'] for l in r['levels'] for v in l['comparison'].values()), stacked=sum(v['stack'] > 0 for c in cases for r in c['rows'] for l in r['levels'] for v in l['comparison'].values()))))
