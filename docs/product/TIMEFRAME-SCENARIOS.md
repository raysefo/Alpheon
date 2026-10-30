# FLOW timeframe failure scenarios

Before implementation, the following end-user failures must be excluded by E2E evidence:

- Switching 5s → 15s → 60s loses OHLC, base volume, buy/sell quote totals or per-price totals. Buckets use UTC epoch boundaries and never invent missing source bars.
- A Replay cutoff inside a higher-period candle includes later 5s source bars. Slice canonical source data by the exact source timestamp before grouping; each Replay step reveals one source bar.
- Changing period moves Replay to the bucket start or another array index. Preserve its exact source event timestamp, including when live snapshots refresh.
- Partial first/last buckets, missing source/flow slices, explicit discontinuities and time gaps become apparently complete candles. Carry partial, discontinuous and time-gap flags.
- EMA/RSI/ATR use 5s rows, future complete buckets or an earlier period's cached history. Recompute from the currently displayed aggregation; insufficient history stays preparing.
- CVD/AVWAP silently reset or shift a source-time anchor on a period change. Keep source-time choices and exclude all source rows before the anchor even within its higher-period bucket.
- Existing drawings vanish, move their stored time/price anchors, or expose future labels in Replay. Map original anchors onto the resampled axis; visibility uses the exact source cutoff.
- A saved period leaks to another user, workspace or chart slot; old version-1 layout preferences become unreadable. Add an optional validated period field with a 5s default and retain the version-1 storage key.
- Engine/backtest charts acquire a selectable FLOW period or their historical replay changes. Restrict aggregation and the selector to FLOW charts.
- Empty or short resampled histories leave stale chart/indicator data. Clear displayed series and show honest insufficient-data states, while keeping the source Replay controls usable.
- Footprint and profile totals disagree with displayed buckets or mark a partial/gapped bucket as complete. Consume the same sliced aggregate and period-aware gap checks.
