"""Exact-cut comparison of the redesigned 1H+4H candidate and 4H control."""

from __future__ import annotations

import argparse
import json
import math
import sys
import uuid
from dataclasses import asdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Mapping

import pandas as pd

from TradeBot import _load_market_data
from alpheon_core import (
    BacktestRunner,
    MarketDataProvider,
    StrategyConfig,
    _resample_closed_candles,
    build_point_in_time_universe,
    calculate_report,
    report_to_text,
)


def _enriched_trades(state: Any) -> pd.DataFrame:
    trades = pd.DataFrame(state.closed_trades)
    if trades.empty:
        return trades
    entries = {
        str(event["position_id"]): event
        for event in state.events
        if event.get("event") == "ENTRY" and event.get("position_id")
    }
    trades["entry_regime"] = trades["position_id"].map(
        lambda value: entries.get(str(value), {}).get("entry_regime", "BİLİNMİYOR")
    )
    return trades


def _run_exact(
    assets: Mapping[str, pd.DataFrame],
    btc: pd.DataFrame,
    funding: Mapping[str, pd.DataFrame],
    universe: Mapping[str, frozenset[str]],
    config: StrategyConfig,
) -> tuple[dict[str, Any], pd.DataFrame, pd.DataFrame]:
    state, equity = BacktestRunner(config).run(
        assets,
        btc,
        funding_frames=funding,
        universe_by_day=universe,
    )
    return calculate_report(state, equity, config), _enriched_trades(state), equity


def _contribution_rows(trades: pd.DataFrame, column: str) -> list[dict[str, Any]]:
    if trades.empty or column not in trades.columns:
        return []
    rows = []
    for key, group in trades.groupby(column, dropna=False):
        pnl = pd.to_numeric(group["net_pnl"], errors="coerce").fillna(0.0)
        rows.append(
            {
                column: str(key),
                "trades": int(len(group)),
                "net_pnl": float(pnl.sum()),
                "win_rate": float((pnl > 0).mean()),
            }
        )
    return sorted(rows, key=lambda row: float(row["net_pnl"]), reverse=True)


def exact_cut_end(
    one_hour_assets: Mapping[str, pd.DataFrame],
    four_hour_assets: Mapping[str, pd.DataFrame],
    btc: pd.DataFrame,
) -> pd.Timestamp:
    """Use the latest market clock; stale/delisted assets exit the universe.

    Taking the minimum last timestamp across symbols would let one delisted
    contract truncate the entire replay, even though point-in-time membership
    already removes that contract after its own final candles.
    """

    return min(
        max(pd.to_datetime(frame["timestamp"], utc=True).max() for frame in one_hour_assets.values()),
        max(pd.to_datetime(frame["timestamp"], utc=True).max() for frame in four_hour_assets.values()),
        pd.to_datetime(btc["timestamp"], utc=True).max(),
    )


def _base_checks(report: Mapping[str, Any], config: StrategyConfig) -> dict[str, bool]:
    pf = report.get("profit_factor")
    return {
        "minimum_150_trades": int(report.get("trades", 0)) >= 150,
        "positive_net_pnl": float(report.get("portfolio_net_pnl", 0.0)) > 0,
        "positive_expectancy": float(report.get("expectancy", 0.0)) > 0,
        "profit_factor_at_least_1_20": pf is not None and float(pf) >= 1.20,
        "max_drawdown_at_most_10_percent": float(report.get("max_drawdown", math.inf)) <= config.max_drawdown,
        "accounting_error_at_most_0_01": abs(float(report.get("accounting_error", math.inf))) <= 0.01,
        "zero_risk_violations": int(report.get("risk_limit_violations", 1)) == 0,
        "symbol_contribution_at_most_50_percent": (
            report.get("max_symbol_contribution") is not None
            and float(report["max_symbol_contribution"]) <= 0.50
        ),
    }


def _export_profile(
    run_dir: Path,
    name: str,
    report: dict[str, Any],
    trades: pd.DataFrame,
    equity: pd.DataFrame,
    config: StrategyConfig,
    metadata: Mapping[str, Any],
) -> dict[str, Any]:
    profile_dir = run_dir / name
    profile_dir.mkdir(parents=True, exist_ok=False)
    report = dict(report)
    report["config"] = asdict(config)
    report["metadata"] = dict(metadata)
    report["checks"] = _base_checks(report, config)
    report["directions"] = _contribution_rows(trades, "direction")
    report["entry_regimes"] = _contribution_rows(trades, "entry_regime")
    report["exit_reasons"] = _contribution_rows(trades, "exit_reason")
    report["symbols"] = _contribution_rows(trades, "symbol")
    (profile_dir / "summary.json").write_text(
        json.dumps(report, ensure_ascii=False, indent=2, default=str), encoding="utf-8"
    )
    trades.to_csv(profile_dir / "trades.csv", index=False, encoding="utf-8-sig")
    equity.to_csv(profile_dir / "equity.csv", index=False, encoding="utf-8-sig")
    return report


