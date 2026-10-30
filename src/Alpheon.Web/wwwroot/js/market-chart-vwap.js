import { dateTime } from './date-format.js';
import { aggregateFlow } from './market-chart-timeframe.js';
const when = time => dateTime(time * 1000);

// Quote = sum(p*q), candle volume = sum(q). Recompute each prefix; no snapshot accumulation.
export function createVwap(host, onChange, onPick) {
    host.innerHTML = `<div class="vwap-heading"><strong>Anchored VWAP</strong><span>Hacim ağırlıklı işlem fiyatı</span></div>
      <div class="vwap-tools"><label>Başlangıç <select data-vwap-mode aria-label="AVWAP başlangıç türü"><option value="session">Kayıt başı</option><option value="anchor">Seçili mum</option></select></label>
      <label data-vwap-anchor-label hidden>Mum <select data-vwap-anchor aria-label="AVWAP başlangıç mumu"></select></label>
      <button type="button" data-vwap-pick aria-pressed="false">Grafikten başlangıç seç</button></div>
      <p class="market-hint" data-vwap-status role="status"></p>
      <output class="vwap-readout" aria-label="Seçili mum AVWAP" data-vwap-readout></output>
      <details class="vwap-method"><summary>AVWAP nasıl hesaplanır?</summary><p>Seçilen mum dahil toplam işlem tutarı, toplam baz hacme bölünür. Fiyatlar doğrudan gözlenen işlemlerden gelir. Kesintili mumlar çizilmez; sonraki sağlam mum yeni bir bölüm başlatır. Bölümler birbirine bağlanmaz. Kısmi kayıt yalnız gözlenen işlemleri kapsar; günlük veya tüm piyasanın eksiksiz VWAP değeri değildir.</p></details>`;
    const $ = selector => host.querySelector(selector), mode = $('[data-vwap-mode]'), anchor = $('[data-vwap-anchor]'), output = $('[data-vwap-readout]'), pick = $('[data-vwap-pick]');
    const abort = new AbortController();
    let input, identity, optionKey = '', selectedTime, points = new Map(), picking = false, disposed = false, message = '';
    function setPicking(value) {
        picking = value; host.dataset.picking = String(value); pick.setAttribute('aria-pressed', String(value));
        pick.textContent = value ? 'Seçimi iptal et' : 'Grafikten başlangıç seç';
        $('[data-vwap-status]').textContent = value ? 'Fiyat grafiğinde bir muma tıkla. Seçimi iptal etmek için Escape kullan.' : message;
    }
    function readout(time) {
        selectedTime = time;
        const row = points.get(time);
        Object.assign(output.dataset, { time: time == null ? '' : String(time), value: row?.value == null ? '' : String(row.value), segment: row?.segment == null ? '' : String(row.segment), partial: String(row?.partial === true) });
        const reason = row?.reason || (host.dataset.state === 'invalid' ? 'Tutar/hacim doğrulanamadı; AVWAP yok.'
            : host.dataset.state === 'limited' ? 'Bölüm sınırı nedeniyle AVWAP yok.'
            : time < Number(host.dataset.anchor) ? 'Seçili başlangıçtan önce; AVWAP yok.' : 'Bu mum için AVWAP verisi yok.');
        output.textContent = row?.value != null
            ? `${when(time)} · AVWAP ${row.value.toLocaleString('tr-TR', { maximumFractionDigits: input.precision })} ${input.asset} · Bölüm ${row.segment}${row.partial ? ' · Kısmi veri' : ''}`
            : time == null ? 'AVWAP verisi yok.' : `${when(time)} · ${reason}`;
    }
    mode.addEventListener('change', () => {
        setPicking(false);
        if (mode.value === 'anchor') anchor.value = String((input?.sourceCandles || input?.candles || []).find(c => c.time === selectedTime)?.time ?? input?.sourceCandles?.[0]?.time ?? input?.candles[0]?.time ?? '');
        onChange();
    }, { signal: abort.signal });
    anchor.addEventListener('change', () => { setPicking(false); onChange(); }, { signal: abort.signal });
    pick.addEventListener('click', () => { setPicking(!picking); if (picking) onPick(); }, { signal: abort.signal });
    host.addEventListener('keydown', event => { if (event.key === 'Escape') { event.preventDefault(); setPicking(false); } }, { signal: abort.signal });
    return {
        get picking() { return picking; },
        cancelPick() { setPicking(false); },
        choose(time) {
            if (!picking || !input?.candles.some(c => c.time === time && c.time <= input.cutoff)) return false;
            const sourceTime = input.sourceCandles?.find(c => c.time >= time && c.time < time + (input.period || 5) && c.time <= input.cutoff)?.time ?? time;
            mode.value = 'anchor'; anchor.value = String(sourceTime); setPicking(false); onChange(); return true;
        },
        update(next) {
            if (disposed) return { segments: [] };
            input = next; points = new Map();
            const { candles, flow, cutoff, enabled, symbol } = next;
            const anchorCandles = next.sourceCandles || candles;
            const nextIdentity = `${next.context || symbol}:${anchorCandles[0]?.time ?? ''}`;
            if (identity !== nextIdentity) { identity = nextIdentity; optionKey = ''; mode.value = 'session'; anchor.value = ''; setPicking(false); }
            const key = `${anchorCandles.length}:${anchorCandles.at(-1)?.time ?? ''}`;
            if (optionKey !== key) {
                const value = anchor.value; anchor.replaceChildren();
                for (const c of anchorCandles) { const option = document.createElement('option'); option.value = c.time; option.textContent = when(c.time); anchor.append(option); }
                if (value && !anchorCandles.some(c => String(c.time) === value)) { const option = document.createElement('option'); option.value = value; option.textContent = when(Number(value)); anchor.append(option); }
                anchor.value = value || String(anchorCandles[0]?.time ?? ''); optionKey = key;
            }
            host.hidden = !enabled || flow.length === 0;
            if (host.hidden) setPicking(false);
            $('[data-vwap-anchor-label]').hidden = mode.value !== 'anchor';
            const from = mode.value === 'anchor' ? Number(anchor.value) : anchorCandles[0]?.time ?? Infinity;
            Object.assign(host.dataset, { mode: mode.value, anchor: Number.isFinite(from) ? String(from) : '', cutoff: Number.isFinite(cutoff) ? String(cutoff) : '', state: 'empty', segments: '0', gaps: '0' });
            const finish = (segments, state, text) => {
                host.dataset.state = state; host.dataset.segments = String(segments.length); message = text; setPicking(picking);
                readout(selectedTime ?? candles.findLast(c => c.time <= cutoff)?.time); return { segments };
            };
            if (host.hidden) return finish([], 'unavailable', '');
            const anchored = next.sourceCandles ? aggregateFlow(next.sourceCandles, next.sourceFlow || [], next.period || 5, cutoff, from) : null;
            const selected = anchored ? anchored.candles : candles.filter(c => c.time >= from && c.time <= cutoff);
            if (!selected.length) return finish([], 'empty', 'Seçilen başlangıç Replay sınırının ilerisinde; AVWAP verisi yok.');
            const times = new Set(selected.map(c => c.time)), relevant = (anchored?.flow || flow).filter(r => times.has(r.time)), byTime = new Map(relevant.map(r => [r.time, r]));
            if (byTime.size !== relevant.length || relevant.some(r => r.invalid || ![r.buyQuote, r.sellQuote].every(n => Number.isFinite(n) && n >= 0))
                || selected.some(c => { const r = byTime.get(c.time); return !Number.isFinite(c.volume) || c.volume < 0 || r && !r.discontinuous && ((c.volume === 0) !== (r.buyQuote + r.sellQuote === 0)); }))
                return finish([], 'invalid', 'İşlem tutarı, baz hacim veya yinelenen zaman doğrulanamadı; AVWAP gösterilemiyor.');
            let gaps = 0, previous, segment, quote = 0, quantity = 0, partial = false;
            const segments = [];
            for (const candle of selected) {
                const row = byTime.get(candle.time), legacyPartial = row && !('discontinuous' in row) && row.partial && candle.time !== candles[0]?.time && candle.time !== candles.at(-1)?.time;
                if (!row || row.discontinuous || legacyPartial) {
                    gaps++; segment = null; points.set(candle.time, { reason: 'Kesintili veya eksik dilim; AVWAP yok.' }); previous = candle.time; continue;
                }
                if (previous != null && (candle.time - previous !== (next.period || 5) || row.timeGap)) { segment = null; gaps++; }
                if (!segment) {
                    segment = []; segments.push(segment); quote = quantity = 0; partial = false;
                    if (segments.length > 32) { points.clear(); return finish([], 'limited', 'Çok sayıda kesinti var; daha geç bir AVWAP başlangıç mumu seçin.'); }
                }
                quote += row.buyQuote + row.sellQuote; quantity += candle.volume; partial ||= !!row.partial;
                if (!Number.isFinite(quote) || !Number.isFinite(quantity)) { points.clear(); return finish([], 'invalid', 'Tutar veya hacim sayısal sınırı aştı; AVWAP gösterilemiyor.'); }
                if (quantity > 0) {
                    const point = { time: candle.time, value: quote / quantity, partial, segment: segments.length };
                    segment.push(point); points.set(candle.time, point);
                } else points.set(candle.time, { reason: 'Henüz pozitif baz hacim yok; AVWAP yok.' });
                previous = candle.time;
            }
            host.dataset.gaps = String(gaps);
            return finish(segments, segments.some(s => s.length) ? 'ready' : 'empty', `${when(from)} başlangıcı · ${segments.length} bölüm · ${gaps} kesintili/eksik dilim veya zaman boşluğu. Mor çizgi: AVWAP. Her bölüm kendi hacim birikimiyle başlar.`);
        },
        readout,
        dispose() { disposed = true; abort.abort(); setPicking(false); points.clear(); host.dataset.state = 'disposed'; output.textContent = ''; }
    };
}
