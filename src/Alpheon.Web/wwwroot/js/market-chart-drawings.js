import { dateTime } from './date-format.js';
const NS = 'http://www.w3.org/2000/svg', COLOR = '#3864a0', SELECTED = '#a06416', MAX = 32;
const date = time => dateTime(time * 1000);
const pointValid = p => p && Number.isInteger(p.time) && p.time > 0 && p.time < 4102444800 && Number.isFinite(p.price) && p.price > 0 && p.price <= 1e12;
const clone = value => JSON.parse(JSON.stringify(value));
const TYPES = { horizontal: 'Yatay seviye', trend: 'Trend çizgisi', measure: 'Ölçüm cetveli', rectangle: 'Dikdörtgen bölge', fibonacci: 'Fibonacci' };
const FIBS = [0, .236, .382, .5, .618, .786, 1];
const priceValid = value => Number.isFinite(value) && value > 0 && value <= 1e12;
const stampValid = value => Number.isInteger(value) && value > 0 && value < 4102444800000;
const alertValid = a => a && ['above', 'below'].includes(a.direction) && ['armed', 'triggered'].includes(a.state) && stampValid(a.armedAt)
    && (a.state !== 'triggered' || stampValid(a.firedAt) && a.firedAt > a.armedAt && priceValid(a.observedPrice));
const shapeValid = d => d && Object.hasOwn(TYPES, d.type) && pointValid(d.a)
    && (d.type === 'horizontal' ? d.b == null : pointValid(d.b) && d.a.time !== d.b.time)
    && (!['rectangle', 'fibonacci'].includes(d.type) || d.a.price !== d.b.price)
    && (d.alert == null || d.type === 'horizontal' && alertValid(d.alert));
const elapsed = seconds => { const n = Math.abs(seconds); return `${Math.floor(n / 3600)} sa ${Math.floor(n % 3600 / 60)} dk ${n % 60} sn`; };

