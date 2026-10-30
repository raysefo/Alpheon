"""Accelerated historical paper replay for Alpheon.

This command replays closed historical futures candles through the same signal,
risk, execution, fee, funding and portfolio-accounting engine used by the live
paper bot. It is intentionally separate from live paper time: replay results
validate implementation and historical robustness, but are not a substitute
for forward-looking market observation.
"""

from __future__ import annotations

import argparse
import json
import sys
import uuid
from dataclasses import asdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import pandas as pd

from TradeBot import _load_market_data
from alpheon_core import (
    BacktestRunner,
    DataQualityError,
    MarketDataProvider,
    StrategyConfig,
    calculate_report,
    report_to_text,
)


def _direction_report(trades: pd.DataFrame, direction: str) -> dict[str, Any]:
    if trades.empty or "direction" not in trades.columns:
        return {"direction": direction, "trades": 0, "net_pnl": 0.0}
    selected = trades[trades["direction"] == direction]
    return {
        "direction": direction,
        "trades": int(len(selected)),
        "net_pnl": float(pd.to_numeric(selected.get("net_pnl", 0.0), errors="coerce").fillna(0.0).sum())
        if not selected.empty
        else 0.0,
    }


def _base_acceptance(report: dict[str, Any], config: StrategyConfig) -> dict[str, Any]:
    """Evaluate the gates a single historical replay can prove by itself."""

    profit_factor = report.get("profit_factor")
    concentration = report.get("max_symbol_contribution")
    checks = {
        "minimum_150_closed_trades": int(report.get("trades", 0)) >= 150,
        "positive_net_pnl": float(report.get("portfolio_net_pnl", 0.0)) > 0.0,
        "positive_expectancy": float(report.get("expectancy", 0.0)) > 0.0,
        "profit_factor_at_least_1_20": profit_factor is not None and float(profit_factor) >= 1.20,
        "max_drawdown_at_most_10_percent": float(report.get("max_drawdown", 1.0)) <= config.max_drawdown,
        "accounting_error_at_most_0_01": abs(float(report.get("accounting_error", 1.0))) <= 0.01,
        "zero_risk_limit_violations": int(report.get("risk_limit_violations", 1)) == 0,
        "symbol_contribution_at_most_50_percent": (
            concentration is not None and float(concentration) <= 0.50
        ),
    }
    return {
        "accepted": all(checks.values()),
        "scope": "single_replay_base_gates_only",
        "checks": checks,
        "remaining_gates": [
            "four_walk_forward_periods_at_least_three_positive",
            "moderate_cost_stress_positive_and_pf_at_least_1_20",
            "period_contribution_at_most_50_percent",
            "candidate_beats_or_matches_4h_control_on_risk_adjusted_result",
        ],
    }


def _export_reports(
    output_dir: Path,
    report: dict[str, Any],
    trades: pd.DataFrame,
    equity: pd.DataFrame,
) -> Path:
    output_dir.mkdir(parents=True, exist_ok=True)
    run_dir = output_dir / str(report["run_id"])
    run_dir.mkdir(parents=True, exist_ok=False)
    (run_dir / "summary.json").write_text(
        json.dumps(report, ensure_ascii=False, indent=2, default=str),
        encoding="utf-8",
    )
    trades.to_csv(run_dir / "trades.csv", index=False, encoding="utf-8-sig")
    equity.to_csv(run_dir / "equity.csv", index=False, encoding="utf-8-sig")
    (output_dir / "latest.json").write_text(
        json.dumps({"run_id": report["run_id"], "path": str(run_dir.resolve())}, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    return run_dir


def run_replay(
    days_back: int,
    output_dir: Path,
    timeframe: str = "1h",
    regime_timeframe: str = "4h",
) -> int:
    config = StrategyConfig.paper_candidate(
        timeframe=timeframe,
        signal_timeframe=timeframe,
        regime_timeframe=regime_timeframe,
    )
    print("\n" + "=" * 100)
    print("ALPHEON HIZLANDIRILMIŞ TARİHSEL PAPER REPLAY")
    print("=" * 100)
    print("Bu çalışma gerçek zamanlı paper trading değildir; geçmiş mumları aynı motorla yeniden oynatır.")

    try:
        btc, data, funding = _load_market_data(
            MarketDataProvider(), days_back, timeframe, regime_timeframe, dynamic_universe=True
        )
        state, equity = BacktestRunner(config).run(data, btc, funding_frames=funding)
        report = calculate_report(state, equity, config)
    except Exception as error:
        print(f"Replay başarısız; güvenilir sonuç üretilemedi: {error}")
        return 2

    trades = pd.DataFrame(state.closed_trades)
    report["mode"] = "historical_paper_replay"
    report["days"] = days_back
    report["run_id"] = f"{datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')}-{uuid.uuid4().hex[:8]}"
    report["generated_at"] = datetime.now(timezone.utc).isoformat()
    report["strategy_version"] = config.strategy_version
    report["signal_timeframe"] = config.signal_timeframe
    report["regime_timeframe"] = config.regime_timeframe
    report["config"] = asdict(config)
    report["data_start"] = None if equity.empty else str(equity["timestamp"].min())
    report["data_end"] = None if equity.empty else str(equity["timestamp"].max())
    report["universe_source"] = "broad_contract_archive_with_point_in_time_30d_quote_volume"
    report["directions"] = [_direction_report(trades, direction) for direction in ("LONG", "SHORT")]
    report["acceptance"] = _base_acceptance(report, config)
    run_dir = _export_reports(output_dir, report, trades, equity)

    print("\nSONUÇ")
    print(report_to_text(report))
    for direction_report in report["directions"]:
        print(
            f"{direction_report['direction']:<5} | Trades: {direction_report['trades']} | "
            f"Net PnL: {direction_report['net_pnl']:+.2f} {config.settlement_asset}"
        )
    print(f"Raporlar: {run_dir.resolve()}")
    print("TEMEL KAPILAR GEÇTİ" if report["acceptance"]["accepted"] else "HENÜZ KABUL EDİLMEDİ")
    print("=" * 100 + "\n")
    return 0 if report["acceptance"]["accepted"] else 1


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace", line_buffering=True)
    parser = argparse.ArgumentParser(description="Alpheon hızlandırılmış tarihsel paper replay")
    parser.add_argument("--days", type=int, default=1095, help="Replay edilecek kapanmış veri süresi")
    parser.add_argument("--timeframe", default="1h", help="Giriş mum aralığı (varsayılan: 1h)")
    parser.add_argument("--regime-timeframe", default="4h", help="BTC rejim aralığı (varsayılan: 4h)")
    parser.add_argument(
        "--output-dir",
        default="reports/paper_replay",
        help="summary.json, trades.csv ve equity.csv çıktı klasörü",
    )
    args = parser.parse_args()
    if args.days < 1:
        raise SystemExit("--days pozitif olmalı")
    try:
        StrategyConfig.paper_candidate(
            timeframe=args.timeframe,
            signal_timeframe=args.timeframe,
            regime_timeframe=args.regime_timeframe,
        )
    except ValueError as error:
        parser.error(str(error))
    raise SystemExit(run_replay(args.days, Path(args.output_dir), args.timeframe, args.regime_timeframe))


if __name__ == "__main__":
    main()
