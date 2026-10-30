import { createBookmarks } from '../js/market-chart-bookmarks.js';
import { calendarDate, dateTime } from '../js/date-format.js';
import { createChart, CandlestickSeries, HistogramSeries, LineSeries, CrosshairMode, LineStyle, createSeriesMarkers } from '../vendor/lightweight-charts/lightweight-charts-5.2.1.mjs';
import { calculate, settings } from '../js/market-chart-indicators.js';
import { createFootprint } from '../js/market-chart-footprint.js';
import { createProfile } from '../js/market-chart-profile.js';
import { createCvd } from '../js/market-chart-cvd.js';
import { createVwap } from '../js/market-chart-vwap.js';
import { createDrawings } from '../js/market-chart-drawings.js';
import { aggregateFlow } from '../js/market-chart-timeframe.js';
import { joinChartSync } from '../js/market-chart-sync.js';
import { createTerminalLayout } from '../js/market-chart-layout.js';
import { createDepth } from '../js/market-chart-depth.js';
import { createPersistentAlerts } from '../js/market-chart-alerts.js';

const UP = '#216b52', DOWN = '#bc4250';
const date = (time, seconds = false) => dateTime(time * 1000, seconds);
const number = (value, digits = 2) => Number(value).toLocaleString('tr-TR', { maximumFractionDigits: digits });