// SVG hit targets own editing gestures only. The chart retains empty-space pan/zoom.
export function createDrawings(root, host, stage, context, activate, requestPersistentAlert = null) {
    host.innerHTML = `<div class="drawing-tools" role="group" aria-label="Çizim araçları">
      <strong>Çizimler</strong><button type="button" data-draw-tool="horizontal" aria-pressed="false">Yatay seviye</button>
      <button type="button" data-draw-tool="trend" aria-pressed="false">Trend çizgisi</button>
      <button type="button" data-draw-tool="measure" aria-pressed="false">Ölçüm cetveli</button>
      <button type="button" data-draw-tool="rectangle" aria-pressed="false">Dikdörtgen bölge</button>
      <button type="button" data-draw-tool="fibonacci" aria-pressed="false">Fibonacci</button><button type="button" data-draw-cancel>Çizim seçimini iptal et</button>
      <label>Çizim <select aria-label="Seçili çizim" data-draw-list></select></label><button type="button" data-draw-delete disabled>Çizimi sil</button></div>
      <p class="market-hint" data-draw-status role="status"></p>
      <div class="drawing-editor" hidden><label>Başlangıç fiyatı <input type="number" step="any" min="0" inputmode="decimal" aria-label="Çizim başlangıç fiyatı" data-draw-price="a"></label>
      <label data-draw-end hidden>Bitiş fiyatı <input type="number" step="any" min="0" inputmode="decimal" aria-label="Çizim bitiş fiyatı" data-draw-price="b"></label><button type="button" data-draw-save>Fiyatı kaydet</button></div>
      <output class="drawing-readout" data-draw-readout aria-label="Seçili çizim ayrıntısı"></output>
      <button type="button" data-draw-persistent-alert hidden>Kalıcı alarm oluştur</button>
      <div class="drawing-alert-editor" hidden><strong>Fiyat uyarısı</strong><p class="market-hint" data-draw-alert-state></p>
      <button type="button" data-draw-alert>Bu seviyede uyar</button><button type="button" data-draw-alert-cancel>Uyarıyı kaldır</button></div>
      <p class="market-hint">Uyarılar yalnız bu sayfa açıkken ve sağlıklı canlı kayıt akarken çalışır. Kaydedilmiş oturumlarda ve Replay'de tetiklenmez.</p>
      <p class="market-hint" data-draw-storage></p>`;
    const $ = s => host.querySelector(s), list = $('[data-draw-list]'), abort = new AbortController();
    const svg = document.createElementNS(NS, 'svg'); svg.classList.add('drawing-overlay'); svg.setAttribute('aria-label', 'Fiyat çizimleri'); stage.append(svg);
    let items = [], selected = '', mode = '', first, drag, identity, key, writable = false, storageText = '', message = '', disposed = false, frame, followup;
    let lines = new Map(), listKey = '', editorKey = '', lastQuote = null, lastNotice = '', hadLive;
    const notice = document.createElement('div'); notice.className = 'market-price-notice'; notice.hidden = true;
    notice.setAttribute('role', 'status'); notice.setAttribute('aria-live', 'polite'); notice.setAttribute('aria-atomic', 'true');
    const noticeText = document.createElement('span'), dismiss = document.createElement('button'); dismiss.type = 'button'; dismiss.textContent = 'Bildirimi kapat';
    notice.append(noticeText, dismiss); root.querySelector('.market-status').after(notice);
    dismiss.addEventListener('click', () => { lastNotice = ''; notice.hidden = true; stage.focus({ preventScroll: true }); }, { signal: abort.signal });
    const c = () => context(), priceText = price => price.toLocaleString('tr-TR', { maximumFractionDigits: c().precision });
    const visible = () => { const { candles, sourceCandles = candles, cutoff } = c(), times = new Set(sourceCandles.filter(p => p.time <= cutoff).map(p => p.time)); return items.filter(d => times.has(d.a.time) && (!d.b || times.has(d.b.time))); };
    const name = d => TYPES[d.type];
    const label = d => `${name(d)} · ${date(d.a.time)} · ${priceText(d.a.price)}${d.b ? ` → ${date(d.b.time)} · ${priceText(d.b.price)}` : ''}`;
    function measurement(d) {
        const source = c().sourceCandles || c().candles, from = source.findIndex(row => row.time === d.a.time), to = source.findIndex(row => row.time === d.b.time);
        return { difference: d.b.price - d.a.price, percent: (d.b.price - d.a.price) / d.a.price * 100, seconds: Math.abs(d.b.time - d.a.time), bars: Math.abs(to - from) };
    }
    function measurementText(m) {
        const signed = (n, digits) => `${n > 0 ? '+' : ''}${n.toLocaleString('tr-TR', { maximumFractionDigits: digits })}`;
        return `${signed(m.difference, c().precision)} ${c().asset || ''} (${signed(m.percent, 3)}%) · ${elapsed(m.seconds)} · ${m.bars} mum aralığı`;
    }
    const fibLevels = d => FIBS.map(ratio => ({ ratio, price: d.b.price + (d.a.price - d.b.price) * ratio }));
    const fibText = levels => levels.map(p => `%${(p.ratio * 100).toLocaleString('tr-TR', { maximumFractionDigits: 1 })}: ${priceText(p.price)}`).join(' · ');
    function quote() {
        const q = c().quote, now = Date.now();
        return !c().replaying && q && priceValid(q.price) && stampValid(q.observedAt) && now - q.observedAt <= 15000 && q.observedAt <= now + 5000 ? q : null;
    }
    function checkAlerts() {
        const next = quote();
        if (next && lastQuote && next.continuity === lastQuote.continuity && next.observedAt > lastQuote.observedAt && next.observedAt - lastQuote.observedAt <= 15000) {
            const fired = [];
            for (const d of items) if (d.alert?.state === 'armed' && d.id !== drag?.original.id && next.observedAt > d.alert.armedAt) {
                const crossed = d.alert.direction === 'above' ? lastQuote.price < d.a.price && next.price >= d.a.price : lastQuote.price > d.a.price && next.price <= d.a.price;
                if (!crossed) continue;
                d.alert = { ...d.alert, state: 'triggered', firedAt: next.observedAt, observedPrice: next.price };
                fired.push(`${priceText(d.a.price)} ${c().asset || ''} ${d.alert.direction === 'above' ? 'yukarı' : 'aşağı'} geçildi`);
            }
            if (fired.length) { save(); lastNotice = `Fiyat uyarısı · ${c().symbol} · ${fired.join(' · ')} · Gözlenen: ${priceText(next.price)} · ${date(next.observedAt / 1000)}`; }
        }
        // A reconnect/Replay return starts a fresh baseline; missing crossings are never inferred.
        if (!next || !lastQuote || next.observedAt > lastQuote.observedAt) lastQuote = next ? { ...next } : null;
        if (c().replaying) lastNotice = '';
        if (noticeText.textContent !== lastNotice) noticeText.textContent = lastNotice;
        notice.hidden = !lastNotice || c().replaying;
    }
    function svgElement(tag, attrs) { const node = document.createElementNS(NS, tag); for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, String(v)); svg.append(node); return node; }
    function load() {
        items = []; writable = !!key;
        storageText = key ? 'Çizimler yalnız bu tarayıcıda, kullanıcı/çalışma alanı, sembol ve grafik bağlamı için saklanır.' : 'Çizimler yalnız açık sayfada tutuluyor; saklama bağlamı doğrulanamadı.';
        if (!key) return;
        try {
            const raw = localStorage.getItem(key); if (!raw) return;
            if (raw.length > 32768) throw new Error('size');
            const parsed = JSON.parse(raw);
            if (![1, 2].includes(parsed?.version) || !Array.isArray(parsed.items) || parsed.items.length > MAX || new Set(parsed.items.map(d => d?.id)).size !== parsed.items.length
                || parsed.items.some(d => !d || typeof d.id !== 'string' || !/^[\w-]{1,64}$/.test(d.id) || !shapeValid(d) || parsed.version === 1 && (!['horizontal', 'trend'].includes(d.type) || d.alert != null))) throw new Error('schema');
            items = parsed.items.map(d => ({ id: d.id, type: d.type, a: { time: d.a.time, price: d.a.price }, ...(d.b ? { b: { time: d.b.time, price: d.b.price } } : {}), ...(d.alert ? { alert: { direction: d.alert.direction, state: d.alert.state, armedAt: d.alert.armedAt, ...(d.alert.state === 'triggered' ? { firedAt: d.alert.firedAt, observedPrice: d.alert.observedPrice } : {}) } } : {}) }));
        } catch { writable = false; storageText = 'Kaydedilen çizimler okunamadı. Eski kayıt değiştirilmez; bu sayfadaki çizimler saklanmıyor.'; }
    }
    function save() {
        if (!key || !writable) return;
        try { const raw = JSON.stringify({ version: 2, items }); if (raw.length > 32768) throw new Error('size'); localStorage.setItem(key, raw); storageText = 'Çizimler bu tarayıcıda kaydedildi; diğer kullanıcı/çalışma alanı, sembol ve kayıtlarla paylaşılmaz.'; }
        catch { storageText = 'Çizimler saklanamadı. Tarayıcı saklaması engelli veya dolu; değişiklikler yalnız açık sayfada.'; }
    }
    function clearLines() { const prices = c().prices; for (const entry of lines.values()) prices?.removePriceLine(entry.line); lines.clear(); }
    function cancel(deselect = false) {
        if (drag) { const index = items.findIndex(d => d.id === drag.original.id); if (index >= 0) items[index] = drag.original; const pointer = drag.pointer; drag = null; if (svg.hasPointerCapture(pointer)) svg.releasePointerCapture(pointer); }
        first = null; mode = ''; message = ''; if (deselect) selected = ''; schedule();
    }
    function ui(shown) {
        const chosen = shown.find(d => d.id === selected);
        if (!chosen) selected = '';
        const signature = JSON.stringify(shown);
        if (signature !== listKey || list.value !== selected) {
            listKey = signature; list.replaceChildren(new Option('Çizim seçin', ''));
            for (const d of shown) list.append(new Option(label(d), d.id)); list.value = selected;
        }
        const editSignature = chosen ? JSON.stringify(chosen) : '';
        if (editSignature !== editorKey) { editorKey = editSignature; for (const end of ['a', 'b']) $(`[data-draw-price="${end}"]`).value = chosen?.[end]?.price ?? ''; }
        $('.drawing-editor').hidden = !chosen; $('[data-draw-end]').hidden = !chosen?.b;
        $('[data-draw-delete]').disabled = !chosen;
        $('[data-draw-readout]').textContent = chosen ? `${label(chosen)} · ${chosen.type === 'measure' ? measurementText(measurement(chosen)) : chosen.type === 'fibonacci' ? `Geri çekilme (0% bitiş, 100% başlangıç) · ${fibText(fibLevels(chosen))}` : chosen.type === 'rectangle' ? `Bölge: ${priceText(Math.min(chosen.a.price, chosen.b.price))} – ${priceText(Math.max(chosen.a.price, chosen.b.price))}` : 'Uç noktaları veya çizginin tamamını sürükleyebilirsin.'}` : '';
        $('.drawing-alert-editor').hidden = chosen?.type !== 'horizontal';
        $('[data-draw-persistent-alert]').hidden = chosen?.type !== 'horizontal' || c().persistentAlerts?.enabled !== true;
        $('[data-draw-persistent-alert]').disabled = c().persistentAlerts?.canCreate !== true || !requestPersistentAlert;
        const live = !!quote(), alert = chosen?.alert;
        $('[data-draw-alert]').disabled = !live || alert?.state === 'armed';
        $('[data-draw-alert]').textContent = alert?.state === 'triggered' ? 'Uyarıyı yeniden kur' : 'Bu seviyede uyar';
        $('[data-draw-alert-cancel]').disabled = !alert;
        $('[data-draw-alert-state]').textContent = c().replaying ? 'Replay sırasında uyarılar duraklatılır.' : !live ? 'Uyarı kurmak için sağlıklı canlı kaydı başlatın; güncel bir fiyat gözlemi bekleniyor.' : alert?.state === 'armed' ? `${priceText(chosen.a.price)} ${c().asset || ''} ${alert.direction === 'above' ? 'yukarı' : 'aşağı'} geçilince bir defa bildirim gösterilecek.` : alert?.state === 'triggered' ? `Tetiklendi · ${date(alert.firedAt / 1000)} · Gözlenen: ${priceText(alert.observedPrice)}` : 'Seviyenin bir sonraki geçişinde bu sayfada bir defa bildirim gösterilir.';
        $('[data-draw-storage]').textContent = storageText;
        $('[data-draw-status]').textContent = message || (items.length >= MAX ? '32 çizim sınırına ulaşıldı. Yeni çizim eklemek için önce bir çizimi sil.' : mode ? mode === 'horizontal' ? 'Fiyat panelinde bir muma tıkla: yatay seviyenin fiyatı ve başlangıcı seçilir.' : first ? 'İkinci noktayı farklı bir mumda seç. Escape: iptal.' : 'Fiyat panelinde ilk noktayı seç, sonra farklı bir mumda ikinci noktayı seç.' : `${shown.length} görünür çizim · Seçmek için çizgiye tıkla veya listeden seç. Escape: iptal/seçimi kaldır · Delete: seçili çizimi sil. Replay sınırının ilerisindeki veya yüklenen mumlarda bulunmayan çizimler gizlidir.`);
        for (const button of host.querySelectorAll('[data-draw-tool]')) { button.setAttribute('aria-pressed', String(mode === button.dataset.drawTool)); button.disabled = !c().chart || c().candles.length < 3 || items.length >= MAX; }
        Object.assign(host.dataset, { mode: mode || 'idle', selected, count: String(shown.length), storage: !key ? 'memory' : writable ? 'browser' : 'unavailable', liveAlerts: String(live), armedAlerts: String(items.filter(d => d.alert?.state === 'armed').length) });
        // Captured touch gestures must stay non-scrolling after handle nodes redraw.
        // Empty-space chart gestures pass through this SVG to its sibling chart canvas.
        svg.style.pointerEvents = mode ? 'all' : 'none'; svg.style.touchAction = 'none';
    }
    function render() {
        if (disposed) return;
        checkAlerts();
        const { chart, prices, candles } = c();
        const shown = visible(); if (!shown.some(d => d.id === selected)) { selected = ''; if (drag) cancel(); }
        const horizontal = shown.filter(d => d.type === 'horizontal'), activeIds = new Set(horizontal.map(d => d.id));
        for (const [id, entry] of lines) if (!activeIds.has(id)) { prices?.removePriceLine(entry.line); lines.delete(id); }
        for (const d of horizontal) if (prices) {
            const options = { price: d.a.price, color: selected === d.id ? SELECTED : COLOR, lineWidth: 2, lineStyle: 2, axisLabelVisible: true, title: 'Seviye' }, signature = JSON.stringify(options);
            if (!lines.has(d.id)) lines.set(d.id, { line: prices.createPriceLine(options), signature });
            else if (lines.get(d.id).signature !== signature) { lines.get(d.id).line.applyOptions(options); lines.get(d.id).signature = signature; }
        }
        svg.replaceChildren();
        const width = chart?.timeScale().width() || 0, height = chart?.panes()[0]?.getHeight() || 0;
        svg.setAttribute('width', String(width)); svg.setAttribute('height', String(height)); svg.setAttribute('viewBox', `0 0 ${width || 1} ${height || 1}`);
        const rendered = [];
        if (chart && candles.length >= 3 && width > 0 && height > 0) {
            const coord = p => ({ x: chart.timeScale().logicalToCoordinate(timeLogical(candles, p.time, c().period)), y: prices.priceToCoordinate(p.price) });
            for (const d of shown) {
                const a = coord(d.a), b = d.b ? coord(d.b) : null;
                if (a.x == null || a.y == null || b && (b.x == null || b.y == null)) continue;
                const x1 = b ? a.x : 0, x2 = b ? b.x : width, y2 = b ? b.y : a.y, color = d.id === selected ? SELECTED : COLOR;
                const hit = { 'data-drawing-id': d.id, 'data-drawing-part': 'body', 'aria-hidden': 'true' };
                const line = (left, top, right, bottom, extra = {}) => svgElement('line', { x1: left, y1: top, x2: right, y2: bottom, stroke: color, 'stroke-width': 2, 'pointer-events': 'none', ...extra });
                const lineHit = (left, top, right, bottom) => svgElement('line', { x1: left, y1: top, x2: right, y2: bottom, class: 'drawing-hit', ...hit });
                let metrics, retracements;
                if (d.type === 'rectangle') {
                    svgElement('rect', { x: Math.min(x1, x2), y: Math.min(a.y, y2), width: Math.abs(x2 - x1), height: Math.abs(y2 - a.y), fill: color, 'fill-opacity': .1, stroke: color, 'stroke-width': 2, class: 'drawing-region-hit', ...hit });
                } else if (d.type === 'fibonacci') {
                    retracements = fibLevels(d);
                    let labelY;
                    for (const level of retracements) {
                        const y = prices.priceToCoordinate(level.price); if (y == null) continue;
                        line(x1, y, x2, y, { 'stroke-dasharray': level.ratio === 0 || level.ratio === 1 ? '' : '4 3' }); lineHit(x1, y, x2, y);
                        // Only the selected annotation labels the plot; tightly spaced levels stay readable in the detail panel.
                        if (d.id === selected && y >= 19 && y <= height && (labelY == null || Math.abs(y - labelY) >= 18)) {
                            const text = svgElement('text', { x: Math.max(4, Math.min(Math.min(x1, x2) + 4, width - 150)), y: y - 5, class: 'drawing-caption', 'pointer-events': 'none' });
                            text.textContent = `%${(level.ratio * 100).toLocaleString('tr-TR', { maximumFractionDigits: 1 })} · ${priceText(level.price)}`; labelY = y;
                        }
                    }
                } else {
                    if (b) line(x1, a.y, x2, y2, { 'data-drawing-line': d.id });
                    lineHit(x1, a.y, x2, y2);
                    if (d.type === 'measure') {
                        metrics = measurement(d); line(x1, a.y, x2, a.y, { 'stroke-dasharray': '3 3' }); line(x2, a.y, x2, y2, { 'stroke-dasharray': '3 3' });
                        if (d.id === selected) {
                            const text = svgElement('text', { x: Math.max(4, Math.min(width - 230, Math.min(x1, x2) + 4)), y: Math.max(16, Math.min(height - 40, Math.min(a.y, y2) - 48)), class: 'drawing-caption', 'pointer-events': 'none' });
                            const details = measurementText(metrics).split(' · ');
                            details.forEach((detail, i) => { const span = document.createElementNS(NS, 'tspan'); span.setAttribute('x', text.getAttribute('x')); span.setAttribute('dy', i ? '16' : '0'); span.textContent = detail; text.append(span); });
                        }
                    }
                }
                if (d.id === selected) for (const [end, p] of [['a', a], ['b', b]]) if (p) {
                    svgElement('circle', { cx: p.x, cy: p.y, r: 22, class: 'drawing-handle-hit', 'data-drawing-id': d.id, 'data-drawing-part': end, 'aria-hidden': 'true' });
                    svgElement('circle', { cx: p.x, cy: p.y, r: 5, fill: '#fff', stroke: color, 'stroke-width': 2, 'pointer-events': 'none' });
                }
                rendered.push({ id: d.id, type: d.type, a: d.a, ...(d.b ? { b: d.b } : {}), ...(metrics ? { metrics } : {}), ...(retracements ? { retracements } : {}), x1, y1: a.y, x2, y2 });
            }
            if (first) { const p = coord(first); if (p.x != null && p.y != null) svgElement('circle', { cx: p.x, cy: p.y, r: 5, fill: SELECTED, 'pointer-events': 'none' }); }
        }
        svg.dataset.rendered = JSON.stringify(rendered); host.dataset.priceLabels = String(lines.size); ui(shown);
    }
    function schedule() {
        if (disposed || frame != null) return;
        frame = requestAnimationFrame(() => { frame = null; render(); if (followup != null) cancelAnimationFrame(followup); followup = requestAnimationFrame(() => { followup = null; render(); }); });
    }
    function point(event) {
        const { chart, prices, candles, cutoff, precision } = c(), rect = svg.getBoundingClientRect(), x = event.clientX - rect.left, y = event.clientY - rect.top;
        if (!chart || x < 0 || y < 0 || x > rect.width || y > rect.height) return null;
        const logical = chart.timeScale().coordinateToLogical(x), index = logical == null ? -1 : Math.round(logical), candle = candles[index], value = prices.coordinateToPrice(y);
        const source = c().sourceCandles || candles;
        const sourceTime = candle && (source.find(row => row.time >= candle.time && row.time < candle.time + (c().period || 5))?.time ?? candle.time);
        const p = { time: sourceTime, price: value == null ? NaN : Number(value.toFixed(precision)), index };
        return candle && p.time <= cutoff && pointValid(p) ? p : null;
    }
    svg.addEventListener('pointerdown', event => {
        if (event.button !== 0 || !event.isPrimary) return;
        const p = point(event); if (!p) return;
        stage.focus({ preventScroll: true });
        if (mode) {
            event.preventDefault(); event.stopPropagation();
            if (mode === 'horizontal') { const d = { id: crypto.randomUUID(), type: mode, a: { time: p.time, price: p.price } }; items.push(d); selected = d.id; mode = ''; save(); }
            else if (!first) first = { time: p.time, price: p.price };
            else if (first.time === p.time) message = 'İkinci nokta farklı bir mumda olmalı.';
            else if (['rectangle', 'fibonacci'].includes(mode) && first.price === p.price) message = 'İkinci nokta farklı bir fiyatta olmalı.';
            else { const d = { id: crypto.randomUUID(), type: mode, a: first, b: { time: p.time, price: p.price } }; items.push(d); selected = d.id; first = null; mode = ''; message = ''; save(); }
            schedule(); return;
        }
        const hit = event.target.closest('[data-drawing-id]'), item = hit && visible().find(d => d.id === hit.dataset.drawingId); if (!item) return;
        event.preventDefault(); event.stopPropagation(); activate(); selected = item.id; message = '';
        drag = { pointer: event.pointerId, original: clone(item), start: p, part: hit.dataset.drawingPart }; svg.setPointerCapture(event.pointerId); schedule();
    }, { signal: abort.signal });
    svg.addEventListener('pointermove', event => {
        if (!drag || event.pointerId !== drag.pointer) return;
        event.preventDefault(); const p = point(event); if (!p) return;
        const { candles, cutoff, precision } = c(), original = drag.original, next = clone(original);
        if (drag.part === 'a' || drag.part === 'b') next[drag.part] = { time: p.time, price: p.price };
        else {
            const ends = original.b ? ['a', 'b'] : ['a'], indexes = ends.map(end => Math.floor(timeLogical(candles, original[end].time, c().period))), last = candles.findLastIndex(row => row.time <= cutoff);
            const shift = original.b ? Math.max(-Math.min(...indexes), Math.min(last - Math.max(...indexes), p.index - drag.start.index)) : 0;
            for (let i = 0; i < ends.length; i++) {
                const offset = original[ends[i]].time - candles[indexes[i]]?.time;
                const time = shift ? candles[indexes[i] + shift]?.time + offset : original[ends[i]].time;
                if (!Number.isInteger(time) || time > cutoff || !(c().sourceCandles || candles).some(row => row.time === time)) return;
                next[ends[i]] = { time, price: Number((original[ends[i]].price + p.price - drag.start.price).toFixed(precision)) };
            }
        }
        if (next.alert && next.a.price !== original.a.price) delete next.alert;
        if (!shapeValid(next)) return;
        items[items.findIndex(d => d.id === selected)] = next; schedule();
    }, { signal: abort.signal });
    svg.addEventListener('pointerup', event => { if (drag?.pointer !== event.pointerId) return; event.preventDefault(); const current = items.find(d => d.id === selected), before = JSON.stringify(drag.original), after = JSON.stringify(current); if (drag.original.alert && !current?.alert) { lastNotice = ''; message = 'Seviye değişti; fiyat uyarısını yeniden kurun.'; } drag = null; if (svg.hasPointerCapture(event.pointerId)) svg.releasePointerCapture(event.pointerId); if (before !== after) save(); schedule(); }, { signal: abort.signal });
    for (const event of ['pointercancel', 'lostpointercapture']) svg.addEventListener(event, () => { if (drag) cancel(); }, { signal: abort.signal });
    host.addEventListener('click', event => {
        const persistent = event.target.closest('[data-draw-persistent-alert]');
        if (persistent && !persistent.disabled) { const d = visible().find(d => d.id === selected); if (d?.type === 'horizontal') requestPersistentAlert?.(d.a.price); return; }
        const tool = event.target.closest('[data-draw-tool]');
        if (tool && !tool.disabled) { cancel(true); activate(true); mode = tool.dataset.drawTool; message = items.length >= MAX ? 'En çok 32 çizim saklanır; önce bir çizimi sil.' : ''; schedule(); return; }
        if (event.target.closest('[data-draw-cancel]')) { cancel(true); return; }
        if (event.target.closest('[data-draw-delete]')) { remove(); return; }
        if (event.target.closest('[data-draw-alert-cancel]')) {
            const d = visible().find(d => d.id === selected); if (d?.alert) { delete d.alert; lastNotice = ''; message = 'Fiyat uyarısı kaldırıldı.'; save(); schedule(); } return;
        }
        if (event.target.closest('[data-draw-alert]')) {
            const d = visible().find(d => d.id === selected), q = quote();
            if (!d || d.type !== 'horizontal' || !q || d.alert?.state === 'armed') { message = 'Güncel ve sağlıklı canlı fiyat bekleniyor.'; schedule(); return; }
            if (q.price === d.a.price) { message = 'Fiyat zaten bu seviyede; farklı bir seviye seçin.'; schedule(); return; }
            d.alert = { state: 'armed', direction: q.price < d.a.price ? 'above' : 'below', armedAt: q.observedAt };
            lastQuote = { ...q }; lastNotice = ''; message = 'Fiyat uyarısı kuruldu; bir sonraki yeni geçiş bekleniyor.'; save(); schedule(); return;
        }
        if (event.target.closest('[data-draw-save]')) {
            const d = visible().find(d => d.id === selected); if (!d) return; const next = clone(d);
            for (const end of d.b ? ['a', 'b'] : ['a']) next[end].price = Number($(`[data-draw-price="${end}"]`).value);
            if (!pointValid(next.a) || next.b && !pointValid(next.b)) { message = 'Pozitif ve geçerli bir fiyat gir (en çok 1.000.000.000.000).'; schedule(); return; }
            if (!shapeValid(next)) { message = 'Bölge ve Fibonacci uçları farklı fiyatlarda olmalı.'; schedule(); return; }
            if (next.alert && next.a.price !== d.a.price) { delete next.alert; lastNotice = ''; message = 'Seviye değişti; fiyat uyarısını yeniden kurun.'; }
            else message = '';
            items[items.findIndex(d => d.id === selected)] = next; save(); schedule();
        }
    }, { signal: abort.signal });
    function remove() { cancel(); if (!selected) return; items = items.filter(d => d.id !== selected); selected = ''; lastNotice = ''; save(); schedule(); }
    list.addEventListener('change', () => { const id = list.value; cancel(); activate(); selected = id; schedule(); }, { signal: abort.signal });
    root.addEventListener('keydown', event => {
        if (event.target.closest('dialog[open]')) return;
        if (event.key === 'Escape' && (mode || drag || selected)) { event.preventDefault(); event.stopImmediatePropagation(); cancel(true); }
        else if (['Delete', 'Backspace'].includes(event.key) && selected && !event.target.closest('input,select,textarea')) { event.preventDefault(); event.stopImmediatePropagation(); remove(); }
    }, { capture: true, signal: abort.signal });
    for (const event of ['pointermove', 'pointerup', 'wheel', 'dblclick']) stage.addEventListener(event, schedule, { capture: true, passive: true, signal: abort.signal });
    document.addEventListener('visibilitychange', () => { if (document.hidden) cancel(); }, { signal: abort.signal });
    const freshness = setInterval(() => { const live = !!quote(); if (live !== hadLive) { hadLive = live; schedule(); } }, 1000);
    return {
        update() {
            if (disposed) return;
            const { scope, symbol, asset } = c(), next = JSON.stringify([scope || '', symbol, asset]);
            if (identity !== next) { cancel(true); clearLines(); identity = next; key = scope ? 'alpheon:drawings:v1:' + next : null; lastQuote = null; lastNotice = ''; load(); listKey = editorKey = ''; }
            if (c().candles.length < 3 || first && !(c().sourceCandles || c().candles).some(p => p.time === first.time && p.time <= c().cutoff)) cancel(true);
            render(); schedule();
        },
        cancel,
        dispose() { cancel(true); disposed = true; clearInterval(freshness); abort.abort(); if (frame != null) cancelAnimationFrame(frame); if (followup != null) cancelAnimationFrame(followup); clearLines(); svg.remove(); notice.remove(); host.dataset.count = '0'; host.dataset.state = 'disposed'; }
    };
}

// Keep stored source anchors unchanged while the displayed bars use a coarser time axis.
function timeLogical(candles, time, period = 5) {
    let lo = 0, hi = candles.length;
    while (lo < hi) { const mid = (lo + hi) >>> 1; if (candles[mid].time <= time) lo = mid + 1; else hi = mid; }
    const index = lo - 1;
    if (index < 0) return (time - (candles[0]?.time ?? time)) / period;
    const interval = candles[index + 1] ? candles[index + 1].time - candles[index].time : period;
    return index + (time - candles[index].time) / interval;
}
