const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const NS = 'http://www.w3.org/2000/svg';
const validPrice = price => Number.isFinite(price) && price > 0 && price <= 1e12;

// SQL state arrives from the authenticated server. No alert records are stored in the browser.
export function createPersistentAlerts(root, host, context, invoke, activate = () => {}) {
    const abort = new AbortController(), lines = new Map(), targets = new Map();
    host.innerHTML = `<h3>Kalıcı alarmlar <span data-palert-count>0</span></h3><p class="market-hint">Kişisel alarmlarınız sayfa kapalıyken de sunucuda izlenir. Düzenlemek için çizgiye tıklayın veya tutamacı taşıyın; değişiklik yalnız Kaydet ile uygulanır.</p><div data-palert-list></div><a href="/uygulama/alarmlar">Alarm geçmişini aç</a>`;
    const notice = document.createElement('p'); notice.className = 'market-persistent-notice'; notice.hidden = true; notice.setAttribute('role', 'status');
    root.querySelector('.market-status').after(notice);
    const dialog = document.createElement('dialog'); dialog.className = 'market-alert-dialog';
    dialog.innerHTML = `<form data-palert-form><div class="palert-heading"><h3>Kalıcı fiyat alarmı</h3><button type="button" data-palert-close aria-label="Alarm penceresini kapat">Kapat</button></div>
      <p data-palert-description>Seçtiğiniz seviye canlı piyasa fiyatıyla izlenir. Replay alarm tetiklemez.</p>
      <label><span>Coin çifti</span><input data-palert-symbol readonly></label>
      <label><span>Eşik fiyatı (USDT)</span><input data-palert-price inputmode="decimal" maxlength="24" required autocomplete="off"></label><p class="market-hint" data-palert-tick></p>
      <label><span>Tetikleme yönü</span><select data-palert-direction><option value="0">Yukarı geçtiğinde</option><option value="1">Aşağı geçtiğinde</option></select></label>
      <label class="palert-check"><input type="checkbox" data-palert-telegram><span>Telegram'a da gönder</span></label>
      <p class="market-hint" data-palert-hint></p><p class="market-hint">Bildirim tercihleriniz, sessiz saatler ve özet düzeni uygulanır.</p>
      <p class="market-hint" data-palert-state role="status" hidden></p>
      <p data-palert-error role="alert" hidden></p><div class="palert-actions"><button type="button" data-palert-close>Vazgeç</button><button type="submit" data-palert-submit>Alarmı kaydet</button></div>
      <a href="/uygulama/alarmlar">Alarmlar ekranını aç</a></form>`;
    const heading = dialog.querySelector('h3'); heading.id = 'palert-' + crypto.randomUUID(); dialog.setAttribute('aria-labelledby', heading.id);
    root.append(dialog);
    const overlay = document.createElement('div'); overlay.className = 'palert-overlay';
    const svg = document.createElementNS(NS, 'svg'); svg.classList.add('palert-hit-lines'); svg.setAttribute('aria-hidden', 'true'); overlay.append(svg);
    const stage = context().stage; stage.append(overlay);
    const $ = s => dialog.querySelector(s), list = host.querySelector('[data-palert-list]');
    const priceInput = $('[data-palert-price]'), direction = $('[data-palert-direction]'), telegram = $('[data-palert-telegram]');
    let disposed = false, identity, draft, drag, preview, busy = false, uncertain = false, returnFocus, signature = '', cancelling = '', frame;
    const c = () => context(), settings = () => c().settings || {};
    const enabled = () => settings().enabled === true;
    const canCreate = () => enabled() && settings().canCreate === true;
    const canEdit = () => enabled() && settings().canEdit === true;
    const items = () => (Array.isArray(settings().items) ? settings().items : []).filter(x => guid.test(x.id) &&
        Number.isFinite(Number(x.price)) && Number(x.price) > 0 && Number(x.price) <= 1e12 && [0, 1].includes(x.direction)).slice(0, 20);
    const priceText = value => Number(value).toLocaleString('tr-TR', { maximumFractionDigits: Math.min(8, Math.max(2, c().precision || 2)) });
    const inputText = value => Number(value).toFixed(8).replace(/\.?0+$/, '').replace('.', ',');
    const snap = value => c().tick > 0 ? Number((Math.round(value / c().tick) * c().tick).toFixed(8)) : value;
    function status(message) { notice.textContent = message; notice.hidden = !message; }
    function error(message) { $('[data-palert-error]').textContent = message; $('[data-palert-error]').hidden = !message; }
    function clearPreview() { if (preview) { preview.series.removePriceLine(preview.line); preview = null; } host.dataset.preview = ''; }
    function showPreview(price) {
        if (!validPrice(price) || !c().prices) { clearPreview(); return; }
        if (preview && preview.series !== c().prices) clearPreview();
        const options = { price, color: '#9a6419', lineStyle: 2, lineWidth: 2, axisLabelVisible: true, title: 'Taslak · Kaydedilmedi' };
        if (!preview) preview = { series: c().prices, line: c().prices.createPriceLine(options) };
        else preview.line.applyOptions(options);
        host.dataset.preview = String(price);
    }
    function controls() {
        dialog.dataset.busy = String(busy); dialog.dataset.mode = draft?.id ? 'edit' : 'create';
        for (const button of dialog.querySelectorAll('[data-palert-close]')) button.disabled = busy;
        priceInput.disabled = busy; direction.disabled = busy;
        // Existing opt-ins can still be turned off after losing Telegram permission.
        telegram.disabled = busy || settings().canSendTelegram !== true && !telegram.checked;
        $('[data-palert-hint]').textContent = settings().telegramHint || 'Telegram bağlantı durumu bekleniyor.';
        $('[data-palert-submit]').disabled = busy || uncertain || !!draft?.stale || !(draft?.id ? canEdit() : canCreate());
        $('[data-palert-submit]').textContent = busy ? 'Kaydediliyor…' : draft?.id ? 'Değişiklikleri kaydet' : 'Alarmı kaydet';
        $('[data-palert-state]').hidden = !draft?.stale;
        $('[data-palert-state]').textContent = draft?.stale ? 'Alarm veya düzenleme yetkiniz değişti. Taslağınız korunuyor; vazgeçip güncel alarmı açın.' : '';
    }
    function close() { draft = null; clearPreview(); if (dialog.open) dialog.close(); schedule(); }
    function cancelDrag() {
        const pointer = drag?.pointer; drag = null;
        if (pointer !== undefined && overlay.hasPointerCapture(pointer)) overlay.releasePointerCapture(pointer);
        clearPreview(); schedule();
    }
    function open(price, item = null) {
        if (disposed || busy || dialog.open || !(item ? canEdit() : canCreate()) || !validPrice(price)) return;
        const ctx = c(); if (item) activate(); returnFocus = document.activeElement;
        draft = { symbol: ctx.symbol, scope: ctx.scope, ...(item ? { id: item.id, revision: item.revision } : {}) }; uncertain = false;
        heading.textContent = item ? 'Alarmı düzenle' : 'Kalıcı fiyat alarmı';
        $('[data-palert-description]').textContent = item ? 'Kaydedene kadar mevcut alarm izlenir. Kaydettikten sonraki ilk taze piyasa fiyatı yeni başlangıç olur. Replay alarm tetiklemez.' : 'Seçtiğiniz seviye canlı piyasa fiyatıyla izlenir. Replay alarm tetiklemez.';
        $('[data-palert-symbol]').value = ctx.symbol;
        priceInput.value = inputText(item ? price : Math.max(ctx.tick || 0, snap(price)));
        $('[data-palert-tick]').textContent = ctx.tick > 0 ? `Fiyat adımı: ${ctx.tick.toLocaleString('tr-TR', { maximumFractionDigits: 8 })} USDT. Taşınan seviye bu adıma yuvarlanır.` : '';
        direction.value = item ? String(item.direction) : ctx.quote && ctx.quote.price > price ? '1' : '0';
        telegram.checked = item ? item.telegramRequested === true : false;
        error(''); controls(); if (item) showPreview(price);
        dialog.showModal(); priceInput.focus(); priceInput.select(); schedule();
    }
    function edit(id) { const item = items().find(x => x.id === id); if (item?.revision) open(Number(item.price), item); }
    dialog.addEventListener('keydown', event => {
        event.stopPropagation();
        if (event.key !== 'Tab') return;
        const controls = [...dialog.querySelectorAll('button:not(:disabled),input:not(:disabled),select:not(:disabled),a[href]')].filter(e => e.getClientRects().length);
        const first = controls[0], last = controls.at(-1);
        if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last?.focus(); }
        else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first?.focus(); }
    }, { signal: abort.signal });
    dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); }, { signal: abort.signal });
    dialog.addEventListener('close', () => {
        draft = null; clearPreview();
        if (returnFocus?.isConnected && !returnFocus.inert && !returnFocus.disabled) returnFocus.focus({ preventScroll: true });
        returnFocus = null; schedule();
    }, { signal: abort.signal });
    dialog.addEventListener('click', event => { if (event.target.closest('[data-palert-close]') && !busy) close(); }, { signal: abort.signal });
    priceInput.addEventListener('input', () => { if (draft?.id && !draft.stale && !uncertain) showPreview(Number(priceInput.value.trim().replaceAll(',', '.'))); }, { signal: abort.signal });
    telegram.addEventListener('change', controls, { signal: abort.signal });
    $('[data-palert-form]').addEventListener('submit', async event => {
        event.preventDefault();
        if (busy || uncertain || !draft || draft.stale || !(draft.id ? canEdit() : canCreate())) return;
        const active = draft, values = [priceInput.value.trim().replaceAll(',', '.'), Number(direction.value), telegram.checked];
        busy = true; error(''); controls();
        try {
            const result = active.id ? await invoke('UpdateChartPriceAlert', active.scope, active.symbol, active.id, active.revision, ...values)
                : await invoke('SaveChartPriceAlert', active.scope, active.symbol, ...values);
            if (disposed || draft !== active) return;
            if (result.succeeded) { close(); status(result.message); }
            else { uncertain = result.unknownOutcome === true; active.stale = result.stale === true; error(result.message || 'Alarm kaydedilemedi.'); if (active.stale || uncertain) clearPreview(); }
        } catch {
            if (!disposed && draft === active) { uncertain = true; clearPreview(); error('Kaydetme sonucu doğrulanamadı. Tekrar kaydetmeden önce Alarmlar ekranını kontrol edin.'); }
        } finally { busy = false; if (!disposed) { controls(); update(); } }
    }, { signal: abort.signal });
    host.addEventListener('click', async event => {
        const editButton = event.target.closest('[data-palert-edit]');
        if (editButton && !editButton.disabled) { edit(editButton.dataset.palertEdit); return; }
        const button = event.target.closest('[data-palert-cancel]');
        if (!button || button.disabled || cancelling || !items().some(x => x.id === button.dataset.palertCancel)) return;
        const ctx = c(), id = button.dataset.palertCancel;
        cancelling = id; button.disabled = true;
        try {
            const result = await invoke('CancelChartPriceAlert', ctx.scope, ctx.symbol, id);
            if (!disposed && identity === `${ctx.scope}\0${ctx.symbol}`) status(result.message || 'Alarm durumu güncellendi.');
        } catch { if (!disposed) status('Alarm durumu doğrulanamadı. Güncel listeyi kontrol edin.'); }
        finally { cancelling = ''; if (!disposed) { signature = ''; update(); } }
    }, { signal: abort.signal });
    overlay.addEventListener('pointerdown', event => {
        const hit = event.target.closest('[data-palert-hit]'), item = hit && items().find(x => x.id === hit.dataset.palertHit);
        if (event.button !== 0 || !event.isPrimary || !item?.revision || !canEdit() || c().interacting || busy || dialog.open || drag) return;
        event.preventDefault(); event.stopPropagation();
        drag = { pointer: event.pointerId, item: { ...item }, x: event.clientX, y: event.clientY, price: Number(item.price), moved: false };
        activate(); targets.get(item.id)?.handle.focus({ preventScroll: true });
        overlay.setPointerCapture(event.pointerId); schedule();
    }, { signal: abort.signal });
    overlay.addEventListener('pointermove', event => {
        if (!drag || drag.pointer !== event.pointerId) return;
        event.preventDefault(); event.stopPropagation();
        if (!drag.moved && Math.hypot(event.clientX - drag.x, event.clientY - drag.y) < 5) return;
        const ctx = c(), height = ctx.chart?.panes()[0]?.getHeight() || 0, y = event.clientY - stage.getBoundingClientRect().top;
        if (y < 0 || y > height) return;
        const price = snap(Number(ctx.prices?.coordinateToPrice(y)));
        if (!validPrice(price)) return;
        drag.moved = true; drag.price = price; showPreview(price); schedule();
    }, { signal: abort.signal });
    overlay.addEventListener('pointerup', event => {
        if (!drag || drag.pointer !== event.pointerId) return;
        event.preventDefault(); event.stopPropagation();
        const active = drag, item = items().find(x => x.id === active.item.id); drag = null;
        if (overlay.hasPointerCapture(event.pointerId)) overlay.releasePointerCapture(event.pointerId);
        if (!canEdit() || !item || item.revision !== active.item.revision) { clearPreview(); status('Alarm değişti. Güncel alarmı yeniden seçin.'); schedule(); return; }
        open(active.price, active.item);
    }, { signal: abort.signal });
    overlay.addEventListener('click', event => {
        event.preventDefault(); event.stopPropagation();
        // Pointer gestures open on pointerup; keyboard activation dispatches detail=0.
        if (event.detail === 0) { const hit = event.target.closest('[data-palert-hit]'); if (hit) edit(hit.dataset.palertHit); }
    }, { signal: abort.signal });
    for (const type of ['pointercancel', 'lostpointercapture']) overlay.addEventListener(type, () => { if (drag) cancelDrag(); }, { signal: abort.signal });
    root.addEventListener('keydown', event => { if (event.key === 'Escape' && drag) { event.preventDefault(); event.stopImmediatePropagation(); cancelDrag(); } }, { capture: true, signal: abort.signal });
    document.addEventListener('visibilitychange', () => { if (document.hidden && drag) cancelDrag(); }, { signal: abort.signal });
    for (const type of ['pointermove', 'pointerup', 'wheel', 'dblclick']) stage.addEventListener(type, schedule, { capture: true, passive: true, signal: abort.signal });
    function clearLines() { for (const entry of lines.values()) entry.series.removePriceLine(entry.line); lines.clear(); }
    function schedule() { if (!disposed && !frame) frame = requestAnimationFrame(() => { frame = null; renderTargets(); }); }
    function renderTargets() {
        if (disposed) return;
        const ctx = c(), width = ctx.chart?.timeScale().width() || 0, height = ctx.chart?.panes()[0]?.getHeight() || 0;
        overlay.style.width = width + 'px'; overlay.style.height = height + 'px';
        svg.setAttribute('width', String(width)); svg.setAttribute('height', String(height));
        overlay.hidden = !canEdit() || ctx.interacting || dialog.open || busy || width <= 0 || height <= 0;
        const active = items(), ids = new Set(active.map(x => x.id));
        for (const [id, target] of targets) if (!ids.has(id)) { target.hit.remove(); target.handle.remove(); targets.delete(id); }
        for (const item of active) {
            let target = targets.get(item.id);
            if (!target) {
                const hit = document.createElementNS(NS, 'line'); hit.classList.add('palert-line-hit'); hit.dataset.palertHit = item.id; svg.append(hit);
                const handle = document.createElement('button'); handle.type = 'button'; handle.className = 'palert-handle'; handle.dataset.palertHit = item.id; handle.textContent = '↕'; overlay.append(handle);
                target = { hit, handle }; targets.set(item.id, target);
            }
            const price = drag?.item.id === item.id ? drag.price : Number(item.price), y = ctx.prices?.priceToCoordinate(price);
            const visible = y != null && y >= 0 && y <= height && !!item.revision;
            target.hit.style.display = visible ? '' : 'none'; target.handle.hidden = !visible;
            target.hit.setAttribute('x1', '0'); target.hit.setAttribute('x2', String(width)); target.hit.setAttribute('y1', String(y || 0)); target.hit.setAttribute('y2', String(y || 0));
            target.handle.style.left = '8px'; target.handle.style.top = Math.max(22, Math.min(height - 22, y || 0)) + 'px';
            const label = `${ctx.symbol} ${priceText(item.price)} ${item.direction === 0 ? 'yukarı' : 'aşağı'} alarmını düzenle`;
            target.handle.setAttribute('aria-label', label); target.handle.title = label + ' · Fiyatı değiştirmek için sürükleyin';
            target.handle.dataset.direction = String(item.direction); target.handle.disabled = !canEdit() || !item.revision;
        }
    }
    function update() {
        if (disposed) return;
        const ctx = c(), nextIdentity = `${ctx.scope}\0${ctx.symbol}`;
        if (identity !== nextIdentity) { cancelDrag(); close(); clearLines(); status(''); signature = ''; identity = nextIdentity; }
        if (!enabled()) { cancelDrag(); close(); clearLines(); host.hidden = true; notice.hidden = true; overlay.hidden = true; return; }
        host.hidden = false;
        const active = items(), ids = new Set(active.map(x => x.id));
        if (drag && (!canEdit() || ctx.interacting || !active.some(x => x.id === drag.item.id && x.revision === drag.item.revision))) { cancelDrag(); status('Alarm veya grafik durumu değişti. Güncel alarmı yeniden seçin.'); }
        if (dialog.open) {
            if (!busy && draft?.id && (!canEdit() || !active.some(x => x.id === draft.id && x.revision === draft.revision))) { draft.stale = true; clearPreview(); }
            controls();
        }
        for (const [id, entry] of lines) if (!ids.has(id) || entry.series !== ctx.prices) { entry.series.removePriceLine(entry.line); lines.delete(id); }
        for (const item of active) if (ctx.prices) {
            const options = { price: Number(item.price), color: item.direction === 0 ? '#12694f' : '#a33947', lineStyle: 1, lineWidth: 1, axisLabelVisible: true, title: `Alarm ${item.direction === 0 ? '↑' : '↓'}` };
            const key = JSON.stringify(options), entry = lines.get(item.id);
            if (!entry) lines.set(item.id, { series: ctx.prices, line: ctx.prices.createPriceLine(options), key });
            else if (entry.key !== key) { entry.line.applyOptions(options); entry.key = key; }
        }
        host.querySelector('[data-palert-count]').textContent = String(active.length);
        Object.assign(host.dataset, { count: String(active.length), lines: String(lines.size), editing: draft?.id || '', dragging: drag?.item.id || '' });
        renderTargets();
        const nextSignature = JSON.stringify([ctx.symbol, active, cancelling, canEdit()]);
        if (signature === nextSignature) return;
        signature = nextSignature; list.replaceChildren();
        if (!active.length) { const empty = document.createElement('p'); empty.className = 'market-hint'; empty.textContent = 'Bu sembolde aktif kalıcı alarm yok.'; list.append(empty); }
        for (const item of active) {
            const row = document.createElement('div'); row.className = 'palert-row'; row.dataset.palertId = item.id;
            const copy = document.createElement('div'), value = document.createElement('strong'), channel = document.createElement('span');
            value.textContent = `${priceText(item.price)} USDT · ${item.direction === 0 ? 'Yukarı' : 'Aşağı'}`;
            channel.textContent = item.telegramRequested ? 'Telegram ve uygulama içi' : 'Uygulama içi'; copy.append(value, channel);
            const actions = document.createElement('div'); actions.className = 'palert-row-actions';
            if (canEdit() && item.revision) {
                const button = document.createElement('button'); button.type = 'button'; button.textContent = 'Düzenle'; button.dataset.palertEdit = item.id;
                button.setAttribute('aria-label', `${ctx.symbol} ${priceText(item.price)} alarmını düzenle`); actions.append(button);
            }
            const button = document.createElement('button'); button.type = 'button'; button.textContent = 'İptal et'; button.dataset.palertCancel = item.id;
            button.setAttribute('aria-label', `${ctx.symbol} ${priceText(item.price)} alarmını iptal et`); button.disabled = !!cancelling;
            actions.append(button); row.append(copy, actions); list.append(row);
        }
    }
    return {
        update,
        open: price => open(price),
        dispose() { if (disposed) return; disposed = true; cancelAnimationFrame(frame); abort.abort(); cancelDrag(); close(); clearLines(); overlay.remove(); targets.clear(); dialog.remove(); notice.remove(); }
    };
}
