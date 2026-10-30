// E2E through real Blazor parameters, deterministic quote controls and native chart gestures.
async page => {
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a180cc-1a90-7a52-b86d-0e9fac136ca5/chart-tools';
    const ctx = await page.context().browser().newContext({ viewport: { width: 1440, height: 1200 }, timezoneId: 'Europe/Istanbul' });
    const p = await ctx.newPage(), checks = [], errors = [];
    p.on('pageerror', e => errors.push(e.message));
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    const root = () => p.locator('.market-chart-client').first(), host = () => root().locator('.market-drawings');
    const notice = () => root().locator('.market-price-notice'), svg = () => root().locator('.drawing-overlay');
    const settle = () => p.evaluate(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))));
    const ready = () => p.waitForFunction(() => document.querySelector('.market-chart-client')?.dataset.chartReady === 'true');
    const open = async () => { if (await root().locator('.market-controls').isHidden()) await root().getByRole('button', { name: 'Çizimler', exact: true }).click(); await root().getByLabel('Araç paneli', { exact: true }).selectOption('drawings'); await settle(); };
    const emit = async name => { const rev = await root().getAttribute('data-revision'); await p.getByRole('button', { name, exact: true }).click(); await p.waitForFunction(rev => document.querySelector('.market-chart-client')?.dataset.revision !== rev, rev); await settle(); };
    const saved = () => p.evaluate(() => { const key = Object.keys(localStorage).find(k => k.startsWith('alpheon:drawings:v1:') && JSON.parse(k.slice('alpheon:drawings:v1:'.length))[1] === 'SOLUSDT'); return key ? JSON.parse(localStorage.getItem(key)) : { items: [] }; });
    let id, failure;
    const state = async () => (await saved()).items.find(d => d.id === id)?.alert;
    const edit = async value => { await open(); await root().getByLabel('Seçili çizim', { exact: true }).selectOption(id); await settle(); await root().getByLabel('Çizim başlangıç fiyatı', { exact: true }).fill(String(value)); await root().getByRole('button', { name: 'Fiyatı kaydet', exact: true }).click(); await settle(); };
    const arm = async () => { await open(); await root().getByLabel('Seçili çizim', { exact: true }).selectOption(id); await settle(); await host().locator('[data-draw-alert]').click(); await settle(); };
    const prepare = async () => { await open(); await root().getByLabel('Seçili çizim', { exact: true }).selectOption(id); await settle(); if (await host().locator('[data-draw-alert-cancel]').isEnabled()) { await host().locator('[data-draw-alert-cancel]').click(); await settle(); } await emit('Fiyat 100'); await edit(101); await arm(); };
    try {
        await p.goto('http://127.0.0.1:5199/cizim-araclari-dogrulama'); await ready();
        check('explicit-synthetic-page-identity', (await p.title()).includes('Çizim ve fiyat uyarısı') && await p.getByText('Sentetik fiyat gözlemleri', { exact: false }).isVisible());
        await open(); await root().getByRole('button', { name: 'Yatay seviye', exact: true }).click(); await svg().evaluate(e => e.scrollIntoView({ block: 'center', behavior: 'instant' })); await settle();
        let box = await svg().boundingBox(); await p.mouse.click(box.x + box.width * .45, box.y + box.height * .4); await settle();
        id = await host().getAttribute('data-selected'); await emit('Fiyat 100'); await edit(101);
        check('fresh-healthy-flow-enables-arming', await host().getAttribute('data-live-alerts') === 'true' && await host().locator('[data-draw-alert]').isEnabled());
        await arm(); check('above-alert-armed-from-current-price', (await state()).direction === 'above' && (await state()).state === 'armed');
        check('existing-high-low-does-not-trigger', await notice().isHidden() && (await state()).state === 'armed');
        await emit('Aynı gözlemi yinele'); check('duplicate-observation-cannot-fire', (await state()).state === 'armed' && await notice().isHidden());
        for (const period of ['15', '60', '5']) { await root().getByLabel('Grafik periyodu', { exact: true }).selectOption(period); await settle(); check(`period-${period}-does-not-replay-price-alert`, (await state()).state === 'armed' && await notice().isHidden()); }
        await root().getByRole('button', { name: 'Araçları kapat', exact: true }).click(); await emit('Fiyat 102');
        check('new-crossing-fires-with-panel-closed', (await state()).state === 'triggered' && (await state()).observedPrice === 102 && await notice().isVisible() && await root().locator('.market-controls').isHidden());
        check('notification-describes-symbol-threshold-direction', (await notice().innerText()).includes('SOLUSDT') && (await notice().innerText()).includes('101 USDT yukarı geçildi'));
        const firstFire = JSON.stringify(await state());
        await notice().scrollIntoViewIfNeeded(); await p.screenshot({ path: out + '/price-alert-desktop.png', fullPage: false });
        await emit('Aynı gözlemi yinele'); await emit('Fiyat 102'); check('trigger-is-persisted-and-one-shot', JSON.stringify(await state()) === firstFire);
        await root().getByRole('button', { name: 'Bildirimi kapat', exact: true }).click(); await emit('Fiyat 98'); check('dismissed-one-shot-never-reappears', await notice().isHidden() && JSON.stringify(await state()) === firstFire);
        await p.reload(); await ready(); await open(); await root().getByLabel('Seçili çizim', { exact: true }).selectOption(id); await settle();
        check('reload-retains-trigger-without-new-notification', JSON.stringify(await state()) === firstFire && await notice().isHidden() && (await host().locator('[data-draw-alert-state]').innerText()).includes('Tetiklendi'));
        await emit('Fiyat 102'); await arm(); check('explicit-rearm-uses-below-direction', (await state()).state === 'armed' && (await state()).direction === 'below');
        await emit('Fiyat 98'); check('downward-crossing-fires-once', (await state()).state === 'triggered' && (await state()).observedPrice === 98 && (await notice().innerText()).includes('aşağı geçildi'));
        await prepare(); await emit('Kaydı durdur'); check('stopped-flow-disables-new-alerts', await host().getAttribute('data-live-alerts') === 'false' && await host().locator('[data-draw-alert]').isDisabled());
        await emit('Fiyat 102'); check('stopped-record-cannot-trigger', (await state()).state === 'armed' && await notice().isHidden());
        await emit('Canlı duruma dön'); check('reconnect-first-observation-is-baseline', (await state()).state === 'armed' && await notice().isHidden());
        await emit('Fiyat 100'); await emit('Fiyat 102'); check('subsequent-post-reconnect-crossing-fires', (await state()).state === 'triggered');
        for (const bad of ['Kesintili gözlem', 'Eski gözlem', 'Gelecek gözlem', 'Bozuk son mum', 'Bozuk akış tutarı']) {
            await prepare(); await emit(bad);
            check(`${bad}-blocks-trigger-and-new-arm`, (await state()).state === 'armed' && await notice().isHidden() && await host().getAttribute('data-live-alerts') === 'false');
            await emit('Fiyat 102'); check(`${bad}-return-does-not-infer-missing-crossing`, (await state()).state === 'armed' && await notice().isHidden());
        }
        await prepare(); await emit('Ara dilimde kesinti'); check('batched-earlier-gap-does-not-infer-crossing-from-clean-tail', (await state()).state === 'armed' && await notice().isHidden());
        await emit('Fiyat 100'); await emit('Fiyat 102'); check('fresh-crossing-after-new-continuity-segment-is-valid', (await state()).state === 'triggered');
        await prepare(); await root().getByRole('button', { name: 'Replay', exact: true }).click(); await settle();
        check('Replay-disables-alerts-and-clears-live-notice', await host().getAttribute('data-live-alerts') === 'false' && await notice().isHidden());
        await emit('Fiyat 102'); check('new-quotes-during-Replay-cannot-fire', (await state()).state === 'armed' && await notice().isHidden());
        await root().getByRole('button', { name: 'Son verilere dön', exact: true }).click(); await settle(); check('Replay-return-does-not-infer-crossing', (await state()).state === 'armed' && await notice().isHidden());
        await emit('Fiyat 100'); await emit('Fiyat 102'); check('new-post-Replay-crossing-fires', (await state()).state === 'triggered');
        await prepare(); await edit(101.5); check('editing-level-removes-old-alert', !(await state()) && (await host().locator('[data-draw-status]').innerText()).includes('yeniden kurun'));
        await emit('Fiyat 102'); check('edited-unarmed-level-cannot-fire', await notice().isHidden());
        await emit('Fiyat 100'); await edit(100); await arm(); check('already-at-level-is-explicitly-rejected', !(await state()) && (await host().locator('[data-draw-status]').innerText()).includes('zaten'));
        await prepare(); await host().locator('[data-draw-alert-cancel]').focus(); await p.keyboard.press('Enter'); await settle(); check('keyboard-cancel-removes-alert', !(await state()));
        await prepare(); await emit('Oturumu değiştir'); check('record-scope-isolates-levels-and-alerts', await host().getAttribute('data-count') === '0' && await notice().isHidden());
        await emit('Fiyat 102'); await emit('Oturumu değiştir'); check('returning-scope-does-not-infer-crossing', await host().getAttribute('data-count') === '1' && (await state()).state === 'armed' && await notice().isHidden());
        await emit('Sembolü değiştir'); check('symbol-isolates-levels-and-alerts', await host().getAttribute('data-count') === '0' && await notice().isHidden());
        await emit('Sembolü değiştir'); await prepare();
        await p.getByRole('button', { name: 'İkinci grafiği aç', exact: true }).click(); await p.waitForFunction(() => document.querySelectorAll('.market-chart-client').length === 2 && [...document.querySelectorAll('.market-chart-client')].every(e => e.dataset.chartReady === 'true')); await settle();
        check('comparison-does-not-copy-alerts', await p.locator('.market-drawings').nth(1).getAttribute('data-count') === '0' && await p.locator('.market-drawings').nth(1).getAttribute('data-armed-alerts') === '0');
        await emit('Fiyat 102'); check('only-own-chart-receives-notification', await notice().isVisible() && await p.locator('.market-price-notice').nth(1).isHidden());
        await p.getByRole('button', { name: 'İkinci grafiği kapat', exact: true }).click(); await settle(); check('comparison-disposal-removes-its-notice', await p.locator('.market-price-notice').count() === 1);
        await p.setViewportSize({ width: 375, height: 1000 }); await notice().scrollIntoViewIfNeeded(); await p.screenshot({ path: out + '/price-alert-mobile.png', fullPage: false });
        check('mobile-notice-is-contained-and-readable', await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1) && await root().getByRole('button', { name: 'Bildirimi kapat', exact: true }).isVisible());
        await open(); await root().getByLabel('Seçili çizim', { exact: true }).selectOption(id); await settle(); await root().getByRole('button', { name: 'Çizimi sil', exact: true }).click(); await emit('Fiyat 98');
        check('deleting-level-removes-alert-and-notice', await host().getAttribute('data-count') === '0' && await notice().isHidden());
        await p.goto('http://127.0.0.1:5199/akis-dogrulama'); await ready(); check('recorded-public-data-never-enables-live-alerts', await host().getAttribute('data-live-alerts') === 'false');
        check('no-browser-errors', errors.length === 0, errors);
    } catch (error) { failure = error.stack || error.message; await p.screenshot({ path: out + '/price-alert-failure.png', fullPage: true }).catch(() => {}); }
    await ctx.close();
    return { passed: !failure, checks, errors, failure, boundary: 'Synthetic quote controls drive the actual Blazor pair/chart components. No live Binance source, OS notifications, email, order or production authentication verification.' };
}
