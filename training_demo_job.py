"""Bounded, offline educational replay using the shared strategy engine.

stdin: downloaded closed Binance Spot klines + request. stdout: JSON evidence.
No exchange credentials, account access, order placement, or ledger writes.
"""
import hashlib
import json
import sys
from dataclasses import asdict, replace

import pandas as pd
from alpheon_core import (BacktestExecutionAssumptions, BacktestRunner, KLINE_COLUMNS,
                         StrategyConfig, validate_candles)


def run(payload):
    request = payload["request"]
    symbol = request["symbol"]
    days = request["days"]
    risk = float(request["riskPercent"])
    start = pd.Timestamp(request["startDate"], tz="UTC")
    end = start + pd.Timedelta(days=days)
    if symbol not in {"BTCUSDT", "ETHUSDT", "SOLUSDT"} or days not in {7, 14, 30} or risk not in {.5, 1, 1.5}:
        raise ValueError("Geçersiz eğitim seçimi")
    if start < pd.Timestamp("2020-06-01", tz="UTC") or end > pd.Timestamp.now(tz="UTC").normalize():
        raise ValueError("Dönem kapanmış geçmiş günlerden seçilmeli")
    frames = {}
    expected = 500 + days * 6
    for key in {symbol, "BTCUSDT"}:
        raw = payload["klines"][key]
        if len(raw) != expected or any(len(row) != 12 for row in raw):
            raise ValueError("Ön hazırlık veya dönem mumları eksik")
        times = [row[0] for row in raw]
        if len(set(times)) != len(times) or times != sorted(times):
            raise ValueError("Tekrarlanan veya sırasız mum")
        frame = validate_candles(pd.DataFrame(raw, columns=KLINE_COLUMNS), timeframe="4h",
                                min_rows=expected, require_closed=True)
        if frame.iloc[0]["timestamp"] != start - pd.Timedelta(hours=500 * 4) or frame.iloc[-1]["timestamp"] != end - pd.Timedelta(hours=4):
            raise ValueError("Mumlar seçilen tarih aralığını kapsamıyor")
        if (frame["close_time"] != frame["timestamp"] + pd.Timedelta(hours=4) - pd.Timedelta(milliseconds=1)).any():
            raise ValueError("Mum kapanış sınırı geçersiz")
        frames[key] = frame
    config = StrategyConfig(initial_capital=100_000, market_type="spot", allowed_directions=("LONG",),
                            selected_instruments=(symbol,), risk_per_trade=risk / 100,
                            max_total_risk=risk / 100, max_cluster_risk=risk / 100)

    def simulate(cfg, delayed):
        runner = BacktestRunner(cfg, BacktestExecutionAssumptions(entry_delay_bars=1 if delayed else 0,
                                                                 entry_fill_ratio=.9 if delayed else 1))
        state, _ = runner.run({symbol: frames[symbol]}, frames["BTCUSDT"], trade_start_at=start)
        trades = [{"positionId": t["position_id"], "symbol": t["symbol"], "entryAt": t["entry_time"],
                   "exitAt": t["exit_time"], "netPnl": t["net_pnl"], "fees": t["fees"], "funding": t["funding"]}
                  for t in state.closed_trades]
        decisions = []
        # Prefer actual passing signals, then most recent rejected evaluations; no fabricated activity.
        rows = runner.last_decisions
        if not rows.empty:
            rows = rows.sort_values(["passed", "timestamp"], ascending=[False, False]).head(12)
            for t in rows.to_dict("records"):
                reasons = json.loads(t["reasons"])
                if t["risk_reason"]:
                    reasons.append(t["risk_reason"])
                decisions.append({"timestamp": t["timestamp"], "symbol": t["symbol"], "passed": t["passed"],
                                  "reason": ", ".join(reasons) or "SIGNAL_FILTERS_PASSED"})
        positions = [{"symbol": p.symbol, "direction": p.direction, "entryPrice": p.entry_price,
                      "stop": p.current_stop, "quantity": p.remaining_qty} for p in state.open_positions]
        return {"trades": trades, "decisions": decisions, "positions": positions}

    config_hash = hashlib.sha256(json.dumps(asdict(config), sort_keys=True).encode()).hexdigest()
    candles = [{"timestamp": t.timestamp.isoformat(), "close": t.close}
               for t in frames[symbol][frames[symbol]["timestamp"] >= start].itertuples()]
    return {"backtest": simulate(config, False), "normal": simulate(config, True),
            "costs": simulate(replace(config, taker_fee_rate=.0015, slippage_bps=15), True),
            "configHash": config_hash, "candles": candles}


if __name__ == "__main__":
    try:
        payload = json.loads(sys.stdin.buffer.read(1_000_001))
        print(json.dumps(run(payload), allow_nan=False, separators=(",", ":")))
    except Exception as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
