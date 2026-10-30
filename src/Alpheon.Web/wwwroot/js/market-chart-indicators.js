// Browser counterpart of alpheon_core.calculate_indicators: EMA adjust=False and rolling-mean ATR.
// RSI is a chart-only Wilder indicator, not an engine signal/filter.
export function settings(run) {
    let config;
    try { config = typeof run?.config === 'string' ? JSON.parse(run.config) : run?.config; } catch { }
    const configured = Number.isInteger(config?.atr_period) && config.atr_period >= 1 && config.atr_period <= 10000
        && Number.isFinite(config?.stop_atr_multiplier) && config.stop_atr_multiplier > 0;
    return { atrPeriod: configured ? config.atr_period : 20, stopMultiplier: configured ? config.stop_atr_multiplier : 1.5,
        configured, multiTimeframe: !!config?.regime_timeframe && config.regime_timeframe !== (config.signal_timeframe || config.timeframe) };
}

export function calculate(candles, options) {
    const ema = [null, null, null], periods = [20, 50, 200], ranges = [];
    let totalRange = 0, gains = 0, losses = 0, averageGain = 0, averageLoss = 0;
    return candles.map((c, i) => {
        const previous = candles[i - 1]?.close;
        const range = i === 0 ? c.high - c.low : Math.max(c.high - c.low, Math.abs(c.high - previous), Math.abs(c.low - previous));
        ranges.push(range); totalRange += range;
        if (i >= options.atrPeriod) totalRange -= ranges[i - options.atrPeriod];
        const values = {};
        periods.forEach((period, n) => {
            const alpha = 2 / (period + 1);
            ema[n] = i === 0 ? c.close : (1 - alpha) * ema[n] + alpha * c.close;
            values['ema' + period] = i + 1 >= period ? ema[n] : null;
        });
        let rsi = null;
        if (i > 0) {
            const gain = Math.max(0, c.close - previous), loss = Math.max(0, previous - c.close);
            if (i <= 14) { gains += gain; losses += loss; }
            if (i === 14) { averageGain = gains / 14; averageLoss = losses / 14; }
            if (i > 14) { averageGain = (averageGain * 13 + gain) / 14; averageLoss = (averageLoss * 13 + loss) / 14; }
            if (i >= 14) rsi = averageLoss === 0 ? averageGain === 0 ? 50 : 100 : 100 - 100 / (1 + averageGain / averageLoss);
        }
        const atr = i + 1 >= options.atrPeriod ? Math.max(0, totalRange / options.atrPeriod) : null;
        return { time: c.time, ...values, rsi, atr, atrStopDistance: atr === null ? null : atr * options.stopMultiplier };
    });
}
