import { dateTime } from './date-format.js';
const number = (value, digits = 2) => value.toLocaleString('tr-TR', { maximumFractionDigits: digits });
const date = time => dateTime(time);
const validPrice = x => Number.isFinite(x) && x > 0 && x <= 1e9;
const validSide = (side, bids) => Array.isArray(side) && side.length > 0 && side.length <= 50 && side.every((p, i) => validPrice(p.price) && validPrice(p.quantity) && (!i || (bids ? p.price < side[i - 1].price : p.price > side[i - 1].price)));

// Sampled book snapshots only. Each chart owns its history, cutoff, hit testing and canvas.
export function createDepth(host) {
    host.innerHTML = `<div class="depth-heading"><div><h3>Emir defteri ve likidite</h3><p class="market-hint">İlk 50 alış / satış kademesi · Yaklaşık 3 saniyelik örnekler · Bekleyen emir tutarı</p></div><span class="depth-state" role="status" data-depth-status></span></div>
      <p class="market-hint" data-depth-empty></p>
      <div data-depth-content hidden><div class="depth-controls"><label>Tarafta kademe <select aria-label="Gösterilen defter kademesi" data-depth-rows><option>10</option><option>20</option><option>50</option></select></label><span data-depth-time></span></div>
      <div class="depth-summary" aria-label="Defter özeti"></div>
      <div class="depth-books"><div class="depth-book"><h4>Alış kademeleri</h4><div class="depth-scroll" tabindex="0" role="region" aria-label="Kaydırılabilir alış kademeleri"><table aria-label="Alış emir defteri"><thead><tr><th scope="col">Fiyat</th><th scope="col">Miktar</th><th scope="col">Birikimli USDT</th></tr></thead><tbody data-depth-bids></tbody></table></div></div><div class="depth-book"><h4>Satış kademeleri</h4><div class="depth-scroll" tabindex="0" role="region" aria-label="Kaydırılabilir satış kademeleri"><table aria-label="Satış emir defteri"><thead><tr><th scope="col">Fiyat</th><th scope="col">Miktar</th><th scope="col">Birikimli USDT</th></tr></thead><tbody data-depth-asks></tbody></table></div></div></div>
      <div class="depth-controls"><h4>Likidite ısı haritası</h4><label>Görünür örnek <select aria-label="Isı haritası örnek sayısı" data-depth-window><option>60</option><option selected>120</option><option>240</option></select></label><label>Fiyat grubu <select aria-label="Isı haritası fiyat grubu" data-depth-step><option value="1">1 fiyat adımı</option><option value="5" selected>5 fiyat adımı</option><option value="10">10 fiyat adımı</option><option value="50">50 fiyat adımı</option></select></label></div>
      <p class="depth-legend"><span class="depth-bid-key">Alış</span><span class="depth-ask-key">Satış</span><span>Yoğunluk: görünen en yüksek USDT tutarına göre · Boş / taralı alan: örneklenmemiş kademe veya zaman</span></p>
      <p class="market-hint" data-depth-range></p>
      <canvas class="depth-heatmap" tabindex="0" role="img" aria-label="Bekleyen alış ve satış emirlerinin zaman ve fiyat ısı haritası. Ayrıntı için hücreye dokunun veya ok tuşlarını kullanın."></canvas>
      <output class="depth-detail" aria-label="Isı haritası hücre ayrıntısı"></output>
      <p class="market-hint">Ok tuşları: zaman / fiyat · Home / End: ilk / son örnek. Her sütun alınmış bir defter örneğidir; aradaki değişimler ve ilk 50 dışındaki kademeler gösterilmez.</p></div>`;
    const $ = selector => host.querySelector(selector), canvas = $('canvas'), abort = new AbortController();
    let frames = [], state = 'unavailable', gaps = 0, received = 0, interval = 3000, view = {}, visible = [], grid, selected, signature = '', disposed = false, animation;
    const labels = { live: 'Canlı örnekleme', connecting: 'Defter alınıyor', reconnecting: 'Defter bağlantısı kesildi', delayed: 'Defter verisi gecikmiş', stopped: 'Kayıt durduruldu', recorded: 'Kayıtlı defter', unavailable: 'Defter kaydı yok', error: 'Defter doğrulanamadı' };
    const price = value => number(value, view.precision ?? 2);
    const quantity = value => number(value, 8);
    const total = side => side.reduce((sum, p) => sum + p.price * p.quantity, 0);
    const baseAsset = () => view.symbol?.endsWith('USDT') ? view.symbol.slice(0, -4) : 'baz varlık';

    function table(selector, levels) {
        const body = $(selector); body.replaceChildren(); let sum = 0;
        for (const p of levels.slice(0, Number($('[data-depth-rows]').value))) {
            sum += p.price * p.quantity;
            const row = document.createElement('tr'); Object.assign(row.dataset, { price: String(p.price), quantity: String(p.quantity), cumulative: String(sum) });
            for (const text of [price(p.price), quantity(p.quantity), number(sum)]) { const td = document.createElement('td'); td.textContent = text; row.append(td); }
            body.append(row);
        }
    }
    function buildGrid() {
        if (!visible.length) { grid = null; return; }
        const low = Math.min(...visible.map(f => f.bids.at(-1).price)), high = Math.max(...visible.map(f => f.asks.at(-1).price));
        const base = view.tick * Number($('[data-depth-step]').value);
        const step = base * Math.max(1, Math.ceil((high - low) / (base * 119)));
        const min = Math.floor(low / step + 1e-7) * step, rows = Math.max(1, Math.min(120, Math.floor((high - min) / step + 1e-7) + 1));
        const columns = visible.map(frame => {
            const cells = new Map();
            for (const [side, key] of [[frame.bids, 'bid'], [frame.asks, 'ask']]) for (const level of side) {
                const row = Math.floor((level.price - min) / step + 1e-7); if (row < 0 || row >= rows) continue;
                if (!cells.has(row)) cells.set(row, { bid: 0, ask: 0, bidQuantity: 0, askQuantity: 0 });
                const cell = cells.get(row); cell[key] += level.price * level.quantity; cell[key + 'Quantity'] += level.quantity;
            }
            return { frame, cells };
        });
        const peak = Math.max(1, ...columns.flatMap(c => [...c.cells.values()].flatMap(v => [v.bid, v.ask])));
        const lastAt = visible.at(-1).at;
        const from = visible.length === 1 ? visible[0].at - interval : visible[0].at;
        const to = Math.max(from + 1, Math.min(lastAt + interval, Number.isFinite(view.cutoff) ? view.cutoff : Math.max(lastAt, Date.now())));
        grid = { columns, min, step, rows, peak, from, to };
        $('[data-depth-range]').textContent = `${date(from)} – ${date(visible.at(-1).at)} · ${visible.length} örnek · Fiyat grubu: ${price(step)} USDT · Renk üst sınırı: ${number(peak)} USDT`;
        if (selected && (!visible.some(f => f.at === selected.at) || selected.row >= rows)) selected = null;
        Object.assign(host.dataset, { heatmapColumns: String(columns.length), heatmapRows: String(rows), heatmapPeak: String(peak), heatmapStep: String(step) });
    }
    function detail() {
        const column = selected && grid?.columns.find(c => c.frame.at === selected.at), cell = column?.cells.get(selected.row);
        if (!column) { $('.depth-detail').textContent = 'Bir hücreye dokunun veya haritaya odaklanıp ok tuşlarını kullanın.'; for (const key of ['at', 'price', 'bid', 'ask']) delete $('.depth-detail').dataset[key]; return; }
        const from = Number((grid.min + selected.row * grid.step).toFixed(view.precision ?? 8));
        $('.depth-detail').textContent = `${date(column.frame.at)} · ${price(from)} – ${price(from + grid.step)} USDT · ${cell ? `Alış: ${quantity(cell.bidQuantity)} ${baseAsset()} / ${number(cell.bid)} USDT · Satış: ${quantity(cell.askQuantity)} ${baseAsset()} / ${number(cell.ask)} USDT` : 'Bu fiyat grubunda örneklenmiş kademe yok.'}${column.frame.discontinuous ? ' · Öncesinde veri kesintisi var.' : ''}`;
        Object.assign($('.depth-detail').dataset, { at: String(column.frame.at), price: String(from), bid: cell ? String(cell.bid) : '', ask: cell ? String(cell.ask) : '' });
    }
    function paint() {
        animation = null; if (disposed || !grid || host.hidden) return;
        const width = canvas.clientWidth, height = canvas.clientHeight; if (!width || !height) return;
        const dpr = Math.min(3, window.devicePixelRatio || 1); canvas.width = Math.round(width * dpr); canvas.height = Math.round(height * dpr);
        const g = canvas.getContext('2d'), style = getComputedStyle(host), forced = matchMedia('(forced-colors: active)').matches;
        const ink = style.color || '#17382c', background = style.backgroundColor || '#fff';
        g.setTransform(dpr, 0, 0, dpr, 0, 0); g.fillStyle = background; g.fillRect(0, 0, width, height);
        const left = Math.min(86, width * .32), right = 8, top = 12, bottom = 34, w = width - left - right, h = height - top - bottom;
        const rowHeight = h / grid.rows, duration = grid.to - grid.from;
        grid.geometry = { left, top, w, h, rowHeight, width, height };
        g.strokeStyle = forced ? ink : '#dce5df'; g.lineWidth = .5;
        for (let x = left - h; x < width; x += 14) { g.beginPath(); g.moveTo(Math.max(left, x), top + Math.max(0, left - x)); g.lineTo(Math.min(width - right, x + h), top + Math.min(h, width - right - x)); g.stroke(); }
        for (let i = 0; i < grid.columns.length; i++) {
            const { frame, cells } = grid.columns[i], x = Math.min(left + w - 1, left + (frame.at - grid.from) / duration * w);
            const cw = Math.max(.5, Math.min(interval, (grid.columns[i + 1]?.frame.at ?? grid.to) - frame.at, grid.to - frame.at) / duration * w - .5);
            for (const [row, cell] of cells) {
                const y = top + (grid.rows - row - 1) * rowHeight;
                const both = cell.bid > 0 && cell.ask > 0;
                for (const [value, offset, color] of [[cell.bid, 0, '#167052'], [cell.ask, both ? .5 : 0, '#b54661']]) if (value > 0) {
                    g.globalAlpha = forced ? 1 : .15 + .85 * value / grid.peak; g.fillStyle = forced ? ink : color;
                    g.fillRect(x + cw * offset, y, Math.max(.5, both ? cw / 2 : cw), Math.max(1, rowHeight - .25));
                }
                g.globalAlpha = 1;
            }
            if (frame.discontinuous) { g.strokeStyle = forced ? ink : '#a77818'; g.setLineDash([3, 3]); g.beginPath(); g.moveTo(x, top); g.lineTo(x, top + h); g.stroke(); g.setLineDash([]); }
        }
        g.globalAlpha = 1; g.fillStyle = ink; g.font = '11px system-ui, sans-serif'; g.textAlign = 'right';
        const labelStep = Math.max(1, Math.ceil(grid.rows / 7));
        for (let row = 0; row < grid.rows; row += labelStep) g.fillText(price(grid.min + row * grid.step), left - 5, top + (grid.rows - row - .5) * rowHeight + 4);
        g.textAlign = 'left';
        for (const fraction of [0, .5, 1]) {
            const time = grid.from + (grid.to - grid.from) * fraction;
            const label = new Date(time).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: '2-digit' });
            g.fillText(label, Math.max(left, Math.min(left + w - g.measureText(label).width, left + w * fraction)), height - 10);
        }
        if (selected) {
            const column = grid.columns.findIndex(c => c.frame.at === selected.at);
            if (column >= 0) { const x = left + (selected.at - grid.from) / duration * w, y = top + (grid.rows - selected.row - 1) * rowHeight; g.strokeStyle = ink; g.lineWidth = 2; g.strokeRect(x, y, Math.max(3, interval / duration * w), Math.max(3, rowHeight)); }
        }
        detail();
    }
    function schedule() { if (!disposed && animation == null) animation = requestAnimationFrame(paint); }
    function render(next = view) {
        if (disposed) return; view = next; host.hidden = !view.enabled;
        if (!view.enabled) { signature = ''; return; }
        visible = frames.filter(f => f.at <= view.cutoff && f.time <= view.cutoff).slice(-Number($('[data-depth-window]').value));
        const last = visible.at(-1), liveState = state === 'live' && last && Date.now() - last.at > 15000 ? 'delayed' : state;
        $('[data-depth-status]').textContent = (view.replay ? 'Replay · Yalnız bu ana kadar alınan örnekler' : labels[liveState] || labels.error) + (gaps ? ` · ${gaps} defter kesintisi` : '');
        Object.assign(host.dataset, { state: view.replay ? 'replay' : liveState, frames: String(frames.length), visibleFrames: String(visible.length), receivedFrames: String(received), gaps: String(gaps), frameAt: String(last?.at ?? ''), cutoff: Number.isFinite(view.cutoff) ? String(view.cutoff) : '' });
        $('[data-depth-empty]').hidden = !!last; $('[data-depth-content]').hidden = !last;
        if (!last) {
            $('[data-depth-empty]').textContent = view.replay ? 'Bu Replay anına kadar emir defteri örneği alınmamış.' : state === 'unavailable' ? 'Bu oturumda emir defteri kaydı yok. Yeni canlı kayıtlar defter örneklerini de saklar.' : 'Geçerli emir defteri örneği bekleniyor.';
            $('[data-depth-bids]').replaceChildren(); $('[data-depth-asks]').replaceChildren(); $('.depth-summary').replaceChildren(); $('.depth-detail').textContent = '';
            for (const key of ['at', 'price', 'bid', 'ask']) delete $('.depth-detail').dataset[key];
            for (const key of ['summary', 'heatmapColumns', 'heatmapRows', 'heatmapPeak', 'heatmapStep']) delete host.dataset[key];
            canvas.getContext('2d').clearRect(0, 0, canvas.width, canvas.height); selected = null; grid = null; signature = ''; return;
        }
        const nextSignature = JSON.stringify([last.at, visible.length, visible[0]?.at, view.cutoff, view.tick, view.symbol, $('[data-depth-rows]').value, $('[data-depth-window]').value, $('[data-depth-step]').value]);
        if (signature !== nextSignature) {
            signature = nextSignature;
            const spread = last.asks[0].price - last.bids[0].price, bid = total(last.bids), ask = total(last.asks);
            $('.depth-summary').replaceChildren();
            for (const [label, value] of [['En iyi alış', price(last.bids[0].price)], ['En iyi satış', price(last.asks[0].price)], ['Alış–satış farkı', `${price(spread)} USDT (${number(spread / last.bids[0].price * 100, 4)}%)`], [`Alış (${last.bids.length} kademe)`, `${number(bid)} USDT`], [`Satış (${last.asks.length} kademe)`, `${number(ask)} USDT`]]) {
                const block = document.createElement('span'), small = document.createElement('small'), strong = document.createElement('strong'); small.textContent = label; strong.textContent = value; block.append(small, strong); $('.depth-summary').append(block);
            }
            $('[data-depth-time]').textContent = `Gözlem: ${date(last.at)} · Kaynak: ${date(last.time)} · Kimlik: ${last.id} · Miktar: ${baseAsset()}`;
            table('[data-depth-bids]', last.bids); table('[data-depth-asks]', last.asks); buildGrid();
            host.dataset.summary = JSON.stringify({ at: last.at, id: last.id, bestBid: last.bids[0].price, bestAsk: last.asks[0].price, spread, bidNotional: bid, askNotional: ask });
        }
        schedule();
    }
    function hit(event) {
        if (!grid?.geometry) return; const b = canvas.getBoundingClientRect(), x = event.clientX - b.left, y = event.clientY - b.top, g = grid.geometry;
        if (x < g.left || x >= g.left + g.w || y < g.top || y >= g.top + g.h) return;
        const time = grid.from + (x - g.left) / g.w * (grid.to - grid.from), column = grid.columns.findLast(c => c.frame.at <= time);
        if (!column || time >= column.frame.at + interval) { selected = null; schedule(); return; }
        selected = { at: column.frame.at, row: grid.rows - 1 - Math.floor((y - g.top) / g.rowHeight) }; schedule();
    }
    canvas.addEventListener('pointermove', hit, { passive: true, signal: abort.signal }); canvas.addEventListener('pointerup', hit, { signal: abort.signal });
    canvas.addEventListener('keydown', event => {
        if (!grid || !['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key)) return;
        event.preventDefault(); let column = selected ? grid.columns.findIndex(c => c.frame.at === selected.at) : grid.columns.length - 1, row = selected?.row ?? Math.floor(grid.rows / 2);
        if (event.key === 'ArrowLeft') column--; if (event.key === 'ArrowRight') column++; if (event.key === 'ArrowUp') row++; if (event.key === 'ArrowDown') row--;
        if (event.key === 'Home') column = 0; if (event.key === 'End') column = grid.columns.length - 1;
        selected = { at: grid.columns[Math.max(0, Math.min(grid.columns.length - 1, column))].frame.at, row: Math.max(0, Math.min(grid.rows - 1, row)) }; schedule();
    }, { signal: abort.signal });
    for (const select of host.querySelectorAll('select')) select.addEventListener('change', () => { selected = null; signature = ''; render(); }, { signal: abort.signal });
    const resize = new ResizeObserver(schedule); resize.observe(canvas);
    return {
        feed(incoming, reset, nextState, nextGaps, nextInterval = 3000) {
            if (disposed) return;
            if (reset) { frames = []; selected = null; signature = ''; received = 0; }
            state = nextState; gaps = nextGaps;
            interval = nextInterval === 500 ? 500 : 3000;
            $('.depth-heading .market-hint').textContent = interval === 500 ? 'İlk 50 alış / satış kademesi · WebSocket · Yaklaşık 500 ms güncellemeler · Bekleyen emir tutarı' : 'İlk 50 alış / satış kademesi · Yaklaşık 3 saniyelik örnekler · Bekleyen emir tutarı';
            host.dataset.interval = String(interval);
            for (const f of incoming) {
                if (!Number.isSafeInteger(f.id) || f.id < 0 || !Number.isSafeInteger(f.at) || !Number.isSafeInteger(f.time) || f.at <= 0 || f.time <= 0 || !validSide(f.bids, true) || !validSide(f.asks, false) || f.bids[0].price >= f.asks[0].price) { state = 'error'; continue; }
                const existing = frames.find(old => old.at === f.at);
                if (existing) { if (JSON.stringify(existing) !== JSON.stringify(f)) state = 'error'; continue; }
                if (frames.length && (f.at <= frames.at(-1).at || f.id < frames.at(-1).id)) { state = 'error'; continue; }
                frames.push(f); received++; if (frames.length > 7202) frames.shift();
            }
        },
        render,
        dispose() { disposed = true; abort.abort(); resize.disconnect(); if (animation != null) cancelAnimationFrame(animation); frames = []; grid = null; host.dataset.state = 'disposed'; host.replaceChildren(); }
    };
}