// Each instance owns its canvas, handlers and Replay clock. No shared globals or engine writes.
export function create(root, initial, callback = null) {
    root.innerHTML = `
      <div class="market-toolbar" aria-label="Grafik araçları">
        <label data-timeframe-label hidden>Periyot <select data-control="timeframe" aria-label="Grafik periyodu"><option value="5">5 sn</option><option value="15">15 sn</option><option value="60">1 dk</option></select></label>
        <button type="button" data-command="older" aria-label="Daha eski mumları göster">← Eski</button>
        <label>Görünür mum <select data-control="window" aria-label="Görünür mum"><option>45</option><option selected>90</option><option>180</option><option>360</option><option>500</option></select></label>
        <button type="button" data-command="newer" aria-label="Daha yeni mumları göster">Yeni →</button>
        <button type="button" data-command="reset">Son verilere dön</button>
        <button type="button" data-command="replay" aria-pressed="false">Replay</button>
        <button type="button" data-layout-action="panels" aria-expanded="false">Paneller</button>
        <button type="button" data-layout-action="drawings" aria-expanded="false">Çizimler</button>
        <button type="button" data-layout-action="alerts" aria-expanded="false" hidden>Alarmlar</button>
        <button type="button" data-layout-action="fullscreen" aria-pressed="false">Tam ekran</button>
      </div>
      <div class="market-studies" role="group" aria-label="Teknik göstergeler">
        <button type="button" data-study="ema" aria-pressed="true">EMA 20 / 50 / 200</button>
        <button type="button" data-study="rsi" aria-pressed="true">RSI 14</button>
        <button type="button" data-study="atr" aria-pressed="true">ATR</button>
        <button type="button" data-study="flow" aria-pressed="true" hidden>Alış / Satış / Delta</button>
        <button type="button" data-study="cvd" aria-pressed="true" hidden>CVD</button>
        <button type="button" data-study="vwap" aria-pressed="true" hidden>Anchored VWAP</button>
        <button type="button" data-study="footprint" aria-pressed="true" hidden>Footprint</button>
        <button type="button" data-study="profile" aria-pressed="true" hidden>Hacim Profili</button>
        <button type="button" data-study="depth" aria-pressed="true" hidden>Emir defteri / Isı haritası</button>
      </div>
      <div class="market-readout" aria-label="Seçili mum bilgisi"><strong data-field="symbol"></strong><span data-field="time"></span><span data-field="open"></span><span data-field="high"></span><span data-field="low"></span><span data-field="close"></span><span data-field="volume"></span></div>
      <div class="market-indicator-readout" aria-label="Seçili mum göstergeleri"></div>
      <p class="market-hint" data-field="indicator-source"></p>
      <div class="market-flow-readout" aria-label="Seçili mum akışı" hidden></div>
      <section class="market-cvd" aria-label="Kümülatif Delta" hidden></section>
      <section class="market-vwap" aria-label="Anchored VWAP" hidden></section>
      <section class="market-drawings" aria-label="Grafik çizimleri"></section>
      <section class="market-persistent-alerts" aria-label="Kalıcı fiyat alarmları"></section>
      <div class="market-canvas" tabindex="0" role="group" aria-label="Mum, hacim ve işlem grafiği"></div>
      <div class="market-empty" hidden role="status"><strong>Mum verisi henüz yok.</strong><span>Grafik için en az üç geçerli kapanmış mum gerekir.</span></div>
      <p class="market-status" data-testid="market-chart-status" role="status"></p>
      <div class="market-levels" aria-label="Açık pozisyon seviyeleri"></div>
      <p class="market-hint">Ok / G: giriş · Nokta / Ç: kapanış · İşlem ayrıntısı için ilgili mumun üzerine gel.</p>
      <p class="market-trade-readout" aria-label="Seçili mumdaki işlemler"></p>
      <section class="market-replay" hidden aria-label="Grafik Replay">
        <div class="market-replay-controls">
          <button type="button" data-command="play">Oynat</button>
          <button type="button" data-command="step">Bir mum ilerle</button>
          <button type="button" data-command="select">Başlangıç seç</button>
          <label>Hız <select data-control="speed" aria-label="Replay hızı"><option value="1">1×</option><option value="2">2×</option><option value="5">5×</option></select></label>
        </div>
        <label>Replay mumu <output data-field="replay-time"></output></label>
        <input type="range" data-control="cursor" aria-label="Replay başlangıç mumu" min="2" step="1" />
        <p class="market-hint" data-field="replay-hint"></p>
      </section>
      <section class="market-profile" aria-label="Hacim Profili" hidden></section>
      <section class="market-depth" aria-label="Emir defteri ve likidite ısı haritası" hidden></section>
      <section class="market-footprint" aria-label="Footprint" hidden></section>
      <p class="market-hint">Crosshair: tarih, OHLC ve hacim · Tekerlek: yakınlaştır · Sürükle: kaydır · Klavye: ← / → kaydır, + / − yakınlaştır.</p>
      <div class="market-footer"><span>Hacim: mumun baz varlık miktarı · Saat: mum açılışı, yerel · Yalnız mevcut kayıtlar</span><a href="https://www.tradingview.com/" target="_blank" rel="noopener noreferrer">Lightweight Charts™ © 2025 TradingView, Inc.</a></div>`;

    const find = selector => root.querySelector(selector);
    const field = name => find(`[data-field="${name}"]`);
    const command = name => find(`[data-command="${name}"]`);
    const canvas = find('.market-canvas'), status = find('.market-status'), levels = find('.market-levels');
    const windowSelect = find('[data-control="window"]'), cursor = find('[data-control="cursor"]'), speed = find('[data-control="speed"]');
    const timeframeSelect = find('[data-control=timeframe]');
    const abort = new AbortController();
    let chart, prices, volume, benchmark, markerPlugin, resize, removal;
    let sourceCandles = [], sourceFlow = [], sourceContinuity = 0, flowMode = false, period = 5, totalDisplayCount = 0;
    let data, candles = [], benchmarkData = [], mappedTrades = [], priceLines = [];
    let indicatorRows = [], indicatorSettings = settings(null);
    const enabled = { ema: true, rsi: true, atr: true, flow: true, cvd: true, vwap: true, footprint: true, profile: true, depth: true }, studySeries = new Map();
    let drawings;
    const terminalLayout = createTerminalLayout(root, enabled, () => { if (data) update(data); }, () => { drawings?.cancel(true); vwap.cancelPick(); });
    const footprint = createFootprint(find('.market-footprint'));
    const depth = createDepth(find('.market-depth'));
    let profileLines = [];
    const profile = createProfile(find('.market-profile'), summary => {
        for (const line of profileLines) prices?.removePriceLine(line);
        profileLines = [];
        if (summary && prices) {
            const unique = new Map();
            for (const [label, price, color] of [['POC', summary.poc, '#a77818'], ['VAL', summary.val, '#357bb0'], ['VAH', summary.vah, '#357bb0']]) {
                const existing = unique.get(price);
                if (existing) existing.label += ' / ' + label; else unique.set(price, { label, price, color });
            }
            for (const line of unique.values()) profileLines.push(prices.createPriceLine({ price: line.price, color: line.color, lineWidth: 1, lineStyle: LineStyle.Dotted, axisLabelVisible: true, title: line.label }));
        }
        root.dataset.profileLines = String(profileLines.length);
    });
    let flowPoints = [], flowBuy, flowSell, flowDelta;
    let cvdSeries = [], cvdPane = -1;
    const cvd = createCvd(find('.market-cvd'), () => { if (!chart) return; pause(); renderCvd(); readout(candles[limit() - 1]); updateStatus(); });
    let vwapSeries = [];
    const vwap = createVwap(find('.market-vwap'), () => { if (!chart) return; pause(); renderVwap(); readout(candles[limit() - 1]); updateStatus(); }, () => { drawings?.cancel(true); pause(); selecting = false; if (chart) positionLevels(); updateStatus(); revealPricePane(); });
    const dateAt = time => date(time, flowPoints.length > 0);
    const studyColors = { ema20: '#357bb0', ema50: '#a77818', ema200: '#805ab0', rsi: '#805ab0', atr: '#bb641c' };
    let replayTime = null, selecting = false, clock = null, disposed = false, settingData = false, previousFocus;
    let syncLink, syncIdentity, applyingSync = false, remotePlaying = false, linkedTime = null;
    const linkedCrosshair = document.createElement('div'); linkedCrosshair.className = 'market-linked-crosshair'; linkedCrosshair.hidden = true; linkedCrosshair.setAttribute('aria-hidden', 'true');
    linkedCrosshair.append(document.createElement('span')); canvas.append(linkedCrosshair);
    let precision = 2;
    const limit = () => flowMode || replayTime === null ? candles.length : upperBound(candles, replayTime);
    const replayRows = () => flowMode ? sourceCandles : candles;
    const replayLimit = () => replayTime === null ? replayRows().length : upperBound(replayRows(), replayTime);
    const sourceCutoff = () => replayTime ?? replayRows().at(-1)?.time ?? -Infinity;
    const playing = () => clock !== null || remotePlaying;
    const formatPrice = value => number(value, precision);
    const persistentAlerts = createPersistentAlerts(root, find('.market-persistent-alerts'),
        () => ({ chart, stage: canvas, prices, precision, tick: Number(data?.tickSize), symbol: data?.symbol, scope: data?.drawingScope, settings: data?.persistentAlerts, quote: liveQuote(),
            interacting: selecting || vwap.picking || (find('.market-drawings').dataset.mode || 'idle') !== 'idle' }),
        (method, ...args) => callback ? callback.invokeMethodAsync(method, ...args) : Promise.reject(new Error('Alarm bağlantısı hazır değil.')),
        () => { drawings?.cancel(true); vwap.cancelPick(); });
    const bookmarks = createBookmarks(root,
        () => ({ scope: data?.drawingScope, symbol: data?.symbol, settings: data?.bookmarks,
            sourceTimes: replayRows().map(x => x.time), selected: replayTime !== null && !selecting ? replayRows()[replayLimit() - 1]?.time : null }),
        (method, ...args) => callback ? callback.invokeMethodAsync(method, ...args) : Promise.reject(new Error('Yer imi bağlantısı hazır değil.')),
        time => { const index = lowerBound(replayRows(), time); if (index < 2 || replayRows()[index]?.time !== time) return false; syncLink?.lead(); choose(index); revealPricePane(); return true; },
        () => { pause(); updateStatus(); });
    drawings = createDrawings(root, find('.market-drawings'), canvas,
        () => ({ chart, prices, candles, sourceCandles: flowMode ? sourceCandles : candles, period, cutoff: flowMode ? sourceCutoff() : candles[limit() - 1]?.time ?? -Infinity, precision, symbol: data?.symbol, asset: data?.asset, scope: data?.drawingScope, replaying: replayTime !== null || selecting, quote: liveQuote(), persistentAlerts: data?.persistentAlerts }),
        reveal => { pause(); selecting = false; vwap.cancelPick(); if (chart) positionLevels(); updateStatus(); if (reveal) revealPricePane(); },
        price => persistentAlerts.open(price));

    function liveQuote() {
        if (!flowMode || data?.liveUpdates !== true) return null;
        const tail = sourceCandles.at(-1), flow = sourceFlow.at(-1), observedAt = data.priceObservedAt;
        if (!tail || !flow || flow.time !== tail.time || flow.discontinuous || !Number.isFinite(flow.buyQuote) || !Number.isFinite(flow.sellQuote) || flow.buyQuote < 0 || flow.sellQuote < 0
            || !Number.isInteger(observedAt) || Math.floor(observedAt / 5000) * 5 !== tail.time) return null;
        return { price: tail.close, observedAt, continuity: sourceContinuity };
    }

    function revealPricePane() { chart?.panes()[0]?.getHTMLElement()?.scrollIntoView({ block: 'center', behavior: 'instant' }); }

    function pause() {
        if (clock !== null) clearInterval(clock);
        clock = null;
        remotePlaying = false;
        command('play').textContent = 'Oynat';
    }

    // Fractional logical positions represent the same UTC instant at different bar periods.
    function timeAt(logical) {
        const i = Math.max(0, Math.min(candles.length - 1, Math.floor(logical))), row = candles[i];
        if (!row) return null;
        const span = candles[i + 1] ? candles[i + 1].time - row.time : period;
        return row.time + (logical - i) * span;
    }
    function logicalAt(time) {
        if (!candles.length) return null;
        const i = Math.max(0, upperBound(candles, time) - 1), row = candles[i];
        const span = candles[i + 1] ? candles[i + 1].time - row.time : period;
        return i + (time - row.time) / span;
    }
    function showLinkedCrosshair() {
        const logical = linkedTime == null ? null : logicalAt(linkedTime), x = logical == null ? null : chart?.timeScale().logicalToCoordinate(logical);
        linkedCrosshair.hidden = x == null || x < 0 || x > canvas.clientWidth - 98 || canvas.hidden;
        if (!linkedCrosshair.hidden) { linkedCrosshair.style.left = x + 'px'; linkedCrosshair.firstChild.textContent = dateAt(linkedTime); }
    }
    function shareView() {
        if (!syncLink?.leader || applyingSync || settingData || disposed) return;
        syncLink.send('replay', { time: replayTime, selecting, playing: playing() });
        const range = chart?.timeScale().getVisibleLogicalRange();
        if (range && candles.length) syncLink.send('range', { from: timeAt(range.from), to: timeAt(range.to) });
    }
    function receiveSync(type, value) {
        if (disposed) return;
        if (type === 'members') { root.dataset.syncMembers = String(value); return; }
        applyingSync = true;
        try {
            root.dataset.syncReceived = String(Number(root.dataset.syncReceived || 0) + 1);
            if (type === 'replay') {
                pause(); drawings.cancel(true); vwap.cancelPick(); selecting = value.selecting; replayTime = value.time; remotePlaying = value.playing;
                if (chart) renderData(chart.timeScale().getVisibleLogicalRange()); else updateStatus();
            } else if (type === 'range' && chart && candles.length) {
                const range = { from: logicalAt(value.from), to: logicalAt(value.to) };
                if (Number.isFinite(range.from) && Number.isFinite(range.to) && range.to > range.from) chart.timeScale().setVisibleLogicalRange(range);
                updateStatus();
            } else if (type === 'crosshair') {
                linkedTime = value; root.dataset.linkedTime = value == null ? '' : String(value); showLinkedCrosshair();
                const row = value == null ? null : candles[upperBound(candles, value) - 1];
                readout(row && value < row.time + period ? row : candles.at(-1));
                footprint.highlight(row?.time ?? null, null);
            }
        } finally { applyingSync = false; }
    }
    function connectSync(key) {
        if (syncIdentity === key) return;
        syncLink?.dispose(); syncIdentity = key; syncLink = null;
        root.dataset.syncGroup = key || ''; root.dataset.syncMembers = '0';
        if (key) syncLink = joinChartSync(key, receiveSync, root);
        shareView();
    }
    for (const type of ['pointerdown', 'wheel', 'keydown', 'change', 'click']) root.addEventListener(type, () => syncLink?.lead(), { capture: true, signal: abort.signal });
    canvas.addEventListener('pointermove', () => { syncLink?.lead(); linkedTime = null; linkedCrosshair.hidden = true; root.dataset.linkedTime = ''; }, { capture: true, signal: abort.signal });

    function ensureChart() {
        if (chart) return;
        const style = getComputedStyle(root);
        chart = createChart(canvas, {
            width: canvas.clientWidth, height: canvas.clientHeight,
            layout: { background: { type: 'solid', color: style.getPropertyValue('--app-surface').trim() || '#ffffff' }, textColor: '#4f625a', fontFamily: 'system-ui, sans-serif', fontSize: 12, attributionLogo: false, panes: { separatorColor: '#dce5df', separatorHoverColor: '#b8cdc0', enableResize: false } },
            grid: { vertLines: { color: '#edf1ed' }, horzLines: { color: '#edf1ed' } },
            crosshair: { mode: CrosshairMode.Normal, vertLine: { color: '#59776b', labelBackgroundColor: '#245944' }, horzLine: { color: '#59776b', labelBackgroundColor: '#245944' } },
            rightPriceScale: { minimumWidth: 98, borderColor: '#dce5df', scaleMargins: { top: .12, bottom: .12 } },
            timeScale: { borderColor: '#dce5df', timeVisible: true, secondsVisible: false, rightOffset: 2, minBarSpacing: 2, fixLeftEdge: !data.syncGroup, fixRightEdge: !data.syncGroup, tickMarkFormatter: time => calendarDate(time * 1000) },
            localization: { locale: 'tr-TR', timeFormatter: dateAt, priceFormatter: formatPrice },
            handleScroll: { mouseWheel: false, pressedMouseMove: true, horzTouchDrag: true, vertTouchDrag: false },
            handleScale: { mouseWheel: true, pinch: true, axisPressedMouseMove: true },
        });
        prices = chart.addSeries(CandlestickSeries, {
            upColor: UP, downColor: DOWN, borderVisible: false, wickUpColor: UP, wickDownColor: DOWN,
            priceFormat: { type: 'custom', formatter: formatPrice, minMove: .01 },
            autoscaleInfoProvider: original => {
                const info = original();
                if (info && replayTime === null && !selecting) {
                    for (const line of priceLines) {
                        const price = line.options().price;
                        info.priceRange.minValue = Math.min(info.priceRange.minValue, price);
                        info.priceRange.maxValue = Math.max(info.priceRange.maxValue, price);
                    }
                }
                return info;
            },
        });
        volume = chart.addSeries(HistogramSeries, { title: 'Hacim', priceFormat: { type: 'volume' }, lastValueVisible: false, priceLineVisible: false }, 1);
        markerPlugin = createSeriesMarkers(prices, [], { autoScale: true });
        chart.panes()[0].setStretchFactor(4);
        chart.panes()[1].setStretchFactor(1);
        chart.subscribeCrosshairMove(event => {
            const index = typeof event.time === 'number' ? lowerBound(candles, event.time) : -1;
            readout(event.point && index >= 0 && index < limit() ? candles[index] : candles[limit() - 1]);
            footprint.highlight(typeof event.time === 'number' ? event.time : null, event.point && event.paneIndex === 0 ? prices.coordinateToPrice(event.point.y) : null);
            if (!applyingSync && syncLink?.leader) syncLink.send('crosshair', event.point && typeof event.time === 'number' ? event.time : null);
        });
        chart.subscribeClick(event => {
            if (vwap.picking) { if (typeof event.time === 'number' && event.paneIndex === 0) vwap.choose(event.time); return; }
            if (!selecting || typeof event.time !== 'number' || event.paneIndex !== 0) return;
            choose(Math.max(2, Math.min(replayRows().length - 1, lowerBound(replayRows(), event.time))));
        });
        chart.timeScale().subscribeVisibleLogicalRangeChange(() => { if (!settingData) updateStatus(); });
        resize = new ResizeObserver(() => { if (!disposed) { chart.resize(canvas.clientWidth, canvas.clientHeight); drawings.update(); persistentAlerts.update(); showLinkedCrosshair(); } });
        resize.observe(canvas);
    }

    function readout(candle) {
        field('symbol').textContent = `${data.symbol} · ${data.asset}`;
        field('time').textContent = candle ? dateAt(candle.time) : 'Veri yok';
        for (const [key, label] of [['open', 'Açılış'], ['high', 'Yüksek'], ['low', 'Düşük'], ['close', 'Kapanış']])
            field(key).textContent = candle ? `${label} ${formatPrice(candle[key])}` : '';
        field('volume').textContent = candle ? `Hacim ${number(candle.volume, 6)}` : '';
        const trades = candle ? mappedTrades.filter(t => t.barTime === candle.time && t.barIndex < limit()) : [];
        find('.market-trade-readout').textContent = trades.length
            ? trades.map(t => `${actionLabel(t.action)} · ${t.direction} · ${formatPrice(t.price)} · net ${number(t.netPnl)} ${data.asset}`).join(' / ')
            : 'Bu mumda kayıtlı işlem yok.';
        const row = candle ? indicatorRows[lowerBound(candles, candle.time)] : null;
        const readout = find('.market-indicator-readout');
        readout.replaceChildren();
        for (const [key, label, group, period] of [
            ['ema20', 'EMA 20', 'ema', 20], ['ema50', 'EMA 50', 'ema', 50], ['ema200', 'EMA 200', 'ema', 200],
            ['rsi', 'RSI 14', 'rsi', 15], ['atr', `ATR ${indicatorSettings.atrPeriod}`, 'atr', indicatorSettings.atrPeriod],
            ['atrStopDistance', `ATR × ${number(indicatorSettings.stopMultiplier)} mesafe`, 'atr', indicatorSettings.atrPeriod]]) {
            if (!enabled[group]) continue;
            const item = document.createElement('span'), value = row?.[key];
            item.dataset.indicator = key;
            item.dataset.value = value == null ? '' : String(value);
            item.style.setProperty('--study-color', studyColors[key] || studyColors.atr);
            item.textContent = `${label}: ${value == null ? `hazırlanıyor (${period} mum)` : key === 'rsi' ? number(value) : formatPrice(value)}`;
            readout.append(item);
        }
        const candidateFlow = candle ? flowPoints.find(p => p.time === candle.time) : null, flow = candidateFlow?.invalid ? null : candidateFlow;
        const flowReadout = find('.market-flow-readout');
        flowReadout.hidden = !enabled.flow || flowPoints.length === 0;
        flowReadout.textContent = flow ? `Agresif alış ${number(flow.buyQuote)} ${data.asset} · Agresif satış ${number(flow.sellQuote)} ${data.asset} · Delta ${number(flow.buyQuote - flow.sellQuote)} ${data.asset}${flow.partial ? ' · Kısmi veri' : ''}` : candidateFlow?.invalid ? 'Akış bütünlüğü doğrulanamadı; bu mumun tutarları gösterilmiyor.' : 'Bu mum için kayıtlı akış yok.';
        flowReadout.dataset.buy = flow ? String(flow.buyQuote) : '';
        flowReadout.dataset.sell = flow ? String(flow.sellQuote) : '';
        flowReadout.dataset.delta = flow ? String(flow.buyQuote - flow.sellQuote) : '';
        cvd.readout(candle?.time);
        vwap.readout(candle?.time);
        for (const [key, label] of [['cvd', 'CVD'], ['vwap', 'AVWAP']]) if (enabled[key] && data.flow?.length) {
            const source = find(`[data-${key}-readout]`), span = document.createElement('span'), value = source.dataset.value;
            span.dataset.indicator = key; span.dataset.value = value;
            span.style.setProperty('--study-color', key === 'cvd' ? '#246e62' : '#9b398b');
            span.textContent = `${label}: ${value === '' ? '—' : number(Number(value), key === 'vwap' ? precision : 2)} ${data.asset}${source.dataset.partial === 'true' ? ' ∗' : ''}`;
            span.title = source.textContent; readout.append(span);
        }
    }

    function rebuildStudies() {
        // Remove trailing panes first; the library compacts empty pane indexes.
        for (const series of [...cvdSeries].reverse()) chart.removeSeries(series);
        cvdSeries = []; cvdPane = -1;
        for (const series of vwapSeries) chart.removeSeries(series);
        vwapSeries = [];
        if (benchmark) { chart.removeSeries(benchmark); benchmark = null; }
        for (const series of [flowDelta, flowSell, flowBuy]) if (series) chart.removeSeries(series);
        flowBuy = flowSell = flowDelta = null;
        for (const series of [...studySeries.values()].reverse()) chart.removeSeries(series);
        studySeries.clear();
        const add = (key, title, pane, extra = {}) => {
            const series = chart.addSeries(LineSeries, { color: studyColors[key], title, lineWidth: 1,
                priceLineVisible: false, lastValueVisible: false, crosshairMarkerVisible: true,
                priceFormat: { type: 'custom', formatter: key === 'rsi' ? value => number(value) : formatPrice, minMove: key === 'rsi' ? .01 : 10 ** -precision }, ...extra }, pane);
            studySeries.set(key, series);
            return series;
        };
        if (enabled.ema) for (const period of [20, 50, 200]) add('ema' + period, 'EMA ' + period, 0);
        let pane = 2;
        if (enabled.rsi) {
            const rsi = add('rsi', 'RSI 14', pane++, { autoscaleInfoProvider: () => ({ priceRange: { minValue: 0, maxValue: 100 } }) });
            for (const price of [30, 70]) rsi.createPriceLine({ price, color: '#88978f', lineWidth: 1, lineStyle: LineStyle.Dashed, axisLabelVisible: true, title: 'Referans' });
        }
        if (enabled.atr) add('atr', `ATR ${indicatorSettings.atrPeriod}`, pane++);
        if (enabled.flow && flowPoints.length > 0) {
            const format = { type: 'custom', formatter: value => number(value), minMove: .01 };
            flowBuy = chart.addSeries(HistogramSeries, { title: `Alış ${data.asset}`, color: UP, priceFormat: format, lastValueVisible: false, priceLineVisible: false }, pane);
            flowSell = chart.addSeries(HistogramSeries, { title: `Satış ${data.asset}`, color: DOWN, priceFormat: format, lastValueVisible: false, priceLineVisible: false }, pane);
            flowDelta = chart.addSeries(LineSeries, { title: `Delta ${data.asset}`, color: '#357bb0', lineWidth: 2, priceFormat: format, priceLineVisible: false, lastValueVisible: false }, pane++);
        }
        if (data.benchmarkSymbol && data.benchmarkSymbol !== data.symbol && benchmarkData.length >= 3) {
            benchmark = chart.addSeries(LineSeries, { color: '#357bb0', title: `${data.benchmarkSymbol} %`, lineWidth: 2, priceFormat: { type: 'custom', formatter: value => `${number(value)}%`, minMove: .01 }, priceLineVisible: false }, pane++);
        }
        if (enabled.cvd && data.flow?.length > 0) {
            cvdPane = pane++; cvdSeries.push(addCvdSeries());
            cvdSeries[0].createPriceLine({ price: 0, color: '#88978f', lineWidth: 1, lineStyle: LineStyle.Dashed, axisLabelVisible: true, title: 'CVD sıfır' });
        }
        for (let i = 2; i < pane; i++) chart.panes()[i].setStretchFactor(1.3);
        canvas.style.height = `calc(var(--chart-base-height, 26rem) + ${(pane - 2) * 10}rem)`;
        root.dataset.studyPanels = String(pane - 2);
    }

    function addCvdSeries() {
        return chart.addSeries(LineSeries, { title: `CVD ${data.asset}`, color: '#246e62', lineWidth: 2,
            pointMarkersVisible: true, pointMarkersRadius: 2, priceLineVisible: false, lastValueVisible: false,
            priceFormat: { type: 'custom', formatter: value => number(value), minMove: .01 } }, cvdPane);
    }

    function renderCvd() {
        const result = cvd.update({ candles, flow: flowPoints, sourceCandles: flowMode ? sourceCandles : undefined, sourceFlow, period, context: data.drawingScope, cutoff: flowMode ? sourceCutoff() : candles[limit() - 1]?.time ?? -Infinity, enabled: enabled.cvd, symbol: data.symbol, asset: data.asset });
        if (cvdSeries.length) {
            const count = Math.max(1, result.segments.length);
            while (cvdSeries.length > count) chart.removeSeries(cvdSeries.pop());
            while (cvdSeries.length < count) cvdSeries.push(addCvdSeries());
            cvdSeries.forEach((series, i) => series.setData((result.segments[i] || []).map(p => ({ time: p.time, value: p.value }))));
        }
        // Actual chart series data, used by repeatable browser E2E and cutoff diagnostics.
        const rendered = cvdSeries.map(series => series.data());
        root.dataset.cvdPoints = JSON.stringify(rendered.filter(segment => segment.length));
        root.dataset.cvdCount = String(rendered.reduce((n, segment) => n + segment.length, 0));
        root.dataset.cvdCutoff = String(rendered.flat().at(-1)?.time || '');
    }

    function renderVwap() {
        const result = vwap.update({ candles, flow: flowPoints, sourceCandles: flowMode ? sourceCandles : undefined, sourceFlow, period, context: data.drawingScope, cutoff: flowMode ? sourceCutoff() : candles[limit() - 1]?.time ?? -Infinity, enabled: enabled.vwap, symbol: data.symbol, asset: data.asset, precision });
        const segments = result.segments.filter(s => s.length);
        if (chart) {
            while (vwapSeries.length > segments.length) chart.removeSeries(vwapSeries.pop());
            while (vwapSeries.length < segments.length) vwapSeries.push(chart.addSeries(LineSeries, {
                title: 'AVWAP', color: '#9b398b', lineWidth: 2, pointMarkersVisible: true, pointMarkersRadius: 2,
                priceLineVisible: false, lastValueVisible: false,
                priceFormat: { type: 'custom', formatter: formatPrice, minMove: 10 ** -precision },
            }, 0));
            vwapSeries.forEach((series, i) => { series.setData(segments[i].map(p => ({ time: p.time, value: p.value }))); series.applyOptions({ lastValueVisible: segments[i].at(-1)?.time === candles[limit() - 1]?.time }); });
        }
        const rendered = vwapSeries.map(series => series.data());
        root.dataset.vwapPoints = JSON.stringify(rendered);
        root.dataset.vwapCount = String(rendered.reduce((n, s) => n + s.length, 0));
        root.dataset.vwapCutoff = String(rendered.flat().at(-1)?.time || '');
        root.dataset.vwapLabelTime = String(vwapSeries.find(series => series.options().lastValueVisible)?.data().at(-1)?.time || '');
    }

    function renderStudies(append = false) {
        const count = limit();
        for (const [key, series] of studySeries) {
            if (append) {
                const row = indicatorRows[count - 1];
                series.update(row[key] == null ? { time: row.time } : { time: row.time, value: row[key] });
            } else series.setData(indicatorRows.slice(0, count).map(row => row[key] == null ? { time: row.time } : { time: row.time, value: row[key] }));
        }
        root.dataset.indicatorCounts = JSON.stringify(Object.fromEntries([...studySeries].map(([key, series]) => [key, series.data().filter(p => p.value != null).length])));
        root.dataset.indicatorCutoff = String(indicatorRows[count - 1]?.time || '');
        const visibleFlow = flowPoints.filter(p => p.time <= (candles[count - 1]?.time ?? -Infinity));
        flowBuy?.setData(visibleFlow.map(p => p.invalid ? { time: p.time } : ({ time: p.time, value: p.buyQuote, color: p.partial ? '#7cb39b' : UP })));
        flowSell?.setData(visibleFlow.map(p => p.invalid ? { time: p.time } : ({ time: p.time, value: -p.sellQuote, color: p.partial ? '#d8999f' : DOWN })));
        flowDelta?.setData(visibleFlow.map(p => p.invalid ? { time: p.time } : ({ time: p.time, value: p.buyQuote - p.sellQuote })));
        root.dataset.flowCount = String(flowBuy ? flowBuy.data().length : 0);
        root.dataset.flowCutoff = String(flowBuy?.data().at(-1)?.time || '');
        renderCvd();
        renderVwap();
        footprint.update(flowPoints, candles[count - 1]?.time ?? -Infinity, enabled.footprint, data.asset, false, data.tickSize);
    }

    function positionLevels() {
        for (const line of priceLines) prices.removePriceLine(line);
        priceLines = [];
        levels.replaceChildren();
        if (replayTime !== null || selecting) {
            const note = document.createElement('span');
            note.textContent = 'Replay: güncel açık pozisyon seviyeleri gizli.';
            levels.append(note);
            return;
        }
        for (const position of data.positions || []) {
            for (const [label, value, color] of [
                ['Giriş', position.entryPrice, '#357bb0'],
                [position.tp1Hit ? 'TP1 ✓' : 'TP1', position.tp1Price, '#a77818'],
                [position.tp1Hit ? 'Trailing' : 'Stop', position.currentStop, position.tp1Hit ? '#805ab0' : DOWN],
            ]) {
                if (!Number.isFinite(value) || value <= 0) continue;
                priceLines.push(prices.createPriceLine({ price: value, color, lineWidth: 1, lineStyle: LineStyle.Dashed, axisLabelVisible: true, title: label }));
                const item = document.createElement('span'), swatch = document.createElement('i');
                swatch.style.setProperty('--level-color', color);
                item.append(swatch, document.createTextNode(`${label} ${formatPrice(value)}`));
                levels.append(item);
            }
        }
    }

    function updateMarkers() {
        const end = limit();
        // A Replay step reveals a complete closed candle, including its intrabar fills.
        const eligible = mappedTrades.filter(t => t.barIndex < end);
        const markers = eligible.map(t => {
            const exit = /CLOSE|EXIT|TP|STOP/.test(t.action.toUpperCase());
            return { time: t.barTime, position: exit ? 'aboveBar' : 'belowBar',
                shape: exit ? 'circle' : t.direction.toUpperCase() === 'SHORT' ? 'arrowDown' : 'arrowUp',
                color: exit ? t.netPnl < 0 ? DOWN : UP : t.direction.toUpperCase() === 'SHORT' ? DOWN : UP,
                text: exit ? 'Ç' : 'G' };
        });
        const bookmarkBars = new Map();
        if (data?.bookmarks?.enabled && data.bookmarks.ready) for (const item of data.bookmarks.items || []) {
            if (item.time > sourceCutoff()) continue;
            const index = upperBound(candles, item.time) - 1, bar = candles[index];
            if (index < 0 || index >= end || item.time >= bar.time + period) continue;
            const group = bookmarkBars.get(bar.time) || []; group.push(item); bookmarkBars.set(bar.time, group);
        }
        for (const [time, items] of bookmarkBars) markers.push({ time, position: 'aboveBar', shape: 'circle', color: '#1b6b80', text: items.length > 1 ? `Yer imleri (${items.length})` : `Yer imi · ${items[0].title.slice(0, 22)}` });
        markerPlugin.setMarkers(markers.sort((a, b) => a.time - b.time));
        root.dataset.bookmarkMarkers = String(bookmarkBars.size);
        root.dataset.markerCount = String(eligible.length);
    }

    function renderData(range) {
        if (flowMode) prepareDisplay();
        settingData = true;
        const count = limit(), cut = candles.slice(0, count);
        positionLevels();
        prices.setData(cut.map(({ time, open, high, low, close }) => ({ time, open, high, low, close })));
        volume.setData(cut.map(c => ({ time: c.time, value: c.volume, color: c.close >= c.open ? '#7cb39b' : '#d8999f' })));
        if (benchmark) benchmark.setData(benchmarkData.filter(c => c.time <= cut.at(-1)?.time));
        renderStudies();
        updateMarkers();
        root.dataset.renderedCandles = String(count);
        root.dataset.volumeCount = String(count);
        root.dataset.benchmarkCount = String(benchmark ? benchmarkData.filter(c => c.time <= cut.at(-1)?.time).length : 0);
        root.dataset.cutoff = String(cut.at(-1)?.time || '');
        root.dataset.sourceCutoff = Number.isFinite(sourceCutoff()) ? String(sourceCutoff()) : '';
        root.dataset.timeframe = String(flowMode ? period : 0);
        if (data.diagnostics === true) {
            root.dataset.timeframeCandles = JSON.stringify(prices.data());
            root.dataset.timeframeVolumes = JSON.stringify(volume.data());
            root.dataset.timeframeFlow = JSON.stringify(flowMode ? flowPoints : []);
        } else { delete root.dataset.timeframeCandles; delete root.dataset.timeframeVolumes; delete root.dataset.timeframeFlow; }
        root.dataset.positionLines = String(priceLines.length);
        if (range) setRange(range);
        settingData = false;
        readout(cut.at(-1));
        updateStatus();
    }

    function setRange(range) {
        const count = limit();
        if (count < 1) return;
        const width = Math.max(3, Math.min(count, range.to - range.from + 1));
        const from = Math.max(0, Math.min(count - width, range.from));
        chart.timeScale().setVisibleLogicalRange({ from, to: from + width - 1 });
    }

    function recentRange() {
        const count = limit(), width = Math.min(count, Number(windowSelect.value));
        return { from: count - width, to: count - 1 };
    }

    function updateStatus() {
        persistentAlerts.update(); bookmarks.update();
        depth.render({ enabled: enabled.depth && flowMode, cutoff: replayTime === null ? Infinity : sourceCutoff() * 1000, replay: replayTime !== null, symbol: data?.symbol, asset: data?.asset, tick: Number(data?.tickSize) || .01, precision });
        const count = limit(), rows = replayRows(), sourceCount = replayLimit(), range = chart?.timeScale().getVisibleLogicalRange();
        const from = Math.max(0, Math.ceil((range?.from ?? 0) - 1e-8)), to = Math.min(count - 1, Math.floor((range?.to ?? count - 1) + 1e-8));
        const shown = Math.max(0, to - from + 1);
        command('older').disabled = !chart || from === 0;
        command('newer').disabled = !chart || to >= count - 1;
        command('replay').disabled = rows.length < 3;
        command('replay').setAttribute('aria-pressed', String(replayTime !== null || selecting));
        command('step').textContent = flowMode ? 'Bir kaynak dilimi ilerle (5 sn)' : 'Bir mum ilerle';
        command('play').disabled = selecting || replayTime === null || sourceCount >= rows.length;
        command('step').disabled = command('play').disabled;
        find('.market-replay').hidden = replayTime === null && !selecting;
        cursor.max = String(Math.max(2, rows.length - 1));
        cursor.value = String(Math.max(2, sourceCount - 1));
        cursor.setAttribute('aria-valuetext', rows[sourceCount - 1] ? dateAt(rows[sourceCount - 1].time) : 'Veri yok');
        field('replay-time').textContent = selecting ? 'Grafikte bir mum seç veya sürgüyü kullan' : rows[sourceCount - 1] ? dateAt(rows[sourceCount - 1].time) : '';
        field('replay-hint').textContent = flowPoints.length > 0
            ? 'Periyot değişse de Replay kaynak zamanı korunur. Her adım kayıttaki bir 5 saniyelik dilimi ve akışını gösterir. Kısmi dilimler ayrıca belirtilir; sonraki akış verileri gizlidir.'
            : 'Her adım bir kapanmış mumu ve o mumdaki işlemleri gösterir. Sonraki mumlar ve işlemler gizlidir. Emir veya backtest çalıştırmaz; güncel stop/hedef geçmişe taşınmaz.';
        status.textContent = canvas.hidden ? 'Yeterli geçerli kaynak mum verisi yok.'
            : selecting ? 'Replay başlangıcı seçiliyor · Grafikte istediğin muma tıkla.'
                : `${replayTime === null ? 'Son kayıtlar' : 'Replay'} · ${shown} görünür / ${count} gösterilen / ${flowMode ? totalDisplayCount : candles.length} toplam mum${flowMode ? ` · ${period} sn · kaynak ${sourceCount}/${rows.length}` : ''} · ${candles[from] ? dateAt(candles[from].time) : ''} – ${candles[to] ? dateAt(candles[to].time) : ''}`;
        root.dataset.replay = selecting ? 'selecting' : replayTime === null ? 'off' : playing() ? 'playing' : 'paused';
        command('play').textContent = playing() ? 'Duraklat' : 'Oynat';
        root.dataset.rangeFrom = String(range?.from ?? '');
        root.dataset.rangeTo = String(range?.to ?? '');
        profile.update({ candles, flow: flowPoints, period, tickSize: data.tickSize, cutoff: candles[count - 1]?.time ?? -Infinity, range, enabled: enabled.profile, asset: data.asset, symbol: data.symbol });
        drawings.update();
        showLinkedCrosshair();
        shareView();
    }

    function choose(index) {
        pause();
        drawings.cancel(true);
        vwap.cancelPick();
        selecting = false;
        replayTime = replayRows()[index].time;
        if (flowMode) prepareDisplay();
        renderData(recentRange());
    }

    function step() {
        if (remotePlaying) pause();
        drawings.cancel(true);
        const count = limit();
        if (selecting || replayTime === null || replayLimit() >= replayRows().length) { pause(); updateStatus(); return; }
        if (flowMode) {
            const next = sourceCandles[replayLimit()], range = chart?.timeScale().getVisibleLogicalRange(), previous = candles.length;
            replayTime = next.time;
            prepareDisplay();
            if (chart) renderData(!range || range.to >= previous - 2 ? recentRange() : range);
            else updateStatus();
            if (replayLimit() >= sourceCandles.length) { pause(); updateStatus(); }
            return;
        }
        // Only append the next historical bar, avoiding a full snapshot transfer on each tick.
        const next = candles[count], range = chart.timeScale().getVisibleLogicalRange();
        const follow = !range || range.to >= count - 2;
        replayTime = next.time;
        settingData = true;
        prices.update({ time: next.time, open: next.open, high: next.high, low: next.low, close: next.close });
        volume.update({ time: next.time, value: next.volume, color: next.close >= next.open ? '#7cb39b' : '#d8999f' });
        renderStudies(true);
        if (benchmark) for (const point of benchmarkData.filter(p => p.time > candles[count - 1].time && p.time <= next.time)) benchmark.update(point);
        updateMarkers();
        if (follow) setRange(range ? { from: range.from + 1, to: range.to + 1 } : recentRange());
        settingData = false;
        root.dataset.renderedCandles = String(count + 1);
        root.dataset.volumeCount = String(count + 1);
        root.dataset.benchmarkCount = String(benchmark ? benchmarkData.filter(p => p.time <= next.time).length : 0);
        root.dataset.cutoff = String(next.time);
        if (count + 1 === candles.length) pause();
        readout(next);
        updateStatus();
    }

    function play() {
        drawings.cancel(true);
        vwap.cancelPick();
        if (playing()) { pause(); updateStatus(); return; }
        if (selecting || replayTime === null || replayLimit() >= replayRows().length) return;
        clock = setInterval(step, 1000 / Number(speed.value));
        command('play').textContent = 'Duraklat';
        updateStatus();
    }

    function reset() {
        pause(); drawings.cancel(true); vwap.cancelPick(); selecting = false; replayTime = null;
        if (flowMode) prepareDisplay();
        if (chart) renderData(recentRange());
    }

    function pan(direction) {
        const range = chart?.timeScale().getVisibleLogicalRange();
        if (!range) return;
        const delta = Math.max(1, Math.round((range.to - range.from + 1) / 2)) * direction;
        setRange({ from: range.from + delta, to: range.to + delta });
    }

    function zoom(direction) {
        const range = chart?.timeScale().getVisibleLogicalRange();
        if (!range) return;
        const width = Math.max(3, Math.min(limit(), (range.to - range.from + 1) * (direction > 0 ? .8 : 1.25)));
        setRange({ from: range.to - width + 1, to: range.to });
    }

    root.addEventListener('click', event => {
        const study = event.target.closest('[data-study]');
        if (study && chart) {
            const key = study.dataset.study;
            enabled[key] = !enabled[key]; study.setAttribute('aria-pressed', String(enabled[key]));
            const range = chart.timeScale().getVisibleLogicalRange();
            terminalLayout.save(); rebuildStudies(); renderData(range); return;
        }
        const button = event.target.closest('[data-command]');
        if (!button || button.disabled) return;
        switch (button.dataset.command) {
            case 'older': pan(-1); break;
            case 'newer': pan(1); break;
            case 'reset': reset(); break;
            case 'replay': drawings.cancel(true); vwap.cancelPick(); if (replayTime !== null || selecting) reset(); else { selecting = true; pause(); positionLevels(); updateStatus(); revealPricePane(); } break;
            case 'select': drawings.cancel(true); vwap.cancelPick(); pause(); selecting = true; replayTime = null; renderData(recentRange()); revealPricePane(); break;
            case 'step': pause(); step(); break;
            case 'play': play(); break;
        }
    }, { signal: abort.signal });
    timeframeSelect.addEventListener('change', () => { if (!flowMode) return; pause(); drawings.cancel(true); vwap.cancelPick(); terminalLayout.save(); update(data); }, { signal: abort.signal });
    windowSelect.addEventListener('change', () => { if (chart) setRange(recentRange()); }, { signal: abort.signal });
    cursor.addEventListener('input', () => { if (replayRows().length >= 3) choose(Number(cursor.value)); }, { signal: abort.signal });
    cursor.addEventListener('keydown', event => {
        // Home/End are explicit selections even when the native range value is already at that edge.
        if (replayRows().length >= 3 && ['Home', 'End'].includes(event.key)) { event.preventDefault(); choose(event.key === 'Home' ? 2 : replayRows().length - 1); }
    }, { signal: abort.signal });
    speed.addEventListener('change', () => { if (playing()) { pause(); play(); } }, { signal: abort.signal });
    canvas.addEventListener('keydown', event => {
        const actions = { ArrowLeft: () => pan(-1), ArrowRight: () => pan(1), '+': () => zoom(1), '=': () => zoom(1), '-': () => zoom(-1), Escape: () => vwap.picking ? vwap.cancelPick() : reset() };
        if (actions[event.key]) { event.preventDefault(); actions[event.key](); }
    }, { signal: abort.signal });
    document.addEventListener('visibilitychange', () => { if (document.hidden) { pause(); updateStatus(); } }, { signal: abort.signal });

    function prepareDisplay() {
        const grouped = aggregateFlow(sourceCandles, sourceFlow, period, sourceCutoff());
        candles = grouped.candles; flowPoints = grouped.flow;
        indicatorRows = calculate(candles, indicatorSettings);
        const usable = flowMode ? sourceCandles.length >= 3 && candles.length > 0 : candles.length >= 3;
        canvas.hidden = !usable;
        find('.market-empty').hidden = usable;
        windowSelect.disabled = !usable;
    }

    function update(next) {
        if (disposed) return;
        const changedSymbol = data?.symbol !== next.symbol;
        const range = chart?.timeScale().getVisibleLogicalRange();
        pause();
        if (changedSymbol) { replayTime = null; selecting = false; previousFocus = undefined; }
        data = next;
        depth.feed(next.depthFrames || [], next.depthReset === true, next.depthState || 'unavailable', next.depthGaps || 0, next.depthIntervalMs || 3000);
        flowMode = next.flowChart === true || !!next.flow?.length;
        find('[data-study=depth]').hidden = !flowMode;
        const oldPeriod = period;
        terminalLayout.load(next.layoutScope, !!next.flow?.length, next.chartSlot || 'primary', next.initialTimeframeSeconds || 5, next.persistentAlerts?.enabled === true);
        period = flowMode ? Number(timeframeSelect.value) : 5;
        find('[data-timeframe-label]').hidden = !flowMode;
        sourceCandles = cleanCandles(next.candles);
        candles = sourceCandles;
        const candleTimes = new Set(sourceCandles.map(c => c.time));
        sourceFlow = (next.flow || []).filter(p => candleTimes.has(p.time))
            .sort((a, b) => a.time - b.time);
        sourceContinuity = sourceFlow.reduce((last, row) => row.discontinuous || !Number.isFinite(row.buyQuote) || !Number.isFinite(row.sellQuote) || row.buyQuote < 0 || row.sellQuote < 0 ? row.time : last, 0);
        flowPoints = sourceFlow;
        totalDisplayCount = flowMode ? aggregateFlow(sourceCandles, sourceFlow, period).candles.length : sourceCandles.length;
        indicatorSettings = settings(next.strategyRun);
        if (flowMode) prepareDisplay();
        find('[data-study=flow]').hidden = flowPoints.length === 0;
        find('[data-study=cvd]').hidden = !next.flow?.length;
        find('[data-study=vwap]').hidden = !next.flow?.length;
        find('[data-study=footprint]').hidden = !flowPoints.some(p => p.levels?.length > 0);
        find('[data-study=profile]').hidden = !flowPoints.some(p => p.levels?.length > 0);
        if (changedSymbol) footprint.update([], -Infinity, false, next.asset, true);
        indicatorSettings = settings(next.strategyRun);
        indicatorRows = calculate(candles, indicatorSettings);
        find('[data-study=atr]').textContent = `ATR ${indicatorSettings.atrPeriod}`;
        field('indicator-source').textContent = `${flowMode ? `${period} sn görüntü periyodu · ` : ''}${indicatorSettings.configured ? 'Kayıtlı strateji ayarları' : 'Grafik varsayılanları · Strateji ayarı alınamadı'} · Yüklenen ${candles.length} mumla hesaplanır; farklı başlangıç geçmişi EMA değerini değiştirebilir. RSI 14 yardımcı göstergedir; 30/70 motor filtresi değildir. ATR çarpımı örnek mesafedir${indicatorSettings.multiTimeframe ? '; çok zaman dilimli motorun risk ATR değeri farklı olabilir' : ''}, pozisyon stopu değildir.`;
        const smallest = Math.min(...candles.map(c => c.low));
        precision = smallest < .01 ? 8 : smallest < 1 ? 6 : smallest < 100 ? 4 : 2;
        if (flowMode && Number(data.tickSize) > 0) precision = Math.max(2, Number(data.tickSize).toFixed(8).replace(/0+$/, "").split(".")[1]?.length || 0);
        const usable = flowMode ? sourceCandles.length >= 3 && candles.length > 0 : candles.length >= 3;
        canvas.hidden = !usable;
        find('.market-empty').hidden = usable;
        windowSelect.disabled = !usable;
        // Engine snapshots are fixed-interval candles. The shortest observed interval
        // prevents a missing bar or an out-of-window trade being clamped to another bar.
        const interval = candles.slice(1).reduce((min, c, i) => Math.min(min, c.time - candles[i].time), Infinity);
        mappedTrades = (next.trades || []).filter(t => Number.isFinite(t.time) && Number.isFinite(t.price) && Number.isFinite(t.netPnl) && typeof t.action === 'string' && typeof t.direction === 'string' && t.time >= (candles[0]?.time ?? Infinity))
            .map(t => { const index = upperBound(candles, t.time) - 1; return { ...t, barIndex: index, barTime: candles[index]?.time }; })
            .filter(t => Number.isFinite(interval) && t.time < t.barTime + interval)
            .sort((a, b) => a.time - b.time);
        benchmarkData = cleanPoints(next.benchmark).filter(c => c.time >= (candles[0]?.time ?? Infinity) && c.time <= (candles.at(-1)?.time ?? 0));
        const base = benchmarkData[0]?.close;
        benchmarkData = base > 0 ? benchmarkData.map(c => ({ time: c.time, value: (c.close / base - 1) * 100 })) : [];
        if (candles.length >= 3 || flowMode && sourceCandles.length >= 3) ensureChart();
        if (chart) {
            chart.applyOptions({ timeScale: { secondsVisible: flowPoints.length > 0, tickMarkFormatter: time => flowPoints.length > 0
                ? new Date(time * 1000).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: '2-digit' })
                : calendarDate(time * 1000) } });
            prices.applyOptions({ priceFormat: { type: 'custom', formatter: formatPrice, minMove: 10 ** -precision } });
            rebuildStudies();
            if (sourceCandles.length < 3) { pause(); replayTime = null; selecting = false; }
            if (!flowMode && replayTime !== null) replayTime = candles[Math.max(2, Math.min(candles.length - 1, upperBound(candles, replayTime) - 1))]?.time ?? null;
            let target = !changedSymbol && oldPeriod === period && range ? range : recentRange();
            if (next.focusTime != null && next.focusTime !== previousFocus && candles.length >= 3) {
                previousFocus = next.focusTime;
                const index = nearestIndex(candles, next.focusTime), width = Math.min(Number(windowSelect.value), limit());
                target = { from: index - width / 2, to: index + width / 2 - 1 };
            }
            renderData(target);
        } else { footprint.update([], -Infinity, false, next.asset, true); renderCvd(); renderVwap(); readout(); updateStatus(); }
        root.dataset.symbol = next.symbol;
        root.dataset.totalCandles = String(totalDisplayCount);
        root.dataset.sourceCandles = String(sourceCandles.length);
        root.dataset.timeframe = String(flowMode ? period : 0);
        root.dataset.sourceCutoff = Number.isFinite(sourceCutoff()) ? String(sourceCutoff()) : '';
        root.dataset.rejectedCandles = String((next.candles || []).length - sourceCandles.length);
        connectSync(next.syncGroup || null);
        root.dataset.revision = String(Number(root.dataset.revision || 0) + 1);
        root.dataset.chartReady = 'true';
    }

    function dispose() {
        if (disposed) return;
        disposed = true;
        pause(); syncLink?.dispose(); syncLink = null; abort.abort(); terminalLayout.dispose(); drawings.dispose(); persistentAlerts.dispose(); bookmarks.dispose(); vwap.dispose(); cvd.dispose(); profile.dispose(); footprint.dispose(); depth.dispose(); resize?.disconnect(); removal?.disconnect(); markerPlugin?.detach(); chart?.remove();
        root.dataset.chartReady = 'false';
        root.dataset.replay = 'off';
    }
    removal = new MutationObserver(() => { if (!root.isConnected) dispose(); });
    removal.observe(document.body, { childList: true, subtree: true });
    try { update(initial); } catch (error) { dispose(); throw error; }
    return { update, dispose };
}

