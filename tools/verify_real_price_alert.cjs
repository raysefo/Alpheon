// Bounded natural market crossing. No source, clock, price feed or threshold is changed after arming.
async page => {
    const out = 'C:/Users/User/.codex/visualizations/2026/10/28/01a180cc-1a90-7a52-b86d-0e9fac136ca5/market-depth';
    const ctx = await page.context().browser().newContext({ viewport: { width: 1440, height: 1200 }, timezoneId: 'Europe/Istanbul' });
    const p = await ctx.newPage(), checks = [], errors = [];
    p.on('pageerror', e => errors.push(e.message));
    const check = (name, passed, detail) => { checks.push({ name, passed, detail }); if (!passed) throw new Error(name); };
    let failure, fired, recordingId, noticeText;
    try {
        await p.goto('http://127.0.0.1:5199/uygulama/akis'); await p.getByRole('button', { name: 'Canlı kaydı başlat', exact: true }).click();
        await p.waitForFunction(() => document.querySelector('.market-drawings')?.dataset.liveAlerts === 'true' && Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles) >= 3, null, { timeout: 25000 });
        await p.getByRole('button', { name: 'Çizimler', exact: true }).click(); await p.getByRole('button', { name: 'Yatay seviye', exact: true }).click();
        await p.locator('.drawing-overlay').evaluate(e => e.scrollIntoView({ block: 'center', behavior: 'instant' })); const box = await p.locator('.drawing-overlay').boundingBox();
        await p.mouse.click(box.x + box.width * .5, box.y + box.height * .35); await p.waitForFunction(() => !!document.querySelector('.market-drawings')?.dataset.selected);
        const id = await p.locator('.market-drawings').getAttribute('data-selected');
        for (const direction of [1, -1]) {
            let armed = false;
            for (let distance = 1; distance <= 3; distance++) {
                await p.mouse.move(1, 1);
                const close = await p.locator('[data-field=close]').innerText(), match = close.match(/\d[\d.,]*/);
                if (!match) throw new Error('latest-source-close-unavailable');
                const value = Number(match[0].replaceAll('.', '').replace(',', '.'));
                await p.getByLabel('Çizim başlangıç fiyatı', { exact: true }).fill((value + direction * distance * .01).toFixed(2));
                await p.getByRole('button', { name: 'Fiyatı kaydet', exact: true }).click(); await p.locator('[data-draw-alert]').click();
                await p.waitForFunction(() => document.querySelector('.market-drawings')?.dataset.armedAlerts === '1' || document.querySelector('[data-draw-status]')?.textContent.includes('zaten'), null, { timeout: 3000 });
                if (await p.locator('.market-drawings').getAttribute('data-armed-alerts') === '1') { armed = true; break; }
            }
            check('real-source-alert-armed-' + direction, armed);
            const triggered = await p.waitForFunction(() => { const e = document.querySelector('.market-price-notice'); return e && !e.hidden && e.textContent.includes('Fiyat uyarısı'); }, null, { timeout: 20000 }).then(() => true).catch(() => false);
            if (triggered) {
                fired = await p.evaluate(id => { for (const key of Object.keys(localStorage).filter(k => k.startsWith('alpheon:drawings:v1:'))) { const item = JSON.parse(localStorage.getItem(key)).items.find(d => d.id === id); if (item) return { level: item.a.price, ...item.alert }; } }, id);
                noticeText = await p.locator('.market-price-notice').innerText(); break;
            }
            await p.locator('[data-draw-alert-cancel]').click();
        }
        if (fired) {
            check('natural-public-price-crossing-triggered-once', fired.state === 'triggered' && fired.firedAt > fired.armedAt && Number.isFinite(fired.observedPrice), fired);
            await p.locator('.market-price-notice').scrollIntoViewIfNeeded(); await p.screenshot({ path: out + '/real-price-alert-triggered.png', fullPage: false });
        }
        await p.getByRole('button', { name: 'Durdur ve incele', exact: true }).click(); await p.waitForFunction(() => document.querySelector('[data-testid=flow-status]')?.dataset.state === 'stopped');
        recordingId = await p.getByLabel('Kayıtlı oturum', { exact: true }).locator('option').nth(1).getAttribute('value');
        check('real-alert-capture-explicitly-stopped', !!recordingId); check('no-browser-errors', errors.length === 0, errors);
    } catch (error) { failure = error.stack || error.message; }
    finally { const stop = p.getByRole('button', { name: 'Durdur ve incele', exact: true }); if (await stop.isEnabled().catch(() => false)) await stop.click().catch(() => {}); await ctx.close(); }
    return { passed: !failure && !!fired, inconclusive: !failure && !fired, checks, errors, failure, fired, noticeText, recordingId, boundary: 'Actual public SOLUSDT observations. A bounded natural crossing is observed; no exchange account/orders, clock injection, provider simulation or post-arm threshold mutation.' };
}
