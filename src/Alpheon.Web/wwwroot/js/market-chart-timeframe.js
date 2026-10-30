// Canonical source bars remain 5s. Always slice by source time BEFORE grouping.
export function aggregateFlow(sourceCandles, sourceFlow, seconds = 5, cutoff = Infinity, from = -Infinity) {
    seconds = [5, 15, 60].includes(Number(seconds)) ? Number(seconds) : 5;
    const flowByTime = new Map(), duplicates = new Set();
    for (const row of sourceFlow) { if (flowByTime.has(row.time)) duplicates.add(row.time); flowByTime.set(row.time, row); }
    const buckets = new Map();
    let previous;
    for (const candle of sourceCandles) {
        if (candle.time > cutoff || candle.time < from) continue;
        const time = Math.floor(candle.time / seconds) * seconds, row = flowByTime.get(candle.time);
        let bucket = buckets.get(time);
        if (!bucket) {
            bucket = { candle: { time, open: candle.open, high: candle.high, low: candle.low, close: candle.close, volume: 0 },
                flow: { time, buyQuote: 0, sellQuote: 0, partial: false, discontinuous: false, timeGap: false, sourceStart: candle.time, sourceEnd: candle.time, sourceCount: 0 }, levels: new Map(), levelsComplete: true };
            buckets.set(time, bucket);
        }
        const c = bucket.candle, f = bucket.flow;
        c.high = Math.max(c.high, candle.high); c.low = Math.min(c.low, candle.low); c.close = candle.close; c.volume += candle.volume;
        const gap = previous != null && candle.time - previous !== 5;
        const legacyPartial = row && !('discontinuous' in row) && row.partial && candle.time !== sourceCandles[0]?.time && candle.time !== sourceCandles.at(-1)?.time;
        f.invalid ||= duplicates.has(candle.time) || !!row?.invalid;
        f.invalid ||= !Number.isFinite(candle.volume) || candle.volume < 0 || !!row && (
            ![row.buyQuote, row.sellQuote].every(value => Number.isFinite(value) && value >= 0)
            || !row.discontinuous && ((candle.volume === 0) !== (row.buyQuote + row.sellQuote === 0))
            || Array.isArray(row.levels) && row.levels.some(level => !Number.isFinite(level.price) || level.price <= 0 || ![level.buyQuote, level.sellQuote].every(value => Number.isFinite(value) && value >= 0)));
        f.timeGap ||= gap;
        f.discontinuous ||= !row || !!row.discontinuous || legacyPartial || (gap && f.sourceCount > 0);
        f.partial ||= !row || !!row.partial;
        f.sourceEnd = candle.time; f.sourceCount++;
        if (row) {
            f.buyQuote += row.buyQuote; f.sellQuote += row.sellQuote;
            bucket.levelsComplete &&= Array.isArray(row.levels) && row.levels.length > 0;
            for (const level of row.levels || []) {
                const merged = bucket.levels.get(level.price) || { price: level.price, buyQuote: 0, sellQuote: 0 };
                merged.buyQuote += level.buyQuote; merged.sellQuote += level.sellQuote; bucket.levels.set(level.price, merged);
            }
        } else bucket.levelsComplete = false;
        previous = candle.time;
    }
    const candles = [], flow = [];
    for (const { candle, flow: row, levels, levelsComplete } of buckets.values()) {
        row.partial ||= row.sourceCount !== seconds / 5 || row.sourceStart !== row.time || row.sourceEnd !== row.time + seconds - 5 || row.discontinuous || row.timeGap;
        row.levels = levelsComplete ? [...levels.values()].sort((a, b) => a.price - b.price) : null;
        Object.assign(candle, { partial: row.partial, discontinuous: row.discontinuous, timeGap: row.timeGap, sourceStart: row.sourceStart, sourceEnd: row.sourceEnd, sourceCount: row.sourceCount });
        candles.push(candle); flow.push(row);
    }
    return { candles, flow };
}