export function ready(host) { host.dataset.ready = 'true'; }

function cleanCandles(rows = []) {
    const unique = new Map();
    for (const candle of rows) {
        if (![candle.time, candle.open, candle.high, candle.low, candle.close, candle.volume].every(Number.isFinite) || !Number.isInteger(candle.time)
            || candle.low <= 0 || candle.volume < 0 || candle.high < Math.max(candle.open, candle.close, candle.low) || candle.low > Math.min(candle.open, candle.close)) continue;
        unique.set(candle.time, candle);
    }
    return [...unique.values()].sort((a, b) => a.time - b.time);
}

function cleanPoints(rows = []) {
    const unique = new Map();
    for (const point of rows) if (Number.isInteger(point.time) && Number.isFinite(point.close) && point.close > 0) unique.set(point.time, point);
    return [...unique.values()].sort((a, b) => a.time - b.time);
}

function lowerBound(rows, time) {
    let lo = 0, hi = rows.length;
    while (lo < hi) { const mid = (lo + hi) >>> 1; if (rows[mid].time < time) lo = mid + 1; else hi = mid; }
    return lo;
}

function upperBound(rows, time) {
    let lo = 0, hi = rows.length;
    while (lo < hi) { const mid = (lo + hi) >>> 1; if (rows[mid].time <= time) lo = mid + 1; else hi = mid; }
    return lo;
}

function nearestIndex(rows, time) {
    const next = lowerBound(rows, time);
    if (next === 0) return 0;
    if (next === rows.length) return next - 1;
    return time - rows[next - 1].time <= rows[next].time - time ? next - 1 : next;
}

function actionLabel(action = '') {
    return ({ OPEN: 'Giriş', BUY: 'Alış', SELL: 'Satış', CLOSE: 'Kapanış', EXIT: 'Çıkış', TP1: 'TP1' })[action.toUpperCase()] || action;
}
