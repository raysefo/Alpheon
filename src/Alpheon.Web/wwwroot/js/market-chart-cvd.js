import { dateTime } from './date-format.js';
import { aggregateFlow } from './market-chart-timeframe.js';
const number = value => value.toLocaleString('tr-TR', { maximumFractionDigits: 2 });
const when = time => dateTime(time * 1000);

// One prefix calculation per snapshot/Replay step, never a running counter across snapshots.
export function createCvd(host, onChange) {
    host.innerHTML = `<div class="cvd-heading"><strong>Kümülatif Delta (CVD)</strong><span>Gözlenen alış − satış · <span data-cvd-unit></span></span></div>
      <div class="cvd-tools"><label>Başlangıç <select data-cvd-mode aria-label="CVD başlangıç türü"><option value="session">Kayıt başı</option><option value="anchor">Seçili mum</option></select></label>
      <label data-cvd-anchor-label hidden>Mum <select data-cvd-anchor aria-label="CVD başlangıç mumu"></select></label></div>
      <p class="market-hint" data-cvd-status role="status"></p>
      <output class="cvd-readout" aria-label="Seçili mum CVD" data-cvd-readout></output>
      <details class="cvd-method"><summary>CVD nasıl hesaplanır?</summary><p>Başlangıç mumunun başında sıfır kabul edilir; ilk nokta o mumun alış − satış USDT tutarıdır. Sonraki mumların deltaları birikir. Kesintiye dokunan mumlar çizilmez; sonraki sağlam mumda yeni bölüm sıfır bazından başlar. Ayrı bölümler birleştirilmez. Kısmi dilimlerin yalnız gözlenen işlemleri sayılır. Kayıt öncesi işlemler bilinmez; günlük veya tüm piyasanın eksiksiz CVD'si değildir.</p></details>`;
    const $ = selector => host.querySelector(selector), mode = $('[data-cvd-mode]'), anchor = $('[data-cvd-anchor]'), output = $('[data-cvd-readout]');
    const abort = new AbortController();
    let identity, optionKey = '', input, selectedTime, points = new Map(), disposed = false;
    function readout(time) {
        selectedTime = time;
        const row = points.get(time);
        output.dataset.time = time == null ? '' : String(time);
        output.dataset.value = row?.value == null ? '' : String(row.value);
        output.dataset.segment = row?.segment == null ? '' : String(row.segment);
        output.dataset.partial = String(row?.partial === true);
        const reason = row?.reason || (host.dataset.state === 'invalid' ? 'Akış doğrulanamadı; CVD yok.'
            : host.dataset.state === 'limited' ? 'Bölüm sınırı nedeniyle CVD yok.'
            : time < Number(host.dataset.anchor) ? 'Seçili başlangıçtan önce; CVD yok.' : 'Bu mum için CVD verisi yok.');
        output.textContent = row?.value != null
            ? `${when(time)} · CVD ${number(row.value)} ${input.asset} · Bölüm ${row.segment}${row.partial ? ' · Kısmi veri' : ''}`
            : time == null ? 'CVD verisi yok.' : `${when(time)} · ${reason}`;
    }
    mode.addEventListener('change', () => {
        if (mode.value === 'anchor') anchor.value = String((input?.sourceCandles || input?.candles || []).find(c => c.time === selectedTime)?.time ?? input?.sourceCandles?.[0]?.time ?? input?.candles[0]?.time ?? '');
        $('[data-cvd-anchor-label]').hidden = mode.value !== 'anchor'; onChange();
    }, { signal: abort.signal });
    anchor.addEventListener('change', onChange, { signal: abort.signal });
    return {
        update(next) {
            if (disposed) return { segments: [], points: [] };
            input = next; points = new Map();
            const { candles, flow, cutoff, enabled, symbol, asset } = next;
            const anchorCandles = next.sourceCandles || candles;
            const nextIdentity = `${next.context || symbol}:${anchorCandles[0]?.time ?? ''}`;
            if (identity !== nextIdentity) { identity = nextIdentity; optionKey = ''; mode.value = 'session'; anchor.value = ''; }
            const key = `${anchorCandles.length}:${anchorCandles.at(-1)?.time ?? ''}`;
            if (optionKey !== key) {
                const value = anchor.value; anchor.replaceChildren();
                for (const c of anchorCandles) { const option = document.createElement('option'); option.value = c.time; option.textContent = when(c.time); anchor.append(option); }
                if (value && !anchorCandles.some(c => String(c.time) === value)) { const option = document.createElement('option'); option.value = value; option.textContent = when(Number(value)); anchor.append(option); }
                anchor.value = value || String(anchorCandles[0]?.time ?? ''); optionKey = key;
            }
            host.hidden = !enabled || flow.length === 0;
            $('[data-cvd-anchor-label]').hidden = mode.value !== 'anchor'; $('[data-cvd-unit]').textContent = asset;
            const from = mode.value === 'anchor' ? Number(anchor.value) : anchorCandles[0]?.time ?? Infinity;
            Object.assign(host.dataset, { mode: mode.value, anchor: Number.isFinite(from) ? String(from) : '', cutoff: Number.isFinite(cutoff) ? String(cutoff) : '', state: 'empty', segments: '0', gaps: '0' });
            const finish = (segments, state, message) => {
                host.dataset.state = state; host.dataset.segments = String(segments.length); $('[data-cvd-status]').textContent = message;
                readout(selectedTime ?? candles.findLast(c => c.time <= cutoff)?.time);
                return { segments, points: [...points.values()] };
            };
            if (host.hidden) return finish([], 'unavailable', '');
            const anchored = next.sourceCandles ? aggregateFlow(next.sourceCandles, next.sourceFlow || [], next.period || 5, cutoff, from) : null;
            const selected = anchored ? anchored.candles : candles.filter(c => c.time >= from && c.time <= cutoff);
            if (!selected.length) return finish([], 'empty', 'Seçilen başlangıç Replay sınırının ilerisinde; CVD verisi yok.');
            const selectedTimes = new Set(selected.map(c => c.time)), relevant = (anchored?.flow || flow).filter(r => selectedTimes.has(r.time)), byTime = new Map(relevant.map(r => [r.time, r]));
            if (byTime.size !== relevant.length || relevant.some(r => r.invalid || ![r.buyQuote, r.sellQuote].every(n => Number.isFinite(n) && n >= 0)))
                return finish([], 'invalid', 'Akış tutarı veya yinelenen zaman doğrulanamadı; CVD gösterilemiyor.');
            let gaps = 0, previous, segment, sum = 0, partial = false;
            const segments = [];
            for (const candle of selected) {
                const row = byTime.get(candle.time), legacyPartial = row && !('discontinuous' in row) && row.partial && candle.time !== candles[0]?.time && candle.time !== candles.at(-1)?.time;
                if (!row || row.discontinuous || legacyPartial) {
                    gaps++; segment = null; sum = 0; partial = false;
                    points.set(candle.time, { time: candle.time, reason: 'Kesintili veya eksik dilim; CVD yok.' }); previous = candle.time; continue;
                }
                if (previous != null && (candle.time - previous !== (next.period || 5) || row.timeGap)) { segment = null; gaps++; }
                if (!segment) {
                    segment = []; segments.push(segment); sum = 0; partial = false;
                    if (segments.length > 32) { points.clear(); return finish([], 'limited', 'Çok sayıda kesinti var; daha geç bir CVD başlangıç mumu seçin.'); }
                }
                sum += row.buyQuote - row.sellQuote; partial ||= !!row.partial;
                const point = { time: candle.time, value: sum, partial, segment: segments.length };
                segment.push(point); points.set(candle.time, point); previous = candle.time;
            }
            host.dataset.gaps = String(gaps);
            return finish(segments, segments.length ? 'ready' : 'gap', `${when(from)} başlangıcı · ${segments.length} bölüm · ${gaps} kesintili/eksik dilim veya zaman boşluğu. Her bölüm sıfır bazından başlar; kısmi değerler yalnız gözlenen işlemlerdir.`);
        },
        readout,
        dispose() { disposed = true; abort.abort(); points.clear(); host.dataset.state = 'disposed'; output.textContent = ''; }
    };
}
