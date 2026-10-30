"""Collect terminal layout E2E, regression, static-asset and build evidence."""
from pathlib import Path
import hashlib
import json
import shutil

root = Path(__file__).resolve().parents[1]
out = root / '.playwright-mcp/terminal-evidence'
read = lambda p: json.loads(p.read_text(encoding='utf-8-sig'))
digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
names = ['ui-results.json', 'edges-results.json', 'drawings-results.json'] + [
    n + '-regression.json' for n in ['chart', 'vwap', 'alignment', 'imbalance']]
suites = {}
for name in names:
    result = read(out / name)
    assert result['passed'] and all(c['passed'] for c in result['checks']), name
    suites[name] = dict(passed=True, checks=len(result['checks']), sha256=digest(out / name))
for name, warnings in [('web-build.txt', 4), ('preview-build.txt', 0)]:
    build = (out / name).read_text(encoding='utf-8')
    assert 'Build succeeded.' in build and '0 Error(s)' in build and f'{warnings} Warning(s)' in build, name
manifest = read(root / 'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity', '')).name == 'market-chart-layout.js' for a in manifest['Assets'])
source = root / '.playwright-mcp/market-flow-evidence/source-aggtrades.json'
assert digest(source) == read(source.with_name('source.json'))['sha256']
ui = read(out / 'ui-results.json')
full = next(c['detail'] for c in ui['checks'] if c['name'] == 'native-fullscreen-fills-viewport-and-fits-chart')
assert full['native'] and full['canvasBottom'] <= full['vh']
checks = sum(s['checks'] for s in suites.values())
assert checks == 194, checks
files = ['src/Alpheon.Web/Components/MarketChart.razor',
         'src/Alpheon.Web/Components/MarketChart.razor.js',
         'src/Alpheon.Web/Components/MarketChart.razor.css',
         'src/Alpheon.Web/wwwroot/js/market-chart-layout.js']
report = dict(passed=True, date='2026-10-25', checks=checks, suites=suites,
              publicSource=dict(events=1000, sha256=digest(source)),
              nativeFullscreen=full, fixtureOwnerScopeVerified=True, productionAssetIncluded=True,
              implementationSha256={f: digest(root / f) for f in files},
              builds=dict(Web=dict(errors=0, warnings=4, existingDependency='System.Security.Cryptography.Pkcs 9.0.11, NU1902/NU1903'),
                          UiPreview=dict(errors=0, warnings=0)),
              boundary='Local production Blazor components with saved genuine public trades and existing recording. Real Chromium fullscreen and responsive emulation; owner/storage/API faults explicitly simulated. No new live capture, real authentication/account/order, physical-device or deployment acceptance.')
(out / 'results.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
target = Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-terminal-20261025')
target.mkdir(parents=True, exist_ok=True)
images = ['terminal-full-desktop.png', 'terminal-full-mobile.png', 'terminal-full-mobile-tools.png',
          'terminal-price-desktop.png', 'terminal-context-desktop.png']
for name in [*names, 'results.json', 'web-build.txt', 'preview-build.txt', *images]:
    assert (out / name).stat().st_size > 0, name
    shutil.copy2(out / name, target / name)
shutil.copy2(root / 'docs/product/TERMINAL-LAYOUT.md', target / 'TERMINAL-LAYOUT.md')
print(json.dumps(dict(passed=True, checks=checks, target=str(target))))
