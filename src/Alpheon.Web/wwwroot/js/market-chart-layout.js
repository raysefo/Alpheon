const STUDIES = ['ema', 'rsi', 'atr', 'flow', 'cvd', 'vwap', 'footprint', 'profile', 'depth'];
const defaults = () => ({ version: 1, enabled: Object.fromEntries(STUDIES.map(k => [k, true])), toolsOpen: false, panel: 'panels', infoOpen: false, window: '90', timeframe: '5' });

// View preferences only: never stores candles, Replay position, drawing data or fullscreen state.
export function createTerminalLayout(root, enabled, onReset, onHideTools) {
    const $ = s => root.querySelector(s), abort = new AbortController(), windowSelect = $('[data-control=window]'), timeframeSelect = $('[data-control=timeframe]');
    const terminal = document.createElement('div'); terminal.className = 'market-terminal';
    const main = document.createElement('div'); main.className = 'market-chart-column';
    const aside = document.createElement('aside'); aside.className = 'market-controls'; aside.hidden = true; aside.setAttribute('aria-label', 'Grafik araç alanı');
    aside.innerHTML = `<div class="market-controls-heading"><strong>Araçlar</strong><button type="button" data-layout-action="close">Araçları kapat</button></div>
      <label>Araç paneli <select aria-label="Araç paneli" data-layout-panel><option value="panels">Paneller ve göstergeler</option><option value="drawings">Çizim araçları</option><option value="alerts" hidden>Kalıcı alarmlar</option><option value="cvd">CVD ayarları</option><option value="vwap">AVWAP ayarları</option></select></label>
      <div data-layout-pane="panels"></div><div data-layout-pane="drawings" hidden></div><div data-layout-pane="alerts" hidden></div><div data-layout-pane="cvd" hidden></div><div data-layout-pane="vwap" hidden></div>
      <button type="button" data-layout-action="reset">Varsayılan düzen</button><p class="market-hint" data-layout-storage></p>`;
    const info = document.createElement('details'); info.className = 'market-info'; info.innerHTML = '<summary>Grafik bilgileri</summary>';
    const move = (selector, target) => { const node = $(selector); if (node) target.append(node); };
    for (const selector of ['.market-readout', '.market-indicator-readout', '.market-flow-readout', '.market-canvas', '.market-empty', '.market-status', '.market-levels', '.market-trade-readout', '.market-replay']) move(selector, main);
    move('.market-studies', aside.querySelector('[data-layout-pane=panels]'));
    for (const panel of ['drawings', 'cvd', 'vwap']) move('.market-' + panel, aside.querySelector(`[data-layout-pane=${panel}]`));
    move('.market-persistent-alerts', aside.querySelector('[data-layout-pane=alerts]'));
    move('[data-field=indicator-source]', info);
    for (const hint of [...root.querySelectorAll(':scope > .market-hint')]) info.append(hint);
    terminal.append(main, aside); $('.market-toolbar').after(terminal);
    terminal.after(info);
    const feedback = document.createElement('p'); feedback.className = 'market-layout-status'; feedback.setAttribute('role', 'status'); feedback.hidden = true; $('.market-toolbar').after(feedback);
    const panelSelect = aside.querySelector('[data-layout-panel]'), storage = aside.querySelector('[data-layout-storage]');
    let state = defaults(), identity, key, writable = false, storageMessage = '', problem = '', hasFlow = false, hasAlerts = false, disposed = false;
    let fallback = false, restoreOverflow, returnFocus, scrollX = 0, scrollY = 0;
    let background = [];
    const expanded = () => fallback || document.fullscreenElement === root;
    const effectivePanel = () => !hasFlow && ['cvd', 'vwap'].includes(state.panel) || !hasAlerts && state.panel === 'alerts' ? 'panels' : state.panel;
    function fitView() {
        if (disposed) return;
        if (!expanded()) { root.style.removeProperty('--terminal-canvas-height'); return; }
        const chart = $('.market-canvas'), top = chart.getBoundingClientRect().top - root.getBoundingClientRect().top + root.scrollTop;
        root.style.setProperty('--terminal-canvas-height', Math.max(280, window.innerHeight - top - 52) + 'px');
    }
    const resize = new ResizeObserver(fitView);
    for (const node of root.querySelectorAll('.market-toolbar,.market-readout,.market-indicator-readout,.market-flow-readout,.market-controls')) resize.observe(node);
    function render() {
        if (disposed) return;
        const panel = effectivePanel(); aside.hidden = !state.toolsOpen;
        for (const pane of aside.querySelectorAll('[data-layout-pane]')) pane.hidden = pane.dataset.layoutPane !== panel;
        panelSelect.value = panel; for (const value of ['cvd', 'vwap']) panelSelect.querySelector(`[value=${value}]`).disabled = !hasFlow;
        for (const button of root.querySelectorAll('[data-study]')) button.setAttribute('aria-pressed', String(enabled[button.dataset.study]));
        panelSelect.querySelector('[value=alerts]').hidden = !hasAlerts;
        $('[data-layout-action=alerts]').hidden = !hasAlerts;
        for (const value of ['panels', 'drawings', 'alerts']) $(`[data-layout-action=${value}]`).setAttribute('aria-expanded', String(state.toolsOpen && panel === value));
        info.open = state.infoOpen;
        const full = $('[data-layout-action=fullscreen]'); full.textContent = expanded() ? 'Tam ekrandan çık' : 'Tam ekran'; full.setAttribute('aria-pressed', String(expanded()));
        feedback.textContent = problem; feedback.hidden = !problem; storage.textContent = storageMessage;
        Object.assign(root.dataset, { toolsOpen: String(state.toolsOpen), toolPanel: panel, terminalView: fallback ? 'window' : document.fullscreenElement === root ? 'native' : 'normal', layoutStorage: !key ? 'memory' : writable ? 'browser' : 'unavailable' });
        fitView();
    }
    function save() {
        state.enabled = { ...enabled }; state.window = windowSelect.value; state.timeframe = timeframeSelect.value;
        if (key && writable) try { localStorage.setItem(key, JSON.stringify(state)); storageMessage = 'Düzen bu tarayıcıda kullanıcı/çalışma alanı için hatırlanır.'; }
        catch { storageMessage = 'Düzen saklanamadı; tercihler yalnız açık sayfada geçerli.'; problem = storageMessage; }
        render();
    }
    function open(panel) {
        if (state.toolsOpen && effectivePanel() !== panel) onHideTools();
        state.toolsOpen = true; state.panel = panel; save();
        aside.scrollIntoView({ block: 'nearest', behavior: 'instant' });
        panelSelect.focus({ preventScroll: true });
    }
    function close() { const target = ['drawings', 'alerts'].includes(effectivePanel()) ? effectivePanel() : 'panels'; onHideTools(); state.toolsOpen = false; save(); $(`[data-layout-action=${target}]`).focus({ preventScroll: true }); }
    function rememberPosition() { returnFocus = document.activeElement; scrollX = window.scrollX; scrollY = window.scrollY; }
    function restorePosition() { window.scrollTo({ left: scrollX, top: scrollY, behavior: 'instant' }); if (returnFocus?.isConnected) returnFocus.focus({ preventScroll: true }); returnFocus = null; }
    function isolateBackground() {
        if (background.length) return;
        for (let node = root; node.parentElement; node = node.parentElement) {
            for (const sibling of node.parentElement.children) if (sibling !== node && sibling instanceof HTMLElement) { background.push([sibling, sibling.inert]); sibling.inert = true; }
            if (node.parentElement === document.body) break;
        }
    }
    function releaseBackground() { for (const [node, inert] of background) node.inert = inert; background = []; }
    function leaveFallback() {
        if (!fallback) return; fallback = false; root.classList.remove('market-focus'); document.body.style.overflow = restoreOverflow; releaseBackground(); render(); restorePosition();
    }
    function fallbackView() {
        for (const other of document.querySelectorAll('.market-focus')) if (other !== root) other.dispatchEvent(new Event('market-exit-focus'));
        fallback = true; restoreOverflow = document.body.style.overflow; document.body.style.overflow = 'hidden'; root.classList.add('market-focus');
        isolateBackground();
        problem = 'Tarayıcı tam ekranı kullanılamadı; pencere içi geniş görünüm açık.'; render(); root.scrollTop = 0;
    }
    async function toggleFullscreen() {
        if (expanded()) { if (fallback) leaveFallback(); else try { await document.exitFullscreen(); } catch { problem = 'Tam ekrandan çıkılamadı; Escape tuşunu kullanabilirsin.'; render(); } return; }
        rememberPosition(); problem = '';
        try { if (!root.requestFullscreen) throw new Error('unsupported'); await root.requestFullscreen(); }
        catch { if (!disposed) fallbackView(); }
        render();
    }
    root.addEventListener('market-exit-focus', leaveFallback, { signal: abort.signal });
    document.addEventListener('fullscreenchange', () => { if (disposed) return; if (document.fullscreenElement === root) isolateBackground(); else if (!fallback) releaseBackground(); render(); if (!document.fullscreenElement && !fallback && returnFocus) restorePosition(); }, { signal: abort.signal });
    root.addEventListener('keydown', event => {
        if (event.target.closest('dialog[open]')) return;
        if (event.key !== 'Escape' || !expanded()) return;
        const drawing = $('.market-drawings');
        if (drawing?.dataset.mode !== 'idle' || drawing?.dataset.selected || $('.market-vwap')?.dataset.picking === 'true' || root.dataset.replay === 'selecting') return;
        event.preventDefault(); event.stopImmediatePropagation(); void toggleFullscreen();
    }, { capture: true, signal: abort.signal });
    root.addEventListener('click', event => {
        const button = event.target.closest('[data-layout-action]'); if (!button || button.disabled) return;
        const action = button.dataset.layoutAction;
        if (action === 'fullscreen') { void toggleFullscreen(); return; }
        if (action === 'close') { close(); return; }
        if (['panels', 'drawings', 'alerts'].includes(action)) { if (action === 'alerts' && !hasAlerts) return; if (state.toolsOpen && effectivePanel() === action) close(); else open(action); return; }
        if (action === 'reset') { onHideTools(); state = defaults(); Object.assign(enabled, state.enabled); windowSelect.value = state.window; timeframeSelect.value = state.timeframe; writable = !!key; problem = 'Varsayılan düzen uygulandı.'; save(); onReset(); }
    }, { signal: abort.signal });
    panelSelect.addEventListener('change', () => { onHideTools(); state.panel = panelSelect.value; save(); }, { signal: abort.signal });
    windowSelect.addEventListener('change', save, { signal: abort.signal });
    info.addEventListener('toggle', () => { if (state.infoOpen !== info.open) { state.infoOpen = info.open; save(); } }, { signal: abort.signal });
    return {
        load(scope, flowAvailable, slot = 'primary', initialTimeframe = 5, alertsAvailable = false) {
            hasFlow = flowAvailable;
            hasAlerts = alertsAvailable;
            const nextIdentity = JSON.stringify([scope || '', slot]);
            if (identity !== nextIdentity) {
                identity = nextIdentity; key = scope ? 'alpheon:terminal:v1:' + scope + (slot === 'primary' ? '' : ':' + encodeURIComponent(slot)) : null; state = defaults(); state.timeframe = ['5', '15', '60'].includes(String(initialTimeframe)) ? String(initialTimeframe) : '5'; writable = !!key; problem = '';
                storageMessage = key ? 'Düzen bu tarayıcıda kullanıcı/çalışma alanı için hatırlanır.' : 'Düzen yalnız açık sayfada tutuluyor.';
                if (key) try {
                    const raw = localStorage.getItem(key);
                    if (raw) {
                        if (raw.length > 4096) throw new Error('size'); const saved = JSON.parse(raw);
                        if (saved?.version !== 1 || !saved.enabled || STUDIES.some(k => typeof saved.enabled[k] !== 'boolean' && !(k === 'depth' && saved.enabled[k] == null)) || !['panels', 'drawings', 'alerts', 'cvd', 'vwap'].includes(saved.panel)
                            || !['45', '90', '180', '360', '500'].includes(saved.window) || typeof saved.toolsOpen !== 'boolean' || typeof saved.infoOpen !== 'boolean' || saved.timeframe != null && !['5', '15', '60'].includes(saved.timeframe)) throw new Error('schema');
                        state = { version: 1, enabled: Object.fromEntries(STUDIES.map(k => [k, saved.enabled[k] ?? true])), toolsOpen: saved.toolsOpen, panel: saved.panel, infoOpen: saved.infoOpen, window: saved.window, timeframe: saved.timeframe || '5' };
                    }
                } catch { writable = false; storageMessage = 'Düzen okunamadı; varsayılan görünüm açık. Eski kayıt değiştirilmez. Varsayılan düzen düğmesiyle yenileyebilirsin.'; problem = storageMessage; }
                Object.assign(enabled, state.enabled); windowSelect.value = state.window; timeframeSelect.value = state.timeframe;
            }
            render();
        },
        save,
        open,
        get expanded() { return expanded(); },
        dispose() { if (disposed) return; leaveFallback(); releaseBackground(); if (document.fullscreenElement === root) document.exitFullscreen().catch(() => {}); disposed = true; resize.disconnect(); abort.abort(); }
    };
}
