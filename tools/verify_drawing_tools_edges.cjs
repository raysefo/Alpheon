// Full browser E2E: native touch, appearance/forced colors, persisted new schemas and disposal.
async page => {
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a180cc-1a90-7a52-b86d-0e9fac136ca5/chart-tools';
    const ctx = await page.context().browser().newContext({ viewport: { width: 375, height: 1100 }, isMobile: true, hasTouch: true, deviceScaleFactor: 1, timezoneId: 'Europe/Istanbul' });
    const p = await ctx.newPage(), checks = [], errors = [];
    p.on('pageerror', e => errors.push(e.message));
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    const settle = () => p.evaluate(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))));
    const svg = () => p.locator('.drawing-overlay'), rows = () => svg().evaluate(e => JSON.parse(e.dataset.rendered || '[]'));
    const models = ds => JSON.stringify(ds.map(({ id, type, a, b }) => ({ id, type, a, ...(b ? { b } : {}) })));
    const open = async panel => { if (await p.locator('.market-controls').isHidden()) await p.getByRole('button', { name: panel === 'drawings' ? 'Çizimler' : 'Paneller', exact: true }).tap(); await p.getByLabel('Araç paneli', { exact: true }).selectOption(panel); await settle(); };
    const center = async () => { await svg().evaluate(e => e.scrollIntoView({ block: 'center', behavior: 'instant' })); await settle(); };
    const tap = async (x, y) => { const b = await svg().boundingBox(); await p.touchscreen.tap(b.x + b.width * x, b.y + b.height * y); await settle(); };
    const tool = async name => { await open('drawings'); await p.getByRole('button', { name, exact: true }).tap(); await center(); };
    let failure;
    try {
        await p.goto('http://127.0.0.1:5199/akis-dogrulama'); await p.waitForFunction(() => document.querySelector('.market-chart-client')?.dataset.chartReady === 'true');
        const source = await (await p.request.get('http://127.0.0.1:5199/flow-evidence/snapshot')).json();
        await open('panels'); for (const key of ['rsi', 'atr', 'flow', 'cvd', 'vwap', 'footprint', 'profile']) { const b = p.locator(`[data-study=${key}]`); if (await b.isVisible() && await b.getAttribute('aria-pressed') === 'true') await b.tap(); }
        const cdp = await ctx.newCDPSession(p);
        const drag = async (x, y, dx, dy) => { await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y, radiusX: 1, radiusY: 1 }] }); for (let i = 1; i <= 6; i++) await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: x + dx * i / 6, y: y + dy * i / 6, radiusX: 1, radiusY: 1 }] }); await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] }); await settle(); };
        await tool('Ölçüm cetveli'); await tap(.2, .7); await tap(.77, .27); let ruler = (await rows()).find(d => d.type === 'measure');
        check('native-touch-creates-ruler-and-real-metrics', !!ruler && ruler.metrics.seconds > 0 && ruler.metrics.percent > 0);
        await center(); let box = await svg().boundingBox(); await drag(box.x + ruler.x2, box.y + ruler.y2, -18, 18); const movedRuler = (await rows()).find(d => d.id === ruler.id);
        check('native-touch-edits-ruler-endpoint', movedRuler.a.time === ruler.a.time && movedRuler.a.price === ruler.a.price && (movedRuler.b.time !== ruler.b.time || movedRuler.b.price !== ruler.b.price));
        await tool('Dikdörtgen bölge'); await tap(.16, .18); await tap(.7, .7); let region = (await rows()).find(d => d.type === 'rectangle');
        check('native-touch-creates-region', !!region && await svg().locator('.drawing-region-hit').count() === 1);
        await center(); box = await svg().boundingBox(); await drag(box.x + (region.x1 + region.x2) / 2, box.y + (region.y1 + region.y2) / 2, 12, -14); const movedRegion = (await rows()).find(d => d.id === region.id);
        check('native-touch-moves-whole-region', movedRegion.a.price !== region.a.price && movedRegion.b.price !== region.b.price && Math.abs((movedRegion.a.price - region.a.price) - (movedRegion.b.price - region.b.price)) < .011);
        await tool('Fibonacci'); await tap(.27, .74); await tap(.83, .23); let fib = (await rows()).find(d => d.type === 'fibonacci');
        check('native-touch-creates-Fibonacci', fib?.retracements.length === 7);
        await center(); box = await svg().boundingBox(); await drag(box.x + fib.x2, box.y + fib.y2, -16, 20); const movedFib = (await rows()).find(d => d.id === fib.id);
        check('native-touch-edits-Fibonacci-endpoint', movedFib.a.time === fib.a.time && movedFib.a.price === fib.a.price && movedFib.b.price !== fib.b.price);
        const original = models(await rows());
        for (const colorScheme of ['light', 'dark']) {
            await p.emulateMedia({ colorScheme }); await settle();
            const captions = await svg().locator('.drawing-caption').evaluateAll(es => es.map(e => { const b = e.getBoundingClientRect(), s = getComputedStyle(e); return { top: b.top, bottom: b.bottom, fill: s.fill, stroke: s.stroke }; }).sort((a, b) => a.top - b.top));
            check(`${colorScheme}-captions-readable-and-not-overlapping`, captions.length > 0 && captions.every((b, i) => b.fill !== b.stroke && (!i || b.top >= captions[i - 1].bottom)), captions);
            check(`${colorScheme}-new-tool-targets-and-page-contained`, await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1) && await p.locator('[data-draw-tool]').evaluateAll(es => es.every(e => e.getBoundingClientRect().height >= 44)));
        }
        await p.emulateMedia({ forcedColors: 'active' }); await settle();
        check('forced-colors-caption-uses-distinct-system-ink', await svg().locator('.drawing-caption').evaluateAll(es => es.length > 0 && es.every(e => getComputedStyle(e).fill !== getComputedStyle(e).stroke)));
        await p.screenshot({ path: out + '/advanced-forced-colors-mobile.png', fullPage: false });
        await p.emulateMedia({ forcedColors: 'none', colorScheme: 'light' });
        await open('drawings'); await p.getByRole('button', { name: 'Çizim seçimini iptal et', exact: true }).tap(); await p.getByLabel('Görünür mum', { exact: true }).selectOption('45'); await center();
        const range = await p.locator('.market-chart-client').getAttribute('data-range-from'); box = await svg().boundingBox();
        const blank = await p.evaluate(box => { for (const fy of [.05, .12, .88, .95, .4]) for (const fx of [.1, .35, .6]) { const x = box.x + box.width * fx, y = box.y + box.height * fy, e = document.elementFromPoint(x, y); if (e?.tagName === 'CANVAS' && e.closest('.market-canvas')) return { x, y, tag: e.tagName }; } return null; }, box);
        check('pan-start-is-an-actual-empty-price-canvas', blank?.tag === 'CANVAS', blank);
        await drag(blank.x, blank.y, box.width * .28, 0);
        check('native-touch-empty-area-retains-pan', await p.locator('.market-chart-client').getAttribute('data-range-from') !== range && models(await rows()) === original, { range, after: await p.locator('.market-chart-client').getAttribute('data-range-from'), blank, original, actual: models(await rows()) });
        await p.reload(); await p.waitForFunction(() => document.querySelector('.market-drawings')?.dataset.count === '3'); await settle();
        check('native-touch-models-survive-reload', models(await rows()) === original);
        await open('drawings'); await p.getByLabel('Seçili çizim', { exact: true }).selectOption(fib.id); await center();
        await p.locator('.market-canvas').screenshot({ path: out + '/advanced-touch-chart.png' });
        const edge = await p.evaluate(async source => {
            const { create } = await import('/Components/MarketChart.razor.js');
            const base = { symbol: 'SOLUSDT', asset: 'USDT', flowChart: true, drawingScope: 'advanced-schema', candles: source.candles.map(c => ({ ...c, time: Date.parse(c.timestamp) / 1000 })), flow: source.flow.map(f => ({ ...f, time: Date.parse(f.timestamp) / 1000 })) };
            const a = { time: base.candles[10].time, price: 101.8 }, b = { time: base.candles[30].time, price: 101.94 };
            const valid = ['measure', 'rectangle', 'fibonacci'].map((type, i) => ({ id: 'new-' + i, type, a, b }));
            const tick = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)));
            const mount = async (scope, payload) => {
                const data = { ...base, drawingScope: scope }, key = 'alpheon:drawings:v1:' + JSON.stringify([scope, data.symbol, data.asset]), raw = JSON.stringify(payload);
                localStorage.setItem(key, raw); const shell = document.querySelector('.market-chart').cloneNode(false), host = document.createElement('div'); shell.append(host); document.body.append(shell);
                const timers = new Set(), originalSet = window.setInterval, originalClear = window.clearInterval;
                window.setInterval = (...args) => { const id = originalSet(...args); timers.add(id); return id; }; window.clearInterval = id => { timers.delete(id); return originalClear(id); };
                const widget = create(host, data); await tick();
                const result = { storage: host.querySelector('.market-drawings').dataset.storage, count: host.querySelector('.market-drawings').dataset.count, unchanged: localStorage.getItem(key) === raw, notices: host.querySelectorAll('.market-price-notice').length };
                widget.dispose(); await tick(); result.disposed = host.querySelectorAll('.drawing-overlay,.market-price-notice').length === 0 && timers.size === 0;
                window.setInterval = originalSet; window.clearInterval = originalClear; shell.remove(); return result;
            };
            const restored = await mount('new-valid', { version: 2, items: valid });
            const invalid = [
                { version: 1, items: valid }, { version: 2, items: [{ ...valid[0], b: null }] },
                { version: 2, items: [{ ...valid[1], b: { ...b, price: a.price } }] },
                { version: 2, items: [{ ...valid[2], b: { ...b, time: a.time } }] },
                { version: 2, items: [{ ...valid[0], alert: { state: 'armed', direction: 'above', armedAt: Date.now() } }] },
                { version: 2, items: [{ id: 'alert', type: 'horizontal', a, alert: { state: 'armed', direction: 'sideways', armedAt: Date.now() } }] },
                { version: 2, items: [{ id: 'alert', type: 'horizontal', a, alert: { state: 'triggered', direction: 'above', armedAt: Date.now(), firedAt: 1, observedPrice: 102 } }] },
                { version: 2, items: [...valid, { ...valid[0] }] }
            ];
            const rejected = []; for (let i = 0; i < invalid.length; i++) rejected.push(await mount('new-invalid-' + i, invalid[i]));
            const legacy = await mount('legacy-unchanged', { version: 1, items: [{ id: 'old-horizontal', type: 'horizontal', a }, { id: 'old-trend', type: 'trend', a, b }] });
            return { restored, rejected, legacy };
        }, source);
        check('version-two-restores-all-new-types-without-rewrite', edge.restored.count === '3' && edge.restored.storage === 'browser' && edge.restored.unchanged);
        check('new-invalid-types-alerts-and-duplicate-ids-preserve-old-data', edge.rejected.every(e => e.count === '0' && e.storage === 'unavailable' && e.unchanged), edge.rejected);
        check('version-one-legacy-load-stays-byte-identical', edge.legacy.count === '2' && edge.legacy.storage === 'browser' && edge.legacy.unchanged);
        check('dispose-cleans-overlays-notices-and-intervals', [edge.restored, edge.legacy, ...edge.rejected].every(e => e.disposed));
        check('no-browser-errors', errors.length === 0, errors);
    } catch (error) { failure = error.stack || error.message; await p.screenshot({ path: out + '/advanced-edges-failure.png', fullPage: true }).catch(() => {}); }
    await ctx.close();
    return { passed: !failure, checks, errors, failure, boundary: 'Production browser widgets with recorded public source, native Chromium touch emulation and explicit malformed localStorage cases; not physical-device or production-authentication acceptance.' };
}
