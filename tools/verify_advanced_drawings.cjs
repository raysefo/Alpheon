// E2E: native user gestures on the production Blazor chart and recorded public candles.
async page => {
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a180cc-1a90-7a52-b86d-0e9fac136ca5/chart-tools';
    const ctx = await page.context().browser().newContext({ viewport: { width: 1440, height: 1200 }, timezoneId: 'Europe/Istanbul' });
    const p = await ctx.newPage(), checks = [], errors = [], consoleErrors = [];
    p.on('pageerror', e => errors.push(e.message)); p.on('console', m => { if (m.type() === 'error') consoleErrors.push(m.text()); });
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    const settle = () => p.evaluate(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))));
    const svg = () => p.locator('.drawing-overlay'), host = () => p.locator('.market-drawings');
    const rows = () => svg().evaluate(e => JSON.parse(e.dataset.rendered || '[]'));
    const models = ds => JSON.stringify(ds.map(({ id, type, a, b }) => ({ id, type, a, ...(b ? { b } : {}) })));
    const ready = () => p.waitForFunction(() => document.querySelector('.market-chart-client')?.dataset.chartReady === 'true');
    const open = async panel => { if (await p.locator('.market-controls').isHidden()) await p.getByRole('button', { name: panel === 'drawings' ? 'Çizimler' : 'Paneller', exact: true }).click(); await p.getByLabel('Araç paneli', { exact: true }).selectOption(panel); await settle(); };
    const center = async () => { await svg().evaluate(e => e.scrollIntoView({ block: 'center', behavior: 'instant' })); await settle(); };
    const click = async (x, y) => { const b = await svg().boundingBox(); await p.mouse.click(b.x + b.width * x, b.y + b.height * y); await settle(); };
    const tool = async name => { await open('drawings'); await p.getByRole('button', { name, exact: true }).click(); await center(); };
    const edit = async (id, a, b) => { await open('drawings'); await p.getByLabel('Seçili çizim', { exact: true }).selectOption(id); await settle(); await p.getByLabel('Çizim başlangıç fiyatı', { exact: true }).fill(String(a)); if (b !== undefined) await p.getByLabel('Çizim bitiş fiyatı', { exact: true }).fill(String(b)); await p.getByRole('button', { name: 'Fiyatı kaydet', exact: true }).click(); await settle(); };
    let failure;
    try {
        await p.goto('http://127.0.0.1:5199/akis-dogrulama'); await ready();
        check('page-identity-and-meaningful-content', p.url().endsWith('/akis-dogrulama') && (await p.title()).includes('Alpheon') && await p.getByRole('heading', { name: 'Alım–satım akışı doğrulaması' }).isVisible());
        check('no-framework-overlay', await p.locator('#blazor-error-ui').isVisible().catch(() => false) === false);
        const source = await (await p.request.get('http://127.0.0.1:5199/flow-evidence/snapshot')).json();
        await open('panels');
        for (const key of ['rsi', 'atr', 'flow', 'cvd', 'vwap', 'footprint', 'profile']) { const b = p.locator(`[data-study=${key}]`); if (await b.isVisible() && await b.getAttribute('aria-pressed') === 'true') await b.click(); }
        await tool('Ölçüm cetveli'); await click(.2, .7); await click(.72, .25);
        let measure = (await rows()).find(d => d.type === 'measure');
        const aIndex = source.candles.findIndex(c => Date.parse(c.timestamp) / 1000 === measure.a.time), bIndex = source.candles.findIndex(c => Date.parse(c.timestamp) / 1000 === measure.b.time);
        check('ruler-price-difference-independent-oracle', Math.abs(measure.metrics.difference - (measure.b.price - measure.a.price)) < 1e-10, measure);
        check('ruler-percent-independent-oracle', Math.abs(measure.metrics.percent - (measure.b.price / measure.a.price - 1) * 100) < 1e-10);
        check('ruler-actual-time-and-source-bar-count', measure.metrics.seconds === Math.abs(measure.b.time - measure.a.time) && measure.metrics.bars === Math.abs(aIndex - bIndex));
        check('ruler-rendered-caption-and-readable-detail', (await svg().locator('.drawing-caption').textContent()).includes('%') && (await host().locator('[data-draw-readout]').innerText()).includes('mum aralığı'));
        await edit(measure.id, 101.94, 101.8); measure = (await rows()).find(d => d.id === measure.id);
        check('downward-ruler-has-negative-difference-and-percent', measure.metrics.difference < 0 && measure.metrics.percent < 0);
        await edit(measure.id, 101.88, 101.88); measure = (await rows()).find(d => d.id === measure.id);
        check('zero-price-change-ruler-is-valid', measure.metrics.difference === 0 && measure.metrics.percent === 0);
        await edit(measure.id, 101.79, 101.92);
        await tool('Ölçüm cetveli'); await click(.4, .3); await click(.4, .6);
        check('same-candle-second-point-rejected', (await rows()).length === 1 && (await host().locator('[data-draw-status]').innerText()).includes('farklı'));
        await p.keyboard.press('Escape'); await settle(); check('Escape-cancels-unfinished-new-tool', await host().getAttribute('data-mode') === 'idle' && (await rows()).length === 1);
        await tool('Dikdörtgen bölge'); await click(.18, .23); await click(.68, .72);
        let rectangle = (await rows()).find(d => d.type === 'rectangle');
        check('rectangle-uses-two-real-time-price-anchors', !!rectangle?.b && rectangle.a.time !== rectangle.b.time && await svg().locator('rect.drawing-region-hit').count() === 1);
        const before = structuredClone(rectangle); await center(); let box = await svg().boundingBox();
        await p.mouse.move(box.x + (rectangle.x1 + rectangle.x2) / 2, box.y + (rectangle.y1 + rectangle.y2) / 2); await p.mouse.down();
        await p.mouse.move(box.x + (rectangle.x1 + rectangle.x2) / 2 + 25, box.y + (rectangle.y1 + rectangle.y2) / 2 + 16, { steps: 5 }); await p.mouse.up(); await settle(); rectangle = (await rows()).find(d => d.id === rectangle.id);
        check('rectangle-body-drag-translates-both-anchors', rectangle.a.price !== before.a.price && rectangle.b.price !== before.b.price && rectangle.a.time - before.a.time === rectangle.b.time - before.b.time);
        await center(); box = await svg().boundingBox(); const savedRectangle = models([rectangle]);
        await p.mouse.move(box.x + rectangle.x2, box.y + rectangle.y2); await p.mouse.down(); await p.mouse.move(box.x + rectangle.x2 - 20, box.y + rectangle.y2 - 20, { steps: 4 }); await p.keyboard.press('Escape'); await p.mouse.up(); await settle();
        check('rectangle-drag-Escape-rolls-back', models([(await rows()).find(d => d.id === rectangle.id)]) === savedRectangle);
        await edit(rectangle.id, 101.94, 101.94);
        check('zero-height-region-rejected', (await rows()).find(d => d.id === rectangle.id).a.price === rectangle.a.price && (await host().locator('[data-draw-status]').innerText()).includes('farklı'));
        await edit(rectangle.id, 101.94, 101.81);
        await tool('Fibonacci'); await click(.28, .74); await click(.8, .2); let fib = (await rows()).find(d => d.type === 'fibonacci');
        await edit(fib.id, 101.8, 101.96); fib = (await rows()).find(d => d.id === fib.id);
        const expected = [101.96, 101.92224, 101.89888, 101.88, 101.86112, 101.83424, 101.8];
        check('upward-Fibonacci-seven-independent-exact-levels', fib.retracements.length === 7 && fib.retracements.every((v, i) => Math.abs(v.price - expected[i]) < 1e-10), fib.retracements);
        check('Fibonacci-caption-and-convention-visible', (await host().locator('[data-draw-readout]').innerText()).includes('0% bitiş, 100% başlangıç') && await svg().locator('.drawing-caption').count() === 7);
        const captionBoxes = await svg().locator('.drawing-caption').evaluateAll(es => es.map(e => { const b = e.getBoundingClientRect(); return { top: b.top, bottom: b.bottom }; }).sort((a, b) => a.top - b.top));
        check('selected-only-captions-never-overlap', captionBoxes.every((b, i) => !i || b.top >= captionBoxes[i - 1].bottom));
        await edit(fib.id, 101.96, 101.8); fib = (await rows()).find(d => d.id === fib.id);
        check('downward-Fibonacci-retraces-upward', fib.retracements[0].price === 101.8 && fib.retracements[6].price === 101.96 && fib.retracements[4].price > fib.retracements[3].price);
        await edit(fib.id, 101.8, 101.8);
        check('flat-Fibonacci-rejected', (await rows()).find(d => d.id === fib.id).b.price === 101.8 && (await rows()).find(d => d.id === fib.id).a.price === 101.96 && (await host().locator('[data-draw-status]').innerText()).includes('farklı'));
        await edit(fib.id, 101.8, 101.96);
        const stored = await p.evaluate(() => { const key = Object.keys(localStorage).find(k => k.startsWith('alpheon:drawings:v1:')); return { key, raw: localStorage.getItem(key) }; });
        check('new-shapes-persist-in-version-two', JSON.parse(stored.raw).version === 2 && JSON.parse(stored.raw).items.length === 3);
        const original = models(await rows());
        for (const period of ['15', '60', '5']) { await p.getByLabel('Grafik periyodu', { exact: true }).selectOption(period); await settle(); check(`period-${period}-preserves-all-source-anchors`, models(await rows()) === original); }
        await p.getByRole('button', { name: 'Replay', exact: true }).click(); await p.getByRole('slider').press('Home'); await settle();
        check('Replay-hides-future-ruler-region-and-Fibonacci', (await rows()).length === 0 && await p.getByLabel('Seçili çizim', { exact: true }).locator('option').count() === 1 && (await host().locator('[data-draw-readout]').innerText()) === '');
        await p.getByRole('slider').press('End'); await settle(); check('Replay-restores-same-three-models', models(await rows()) === original);
        check('Replay-never-rewrites-storage', await p.evaluate(k => localStorage.getItem(k), stored.key) === stored.raw);
        await p.getByRole('button', { name: 'Son verilere dön', exact: true }).click(); await settle();
        await p.reload(); await ready(); await settle(); check('reload-restores-all-three-shape-models', models(await rows()) === original);
        await open('drawings'); await p.getByLabel('Seçili çizim', { exact: true }).selectOption(fib.id); await settle();
        await p.screenshot({ path: out + '/advanced-desktop.png', fullPage: false });
        for (const width of [375, 414, 768, 1024, 1440]) {
            await p.setViewportSize({ width, height: 1100 }); await open('drawings'); await settle();
            const geometry = await p.evaluate(() => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1, buttons: [...document.querySelectorAll('.market-drawings button')].filter(e => e.getClientRects().length).map(e => ({ text: e.textContent, width: e.getBoundingClientRect().width, height: e.getBoundingClientRect().height })) }));
            check(`responsive-${width}-no-overflow-and-44px-targets`, !geometry.overflow && geometry.buttons.every(b => b.width >= 43.5 && b.height >= 43.5), geometry);
            if (width === 375) await p.screenshot({ path: out + '/advanced-mobile.png', fullPage: false });
        }
        await p.setViewportSize({ width: 1440, height: 1200 });
        await p.getByRole('button', { name: 'Tam ekran', exact: true }).click(); await settle(); check('fullscreen-keeps-advanced-models', models(await rows()) === original && (await p.locator('.market-chart-client').getAttribute('data-terminal-view')) !== 'normal');
        await p.getByRole('button', { name: 'Tam ekrandan çık', exact: true }).click(); await settle();
        await p.getByLabel('Seçili çizim', { exact: true }).selectOption(measure.id); await center(); await p.locator('.market-canvas').focus(); await p.keyboard.press('Delete'); await settle();
        check('Delete-removes-only-selected-new-shape', (await rows()).length === 2 && !(await rows()).some(d => d.id === measure.id));
        check('page-and-console-health', errors.length === 0 && consoleErrors.length === 0, { errors, consoleErrors });
    } catch (error) { failure = error.stack || error.message; await p.screenshot({ path: out + '/advanced-failure.png', fullPage: true }).catch(() => {}); }
    await ctx.close();
    return { passed: !failure, checks, errors, consoleErrors, failure, boundary: 'Recorded public market source with production Blazor chart; native mouse/keyboard and responsive Chromium. No production authentication, live source, account or order operations.' };
}
