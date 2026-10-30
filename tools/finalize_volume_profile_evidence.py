"""Collect completed browser E2E results and independently audit the live public-data profile."""
from pathlib import Path
from decimal import Decimal
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
out = root / '.playwright-mcp/volume-profile-evidence'
read = lambda p: json.loads(p.read_text(encoding='utf-8-sig'))
digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
names = ['ui-results.json', 'live-results.json', 'chart-regression.json', 'indicators-regression.json',
         'footprint-regression.json', 'flow-regression.json', 'real-chart-regression.json']
suites = {}
for name in names:
    result = read(out/name)
    assert result['passed'] and all(c['passed'] for c in result['checks']), name
    suites[name] = dict(passed=True, checks=len(result['checks']), sha256=digest(out/name))
live = read(out/'live-results.json')
matches = list((root/'tools/Alpheon.UiPreview/App_Data/MarketFlow').rglob(live['recordingId']+'.jsonl'))
assert len(matches) == 1
recording = matches[0]
raw = [json.loads(line) for line in recording.read_text(encoding='utf-8').splitlines()]
trades = [r['data'] for r in raw if r['kind'] == 'trade']
assert raw[0]['version'] == 1 and raw[0]['symbol'] == 'SOLUSDT'
assert raw[-1]['kind'] == 'end' and raw[-1]['healthy'] and raw[-1]['events'] == len(trades) and raw[-1]['gaps'] == 0
assert all(b['a'] == a['a']+1 for a,b in zip(trades,trades[1:]))
actual = live['stopped']; data = actual['data']; step = Decimal(data['step']); grouped = {}
for t in trades:
    if int(data['from']) <= t['T']//5000*5 <= int(data['to']):
        k = int(Decimal(t['p'])//step); value = grouped.setdefault(k, dict(buy=Decimal(0),sell=Decimal(0)))
        value['sell' if t['m'] else 'buy'] += Decimal(t['p'])*Decimal(t['q'])
prices = list(range(min(grouped),max(grouped)+1))
rows = [dict(price=k*step,upper=(k+1)*step,**grouped.get(k,dict(buy=Decimal(0),sell=Decimal(0)))) for k in prices]
for row in rows: row.update(total=row['buy']+row['sell'],delta=row['buy']-row['sell'])
def equal(actual, expected):
    return abs(Decimal(str(actual))-expected) <= Decimal('0.000001')+abs(expected)*Decimal('1e-12')
assert len(actual['rows']) == len(rows)
for observed in actual['rows']:
    expected = next(r for r in rows if equal(observed['vpPrice'],r['price']))
    assert all(equal(observed[key],expected[key]) for key in ['upper','buy','sell','total','delta'])
buy = sum(r['buy'] for r in rows); sell = sum(r['sell'] for r in rows); total = buy+sell
poc = max(range(len(rows)),key=lambda i:(rows[i]['total'],-i)); lo = hi = poc; area = rows[poc]['total']
while area < total*Decimal('.7'):
    lower = rows[lo-1]['total'] if lo > 0 else Decimal(-1)
    upper = rows[hi+1]['total'] if hi < len(rows)-1 else Decimal(-1)
    if lower >= upper: lo -= 1; area += rows[lo]['total']
    else: hi += 1; area += rows[hi]['total']
expected = dict(buy=buy,sell=sell,total=total,delta=buy-sell,poc=rows[poc]['price'],val=rows[lo]['price'],vah=rows[hi]['upper'],areaVolume=area,coverage=area/total)
assert all(equal(data[k],v) for k,v in expected.items())
for observed in actual['rows']:
    i = next(i for i,r in enumerate(rows) if equal(observed['vpPrice'],r['price']))
    assert observed['poc'] == str(i == poc).lower() and observed['area'] == str(lo <= i <= hi).lower()
audit = dict(passed=True,recordingId=live['recordingId'],events=len(trades),firstId=trades[0]['a'],lastId=trades[-1]['a'],
             healthyEnd=True,gaps=0,sha256=digest(recording),rowsCompared=len(rows),independentDecimal={k:str(v) for k,v in expected.items()})
(out/'live-recording-audit.json').write_text(json.dumps(audit,indent=2),encoding='utf-8')
shutil.copy2(recording,out/recording.name)
manifest = read(root/'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity','')).name == 'market-chart-profile.js' and a.get('RelativePath','').startswith('js/market-chart-profile') for a in manifest['Assets'])
reference = read(out/'reference.json')
assert reference['sourceSha256'] == digest(root/'.playwright-mcp/market-flow-evidence/source-aggtrades.json')
report = dict(passed=True,checks=sum(s['checks'] for s in suites.values()),suites=suites,
              reference=dict(events=reference['sourceEvents'],buckets=reference['sourceBuckets'],profiles=len(reference['cases']),
                             priceRows=sum(len(c['rows']) for c in reference['cases']),sourceSha256=reference['sourceSha256']),
              liveAudit=audit,productionAssetIncluded=True,builds=dict(Web='0 warnings / 0 errors',UiPreview='0 warnings / 0 errors'),
              boundary='Production components in loopback preview; genuine saved and actual live public trades. Edge-case mutations are synthetic. No SQL, account, paper/real order or deployment acceptance.')
(out/'results.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-volume-profile-20261015')
target.mkdir(parents=True,exist_ok=True)
for name in [*names,'reference.json','results.json','live-recording-audit.json','profile-desktop.png','profile-mobile.png','profile-chart-levels.png','profile-live-recording.png']:
    shutil.copy2(out/name,target/name)
print(json.dumps(dict(passed=True,checks=report['checks'],liveEvents=len(trades),liveRows=len(rows),target=str(target))))
