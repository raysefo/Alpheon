import { dateTime } from './date-format.js';
import { configurePriceSteps } from './market-chart-price-steps.js';
const SCALE = 1e8;
const fmt = (n, digits = 2) => n.toLocaleString('tr-TR', { minimumFractionDigits: digits, maximumFractionDigits: digits });
const when = t => dateTime(t * 1000);
const near = (a, b) => Math.abs(a - b) <= Number.EPSILON * 32 * Math.max(1, Math.abs(a), Math.abs(b));
const matches = (a, b) => Math.abs(a - b) <= 1e-7 + 1e-12 * Math.max(1, Math.abs(b));

export function createProfile(host, showLevels) {
    host.innerHTML = `<div class="profile-heading"><strong>Hacim Profili</strong><span>Fiyat başına işlem tutarı · <span data-vp-unit></span></span></div>
      <div class="profile-tools">
        <label>Aralık <select aria-label="Hacim profili aralığı" data-vp-mode><option value="visible">Grafikte görünür aralık</option><option value="fixed">Seçili aralık</option></select></label>
        <label>Fiyat adımı <select aria-label="Hacim profili fiyat adımı" data-vp-step><option value="0.01">0,01</option><option value="0.05">0,05</option><option value="0.1">0,10</option><option value="0.5">0,50</option></select></label>
      </div>
      <div class="profile-tools profile-selection" hidden>
        <label>Başlangıç <select aria-label="Hacim profili başlangıç" data-vp-start></select></label>
        <label>Bitiş <select aria-label="Hacim profili bitiş" data-vp-end></select></label>
      </div>
      <p class="market-hint" data-vp-range role="status"></p>
      <div class="profile-summary" aria-label="Hacim profili özeti"></div>
      <div class="profile-legend"><span class="vp-sell-key">Satış</span><span class="vp-buy-key">Alış</span><span class="vp-value-key">%70 değer alanı</span><span>POC: en yüksek toplam tutar</span></div>
      <div class="profile-rows" role="group" aria-label="Fiyat hacim çubukları"></div>
      <p class="profile-detail" data-vp-detail aria-label="Hacim profili fiyat ayrıntısı"></p>
      <details class="profile-method"><summary>Hesap yöntemi</summary><p>USDT hacmi, gerçekleşen fiyat × miktardır. Fiyatlar seçilen adımın alt sınırına gruplanır. POC en büyük toplam tutarlı gruptur; eşitlikte düşük fiyat seçilir. %70 alanı POC'tan başlayıp daha hacimli komşu fiyat grubuna genişler; eşitlikte alt grup önce alınır. VAL alt sınır, VAH üst grubun hariç üst sınırıdır. Kayıtlı işlemlerle hesaplanır; Replay'in sonrasını içermez.</p></details>`;
    const $ = s => host.querySelector(s), mode = $('[data-vp-mode]'), step = $('[data-vp-step]'), start = $('[data-vp-start]'), end = $('[data-vp-end]');
    const abort = new AbortController();
    let context, identity, optionKey = '', disposed = false, priceDigits = 2;
    const priceText = value => fmt(value, priceDigits);
    const el = (tag, text, parent) => { const e = document.createElement(tag); if (text != null) e.textContent = text; parent?.append(e); return e; };
    function clear(state, message = '') {
        $('.profile-rows').replaceChildren(); $('.profile-summary').replaceChildren(); $('[data-vp-detail]').textContent = '';
        for (const key of ['from', 'to', 'buy', 'sell', 'total', 'delta', 'poc', 'val', 'vah', 'coverage', 'areaVolume']) host.dataset[key] = '';
        host.dataset.count = '0'; host.dataset.rows = '0'; host.dataset.state = state; host.dataset.partial = 'false';
        $('[data-vp-range]').textContent = message; showLevels(null);
    }
    function visibleBounds() {
        const { candles, range, cutoff } = context;
        // Pixel/logical conversion may return an integer edge a few ulps away from itself.
        const first = Math.max(0, Math.ceil((range?.from ?? 0) - 1e-8)), last = Math.min(candles.length - 1, Math.floor((range?.to ?? candles.length - 1) + 1e-8));
        return [candles[first]?.time ?? Infinity, Math.min(candles[last]?.time ?? -Infinity, cutoff)];
    }
    function detail(row) {
        if (!row) return;
        const d = row.dataset;
        $('[data-vp-detail]').textContent = `${priceText(Number(d.vpPrice))} ≤ fiyat < ${priceText(Number(d.upper))} · Satış ${fmt(Number(d.sell))} · Alış ${fmt(Number(d.buy))} · Toplam ${fmt(Number(d.total))} · Delta ${fmt(Number(d.delta))} ${context.asset}${d.poc === 'true' ? ' · POC' : ''}${d.area === 'true' ? ' · %70 değer alanı' : ''}`;
    }
    function render() {
        if (disposed || !context) return;
        const { candles, flow, enabled, asset, cutoff } = context;
        const focusPrice = host.contains(document.activeElement) ? document.activeElement?.dataset.vpPrice : null;
        const hasLevels = flow.some(r => r.levels?.length > 0);
        host.hidden = !enabled || !hasLevels;
        if (host.hidden) { clear('unavailable'); return; }
        clear('empty');
        $('.profile-selection').hidden = mode.value !== 'fixed';
        host.dataset.mode = mode.value; host.dataset.step = step.value; host.dataset.cutoff = String(cutoff);
        $('[data-vp-unit]').textContent = asset;
        const [from, to] = mode.value === 'fixed' ? [Number(start.value), Math.min(Number(end.value), cutoff)] : visibleBounds();
        const selected = candles.filter(c => c.time >= from && c.time <= to && c.time <= cutoff);
        if (!selected.length) { $('[data-vp-range]').textContent = 'Bu aralıkta Replay sınırı içinde kayıtlı dilim yok.'; return; }
        const byTime = new Map(flow.map(r => [r.time, r])), rows = selected.map(c => byTime.get(c.time));
        const valid = rows.every(r => r && !r.invalid && [r.buyQuote, r.sellQuote].every(n => Number.isFinite(n) && n >= 0) && Array.isArray(r.levels) && r.levels.length > 0
            && r.levels.every(l => Number.isFinite(l.price) && l.price > 0 && l.price <= 1e6 && [l.buyQuote, l.sellQuote].every(n => Number.isFinite(n) && n >= 0))
            && matches(r.levels.reduce((n, l) => n + l.buyQuote, 0), r.buyQuote) && matches(r.levels.reduce((n, l) => n + l.sellQuote, 0), r.sellQuote));
        if (!valid) { clear('invalid', 'Fiyat seviyeleri eksik veya toplamlarla uyuşmuyor; hacim profili gösterilemiyor.'); return; }
        const units = Math.round(Number(step.value) * SCALE), groups = new Map();
        let lowest = Infinity, highest = -Infinity;
        for (const r of rows) for (const l of r.levels) {
            const k = Math.floor(Math.round(l.price * SCALE) / units), g = groups.get(k) || { buy: 0, sell: 0 };
            g.buy += l.buyQuote; g.sell += l.sellQuote; groups.set(k, g); lowest = Math.min(lowest, k); highest = Math.max(highest, k);
        }
        if (highest - lowest + 1 > 120) { clear('limited', 'Çok fazla fiyat grubu var; fiyat adımını büyütün. Gruplar kesilmeden yeniden hesaplanır.'); return; }
        const profile = Array.from({ length: highest - lowest + 1 }, (_, i) => {
            const k = lowest + i, g = groups.get(k) || { buy: 0, sell: 0 };
            return { price: k * units / SCALE, upper: (k + 1) * units / SCALE, ...g, total: g.buy + g.sell };
        });
        const buy = profile.reduce((n, r) => n + r.buy, 0), sell = profile.reduce((n, r) => n + r.sell, 0), total = buy + sell;
        const partial = rows.some(r => r.partial) || selected.some((c, i) => i > 0 && c.time - selected[i - 1].time !== (context.period || 5));
        const first = selected[0].time, last = selected.at(-1).time;
        Object.assign(host.dataset, { from: String(first), to: String(last), count: String(rows.length), rows: String(profile.length), buy: String(buy), sell: String(sell), total: String(total), delta: String(buy - sell), partial: String(partial) });
        $('[data-vp-range]').textContent = `${when(first)} – ${when(last)} · ${rows.length} dilim${partial ? ' · Kısmi veri' : ''}${mode.value === 'fixed' && Number(end.value) > cutoff ? ' · Replay sınırında kesildi' : ''}`;
        if (total <= 0) { host.dataset.state = 'zero'; $('[data-vp-range]').textContent += ' · İşlem hacmi sıfır; POC ve değer alanı yok.'; return; }
        let poc = 0;
        for (let i = 1; i < profile.length; i++) if (profile[i].total > profile[poc].total && !near(profile[i].total, profile[poc].total)) poc = i;
        let lo = poc, hi = poc, areaVolume = profile[poc].total;
        while (areaVolume < total * .7 && !near(areaVolume, total * .7) && (lo > 0 || hi < profile.length - 1)) {
            const lower = lo > 0 ? profile[lo - 1].total : -1, upper = hi < profile.length - 1 ? profile[hi + 1].total : -1;
            if (lo > 0 && (lower >= upper || near(lower, upper))) areaVolume += profile[--lo].total;
            else areaVolume += profile[++hi].total;
        }
        const summary = { poc: profile[poc].price, val: profile[lo].price, vah: profile[hi].upper };
        Object.assign(host.dataset, { state: 'ready', poc: String(summary.poc), val: String(summary.val), vah: String(summary.vah), areaVolume: String(areaVolume), coverage: String(areaVolume / total) });
        const box = $('.profile-summary');
        for (const [name, value] of [['Toplam', `${fmt(total)} ${asset}`], ['POC grubu', `${priceText(summary.poc)}–${priceText(profile[poc].upper)}`], ['VAL', priceText(summary.val)], ['VAH', priceText(summary.vah)], ['Kapsanan hacim', `%${fmt(areaVolume / total * 100)}`]]) {
            const item = el('span', null, box); el('small', name, item); el('strong', value, item);
        }
        const max = profile[poc].total;
        for (let i = profile.length - 1; i >= 0; i--) {
            const r = profile[i], button = el('button', null, $('.profile-rows')); button.type = 'button'; button.className = 'profile-row';
            Object.assign(button.dataset, { vpPrice: String(r.price), upper: String(r.upper), buy: String(r.buy), sell: String(r.sell), total: String(r.total), delta: String(r.buy - r.sell), poc: String(i === poc), area: String(i >= lo && i <= hi) });
            const label = el('span', priceText(r.price), button); label.className = 'vp-price';
            if (i === poc || i === lo || i === hi) el('small', [i === poc ? 'POC' : '', i === lo ? 'VAL' : '', i === hi ? 'VAH ↑' : ''].filter(Boolean).join(' / '), label);
            const track = el('span', null, button); track.className = 'vp-track';
            for (const side of ['sell', 'buy']) { const bar = el('span', null, track); bar.className = 'vp-' + side; bar.style.width = (r[side] / max * 100) + '%'; }
            const amount = el('span', fmt(r.total), button); amount.className = 'vp-amount';
            button.setAttribute('aria-label', `Fiyat ${priceText(r.price)}–${priceText(r.upper)} · Satış ${fmt(r.sell)} · Alış ${fmt(r.buy)} · Toplam ${fmt(r.total)} ${asset}${i === poc ? ' · POC' : ''}${i >= lo && i <= hi ? ' · Değer alanı' : ''}`);
        }
        $('[data-vp-detail]').textContent = 'Bir fiyat satırına gelin veya Tab ile odaklanın: alış, satış, toplam ve delta.';
        if (focusPrice != null) { const focused = host.querySelector(`[data-vp-price="${focusPrice}"]`); focused?.focus({ preventScroll: true }); if (focused) detail(focused); }
        showLevels(summary);
    }
    mode.addEventListener('change', () => {
        if (mode.value === 'fixed' && context) { const [from, to] = visibleBounds(); start.value = String(from); end.value = String(to); }
        render();
    }, { signal: abort.signal });
    step.addEventListener('change', render, { signal: abort.signal });
    for (const control of [start, end]) control.addEventListener('change', () => {
        if (Number(start.value) > Number(end.value)) (control === start ? end : start).value = control.value;
        render();
    }, { signal: abort.signal });
    host.addEventListener('pointerover', e => detail(e.target.closest('[data-vp-price]')), { signal: abort.signal });
    host.addEventListener('focusin', e => detail(e.target.closest('[data-vp-price]')), { signal: abort.signal });
    return {
        update(next) {
            if (disposed) return;
            context = next;
            priceDigits = configurePriceSteps(step, next.tickSize); host.dataset.tickSize = step.dataset.tick;
            const nextIdentity = `${next.symbol}:${next.candles[0]?.time ?? ''}`;
            if (identity !== nextIdentity) { identity = nextIdentity; mode.value = 'visible'; optionKey = ''; }
            const key = `${next.candles.length}:${next.candles.at(-1)?.time ?? ''}`;
            if (optionKey !== key) {
                const values = [start.value, end.value];
                for (const control of [start, end]) { control.replaceChildren(); for (const candle of next.candles) { const option = el('option', when(candle.time), control); option.value = candle.time; } }
                start.value = values[0] || String(next.candles[0]?.time); end.value = values[1] || String(next.candles.at(-1)?.time);
                optionKey = key;
            }
            render();
        },
        dispose() { if (disposed) return; disposed = true; abort.abort(); clear('disposed'); }
    };
}
