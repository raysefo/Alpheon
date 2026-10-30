"""Validate and collect the three approved terminal features and their E2E evidence."""
from pathlib import Path
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
out = root / '.playwright-mcp/market-terminal-evidence'
read = lambda p: json.loads(p.read_text(encoding='utf-8-sig'))
digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
for src, name in [('multi-symbol-evidence/service-results.json', 'symbols-service-results.json'),
                  ('market-flow-evidence/service-results.json', 'flow-service-results.json')]:
    shutil.copy2(root / '.playwright-mcp' / src, out / name)
names = [n + '-results.json' for n in ['timeframes', 'symbols-ui', 'pair', 'terminal', 'edges', 'chart', 'drawings', 'vwap', 'alignment', 'imbalance', 'symbols-service', 'flow-service']]
suites = {}
for name in names:
    result = read(out / name)
    assert result['passed'] and all(c['passed'] for c in result['checks']), name
    suites[name] = dict(checks=len(result['checks']), sha256=digest(out / name))
assert sum(s['checks'] for s in suites.values()) == 383
for name in ['web-build.txt', 'preview-build.txt']:
    build = (out / name).read_text(encoding='utf-8-sig')
    assert 'Build succeeded.' in build and '0 Error(s)' in build, name
manifest = read(root / 'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assets = {Path(a.get('Identity', '')).name for a in manifest['Assets']}
assert {'market-chart-timeframe.js', 'market-chart-sync.js', 'market-chart-price-steps.js'} <= assets
provider = read(out / 'provider-read.json')
assert provider['metadataStatus'] == 200 and len(provider['sources']) == 3
for source in provider['sources']:
    assert source['status'] == 200 and len(source['packets']) == 1000
    assert all(float(p['p']) > 0 and float(p['q']) > 0 and p['T'] > 0 and isinstance(p['m'], bool) for p in source['packets'])
files = ['src/Alpheon.Application/MarketFlow.cs', 'src/Alpheon.Contracts/MarketFlowContracts.cs',
         'src/Alpheon.Infrastructure/Services/MarketFlowService.cs']
files += ['src/Alpheon.Web/Components/' + p for p in ['MarketChart.razor', 'MarketChart.razor.js', 'MarketChart.razor.css', 'MarketChartPair.razor', 'MarketChartPair.razor.css', 'Pages/MarketFlow.razor', 'Pages/MarketFlow.razor.css']]
files += ['src/Alpheon.Web/wwwroot/js/market-chart-' + p + '.js' for p in ['timeframe', 'sync', 'price-steps', 'layout', 'cvd', 'vwap', 'footprint', 'profile', 'drawings']]
images = [('chart-pair-evidence', n) for n in ['pair-desktop.png', 'pair-mobile-primary.png', 'pair-mobile-secondary.png']]
images += [('multi-symbol-evidence', n) for n in ['symbols-desktop.png', 'symbols-mobile.png']]
for folder, name in images:
    shutil.copy2(root / '.playwright-mcp' / folder / name, out / name)
report = dict(passed=True, date='2026-10-25', checks=383, suites=suites,
              productionAssetsIncluded=True, implementationSha256={f: digest(root / f) for f in files},
              providerRead=dict(requests=4, events=3000, fetchedAt=provider['fetchedAt'], sha256=digest(out / 'provider-read.json')),
              builds=dict(Web='success / 0 errors', UiPreview='success / 0 errors', restore='Local cache, NuGetAudit=false; existing Pkcs advisories not remediated'),
              boundary='Local production components, saved genuine public SOL trades and explicit synthetic symbol/HTTP/storage faults with actual durable files. Separate four public GETs captured current metadata and 1000 BTC/ETH/SOL packets. No three-symbol live UI capture, real authentication/account/order, physical-device or production-deployment acceptance.')
(out / 'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-terminal-steps-20261025')
target.mkdir(parents=True, exist_ok=True)
for name in [*names, 'results.json', 'provider-read.json', 'web-build.txt', 'preview-build.txt', *[n for _, n in images]]:
    shutil.copy2(out / name, target / name)
shutil.copy2(root / 'docs/product/MARKET-TERMINAL-NEXT-STEPS.md', target / 'MARKET-TERMINAL-NEXT-STEPS.md')
print(json.dumps(dict(passed=True, checks=383, target=str(target))))
