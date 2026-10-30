import { dateTime } from './date-format.js';
import { configurePriceSteps } from './market-chart-price-steps.js';
const SCALE = 1e8;
const fmt = (n, digits = 2) => n.toLocaleString('tr-TR', { minimumFractionDigits: digits, maximumFractionDigits: digits });
const when = t => dateTime(t * 1000);
const close = (a, b) => Math.abs(a - b) <= 1e-7 + 1e-12 * Math.max(1, Math.abs(b));

// DOM table shares the chart's Replay cutoff; it never owns a second clock or data feed.
export function createFootprint(host) {
    host.innerHTML = `<div class="footprint-heading"><strong>Footprint</strong><span>Agresif satış | alış · <span data-fp-unit></span></span></div>
      <div class="footprint-tools">
        <label>Fiyat adımı <select aria-label="Footprint fiyat adımı" data-fp-step><option value="0.01">0,01</option><option value="0.05">0,05</option><option value="0.1">0,10</option><option value="0.5">0,50</option></select></label>
        <label>Sütun <select aria-label="Footprint sütun sayısı" data-fp-columns><option>4</option><option selected>6</option><option>8</option><option>12</option></select></label>
        <label>Dengesizlik <select aria-label="Footprint dengesizlik eşiği" data-fp-imbalance><option value="3">3×</option><option value="4">4×</option><option value="off">Kapalı</option></select></label>
        <button type="button" data-fp-command="older">← Önceki</button><button type="button" data-fp-command="newer">Sonraki →</button><button type="button" data-fp-command="latest">Son dilimler</button>
      </div>
      <p class="market-hint" data-fp-range role="status"></p>
      <div class="footprint-scroll" tabindex="0" role="region" aria-label="Footprint fiyat ve zaman tablosu"><table><caption>Fiyat seviyesine göre gerçekleşen agresif işlem hacmi</caption><thead></thead><tbody></tbody><tfoot></tfoot></table></div>
      <p class="footprint-detail" data-fp-detail aria-label="Footprint hücre ayrıntısı"></p>
      <p class="market-hint" data-fp-legend>Sol kırmızı: satış · Sağ yeşil: alış. Koyuluk, bu penceredeki en büyük taraf hacmine göredir. ↑ / ↓: çapraz dengesizlik · 3+: aynı yönde en az üç bitişik fiyat seviyesi. Fiyatlar seçilen adımın alt sınırına gruplanır; ∗ kısmi veri. Kısmi/kesintili mumlar, eksik komşular ve sıfır paydalar işaretlenmez.</p>
      <details class="footprint-method"><summary>Dengesizlik nasıl hesaplanır?</summary><p>Alış(p), bir alt fiyat grubunun satış(p−adım) tutarıyla; satış(p), bir üst fiyat grubunun alış(p+adım) tutarıyla karşılaştırılır. Her iki tutar USDT'dir. İki fiyat grubu da gözlenmiş ve payda pozitif olmalıdır. Seçilen eşiği geçen taraf okla, aynı yönde en az üç bitişik seviyenin tamamı 3+ rozetiyle gösterilir. Hacimler önce seçilen fiyat adımında gruplanır. Hücreye gelerek, dokunarak veya klavyeyle odaklanarak tam tutarları ve oranı görebilirsin.</p></details>`;
    const $ = s => host.querySelector(s), step = $('[data-fp-step]'), columns = $('[data-fp-columns]'), threshold = $('[data-fp-imbalance]');
    const abort = new AbortController();
    let rows = [], end = 0, previousCutoff, unit = '', available = false, priceDigits = 2;
    const priceText = value => fmt(value, priceDigits);
    const key = price => Math.floor(Math.round(price * SCALE) / Math.round(Number(step.value) * SCALE));
    const price = k => k * Math.round(Number(step.value) * SCALE) / SCALE;
    const element = (tag, text, parent) => { const e = document.createElement(tag); if (text != null) e.textContent = text; parent?.append(e); return e; };
    function comparisons(map, row) {
        const result = { buy: new Map(), sell: new Map() };
        for (const side of ['buy', 'sell']) {
            for (const [k, value] of map) {
                const oppositeKey = k + (side === 'buy' ? -1 : 1), opposite = map.get(oppositeKey), numerator = value[side], denominator = opposite?.[side === 'buy' ? 'sell' : 'buy'];
                const ratio = denominator > 0 ? numerator / denominator : null;
                const reason = threshold.value === 'off' ? 'Dengesizlik kapalı.' : row.partial || row.discontinuous ? 'Kısmi/kesintili mum; işaretlenmez.'
                    : !opposite ? 'Komşu fiyat grubu gözlenmedi; oran yok.' : denominator === 0 ? 'Karşı tutar sıfır; oran yok.'
                        : numerator === 0 ? 'Bu tarafta işlem tutarı sıfır; işaretlenmez.' : !Number.isFinite(ratio) ? 'Oran sayısal sınırı aşıyor; işaretlenmez.' : '';
                result[side].set(k, { numerator, denominator, oppositeKey, ratio, marked: !reason && ratio + 1e-12 >= Number(threshold.value), stack: 0, reason });
            }
            let run = [], previous;
            const finish = () => { if (run.length >= 3) for (const item of run) item.stack = run.length; run = []; };
            for (const [k, item] of [...result[side]].sort((a, b) => a[0] - b[0])) {
                if (!item.marked || previous != null && k !== previous + 1) finish();
                if (item.marked) run.push(item); previous = k;
            }
            finish();
        }
        return result;
    }
    function explanation(item, side) {
        const label = side === 'buy' ? 'Alış' : 'Satış', opposite = side === 'buy' ? 'satış' : 'alış';
        const amounts = `${label} karşılaştırması: ${fmt(item.numerator)} ${unit} / ${item.denominator == null ? 'gözlenmedi' : fmt(item.denominator) + ' ' + unit} (${priceText(price(item.oppositeKey))} ${opposite})`;
        return `${amounts}${item.reason ? ' · ' + item.reason : ` = ${fmt(item.ratio)}× · ${item.marked ? 'Eşik karşılandı' : 'Eşik altında'} (≥${threshold.value}×)${item.stack ? ` · Aynı yönde ${item.stack} bitişik seviye (3+)` : ''}`}`;
    }
    function highlight(time, value) {
        const group = Number.isFinite(value) ? key(value) : null;
        for (const e of host.querySelectorAll('th[data-fp-time], td[data-fp-time]')) e.classList.toggle('fp-time', Number(e.dataset.fpTime) === time);
        for (const e of host.querySelectorAll('tbody tr')) e.classList.toggle('fp-price', group !== null && Number(e.dataset.fpPrice) === group);
        host.dataset.highlightTime = time == null ? '' : String(time);
        host.dataset.highlightPrice = group == null ? '' : String(price(group));
    }
    function detail(cell) {
        if (!cell) return;
        const d = cell.dataset, lower = price(Number(d.fpPrice));
        $('[data-fp-detail]').textContent = `${when(Number(d.fpTime))} · ${priceText(lower)} ≤ fiyat < ${priceText(lower + Number(step.value))} · Satış ${fmt(Number(d.sell))} ${unit} · Alış ${fmt(Number(d.buy))} ${unit} · Delta ${fmt(Number(d.delta))} ${unit}${d.partial === 'true' ? ' · Kısmi veri' : ''}${d.discontinuous === 'true' ? ' · Kesintili veri' : ''} · ${d.comparison}`;
        highlight(Number(d.fpTime), lower);
    }
    function clear() {
        for (const tag of ['thead', 'tbody', 'tfoot']) $(tag).replaceChildren();
        host.dataset.count = '0'; host.dataset.eligible = '0'; host.dataset.cutoff = ''; host.dataset.visibleTimes = '[]';
        host.dataset.imbalance = threshold.value; host.dataset.imbalanceCount = '0'; host.dataset.stackedCount = '0';
        $('[data-fp-detail]').textContent = ''; highlight(null, null);
    }
    function render() {
        const active = document.activeElement, focus = host.contains(active) && active.matches('[data-fp-cell]') ? { ...active.dataset } : null;
        clear();
        if (!available) return;
        end = Math.max(Math.min(Number(columns.value), rows.length), Math.min(end, rows.length));
        const start = Math.max(0, end - Number(columns.value)), visible = rows.slice(start, end);
        for (const [cmd, disabled] of [['older', start === 0], ['newer', end === rows.length], ['latest', end === rows.length]]) $(`[data-fp-command=${cmd}]`).disabled = disabled;
        const grouped = visible.map(row => {
            const levels = new Map();
            for (const l of row.levels) { const k = key(l.price), value = levels.get(k) || { buy: 0, sell: 0 }; value.buy += l.buyQuote; value.sell += l.sellQuote; levels.set(k, value); }
            return levels;
        });
        const keys = [...new Set(grouped.flatMap(m => [...m.keys()]))].sort((a, b) => b - a);
        const compared = grouped.map((map, i) => comparisons(map, visible[i]));
        $('[data-fp-range]').textContent = `${start + 1}–${end} / ${rows.length} dilim · ${visible.length ? when(visible[0].time) + ' – ' + when(visible.at(-1).time) : ''}`;
        if (keys.length > 120) { $('[data-fp-range]').textContent += ' · Çok fazla fiyat satırı var; fiyat adımını büyütün.'; return; }
        host.dataset.count = String(visible.length); host.dataset.eligible = String(rows.length); host.dataset.cutoff = String(rows.at(-1)?.time || '');
        host.dataset.visibleTimes = JSON.stringify(visible.map(r => r.time)); host.dataset.step = step.value;
        const header = element('tr', null, $('thead')); element('th', 'Fiyat', header).scope = 'col';
        for (const row of visible) { const th = element('th', new Date(row.time * 1000).toLocaleTimeString('tr-TR') + (row.partial || row.discontinuous ? ' ∗' : ''), header); th.scope = 'col'; th.dataset.fpTime = row.time; th.title = when(row.time) + (row.partial ? ' · Kısmi veri' : '') + (row.discontinuous ? ' · Kesintili veri' : ''); }
        const max = Math.max(1, ...grouped.flatMap(m => [...m.values()].flatMap(l => [l.buy, l.sell])));
        for (const k of keys) {
            const tr = element('tr', null, $('tbody')); tr.dataset.fpPrice = k;
            const label = element('th', priceText(price(k)), tr); label.scope = 'row'; label.title = `${priceText(price(k))} ≤ fiyat < ${priceText(price(k) + Number(step.value))}`;
            grouped.forEach((map, i) => {
                const value = map.get(k) || { buy: 0, sell: 0 }, td = element('td', null, tr), cell = element('button', null, td);
                td.dataset.fpTime = String(visible[i].time);
                cell.type = 'button'; cell.className = 'footprint-cell';
                Object.assign(cell.dataset, { fpCell: '', fpPrice: String(k), fpTime: String(visible[i].time), buy: String(value.buy), sell: String(value.sell), delta: String(value.buy - value.sell), partial: String(visible[i].partial), discontinuous: String(!!visible[i].discontinuous) });
                const descriptions = [];
                for (const side of ['sell', 'buy']) {
                    const span = element('span', value[side] === 0 ? '—' : fmt(value[side]), cell), item = compared[i][side].get(k);
                    span.className = 'fp-' + side; span.style.setProperty('--fp-intensity', value[side] ? String(.08 + .47 * value[side] / max) : '0');
                    Object.assign(span.dataset, { fpSide: side, imbalance: String(!!item?.marked), stacked: String(item?.stack || 0), ratio: item?.ratio != null && Number.isFinite(item.ratio) ? String(item.ratio) : '', oppositePrice: String(price(k + (side === 'buy' ? -1 : 1))), opposite: item?.denominator == null ? '' : String(item.denominator) });
                    descriptions.push(item ? explanation(item, side) : `${side === 'buy' ? 'Alış' : 'Satış'}: bu fiyat grubu bu mumda gözlenmedi; oran yok.`);
                    if (item?.marked) {
                        span.classList.add('fp-imbalance'); if (item.stack) span.classList.add('fp-stacked');
                        const badge = element('small', `${side === 'buy' ? '↑' : '↓'}≥${threshold.value}×${item.stack ? ' ·3+' : ''}`, span); badge.className = 'fp-imbalance-tag'; badge.setAttribute('aria-hidden', 'true');
                    }
                }
                cell.dataset.comparison = descriptions.join(' · ');
                cell.setAttribute('aria-label', `${when(visible[i].time)} · fiyat ${priceText(price(k))} · satış ${fmt(value.sell)} · alış ${fmt(value.buy)} · delta ${fmt(value.buy - value.sell)} ${unit}${visible[i].partial ? ' · Kısmi veri' : ''}${visible[i].discontinuous ? ' · Kesintili veri' : ''} · ${cell.dataset.comparison}`);
            });
        }
        const footer = element('tr', null, $('tfoot')); element('th', 'Toplam / Δ', footer).scope = 'row';
        visible.forEach((row, i) => {
            const td = element('td', null, footer), values = [...grouped[i].values()], buy = values.reduce((n, l) => n + l.buy, 0), sell = values.reduce((n, l) => n + l.sell, 0);
            Object.assign(td.dataset, { fpTime: String(row.time), buy: String(buy), sell: String(sell), delta: String(buy - sell) });
            element('span', fmt(sell) + ' / ' + fmt(buy), td); const delta = element('strong', 'Δ ' + fmt(buy - sell), td); delta.className = buy >= sell ? 'fp-positive' : 'fp-negative';
        });
        host.dataset.imbalanceCount = String(host.querySelectorAll('[data-imbalance=true]').length);
        host.dataset.stackedCount = String(host.querySelectorAll('[data-stacked]:not([data-stacked="0"])').length);
        $('[data-fp-detail]').textContent = 'Hücrenin üzerine gelin veya klavyeyle odaklanın: zaman, fiyat aralığı, satış, alış ve delta.';
        if (focus) { const cell = host.querySelector(`[data-fp-cell][data-fp-time="${focus.fpTime}"][data-fp-price="${focus.fpPrice}"]`); cell?.focus({ preventScroll: true }); if (cell) detail(cell); }
    }
    host.addEventListener('pointerover', e => detail(e.target.closest('[data-fp-cell]')), { signal: abort.signal });
    host.addEventListener('focusin', e => detail(e.target.closest('[data-fp-cell]')), { signal: abort.signal });
    for (const control of [step, columns, threshold]) control.addEventListener('change', render, { signal: abort.signal });
    host.addEventListener('click', e => {
        const cmd = e.target.closest('[data-fp-command]'); if (!cmd || cmd.disabled) return;
        end = cmd.dataset.fpCommand === 'latest' ? rows.length : end + Number(columns.value) * (cmd.dataset.fpCommand === 'older' ? -1 : 1); render();
    }, { signal: abort.signal });
    host.addEventListener('click', e => detail(e.target.closest('[data-fp-cell]')), { signal: abort.signal });
    return {
        update(flow, cutoff, enabled, asset, reset = false, tickSize = .01) {
            priceDigits = configurePriceSteps(step, tickSize); host.dataset.tickSize = step.dataset.tick;
            rows = flow.filter(r => r.time <= cutoff); unit = asset; $('[data-fp-unit]').textContent = unit;
            const hasLevels = rows.some(r => Array.isArray(r.levels) && r.levels.length > 0);
            const valid = new Set(rows.map(r => r.time)).size === rows.length && rows.every(r => !r.invalid && Number.isInteger(r.time) && Array.isArray(r.levels) && r.levels.length > 0 && r.levels.every(l => Number.isFinite(l.price) && l.price > 0 && l.price <= 1e6 && [l.buyQuote, l.sellQuote].every(v => Number.isFinite(v) && v >= 0))
                && close(r.levels.reduce((n, l) => n + l.buyQuote, 0), r.buyQuote) && close(r.levels.reduce((n, l) => n + l.sellQuote, 0), r.sellQuote));
            available = enabled && hasLevels && valid;
            host.hidden = !enabled || !hasLevels;
            host.dataset.state = available ? 'ready' : hasLevels ? 'invalid' : 'unavailable';
            if (reset || previousCutoff !== cutoff || !end) end = rows.length;
            previousCutoff = cutoff;
            if (available) render(); else { clear(); $('[data-fp-range]').textContent = hasLevels ? 'Fiyat seviyeleri eksik veya toplamlarla uyuşmuyor; footprint gösterilemiyor.' : ''; }
        },
        highlight,
        dispose() { abort.abort(); clear(); }
    };
}
