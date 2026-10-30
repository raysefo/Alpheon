// E2E through the real authenticated flow page, production service, HTTP transport and journals.
async page => {
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a180cc-1a90-7a52-b86d-0e9fac136ca5/market-depth';
    const ctx = await page.context().browser().newContext({ viewport: { width: 1440, height: 1300 }, timezoneId: 'Europe/Istanbul' });
    const p = await ctx.newPage(), checks = [], errors = [], consoleErrors = [];
    p.on('pageerror', e => errors.push(e.message)); p.on('console', m => { if (m.type() === 'error') consoleErrors.push(m.text()); });
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    const settle = () => p.evaluate(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))));
    const chart = () => p.locator('.market-chart-client').first(), host = () => chart().locator('.market-depth');
    const snapshot = async () => (await p.request.get('http://127.0.0.1:5199/depth-evidence/current')).json();
    const mode = async value => { const result = await p.request.post('http://127.0.0.1:5199/depth-evidence/mode/' + value); if (!result.ok()) throw new Error('fixture-mode-' + value); };
    const summary = async () => JSON.parse(await host().getAttribute('data-summary'));
    const near = (a, b) => Math.abs(a - b) <= Math.max(1e-8, Math.abs(b) * 1e-12);
    let failure;
    try {
        await mode('normal'); await p.goto('http://127.0.0.1:5199/uygulama/akis');
        await p.getByRole('button', { name: 'Canlı kaydı başlat', exact: true }).click();
        await p.waitForFunction(() => Number(document.querySelector('.market-depth')?.dataset.visibleFrames) >= 4, null, { timeout: 25000 });
        check('real-flow-page-renders-meaningful-depth', (await p.title()).includes('Alım-satım akışı') && await host().getByRole('heading', { name: 'Emir defteri ve likidite', exact: true }).count() === 1 && await host().getAttribute('data-state') === 'live');
        check('framework-overlay-absent', await p.locator('#blazor-error-ui').isVisible().catch(() => false) === false);
        await p.getByRole('button', { name: 'Durdur ve incele', exact: true }).click(); await p.waitForFunction(() => document.querySelector('.market-depth')?.dataset.state === 'stopped');
        let source = await snapshot(); const frames = source.depth.frames, last = frames.at(-1), value = await summary();
        const bidTotal = last.bids.reduce((s, x) => s + x.price * x.quantity, 0), askTotal = last.asks.reduce((s, x) => s + x.price * x.quantity, 0);
        check('book-summary-matches-full-server-snapshot', near(value.bidNotional, bidTotal) && near(value.askNotional, askTotal) && near(value.spread, last.asks[0].price - last.bids[0].price) && value.bestBid === last.bids[0].price && value.bestAsk === last.asks[0].price, value);
        const call = last.updateId - 10000, midpoint = 100 + (call % 7 - 3) * .01, m = call % 11;
        const closedBid = 2 * (midpoint * (1275 + 50 * m) - .01 * (42925 + 1275 * m));
        const closedAsk = 3 * (midpoint * (1275 + 50 * m) + .01 * (42925 + 1275 * m));
        check('independent-closed-form-fifty-level-oracle', near(value.bidNotional, closedBid) && near(value.askNotional, closedAsk), { closedBid, closedAsk });
        check('incremental-interop-has-no-duplicated-frames', Number(await host().getAttribute('data-received-frames')) === frames.length && Number(await host().getAttribute('data-frames')) === frames.length);
        for (const count of [10, 20, 50]) {
            await host().getByLabel('Gösterilen defter kademesi', { exact: true }).selectOption(String(count)); await settle();
            const rows = await host().locator('[data-depth-bids] tr').evaluateAll(es => es.map(e => ({ price: Number(e.dataset.price), quantity: Number(e.dataset.quantity), cumulative: Number(e.dataset.cumulative) })));
            let cumulative = 0;
            check(`book-${count}-rows-order-quantity-and-cumulative-match`, rows.length === count && rows.every((row, i) => { cumulative += last.bids[i].price * last.bids[i].quantity; return row.price === last.bids[i].price && row.quantity === last.bids[i].quantity && near(row.cumulative, cumulative); }));
        }
        await host().getByLabel('Gösterilen defter kademesi', { exact: true }).selectOption('10');
        const canvas = host().locator('canvas'); await canvas.scrollIntoViewIfNeeded(); await canvas.focus(); await p.keyboard.press('End'); await settle();
        let detail = await host().locator('.depth-detail').evaluate(e => ({ ...e.dataset }));
        const selected = frames.find(f => Date.parse(f.observedAt) === Number(detail.at)); const lower = Number(detail.price), step = Number(await host().getAttribute('data-heatmap-step'));
        const inBin = level => level.price >= lower - 1e-8 && level.price < lower + step - 1e-8;
        check('keyboard-cell-matches-independent-source-bin', !!selected && near(Number(detail.bid), selected.bids.filter(inBin).reduce((s, x) => s + x.price * x.quantity, 0)) && near(Number(detail.ask), selected.asks.filter(inBin).reduce((s, x) => s + x.price * x.quantity, 0)), detail);
        await p.keyboard.press('Home'); await settle(); check('keyboard-Home-seeks-first-observed-snapshot', Number(await host().locator('.depth-detail').getAttribute('data-at')) === Date.parse(frames[0].observedAt));
        for (const factor of [1, 5, 10, 50]) { await host().getByLabel('Isı haritası fiyat grubu', { exact: true }).selectOption(String(factor)); await settle(); check(`price-bin-${factor}-tick-multiple-and-bounded-rows`, Number(await host().getAttribute('data-heatmap-rows')) <= 120 && near(Number(await host().getAttribute('data-heatmap-step')) / .01, Math.round(Number(await host().getAttribute('data-heatmap-step')) / .01))); }
        await host().getByLabel('Isı haritası fiyat grubu', { exact: true }).selectOption('5');
        for (const window of ['60', '120', '240']) { await host().getByLabel('Isı haritası örnek sayısı', { exact: true }).selectOption(window); await settle(); check(`history-window-${window}-never-invents-frames`, Number(await host().getAttribute('data-visible-frames')) === Math.min(Number(window), frames.length)); }
        for (const period of ['15', '60', '5']) { await chart().getByLabel('Grafik periyodu', { exact: true }).selectOption(period); await settle(); check(`period-${period}-preserves-book-frame-and-cache`, (await summary()).at === value.at && Number(await host().getAttribute('data-received-frames')) === frames.length); }
        await chart().getByRole('button', { name: 'Replay', exact: true }).click(); await p.getByRole('slider').press('Home'); await settle();
        check('Replay-before-first-snapshot-hides-book-heatmap-and-detail', await host().getAttribute('data-visible-frames') === '0' && await host().locator('[data-depth-content]').isHidden() && await host().locator('tbody tr').count() === 0 && !await host().getAttribute('data-summary') && !await host().locator('.depth-detail').getAttribute('data-at'));
        await chart().getByRole('button', { name: 'Son verilere dön', exact: true }).click(); await settle();
        check('reset-from-empty-Replay-restores-both-tables-and-canvas', (await summary()).at === value.at && await host().locator('[data-depth-bids] tr').count() === 10 && Number(await host().getAttribute('data-heatmap-columns')) === frames.length);
        await chart().getByRole('button', { name: 'Replay', exact: true }).click(); await p.getByRole('slider').press('End'); await settle();
        const cut = Number(await chart().getAttribute('data-source-cutoff')) * 1000, expected = frames.filter(f => Date.parse(f.observedAt) <= cut && Date.parse(f.sourceTime) <= cut);
        check('Replay-cutoff-filters-actual-observation-and-source-times', Number(await host().getAttribute('data-visible-frames')) === expected.length && (!expected.length || (await summary()).at === Date.parse(expected.at(-1).observedAt)), { cut, visible: expected.length });
        if (expected.length) { await canvas.focus(); await p.keyboard.press('End'); await settle(); check('Replay-tooltip-never-exposes-future-snapshot', Number(await host().locator('.depth-detail').getAttribute('data-at')) <= cut); }
        await chart().getByRole('button', { name: 'Son verilere dön', exact: true }).click(); await settle();
        await p.getByRole('button', { name: 'İkinci grafiği aç', exact: true }).click(); await p.waitForFunction(() => document.querySelectorAll('.market-depth').length === 2 && [...document.querySelectorAll('.market-depth')].every(e => e.dataset.frameAt));
        const comparison = p.locator('[data-chart-slot=compare] .market-depth');
        check('comparison-receives-same-book-with-independent-canvas', (await comparison.getAttribute('data-frame-at')) === String(value.at) && await p.locator('.depth-heatmap').count() === 2);
        await host().getByLabel('Isı haritası fiyat grubu', { exact: true }).selectOption('50'); await settle(); check('comparison-tools-and-price-group-are-independent', await comparison.getByLabel('Isı haritası fiyat grubu', { exact: true }).inputValue() === '5');
        await chart().getByRole('button', { name: 'Replay', exact: true }).click(); await chart().getByRole('slider').press('Home'); await settle();
        check('linked-Replay-hides-future-book-on-both-charts', await host().getAttribute('data-visible-frames') === '0' && await comparison.getAttribute('data-visible-frames') === '0');
        await chart().getByRole('button', { name: 'Son verilere dön', exact: true }).click(); await p.getByRole('button', { name: 'İkinci grafiği kapat', exact: true }).click(); await settle(); check('comparison-disposal-removes-extra-heatmap', await p.locator('.depth-heatmap').count() === 1);
        await host().getByLabel('Isı haritası fiyat grubu', { exact: true }).selectOption('5');
        await host().getByRole('heading', { name: 'Emir defteri ve likidite', exact: true }).evaluate(e => e.scrollIntoView({ block: 'start', behavior: 'instant' })); await p.evaluate(() => scrollBy(0, -90));
        await p.screenshot({ path: out + '/depth-desktop.png', fullPage: false });
        for (const width of [375, 414, 768, 1024, 1440]) {
            await p.setViewportSize({ width, height: 1100 }); await settle();
            const geometry = await host().locator('select').evaluateAll(es => es.map(e => ({ h: e.getBoundingClientRect().height, w: e.getBoundingClientRect().width })));
            check(`responsive-${width}-contained-and-44px-controls`, await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1) && geometry.every(v => v.h >= 43.5 && v.w >= 43.5), geometry);
            if (width === 375) { await host().locator('canvas').scrollIntoViewIfNeeded(); await p.screenshot({ path: out + '/depth-mobile.png', fullPage: false }); }
        }
        await p.setViewportSize({ width: 1440, height: 1300 });
        for (const colorScheme of ['light', 'dark']) { await p.emulateMedia({ colorScheme }); await settle(); check(`${colorScheme}-book-and-heatmap-remain-readable`, await host().locator('canvas').isVisible() && await host().locator('[data-depth-bids] tr').count() === 10); }
        await p.emulateMedia({ forcedColors: 'active' }); await canvas.focus(); await p.keyboard.press('End'); await settle(); check('forced-colors-preserves-accessible-cell-readout', (await host().locator('.depth-detail').innerText()).includes('USDT') && Number(await host().locator('.depth-detail').getAttribute('data-at')) <= value.at);
        await p.emulateMedia({ forcedColors: 'none', colorScheme: 'light' });
        const id = source.recordingId; await p.getByLabel('Kayıtlı oturum', { exact: true }).selectOption(id); await p.getByRole('button', { name: 'Oturumu aç', exact: true }).click(); await p.waitForFunction(() => document.querySelector('[data-testid=flow-status]')?.dataset.state === 'recorded'); await settle();
        check('recording-reopen-preserves-book-and-frame-count', (await summary()).at === value.at && Number(await host().getAttribute('data-frames')) === frames.length);
        await p.getByRole('button', { name: 'Canlı kaydı başlat', exact: true }).click(); await p.waitForFunction(() => document.querySelector('.market-depth')?.dataset.state === 'live');
        let before = await snapshot(); await mode('gap'); await p.waitForFunction(gaps => Number(document.querySelector('.market-depth')?.dataset.gaps) > gaps, before.depth.gaps, { timeout: 12000 });
        check('depth-outage-is-visible-without-fabricating-frames', await host().getAttribute('data-state') === 'reconnecting' && await p.getByTestId('flow-status').getAttribute('data-state') === 'live');
        await mode('normal'); await p.waitForFunction(() => document.querySelector('.market-depth')?.dataset.state === 'live', null, { timeout: 12000 });
        source = await snapshot(); check('recovered-depth-segment-is-marked-discontinuous', source.depth.frames.at(-1).discontinuous === true && source.gaps === 0);
        const requests = await (await p.request.get('http://127.0.0.1:5199/depth-evidence/requests')).json(); check('UI-session-only-used-public-GET-requests', requests.every(r => r.method === 'GET' && r.path.startsWith('/fapi/v1/')));
        await p.getByRole('button', { name: 'Durdur ve incele', exact: true }).click();
        await p.goto('http://127.0.0.1:5199/akis-dogrulama'); await p.waitForFunction(() => document.querySelector('.market-chart-client')?.dataset.chartReady === 'true');
        check('legacy-recording-explicitly-shows-no-depth', await host().getAttribute('data-visible-frames') === '0' && (await host().locator('[data-depth-empty]').innerText()).includes('defteri kaydı yok') && !await host().getAttribute('data-summary'));
        check('page-and-console-health', errors.length === 0 && consoleErrors.length === 0, { errors, consoleErrors });
    } catch (error) { failure = error.stack || error.message; await p.screenshot({ path: out + '/depth-ui-failure.png', fullPage: true }).catch(() => {}); }
    finally { const stop = p.getByRole('button', { name: 'Durdur ve incele', exact: true }); if (await stop.isEnabled().catch(() => false)) await stop.click().catch(() => {}); await ctx.close(); }
    return { passed: !failure, checks, errors, consoleErrors, failure, boundary: 'Actual MarketFlow page and production service with explicitly synthetic HTTP source, filesystem recording, Replay, native browser actions and responsive Chromium; no real account/orders/SQL/production authentication or physical-phone acceptance.' };
}