def compare(days_back: int, output_dir: Path, *, include_rejected_v1: bool = False) -> int:
    provider = MarketDataProvider()
    print("Aynı veri kesimi için 1H arşiv, 4H BTC rejimi ve funding indiriliyor...", flush=True)
    try:
        btc, one_hour_assets, funding = _load_market_data(
            provider, days_back, "1h", "4h", dynamic_universe=True
        )
    except Exception as error:
        print(f"Veri yüklenemedi: {error}")
        return 2

    candidate = StrategyConfig.paper_candidate()
    control = StrategyConfig.dynamic_4h_control()
    universe = build_point_in_time_universe(one_hour_assets, candidate)
    four_hour_assets = {
        symbol: _resample_closed_candles(frame, "4h") for symbol, frame in one_hour_assets.items()
    }
    common_end = exact_cut_end(one_hour_assets, four_hour_assets, btc)
    data_start = min(
        min(pd.to_datetime(frame["timestamp"], utc=True).min() for frame in one_hour_assets.values()),
        pd.to_datetime(btc["timestamp"], utc=True).min(),
    )
    one_hour_assets = {
        symbol: frame[pd.to_datetime(frame["timestamp"], utc=True) <= common_end].copy()
        for symbol, frame in one_hour_assets.items()
    }
    four_hour_assets = {
        symbol: frame[pd.to_datetime(frame["timestamp"], utc=True) <= common_end].copy()
        for symbol, frame in four_hour_assets.items()
    }
    btc = btc[pd.to_datetime(btc["timestamp"], utc=True) <= common_end].copy()

    run_id = f"{datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')}-{uuid.uuid4().hex[:8]}"
    generated_at = datetime.now(timezone.utc).isoformat()
    metadata = {
        "run_id": run_id,
        "generated_at": generated_at,
        "data_start": str(data_start),
        "data_end": str(common_end),
        "requested_days": days_back,
        "point_in_time_universe": True,
    }
    run_dir = output_dir / run_id
    run_dir.mkdir(parents=True, exist_ok=False)
    profiles: dict[str, dict[str, Any]] = {}
    run_profiles = [
        ("candidate_v2_1h_4h", one_hour_assets, candidate),
        ("control_4h", four_hour_assets, control),
    ]
    if include_rejected_v1:
        rejected_v1 = StrategyConfig.paper_candidate_v1(universe_min_history_bars=720)
        run_profiles.insert(1, ("rejected_v1_1h_4h", one_hour_assets, rejected_v1))
    for name, assets, config in run_profiles:
        print(f"{name} çalıştırılıyor...", flush=True)
        report, trades, equity = _run_exact(assets, btc, funding, universe, config)
        profiles[name] = _export_profile(run_dir, name, report, trades, equity, config, metadata)
        print(f"{name:<24} | {report_to_text(report)}", flush=True)

    candidate_report = profiles["candidate_v2_1h_4h"]
    control_report = profiles["control_4h"]
    candidate_dd = max(float(candidate_report.get("max_drawdown", 0.0)), 1e-9)
    control_dd = max(float(control_report.get("max_drawdown", 0.0)), 1e-9)
    candidate_net = float(candidate_report.get("portfolio_net_pnl", 0.0))
    control_net = float(control_report.get("portfolio_net_pnl", 0.0))
    comparison_checks = {
        **candidate_report["checks"],
        "more_trades_than_4h_control": int(candidate_report.get("trades", 0)) > int(control_report.get("trades", 0)),
        "risk_adjusted_result_at_least_90_percent_of_control": (
            candidate_net > 0
            and (control_net <= 0 or candidate_net / candidate_dd >= (control_net / control_dd) * 0.90)
        ),
    }
    comparison = {
        "run_id": run_id,
        "generated_at": generated_at,
        "days": days_back,
        "data_start": str(data_start),
        "data_end": str(common_end),
        "universe_days": len(universe),
        "profiles": profiles,
        "comparison_checks": comparison_checks,
        "accepted_for_robustness_suite": all(comparison_checks.values()),
    }
    (run_dir / "comparison.json").write_text(
        json.dumps(comparison, ensure_ascii=False, indent=2, default=str), encoding="utf-8"
    )
    output_dir.mkdir(parents=True, exist_ok=True)
    (output_dir / "latest.json").write_text(
        json.dumps({"run_id": run_id, "path": str(run_dir.resolve())}, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    print(f"Karşılaştırma raporu: {run_dir.resolve()}")
    print("SAĞLAMLIK SUİTİNE GEÇEBİLİR" if comparison["accepted_for_robustness_suite"] else "ADAY TEMEL KAPILARDA RED")
    return 0 if comparison["accepted_for_robustness_suite"] else 1


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace", line_buffering=True)
    parser = argparse.ArgumentParser(description="Alpheon aynı-kesit 1H+4H / 4H strateji karşılaştırması")
    parser.add_argument("--days", type=int, default=1095)
    parser.add_argument("--output-dir", default="reports/strategy_comparison")
    parser.add_argument(
        "--include-rejected-v1",
        action="store_true",
        help="Tanısal olarak önceki reddedilmiş 1H+4H profilini de çalıştır",
    )
    args = parser.parse_args()
    raise SystemExit(
        compare(args.days, Path(args.output_dir), include_rejected_v1=args.include_rejected_v1)
    )


if __name__ == "__main__":
    main()
