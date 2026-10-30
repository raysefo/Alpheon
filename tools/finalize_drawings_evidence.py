"""Collect completed drawing UI/gesture/storage E2E and current static-asset/build evidence."""
from pathlib import Path
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
out = root/'.playwright-mcp/drawings-evidence'
read = lambda p: json.loads(p.read_text(encoding='utf-8-sig'))
digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
names = ['ui-results.json', 'edges-results.json', 'geometry-results.json']+[n+'-regression.json' for n in ['chart', 'indicators', 'vwap', 'imbalance']]
suites = {}
for name in names:
    result = read(out/name)
    assert result['passed'] and all(c['passed'] for c in result['checks']), name
    suites[name] = dict(passed=True, checks=len(result['checks']), sha256=digest(out/name))
for name in ['web-build.txt', 'preview-build.txt']:
    build = (out/name).read_text(encoding='utf-8')
    assert 'Build succeeded.' in build and '0 Warning(s)' in build and '0 Error(s)' in build
manifest = read(root/'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity', '')).name == 'market-chart-drawings.js' for a in manifest['Assets'])
source = root/'.playwright-mcp/market-flow-evidence/source-aggtrades.json'
assert digest(source) == read(source.with_name('source.json'))['sha256']
ui = read(out/'ui-results.json')
ownership = next(c for c in ui['checks'] if c['name'] == 'server-owner-scope-hashed-and-model-persisted')
expected_scope = hashlib.sha256(b'11111111111111111111111111111111\0fixture\0flow-evidence').hexdigest().upper()
assert ownership['passed'] and ownership['detail'] == [expected_scope, 'SOLUSDT', 'USDT']
geometry = read(out/'geometry-results.json')
axis = next(c['detail'] for c in geometry['checks'] if c['name'] == 'price-axis-scale-moves-pixels-not-stored-prices')
touch = next(c['detail'] for c in geometry['checks'] if c['name'] == 'native-touch-drags-endpoint-without-chart-pan')
assert axis['beforeY'] != axis['afterY'] and touch['before']['b'] != touch['after']['b']
assert not any(e['type'] == 'pointercancel' for e in touch['events'])
files = ['src/Alpheon.Web/Components/MarketChart.razor', 'src/Alpheon.Web/Components/MarketChart.razor.js', 'src/Alpheon.Web/Components/MarketChart.razor.css',
         'src/Alpheon.Web/Components/Pages/MarketFlow.razor', 'src/Alpheon.Web/wwwroot/js/market-chart-drawings.js']
report = dict(passed=True, date='2026-10-19', checks=sum(s['checks'] for s in suites.values()), suites=suites,
              publicSource=dict(events=1000, sha256=digest(source)), fixtureOwnerScopeVerified=True, productionAssetIncluded=True,
              geometry=dict(priceScale=axis, nativeTouchEvents=len(touch['events']), pointerCancellation=False), implementationSha256={f:digest(root/f) for f in files},
              builds=dict(Web='0 warnings / 0 errors', UiPreview='0 warnings / 0 errors'),
              boundary='Production components in local Blazor, saved genuine public trades and existing JSONL recording. Native desktop pointers and Chromium touch emulation; storage/owner faults explicitly simulated. No physical-device, production-authentication, new live capture, order, cloud-sync or deployment acceptance.')
(out/'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-chart-drawings-20261019')
target.mkdir(parents=True, exist_ok=True)
for name in [*names, 'results.json', 'web-build.txt', 'preview-build.txt', 'drawings-price-desktop.png', 'drawings-tools-desktop.png', 'drawings-price-mobile.png', 'drawings-tools-mobile.png', 'drawings-touch-price.png', 'drawings-touch-tools.png']:
    shutil.copy2(out/name, target/name)
shutil.copy2(root/'docs/product/CHART-DRAWINGS.md', target/'CHART-DRAWINGS.md')
print(json.dumps(dict(passed=True, checks=report['checks'], target=str(target))))
