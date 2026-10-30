"""Collect completed E2E evidence and independently audit reopened recording DOM against raw JSONL."""
from pathlib import Path
from decimal import Decimal, ROUND_FLOOR
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
out = root / '.playwright-mcp/imbalance-evidence'
read = lambda p: json.loads(p.read_text(encoding='utf-8-sig'))
digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
names = ['ui-results.json', 'recording-results.json', 'layout-results.json']+[n+'-regression.json' for n in ['footprint', 'alignment', 'chart', 'cvd', 'vwap']]
suites = {}
for name in names:
    result = read(out/name)
    assert result['passed'] and all(c['passed'] for c in result['checks']), name
    suites[name] = dict(passed=True, checks=len(result['checks']), sha256=digest(out/name))
reference = read(out/'reference.json')
assert reference['sourceSha256'] == digest(root/'.playwright-mcp/market-flow-evidence/source-aggtrades.json')
recording_result = read(out/'recording-results.json')
matches = list((root/'tools/Alpheon.UiPreview/App_Data/MarketFlow').rglob(recording_result['recordingId']+'.jsonl'))
assert len(matches) == 1
recording = matches[0]
records = [json.loads(line) for line in recording.read_text(encoding='utf-8').splitlines()]
assert records[0]['version'] == 1 and records[0]['symbol'] == 'SOLUSDT'
grouped = {}
bad = set()
previous = None
pending = False
events = gaps = 0
for r in records:
    if r['kind'] == 'interruption':
        pending = True
        gaps += 1
        if previous is not None:
            bad.add(previous['T']//5000*5)
    if r['kind'] != 'trade':
        continue
    trade = r['data']
    time = trade['T']//5000*5
    if previous is not None:
        assert trade['a'] > previous['a'] and trade['T'] >= previous['T']
        if trade['a'] != previous['a']+1:
            gaps += 1
            bad.add(previous['T']//5000*5)
            bad.add(time)
    if pending:
        bad.add(time)
    pending = False
    events += 1
    price = Decimal(trade['p'])
    key = int((price/Decimal('0.01')).to_integral_value(rounding=ROUND_FLOOR))
    level = grouped.setdefault(time, {}).setdefault(key, dict(buy=Decimal(0), sell=Decimal(0)))
    level['sell' if trade['m'] else 'buy'] += price*Decimal(trade['q'])
    previous = trade
assert records[-1]['kind'] == 'end' and records[-1]['healthy'] and records[-1]['events'] == events and records[-1]['gaps'] == gaps
times = sorted(grouped)
expected = {}
for time, levels in grouped.items():
    partial = time in (times[0], times[-1]) or time in bad
    for side, offset, opposite in [('buy', -1, 'sell'), ('sell', 1, 'buy')]:
        flags = set()
        for key, value in levels.items():
            denominator = levels.get(key+offset, {}).get(opposite)
            ratio = value[side]/denominator if denominator is not None and denominator > 0 else None
            marked = not partial and value[side] > 0 and ratio is not None and ratio+Decimal('1e-12') >= 3
            if marked:
                flags.add(key)
            expected[time, key, side] = dict(ratio=ratio, marked=marked, stack=0)
        for key in flags:
            low = high = key
            while low-1 in flags:
                low -= 1
            while high+1 in flags:
                high += 1
            expected[time, key, side]['stack'] = high-low+1 if high-low+1 >= 3 else 0
compared = marked_count = stacked_count = 0
for cell in recording_result['first']['cells']:
    time, key = int(cell['time']), int(cell['key'])
    assert (cell['partial'] == 'true') == (time in (times[0], times[-1]) or time in bad)
    assert (cell['discontinuous'] == 'true') == (time in bad)
    for s in cell['sides']:
        side = s['fpSide']
        value = grouped[time].get(key, {}).get(side, Decimal(0))
        assert abs(Decimal(cell[side])-value) <= Decimal('0.000001')
        item = expected.get((time, key, side), dict(ratio=None, marked=False, stack=0))
        assert (s['imbalance'] == 'true') == item['marked'] and int(s['stacked']) == item['stack']
        if item['ratio'] is None:
            assert s['ratio'] == ''
        else:
            assert abs(Decimal(s['ratio'])-item['ratio']) <= Decimal('1e-9')*max(Decimal(1), item['ratio'])
        compared += 1
        marked_count += item['marked']
        stacked_count += item['stack'] > 0
audit = dict(passed=True, recordingId=recording_result['recordingId'], events=events, gaps=gaps, sha256=digest(recording), comparedVisibleSides=compared,
             comparedBuckets=len(recording_result['first']['times']), markedSides=marked_count, stackedSides=stacked_count, boundary='Existing actual public-trade recording; no new live capture.')
(out/'recording-audit.json').write_text(json.dumps(audit, indent=2), encoding='utf-8')
shutil.copy2(recording, out/recording.name)
for name in ['web-build.txt', 'preview-build.txt']:
    build = (out/name).read_text(encoding='utf-8')
    assert 'Build succeeded.' in build and '0 Warning(s)' in build and '0 Error(s)' in build
manifest = read(root/'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity', '')).name == 'market-chart-footprint.js' for a in manifest['Assets'])
layout = read(out/'layout-results.json')
geometry = [m for check in layout['checks'] if check['name'].startswith('stacked-column-edges') for m in check['detail']]
assert len(geometry) == 20 and all(int(m['columns']) == m['actualColumns'] for m in geometry)
report = dict(passed=True, date='2026-10-18', checks=sum(s['checks'] for s in suites.values()), suites=suites,
              reference=dict(events=reference['events'], bars=len(reference['times']), cases=len(reference['cases']), comparedObservedSides=sum(len(r['levels'])*2 for c in reference['cases'] for r in c['rows']),
                             markedSides=sum(v['marked'] for c in reference['cases'] for r in c['rows'] for l in r['levels'] for v in l['comparison'].values()), stackedSides=sum(v['stack'] > 0 for c in reference['cases'] for r in c['rows'] for l in r['levels'] for v in l['comparison'].values()), sha256=reference['sourceSha256']),
              layout=dict(configurations=len(geometry), maximumDriftPx=max(m['drift'] for m in geometry)), recordingAudit=audit, productionAssetIncluded=True,
              builds=dict(Web='0 warnings / 0 errors', UiPreview='0 warnings / 0 errors'), boundary='Production chart components in local Blazor. Saved genuine public trades; invalid/gap/boundary cases explicitly simulated. No new live capture or production deployment.')
(out/'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-footprint-imbalance-20261018')
target.mkdir(parents=True, exist_ok=True)
for name in [*names, 'reference.json', 'results.json', 'recording-audit.json', recording.name, 'web-build.txt', 'preview-build.txt', 'imbalance-desktop.png', 'imbalance-mobile.png', 'imbalance-detail-desktop.png']:
    shutil.copy2(out/name, target/name)
print(json.dumps(dict(passed=True, checks=report['checks'], referenceSides=report['reference']['comparedObservedSides'], recordingSides=compared, maxDrift=report['layout']['maximumDriftPx'], target=str(target))))
