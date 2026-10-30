"""Collect browser evidence and independently audit live AVWAP from raw public JSONL."""
from pathlib import Path
from decimal import Decimal
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
out = root / '.playwright-mcp/vwap-evidence'
read = lambda p: json.loads(p.read_text(encoding='utf-8-sig'))
digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
names = ['ui-results.json', 'live-results.json'] + [n+'-regression.json' for n in ['chart', 'indicators', 'flow', 'footprint', 'profile', 'alignment', 'real-chart', 'cvd']]
suites = {}
for name in names:
    data = read(out / name)
    assert data['passed'] and all(c['passed'] for c in data['checks']), name
    suites[name] = dict(passed=True, checks=len(data['checks']), sha256=digest(out / name))
live = read(out / 'live-results.json')
matches = list((root / 'tools/Alpheon.UiPreview/App_Data/MarketFlow').rglob(live['recordingId']+'.jsonl'))
assert len(matches) == 1
recording = matches[0]
records = [json.loads(line) for line in recording.read_text(encoding='utf-8').splitlines()]
assert records[0]['version'] == 1 and records[0]['symbol'] == 'SOLUSDT'
totals = {}
bad = set()
previous = None
pending = False
events = gaps = 0
for record in records:
    if record['kind'] == 'interruption':
        gaps += 1
        pending = True
        if previous is not None:
            bad.add(previous['T']//5000*5)
    if record['kind'] != 'trade':
        continue
    trade = record['data']
    at = trade['T']//5000*5
    if previous is not None:
        assert trade['a'] > previous['a'] and trade['T'] >= previous['T']
        if trade['a'] != previous['a']+1:
            gaps += 1
            bad.add(previous['T']//5000*5)
            bad.add(at)
    if pending:
        bad.add(at)
    pending = False
    events += 1
    quote, qty = totals.get(at, (Decimal(0), Decimal(0)))
    q = Decimal(trade['q'])
    totals[at] = (quote+Decimal(trade['p'])*q, qty+q)
    previous = trade
assert records[-1]['kind'] == 'end' and records[-1]['healthy'] and records[-1]['events'] == events and records[-1]['gaps'] == gaps
expected = []
segment = previous_time = None
quote = qty = Decimal(0)
for time, (value, amount) in sorted(totals.items()):
    if time in bad:
        segment = None
        previous_time = time
        continue
    if previous_time is not None and time-previous_time != 5:
        segment = None
    if segment is None:
        segment = []
        expected.append(segment)
        quote = qty = Decimal(0)
    quote += value
    qty += amount
    segment.append(dict(time=time, value=quote/qty))
    previous_time = time
actual = live['stopped']['points']
assert len(actual) == len(expected)
compared = 0
max_error = Decimal(0)
for observed, reference in zip(actual, expected):
    assert len(observed) == len(reference)
    for a, b in zip(observed, reference):
        error = abs(Decimal(str(a['value']))-b['value'])
        assert a['time'] == b['time'] and error <= Decimal('0.000000001')
        max_error = max(max_error, error)
        compared += 1
audit = dict(passed=True, recordingId=live['recordingId'], events=events, gaps=gaps, healthyEnd=True, sha256=digest(recording), segments=len(expected), pointsCompared=compared,
             excludedDiscontinuousBuckets=sorted(bad), lastValue=str(expected[-1][-1]['value']), maximumAbsoluteError=str(max_error), unit='USDT per SOL')
(out / 'live-recording-audit.json').write_text(json.dumps(audit, indent=2), encoding='utf-8')
shutil.copy2(recording, out / recording.name)
reference = read(out / 'reference.json')
assert reference['sourceSha256'] == digest(root / '.playwright-mcp/market-flow-evidence/source-aggtrades.json')
manifest = read(root / 'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity', '')).name == 'market-chart-vwap.js' for a in manifest['Assets'])
for name in ['web-build.txt', 'preview-build.txt']:
    build = (out / name).read_text(encoding='utf-8')
    assert 'Build succeeded.' in build and '0 Warning(s)' in build and '0 Error(s)' in build
report = dict(passed=True, date='2026-10-17', checks=sum(s['checks'] for s in suites.values()), suites=suites,
              reference=dict(events=reference['events'], bars=len(reference['times']), cases=len(reference['cases']), points=sum(len(c['points']) for c in reference['cases']), sha256=reference['sourceSha256']),
              liveAudit=audit, productionAssetIncluded=True, builds=dict(Web='0 warnings / 0 errors', UiPreview='0 warnings / 0 errors'),
              boundary='Local Blazor preview with production components. Genuine saved and actual live public trades; interruptions/invalid inputs explicitly simulated. No SQL/account/worker/order/deployment acceptance.')
(out / 'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-anchored-vwap-20261017')
target.mkdir(parents=True, exist_ok=True)
artifacts = [*names, 'reference.json', 'results.json', 'live-recording-audit.json', recording.name, 'web-build.txt', 'preview-build.txt',
             'vwap-controls-desktop.png', 'vwap-price-desktop.png', 'vwap-controls-mobile.png', 'vwap-price-mobile.png', 'vwap-live-controls.png', 'vwap-live-chart.png']
for name in artifacts:
    shutil.copy2(out / name, target / name)
print(json.dumps(dict(passed=True, checks=report['checks'], liveEvents=events, livePoints=compared, maximumAbsoluteError=str(max_error), target=str(target))))
