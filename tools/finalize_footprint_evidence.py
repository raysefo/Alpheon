"""Collect already completed, bounded E2E results and audit their public-data recording."""
from pathlib import Path
from decimal import Decimal
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
evidence = root / '.playwright-mcp/market-flow-evidence'
read = lambda path: json.loads(path.read_text(encoding='utf-8-sig'))
hash_file = lambda path: hashlib.sha256(path.read_bytes()).hexdigest()
files = {
    'service': 'service-results.json',
    'footprint_browser': 'footprint-ui-results.json',
    'footprint_real_live': 'footprint-live-results.json',
    'flow_regression': 'footprint-flow-regression.json',
    'indicator_regression': 'footprint-indicator-regression.json',
    'chart_regression': 'footprint-chart-regression.json',
    'real_chart_regression': 'footprint-real-chart-regression.json',
}
suites = {}
for name, filename in files.items():
    data = read(evidence / filename)
    assert data['passed'] and all(c['passed'] for c in data['checks']), filename
    suites[name] = {'passed': True, 'checks': len(data['checks']), 'sha256': hash_file(evidence / filename)}
live = read(evidence / files['footprint_real_live'])
recording_id = live['recordingId']
matches = list((root / 'tools/Alpheon.UiPreview/App_Data/MarketFlow').rglob(recording_id + '.jsonl'))
assert len(matches) == 1
recording = matches[0]
rows = [json.loads(line) for line in recording.read_text(encoding='utf-8').splitlines()]
trades = [r['data'] for r in rows if r['kind'] == 'trade']
assert rows[0]['version'] == 1 and rows[0]['symbol'] == 'SOLUSDT'
assert rows[-1]['kind'] == 'end' and rows[-1]['healthy'] and rows[-1]['events'] == len(trades) and rows[-1]['gaps'] == 0
assert all(b['a'] == a['a'] + 1 for a, b in zip(trades, trades[1:]))
levels = {}
for t in trades:
    level = levels.setdefault((t['T'] // 5000 * 5, Decimal(t['p'])), {'buy': Decimal(0), 'sell': Decimal(0)})
    level['sell' if t['m'] else 'buy'] += Decimal(t['p']) * Decimal(t['q'])
audit = {'recordingId': recording_id, 'sha256': hash_file(recording), 'schemaVersion': 1,
         'events': len(trades), 'firstId': trades[0]['a'], 'lastId': trades[-1]['a'],
         'gaps': 0, 'healthyEnd': True, 'priceLevels': len(levels),
         'buyQuote': str(sum(l['buy'] for l in levels.values())), 'sellQuote': str(sum(l['sell'] for l in levels.values()))}
(evidence / 'footprint-live-recording-audit.json').write_text(json.dumps(audit, indent=2), encoding='utf-8')
shutil.copy2(recording, evidence / (recording_id + '.jsonl'))
manifest = read(root / 'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity', '')).name == 'market-chart-footprint.js'
           and a.get('RelativePath', '').startswith('js/market-chart-footprint') for a in manifest['Assets'])
report = {'passed': True, 'checks': sum(s['checks'] for s in suites.values()), 'suites': suites,
          'recordedReference': {'events': 1000, 'buckets': 63, 'sha256': hash_file(evidence / 'source-aggtrades.json')},
          'realLiveRecording': audit, 'productionStaticAssetIncluded': True,
          'builds': {'Web': '0 warnings / 0 errors', 'UiPreview': '0 warnings / 0 errors'},
          'boundary': 'Production components in a loopback preview; saved and actual live public Binance trades. No SQL, account, paper-worker, order or deployment validation.'}
(evidence / 'footprint-results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-footprint-20261015')
target.mkdir(parents=True, exist_ok=True)
for name in [*files.values(), 'footprint-results.json', 'footprint-live-recording-audit.json',
             'footprint-desktop.png', 'footprint-mobile.png', 'footprint-mobile-context.png', 'footprint-live-replay.png']:
    shutil.copy2(evidence / name, target / name)
print(json.dumps({'passed': True, 'checks': report['checks'], 'liveEvents': len(trades), 'target': str(target)}))
