async page => {
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/chart-alarm-edit';
    const api = 'http://127.0.0.1:5225', base = 'http://127.0.0.1:5224', checks = [], errors = [];
    const ctx = await page.context().browser().newContext({ viewport: { width: 1440, height: 1100 } }), p = await ctx.newPage(); let failure;
    p.on('pageerror', e => errors.push(e.message));
    const post = async (path, data = {}) => { const r = await ctx.request.post(api + path, { data }); if (!r.ok()) throw new Error(path + ':' + r.status()); const t = await r.text(); return t ? JSON.parse(t) : null; };
    const state = async () => (await ctx.request.get(api + '/state')).json();
    const alert = async id => (await state()).alerts.find(x => x.id === id);
    const until = async fn => { const end = Date.now() + 20000; while (Date.now() < end) { const r = await fn(); if (r) return r; await new Promise(r => setTimeout(r, 100)); } throw new Error('Condition timeout'); };
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    const root = () => p.locator('.market-chart-client').first(), panel = () => root().locator('.market-persistent-alerts');
    const dialog = () => root().locator('dialog'), field = () => dialog().locator('[data-palert-price]'), submit = () => dialog().locator('[data-palert-submit]');
    const handle = id => root().locator('button[data-palert-hit="' + id + '"]');
    const edit = async id => { if (await root().getAttribute('data-tool-panel') !== 'alerts' || await root().locator('.market-controls').isHidden()) await root().locator('[data-layout-action=alerts]').click(); await root().locator('[data-palert-edit="' + id + '"]').click(); await dialog().waitFor({ state: 'visible' }); };
    const close = async () => { await dialog().getByRole('button', { name: 'Vazgeç', exact: true }).click(); await dialog().waitFor({ state: 'hidden' }); };
    const drag = async id => { await handle(id).scrollIntoViewIfNeeded(); const b = await handle(id).boundingBox(); await p.mouse.move(b.x + 22, b.y + 22); await p.mouse.down(); await p.mouse.move(b.x + 22, b.y - 6, { steps: 7 }); };
    // Acceptance-only response loss and forged-input injection. The real authenticated
    // DotNet callback, production UI, SQL service and workers still execute unchanged.
    await p.route('**/*market-chart-alerts*.js*', async route => {
        const response = await route.fetch(), body = await response.text();
        const marker = 'const abort = new AbortController(), lines';
        if (!body.includes(marker)) throw new Error('Diagnostic hook marker missing');
        const hook = `const originalInvoke = invoke; globalThis.__alertEditAcceptance ??= { instances: new Map(), dropNext: false }; const acceptance = globalThis.__alertEditAcceptance;
            acceptance.instances.set(root, { invoke: originalInvoke, context }); invoke = async (method, ...args) => { const result = await originalInvoke(method, ...args); if (method === 'UpdateChartPriceAlert' && acceptance.dropNext) { acceptance.dropNext = false; throw new Error('Acceptance: committed response lost'); } return result; }; `;
        await route.fulfill({ response, body: body.replace(marker, hook + marker) });
    });
    try {
        await p.goto(base + '/Account/Login'); const password = await p.evaluate(() => crypto.randomUUID() + crypto.randomUUID() + 'aA1!');
        const a = await post('/provision', { tag: 'A', password }); await post('/provision', { tag: 'B', password });
        await post('/mutate', { action: 'role', value: 'owner' }); await post('/mutate', { action: 'plan', value: 'analysis' }); await post('/mutate', { action: 'connection-reset' });
        await post('/mutate', { action: 'cancel-all' }); await post('/poll'); await until(async () => !(await (await ctx.request.get(api + '/stream/state')).json()).peers.length);
        await post('/mutate', { action: 'clear' }); await post('/source', { symbol: 'SOLUSDT', price: 150 }); await post('/stream/auto', { enabled: true });
        await p.locator('[name="Input.Email"]').fill(a.email); await p.locator('[name="Input.Password"]').fill(password); await p.getByRole('button', { name: 'Giriş yap', exact: true }).click(); await p.waitForURL(u => !u.pathname.includes('/Login'));
        await p.goto(base + '/uygulama/akis'); await p.waitForFunction(() => document.querySelector('.market-chart-client')?.dataset.chartReady === 'true');
        check('idle-chart-has-no-visible-edit-hit-layer', !(await root().locator('.palert-overlay').isVisible()));
        await p.getByRole('button', { name: 'Canlı kaydı başlat', exact: true }).click(); await p.waitForFunction(() => Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles) >= 50);
        const id = (await post('/act', { action: 'create', price: 150.1 })).id, twin = (await post('/act', { action: 'create', price: 150.1, telegram: true })).id;
        await until(async () => await root().locator('[data-palert-edit]').count() === 2); await edit(id);
        check('overlapping-level-first-record-has-independent-editor', !(await dialog().locator('[data-palert-telegram]').isChecked())); await close(); await edit(twin);
        check('overlapping-level-second-record-retains-own-channel', await dialog().locator('[data-palert-telegram]').isChecked()); await close();
        const invoke = async changes => p.evaluate(async changes => {
            const hook = globalThis.__alertEditAcceptance.instances.get(document.querySelector('.market-chart-client')), c = hook.context(), item = c.settings.items.find(x => x.id === changes.target);
            const a = { scope: c.scope, symbol: c.symbol, id: item.id, revision: item.revision, price: '150.12', direction: 0, telegram: false, ...changes };
            return hook.invoke('UpdateChartPriceAlert', a.scope, a.symbol, a.id, a.revision, a.price, a.direction, a.telegram);
        }, changes);
        for (const [name, values] of [
            ['wrong-scope', { scope: 'foreign-recording' }], ['wrong-symbol', { symbol: 'BTCUSDT' }],
            ['foreign-guid', { id: '00000000-0000-0000-0000-000000000001' }], ['malformed-id', { id: 'invalid' }],
            ['malformed-revision', { revision: 'not-a-date' }], ['outdated-revision', { revision: '2020-01-01T00:00:00.0000000+00:00' }],
            ['invalid-direction', { direction: 88 }], ['zero-price', { price: '0' }], ['negative-price', { price: '-1' }],
            ['nan-price', { price: 'NaN' }], ['overflow-price', { price: '1000000000001' }], ['excess-precision', { price: '150.000000001' }],
            ['exponent-price', { price: '1e2' }], ['comma-over-interop', { price: '150,12' }]
        ]) { const r = await invoke({ target: id, ...values }); check('real-authenticated-interop-rejects-' + name, !r.succeeded && (await alert(id)).price === 150.1); }
        check('interop-includes-exact-seven-digit-SQL-revision', await p.evaluate(id => {
            const h = globalThis.__alertEditAcceptance.instances.get(document.querySelector('.market-chart-client'));
            return /\.\d{7}[+-]\d\d:\d\d$/.test(h.context().settings.items.find(x => x.id === id).revision);
        }, id));
        await post('/mutate', { action: 'role', value: 'viewer' }); const denied = await invoke({ target: id });
        check('stale-client-role-cannot-bypass-server-write-check', !denied.succeeded && (await alert(id)).price === 150.1); await post('/mutate', { action: 'role', value: 'owner' });
        await post('/act', { action: 'cancel', id: twin }); await until(async () => await root().locator('[data-palert-edit]').count() === 1);
        await edit(id); await field().fill('150,11'); await p.evaluate(() => globalThis.__alertEditAcceptance.dropNext = true); await submit().click();
        await dialog().locator('[data-palert-error]').waitFor({ state: 'visible' }); const committed = await alert(id);
        check('lost-success-response-keeps-dialog-and-blocks-retry', committed.price === 150.11 && await submit().isDisabled() && (await dialog().locator('[data-palert-error]').innerText()).includes('doğrulanamadı'));
        await new Promise(r => setTimeout(r, 3500));
        check('unknown-outcome-is-not-automatically-resubmitted', (await alert(id)).updatedAt === committed.updatedAt && (await state()).alerts.length === 2);
        await close(); await edit(id); check('reopening-after-unknown-outcome-loads-committed-level', await field().inputValue() === '150,11'); await close();
        await drag(id); await root().locator('.palert-overlay').evaluate(e => { if (e.hasPointerCapture(1)) e.releasePointerCapture(1); }); await p.mouse.up();
        check('lostpointercapture-rolls-back-without-opening-dialog', await panel().getAttribute('data-preview') === '' && !(await dialog().isVisible()) && (await alert(id)).price === 150.11);
        await post('/stream/auto', { enabled: false }); await post('/poll'); await post('/source', { symbol: 'SOLUSDT', price: 150 });
        await until(async () => (await state()).sources.some(x => x.price === 150)); await drag(id);
        await post('/source', { symbol: 'SOLUSDT', price: 150.2 }); await until(async () => (await alert(id)).state === 1);
        await until(async () => await root().locator('[data-palert-edit]').count() === 0); await p.mouse.up();
        check('trigger-during-captured-drag-removes-draft-and-does-not-reopen', await panel().getAttribute('data-preview') === '' && !(await dialog().isVisible()) && (await alert(id)).price === 150.11);
        await post('/stream/auto', { enabled: true }); await post('/source', { symbol: 'SOLUSDT', price: 150 });
        const last = (await post('/act', { action: 'create', price: 150.15 })).id; await until(async () => await root().locator('[data-palert-edit]').count() === 1);
        await root().locator('[data-layout-action=drawings]').click(); await root().locator('[data-draw-tool=horizontal]').click();
        const drawing = root().locator('.drawing-overlay'); await drawing.scrollIntoViewIfNeeded(); const db = await drawing.boundingBox();
        await p.mouse.click(db.x + db.width * .4, db.y + db.height * .5); await p.waitForFunction(() => !!document.querySelector('.market-drawings')?.dataset.selected);
        check('drawing-mode-keeps-its-native-gesture-and-server-level', !(await dialog().isVisible()) && (await alert(last)).price === 150.15);
        await p.keyboard.press('Escape');
        await root().getByRole('button', { name: 'Replay', exact: true }).click();
        check('Replay-selection-hides-alarm-edit-hit-targets', await root().locator('.palert-overlay').isHidden());
        await root().locator('.market-canvas').evaluate(e => window.scrollTo(0, window.scrollY + e.getBoundingClientRect().top - 180));
        const cb = await root().locator('.market-canvas').boundingBox(); await p.mouse.click(cb.x + cb.width * .45, cb.y + 45);
        await p.waitForFunction(() => ['paused','playing'].includes(document.querySelector('.market-chart-client')?.dataset.replay));
        check('Replay-selection-works-without-alarm-dialog-or-SQL-trigger', !(await dialog().isVisible()) && (await alert(last)).state === 0);
        await root().getByRole('button', { name: 'Replay', exact: true }).click();
        for (const period of ['15', '60', '5']) {
            await root().locator('[data-control=timeframe]').selectOption(period); await handle(last).waitFor({ state: 'visible' }); await handle(last).focus(); await p.keyboard.press('Enter'); await dialog().waitFor({ state: 'visible' });
            check('period-' + period + '-retains-correct-editable-server-level', await field().inputValue() === '150,15'); await close();
        }
        await handle(last).hover(); await root().locator('.market-canvas').screenshot({ path: out + '/chart-edit-handle-hover.png' });
        await edit(last); await p.emulateMedia({ forcedColors: 'active' }); await p.screenshot({ path: out + '/edge-forced-colors.png' }); await p.emulateMedia({ forcedColors: 'none' }); await close();
        const diag = await (await ctx.request.get(api + '/diagnostics')).json(); check('edge-workflows-no-browser-or-disposed-errors', errors.length === 0 && diag.disposalErrors.length === 0, { errors, disposalErrors: diag.disposalErrors });
    } catch (e) { failure = { message: e.message, stack: e.stack }; await p.screenshot({ path: out + '/chart-edit-edge-failure.png', fullPage: true }).catch(() => {}); }
    finally { await ctx.close(); }
    return { passed: !failure, checks, errors, failure, boundary: 'Real Identity/SQL/production callbacks and workers with loopback providers. Acceptance-only module instrumentation exposes the existing callback for forged arguments and drops one response AFTER a real successful commit. Native mouse/keyboard interactions. No production diagnostic endpoint or actual external message.' };
}
