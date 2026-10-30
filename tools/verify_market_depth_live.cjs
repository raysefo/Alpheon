// One bounded real public-source session. Change only the symbol constant for BTC/ETH runs.
async page => {
    const symbol = 'SOLUSDT';
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a180cc-1a90-7a52-b86d-0e9fac136ca5/market-depth';
    const ctx = await page.context().browser().newContext({ viewport: { width: 1440, height: 1300 }, timezoneId: 'Europe/Istanbul' });
    const p = await ctx.newPage(), checks = [], errors = [];
    p.on('pageerror', e => errors.push(e.message));
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    const host = () => p.locator('.market-depth').first(); let failure, recordingId, sourceStatus, frozen;
    try {
        await p.goto('http://127.0.0.1:5199/uygulama/akis'); await p.getByRole('button', { name: 'Canlı kaydı başlat', exact: true }).waitFor();
        check('synthetic-depth-endpoints-absent', (await p.request.get('http://127.0.0.1:5199/depth-evidence/current')).status() === 404);
        await p.getByLabel('Akış sembolü', { exact: true }).selectOption(symbol);
        for (let attempt = 0; attempt < 3; attempt++) {
            await p.getByRole('button', { name: 'Canlı kaydı başlat', exact: true }).click();
            await p.waitForFunction(() => document.querySelector('.flow-error') || ['live', 'reconnecting', 'delayed'].includes(document.querySelector('[data-testid=flow-status]')?.dataset.state), null, { timeout: 20000 });
            if (await p.getByTestId('flow-status').getAttribute('data-state') !== 'idle') break;
        }
        check(symbol + '-public-trade-source-started', ['live', 'reconnecting', 'delayed'].includes(await p.getByTestId('flow-status').getAttribute('data-state')), await p.locator('.flow-error').allTextContents());
        await p.waitForFunction(() => Number(document.querySelector('.market-depth')?.dataset.frames) >= 3 && document.querySelector('.market-depth')?.dataset.state === 'live', null, { timeout: 30000 });
        check(symbol + '-public-fifty-level-book-is-live', true, JSON.parse(await host().getAttribute('data-summary')));
        const at = await host().getAttribute('data-frame-at');
        await p.waitForFunction(at => document.querySelector('.market-depth')?.dataset.frameAt !== at, at, { timeout: 15000 });
        check(symbol + '-book-observation-progresses', Number(await host().getAttribute('data-frame-at')) > Number(at));
        sourceStatus = await p.getByTestId('flow-status').innerText();
        check(symbol + '-correct-symbol-and-native-price-step', (await p.locator('.flow-note').allTextContents()).some(t => t.includes(symbol) && t.includes('Fiyat adımı')) && Number(await host().getAttribute('data-heatmap-step')) > 0, sourceStatus);
        if (symbol === 'SOLUSDT') {
            await p.waitForFunction(() => document.querySelector('.market-drawings')?.dataset.liveAlerts === 'true');
            await p.getByRole('button', { name: 'Çizimler', exact: true }).click(); await p.getByRole('button', { name: 'Yatay seviye', exact: true }).click();
            await p.locator('.drawing-overlay').evaluate(e => e.scrollIntoView({ block: 'center', behavior: 'instant' })); const b = await p.locator('.drawing-overlay').boundingBox();
            await p.mouse.click(b.x + b.width * .5, b.y + b.height * .3); await p.waitForFunction(() => !!document.querySelector('.market-drawings')?.dataset.selected);
            const input = p.getByLabel('Çizim başlangıç fiyatı', { exact: true }); await input.fill((Number(await input.inputValue()) * 1.02).toFixed(2)); await p.getByRole('button', { name: 'Fiyatı kaydet', exact: true }).click();
            await p.locator('[data-draw-alert]').click(); await p.waitForFunction(() => document.querySelector('.market-drawings')?.dataset.armedAlerts === '1');
            check('real-source-observation-arms-existing-price-alert', true, await p.locator('[data-draw-alert-state]').innerText()); await p.locator('[data-draw-alert-cancel]').click();
        }
        await p.getByRole('button', { name: 'Durdur ve incele', exact: true }).click(); await p.waitForFunction(() => document.querySelector('[data-testid=flow-status]')?.dataset.state === 'stopped');
        frozen = { summary: JSON.parse(await host().getAttribute('data-summary')), frames: Number(await host().getAttribute('data-frames')), candles: await p.locator('.market-chart-client').getAttribute('data-source-candles') };
        recordingId = await p.getByLabel('Kayıtlı oturum', { exact: true }).locator('option').nth(1).getAttribute('value');
        check(symbol + '-real-recording-stopped-and-listed', !!recordingId && frozen.frames >= 3);
        await p.getByLabel('Kayıtlı oturum', { exact: true }).selectOption(recordingId); await p.getByRole('button', { name: 'Oturumu aç', exact: true }).click(); await p.waitForFunction(() => document.querySelector('[data-testid=flow-status]')?.dataset.state === 'recorded');
        check(symbol + '-real-book-and-candles-reopen-identically', JSON.stringify(JSON.parse(await host().getAttribute('data-summary'))) === JSON.stringify(frozen.summary) && Number(await host().getAttribute('data-frames')) === frozen.frames && await p.locator('.market-chart-client').getAttribute('data-source-candles') === frozen.candles);
        await p.getByRole('button', { name: 'Replay', exact: true }).click(); await p.getByRole('slider').press('Home');
        check(symbol + '-real-Replay-hides-later-order-book', await host().getAttribute('data-visible-frames') === '0' && await host().locator('[data-depth-content]').isHidden());
        await p.getByRole('button', { name: 'Son verilere dön', exact: true }).click(); await host().locator('h3').evaluate(e => e.scrollIntoView({ block: 'start', behavior: 'instant' })); await p.evaluate(() => scrollBy(0, -90));
        await p.screenshot({ path: out + '/live-' + symbol + '-depth.png', fullPage: false });
        check(symbol + '-no-browser-errors', errors.length === 0, errors);
    } catch (error) { failure = error.stack || error.message; await p.screenshot({ path: out + '/live-' + symbol + '-failure.png', fullPage: true }).catch(() => {}); }
    finally { const stop = p.getByRole('button', { name: 'Durdur ve incele', exact: true }); if (await stop.isEnabled().catch(() => false)) await stop.click().catch(() => {}); await ctx.close(); }
    return { passed: !failure, symbol, checks, errors, failure, recordingId, sourceStatus, frozen, boundary: 'Actual public Binance metadata, aggregate trades and 50-level REST order book through production service and actual flow UI in normal-process UiPreview. Mock authentication only. No exchange account/orders, production SQL or physical-device acceptance. Alert activation/removal only; forced threshold crossings use controlled-source E2E.' };
}
