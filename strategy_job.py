"""Run one immutable Alpheon backtest job and emit a machine-readable artifact.

The worker is read-only against Binance public market-data endpoints. It never
loads API keys and has no order endpoint.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import random
import sys
from dataclasses import asdict, fields, replace
from datetime import date, datetime, timezone
from pathlib import Path
from typing import Any

import pandas as pd

from alpheon_core import (
    BacktestExecutionAssumptions,
    BacktestRunner,
    DataQualityError,
    MarketDataProvider,
    StrategyConfig,
    calculate_report,
    normalize_exchange_symbol,
)
from TradeBot import run_walk_forward

STRESS_SCENARIO_NAMES = (
    "seeded_execution_cost_shock",
    "stricter_entry_thresholds",
    "wider_stop_sensitivity",
    "latency_partial_fill_stress",
)


def load_config(path: Path) -> StrategyConfig:
    payload = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(payload, dict):
        raise ValueError("strateji config JSON nesnesi olmalı")
    allowed = {field.name for field in fields(StrategyConfig)}
    values = {key: value for key, value in payload.items() if key in allowed}
    if "selected_instruments" in values:
        values["selected_instruments"] = tuple(values["selected_instruments"])
    if "allowed_directions" in values:
        values["allowed_directions"] = tuple(values["allowed_directions"])
    return StrategyConfig(**values)


def frame_hash(frames: dict[str, pd.DataFrame], benchmark: pd.DataFrame) -> str:
    digest = hashlib.sha256()
    for symbol, frame in sorted({"__benchmark__": benchmark, **frames}.items()):
        digest.update(symbol.encode("utf-8"))
        columns = [column for column in ("timestamp", "open", "high", "low", "close", "volume", "quote_volume") if column in frame]
        digest.update(frame[columns].to_csv(index=False, lineterminator="\n").encode("utf-8"))
    return digest.hexdigest()


def ledger_hash(frame: pd.DataFrame) -> str:
    return hashlib.sha256(frame.to_csv(index=False, lineterminator="\n").encode("utf-8")).hexdigest()


def file_hash(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def acceptance_gates(report: dict[str, Any]) -> dict[str, bool]:
    profit_factor = numeric_metric(report, "profit_factor")
    return {
        "minimum_150_trades": integer_metric(report, "trades", 0) >= 150,
        "positive_net_pnl": numeric_metric(report, "net_pnl", 0.0) > 0,
        "positive_expectancy": numeric_metric(report, "expectancy", 0.0) > 0,
        "profit_factor_at_least_1_20": profit_factor is not None and profit_factor >= 1.20,
        "max_drawdown_at_most_10_percent": 0 <= numeric_metric(report, "max_drawdown", 1.0) <= 0.10,
        "accounting_error_at_most_0_01": abs(numeric_metric(report, "accounting_error", 1.0)) <= 0.01,
        "zero_risk_violations": integer_metric(report, "risk_limit_violations", 1) == 0,
    }


def numeric_metric(report: dict[str, Any], key: str, default: float | None = None) -> float | None:
    try:
        value = report.get(key)
        if value is None or isinstance(value, bool):
            return default
        number = float(value)
        return number if math.isfinite(number) else default
    except (TypeError, ValueError, OverflowError):
        return default


def integer_metric(report: dict[str, Any], key: str, default: int) -> int:
    try:
        value = report.get(key)
        if value is None or isinstance(value, bool):
            return default
        if isinstance(value, int):
            return value if value >= 0 else default
        number = float(value)
        return int(number) if math.isfinite(number) and number >= 0 and number.is_integer() else default
    except (TypeError, ValueError, OverflowError):
        return default


def json_safe(value: Any) -> Any:
    if isinstance(value, float) and not math.isfinite(value):
        return None
    if isinstance(value, dict):
        return {key: json_safe(item) for key, item in value.items()}
    if isinstance(value, (list, tuple)):
        return [json_safe(item) for item in value]
    return value


def walk_forward_evidence(
    reports: list[dict[str, Any]],
    *,
    minimum_windows: int = 3,
    minimum_total_trades: int = 30,
) -> dict[str, Any]:
    pnls = [numeric_metric(report, "net_pnl") for report in reports]
    trade_counts = [integer_metric(report, "trades", -1) for report in reports]
    valid_pnls = bool(reports) and all(value is not None for value in pnls)
    positive_windows = sum(value is not None and value > 0 for value in pnls)
    positive_ratio = positive_windows / len(reports) if reports else 0.0
    total_trades = sum(max(0, count) for count in trade_counts)
    positive_pnls = [max(0.0, value) if value is not None else 0.0 for value in pnls]
    total_positive_pnl = sum(positive_pnls)
    maximum_period_contribution = (
        max(positive_pnls) / total_positive_pnl
        if valid_pnls and math.isfinite(total_positive_pnl) and total_positive_pnl > 0 else None
    )
    gates = {
        "walk_forward_minimum_windows": len(reports) >= minimum_windows,
        "walk_forward_positive_window_ratio": valid_pnls and positive_ratio >= 0.75,
        "walk_forward_minimum_30_trades": bool(reports) and all(count >= 0 for count in trade_counts) and total_trades >= minimum_total_trades,
        "walk_forward_accounting_reconciled": bool(reports) and all(
            abs(numeric_metric(report, "accounting_error", 1.0)) <= 0.01 for report in reports
        ),
        "walk_forward_zero_risk_violations": bool(reports) and all(
            integer_metric(report, "risk_limit_violations", 1) == 0 for report in reports
        ),
        "walk_forward_period_contribution_at_most_60_percent": (
            maximum_period_contribution is not None and maximum_period_contribution <= 0.60
        ),
    }
    return {
        "available": len(reports) >= minimum_windows,
        "passed": bool(gates) and all(gates.values()),
        "window_count": len(reports),
        "positive_windows": positive_windows,
        "positive_ratio": positive_ratio,
        "total_trades": total_trades,
        "maximum_period_contribution": maximum_period_contribution,
        "gates": gates,
        "windows": reports,
    }


def holdout_evidence(
    report: dict[str, Any] | None,
    *,
    start_at: pd.Timestamp | None = None,
    end_at: pd.Timestamp | None = None,
    evaluation_bars: int = 0,
    context_data_hash: str | None = None,
    evaluation_data_hash: str | None = None,
    trade_ledger_hash: str | None = None,
    signal_ledger_hash: str | None = None,
    minimum_trades: int = 20,
) -> dict[str, Any]:
    available = report is not None
    profit_factor = numeric_metric(report or {}, "profit_factor")
    gates = {
        "holdout_minimum_20_trades": available and integer_metric(report or {}, "trades", -1) >= minimum_trades,
        "holdout_positive_net_pnl": available and numeric_metric(report or {}, "net_pnl", 0.0) > 0,
        "holdout_positive_expectancy": available and numeric_metric(report or {}, "expectancy", 0.0) > 0,
        "holdout_profit_factor_at_least_1_10": available and profit_factor is not None and profit_factor >= 1.10,
        "holdout_max_drawdown_at_most_10_percent": available and 0 <= numeric_metric(report or {}, "max_drawdown", 1.0) <= 0.10,
        "holdout_accounting_error_at_most_0_01": available and abs(numeric_metric(report or {}, "accounting_error", 1.0)) <= 0.01,
        "holdout_zero_risk_violations": available and integer_metric(report or {}, "risk_limit_violations", 1) == 0,
    }
    return {
        "available": available,
        "passed": available and all(gates.values()),
        "start": str(start_at) if start_at is not None else None,
        "end": str(end_at) if end_at is not None else None,
        "evaluation_bars": evaluation_bars,
        "context_data_hash": context_data_hash,
        "evaluation_data_hash": evaluation_data_hash,
        "trade_ledger_hash": trade_ledger_hash,
        "signal_ledger_hash": signal_ledger_hash,
        "gates": gates,
        "metrics": report or {},
    }


def stress_scenario_configs(
    config: StrategyConfig,
    random_seed: int,
) -> list[tuple[str, StrategyConfig, dict[str, float | int], BacktestExecutionAssumptions]]:
    """Build deterministic adverse variants without changing the frozen user version."""

    if isinstance(random_seed, bool) or not isinstance(random_seed, int) or random_seed < 1:
        raise ValueError("backtest random seed pozitif tamsayı olmalı")
    rng = random.Random(random_seed)
    fee_rate = max(config.taker_fee_rate * rng.uniform(1.50, 2.00), config.taker_fee_rate + 0.00025)
    spread_bps = config.spread_bps + rng.uniform(3.0, 8.0)
    slippage_bps = config.slippage_bps + rng.uniform(8.0, 15.0)
    gap_slippage_pct = max(config.gap_slippage_pct, rng.uniform(0.001, 0.003))
    stricter_adx = config.adx_threshold * 1.10
    stricter_efficiency = min(0.95, config.efficiency_threshold * 1.10)
    entry_delay_bars = rng.randint(1, 3)
    entry_fill_ratio = rng.uniform(0.55, 0.80)
    normal_execution = BacktestExecutionAssumptions()
    return [
        (
            "seeded_execution_cost_shock",
            replace(
                config,
                taker_fee_rate=fee_rate,
                spread_bps=spread_bps,
                slippage_bps=slippage_bps,
                gap_slippage_pct=gap_slippage_pct,
            ),
            {
                "taker_fee_rate": fee_rate,
                "spread_bps": spread_bps,
                "slippage_bps": slippage_bps,
                "gap_slippage_pct": gap_slippage_pct,
            },
            normal_execution,
        ),
        (
            "stricter_entry_thresholds",
            replace(
                config,
                adx_threshold=stricter_adx,
                continuation_adx_threshold=max(stricter_adx, config.continuation_adx_threshold * 1.10),
                efficiency_threshold=stricter_efficiency,
                continuation_efficiency_threshold=max(
                    stricter_efficiency,
                    min(0.99, config.continuation_efficiency_threshold * 1.10),
                ),
            ),
            {
                "adx_threshold": stricter_adx,
                "efficiency_threshold": stricter_efficiency,
            },
            normal_execution,
        ),
        (
            "wider_stop_sensitivity",
            replace(
                config,
                stop_atr_multiplier=config.stop_atr_multiplier * 1.10,
                trailing_atr_multiplier=config.trailing_atr_multiplier * 1.10,
            ),
            {
                "stop_atr_multiplier": config.stop_atr_multiplier * 1.10,
                "trailing_atr_multiplier": config.trailing_atr_multiplier * 1.10,
            },
            normal_execution,
        ),
        (
            "latency_partial_fill_stress",
            config,
            {
                "entry_delay_bars": entry_delay_bars,
                "entry_fill_ratio": entry_fill_ratio,
            },
            BacktestExecutionAssumptions(
                entry_delay_bars=entry_delay_bars,
                entry_fill_ratio=entry_fill_ratio,
            ),
        ),
    ]


def stress_evidence(
    scenarios: list[dict[str, Any]],
    *,
    random_seed: int,
    expected_evaluation_data_hash: str | None,
) -> dict[str, Any]:
    reports = [item.get("metrics") for item in scenarios if item.get("available") is True]
    names = [item.get("name") for item in scenarios]
    latency_scenarios = [item for item in scenarios if item.get("name") == "latency_partial_fill_stress"]
    latency_overrides = latency_scenarios[0].get("overrides") if len(latency_scenarios) == 1 else None
    valid_latency_overrides = (
        isinstance(latency_overrides, dict)
        and isinstance(latency_overrides.get("entry_delay_bars"), int)
        and not isinstance(latency_overrides.get("entry_delay_bars"), bool)
        and 1 <= latency_overrides["entry_delay_bars"] <= 3
        and isinstance(latency_overrides.get("entry_fill_ratio"), (int, float))
        and not isinstance(latency_overrides.get("entry_fill_ratio"), bool)
        and math.isfinite(float(latency_overrides["entry_fill_ratio"]))
        and 0.55 <= float(latency_overrides["entry_fill_ratio"]) <= 0.80
    )
    complete = (
        len(scenarios) == len(STRESS_SCENARIO_NAMES)
        and all(isinstance(name, str) for name in names)
        and set(names) == set(STRESS_SCENARIO_NAMES)
        and len(set(names)) == len(names)
        and len(reports) == len(scenarios)
        and all(isinstance(report, dict) for report in reports)
        and valid_latency_overrides
    )
    net_pnls = [numeric_metric(report, "net_pnl") for report in reports] if complete else []
    drawdowns = [numeric_metric(report, "max_drawdown") for report in reports] if complete else []
    same_data = complete and isinstance(expected_evaluation_data_hash, str) and len(expected_evaluation_data_hash) == 64 and all(
        item.get("evaluation_data_hash") == expected_evaluation_data_hash for item in scenarios
    )
    gates = {
        "stress_required_4_scenarios": complete,
        "stress_same_evaluation_data": same_data,
        "stress_all_accounting_reconciled": complete and all(
            abs(numeric_metric(report, "accounting_error", 1.0)) <= 0.01 for report in reports
        ),
        "stress_zero_risk_violations": complete and all(
            integer_metric(report, "risk_limit_violations", 1) == 0 for report in reports
        ),
        "stress_worst_case_net_pnl_positive": complete and all(value is not None and value > 0 for value in net_pnls),
        "stress_worst_case_drawdown_at_most_15_percent": complete and all(
            value is not None and 0 <= value <= 0.15 for value in drawdowns
        ),
    }
    return {
        "available": complete,
        "passed": complete and all(gates.values()),
        "random_seed": random_seed,
        "scenario_count": len(scenarios),
        "expected_evaluation_data_hash": expected_evaluation_data_hash,
        "gates": gates,
        "scenarios": scenarios,
    }


def run_stress_suite(
    data: dict[str, pd.DataFrame],
    benchmark: pd.DataFrame,
    funding: dict[str, pd.DataFrame],
    config: StrategyConfig,
    *,
    random_seed: int,
    expected_evaluation_data_hash: str | None,
) -> dict[str, Any]:
    scenarios: list[dict[str, Any]] = []
    for name, scenario_config, overrides, execution_assumptions in stress_scenario_configs(config, random_seed):
        try:
            result = run_version_holdout(
                data,
                benchmark,
                funding,
                scenario_config,
                execution_assumptions=execution_assumptions,
            )
        except (DataQualityError, ValueError):
            result = None
        scenarios.append({
            "name": name,
            "available": result is not None,
            "overrides": overrides,
            "evaluation_data_hash": result["evaluation_data_hash"] if result is not None else None,
            "metrics": result["report"] if result is not None else None,
        })
    return stress_evidence(
        scenarios,
        random_seed=random_seed,
        expected_evaluation_data_hash=expected_evaluation_data_hash,
    )


def run_version_holdout(
    data: dict[str, pd.DataFrame],
    benchmark: pd.DataFrame,
    funding: dict[str, pd.DataFrame],
    config: StrategyConfig,
    *,
    holdout_fraction: float = 0.20,
    minimum_evaluation_bars: int = 40,
    execution_assumptions: BacktestExecutionAssumptions | None = None,
) -> dict[str, Any] | None:
    """Run a purged, version-bound final time segment with warm-up-only context."""

    if not 0.10 <= holdout_fraction <= 0.50:
        raise ValueError("holdout oranı 0.10 ile 0.50 arasında olmalı")
    if minimum_evaluation_bars < 20:
        raise ValueError("holdout en az 20 değerlendirme mumu istemeli")
    timestamps = sorted(set().union(*(set(frame["timestamp"]) for frame in data.values())))
    eligible_bars = len(timestamps) - config.warmup_bars
    if eligible_bars < minimum_evaluation_bars:
        return None
    holdout_size = max(minimum_evaluation_bars, int(math.ceil(eligible_bars * holdout_fraction)))
    holdout_size = min(eligible_bars, holdout_size)
    test_start_index = len(timestamps) - holdout_size
    if test_start_index < config.warmup_bars:
        return None
    context_start_index = test_start_index - config.warmup_bars
    context_start = timestamps[context_start_index]
    test_start = timestamps[test_start_index]
    test_end = timestamps[-1]

    holdout_data = {
        symbol: frame[(frame["timestamp"] >= context_start) & (frame["timestamp"] <= test_end)].copy()
        for symbol, frame in data.items()
    }
    holdout_benchmark = benchmark[
        (benchmark["timestamp"] >= context_start) & (benchmark["timestamp"] <= test_end)
    ].copy()
    holdout_funding = {
        symbol: frame[(frame["timestamp"] >= context_start) & (frame["timestamp"] <= test_end)].copy()
        for symbol, frame in funding.items()
    }
    if len(holdout_benchmark) < config.warmup_bars or any(
        len(frame) < config.warmup_bars + minimum_evaluation_bars for frame in holdout_data.values()
    ):
        return None

    runner = BacktestRunner(config, execution_assumptions=execution_assumptions)
    state, equity = runner.run(
        holdout_data,
        holdout_benchmark,
        funding_frames=holdout_funding,
        trade_start_at=test_start,
    )
    evaluation_data = {
        symbol: frame[frame["timestamp"] >= test_start].copy()
        for symbol, frame in holdout_data.items()
    }
    evaluation_benchmark = holdout_benchmark[holdout_benchmark["timestamp"] >= test_start].copy()
    return {
        "report": calculate_report(state, equity, config),
        "trades": pd.DataFrame(state.closed_trades),
        "equity": equity,
        "signals": runner.last_decisions,
        "start": test_start,
        "end": test_end,
        "evaluation_bars": holdout_size,
        "context_data_hash": frame_hash(holdout_data, holdout_benchmark),
        "evaluation_data_hash": frame_hash(evaluation_data, evaluation_benchmark),
    }


def run(config: StrategyConfig, start: date, end: date, output_dir: Path, random_seed: int = 42) -> dict[str, Any]:
    if end <= start:
        raise ValueError("backtest bitiş tarihi başlangıçtan sonra olmalı")
    if end > datetime.now(timezone.utc).date():
        raise ValueError("gelecek tarih için backtest çalıştırılamaz")
    if isinstance(random_seed, bool) or not isinstance(random_seed, int) or random_seed < 1:
        raise ValueError("backtest random seed pozitif tamsayı olmalı")
    provider = MarketDataProvider(market_type=config.market_type)
    days_back = max(30, (datetime.now(timezone.utc).date() - start).days + 3)
    benchmark = provider.fetch_historical_klines(config.benchmark_symbol, days_back=days_back, interval=config.regime_timeframe)
    assets: dict[str, pd.DataFrame] = {}
    funding: dict[str, pd.DataFrame] = {}
    for symbol in config.selected_instruments:
        normalized = normalize_exchange_symbol(symbol)
        if normalized in config.excluded_instruments:
            continue
        assets[normalized] = provider.fetch_historical_klines(normalized, days_back=days_back, interval=config.signal_timeframe or config.timeframe)
        funding[normalized] = provider.fetch_historical_funding(normalized, days_back=days_back)
    if not assets:
        raise ValueError("backtest için seçili işlem çifti yok")

    start_at = pd.Timestamp(start, tz="UTC")
    end_at = pd.Timestamp(end, tz="UTC") + pd.Timedelta(days=1)
    benchmark = benchmark[(benchmark["timestamp"] >= start_at) & (benchmark["timestamp"] < end_at)].reset_index(drop=True)
    assets = {symbol: frame[(frame["timestamp"] >= start_at) & (frame["timestamp"] < end_at)].reset_index(drop=True) for symbol, frame in assets.items()}
    funding = {symbol: frame[(frame["timestamp"] >= start_at) & (frame["timestamp"] < end_at)].reset_index(drop=True) for symbol, frame in funding.items()}
    if len(benchmark) < config.warmup_bars or any(len(frame) < config.warmup_bars for frame in assets.values()):
        raise DataQualityError("seçilen tarih aralığında indikatör ısınması için yeterli mum yok")

    runner = BacktestRunner(config)
    state, equity = runner.run(assets, benchmark, funding_frames=funding)
    decisions = runner.last_decisions
    report = calculate_report(state, equity, config)
    trades = pd.DataFrame(state.closed_trades)
    gates = acceptance_gates(report)
    try:
        holdout = run_version_holdout(assets, benchmark, funding, config)
    except DataQualityError:
        holdout = None
    if holdout is not None:
        holdout_start = holdout["start"]
        walk_forward_assets = {
            symbol: frame[frame["timestamp"] < holdout_start].copy()
            for symbol, frame in assets.items()
        }
        walk_forward_benchmark = benchmark[benchmark["timestamp"] < holdout_start].copy()
        walk_forward_funding = {
            symbol: frame[frame["timestamp"] < holdout_start].copy()
            for symbol, frame in funding.items()
        }
    else:
        walk_forward_assets = assets
        walk_forward_benchmark = benchmark
        walk_forward_funding = funding
    walk_forward = run_walk_forward(
        walk_forward_assets,
        walk_forward_benchmark,
        walk_forward_funding,
        config,
        windows=4,
    )
    validation = walk_forward_evidence(walk_forward)
    report["walk_forward"] = validation
    gates.update(validation["gates"])
    output_dir.mkdir(parents=True, exist_ok=True)
    trades_path = output_dir / "trades.csv"
    equity_path = output_dir / "equity.csv"
    decisions_path = output_dir / "signals.csv"
    holdout_trades_path = output_dir / "holdout-trades.csv"
    holdout_equity_path = output_dir / "holdout-equity.csv"
    holdout_signals_path = output_dir / "holdout-signals.csv"
    trades.to_csv(trades_path, index=False)
    equity.to_csv(equity_path, index=False)
    decisions.to_csv(decisions_path, index=False)
    holdout_trades = holdout["trades"] if holdout is not None else pd.DataFrame()
    holdout_equity = holdout["equity"] if holdout is not None else pd.DataFrame()
    holdout_signals = holdout["signals"] if holdout is not None else pd.DataFrame()
    holdout_trades.to_csv(holdout_trades_path, index=False)
    holdout_equity.to_csv(holdout_equity_path, index=False)
    holdout_signals.to_csv(holdout_signals_path, index=False)
    holdout_validation = holdout_evidence(
        holdout["report"] if holdout is not None else None,
        start_at=holdout["start"] if holdout is not None else None,
        end_at=holdout["end"] if holdout is not None else None,
        evaluation_bars=holdout["evaluation_bars"] if holdout is not None else 0,
        context_data_hash=holdout["context_data_hash"] if holdout is not None else None,
        evaluation_data_hash=holdout["evaluation_data_hash"] if holdout is not None else None,
        trade_ledger_hash=file_hash(holdout_trades_path),
        signal_ledger_hash=file_hash(holdout_signals_path),
    )
    report["holdout"] = holdout_validation
    gates.update(holdout_validation["gates"])
    stress = run_stress_suite(
        assets,
        benchmark,
        funding,
        config,
        random_seed=random_seed,
        expected_evaluation_data_hash=holdout["evaluation_data_hash"] if holdout is not None else None,
    )
    report["stress"] = stress
    gates.update(stress["gates"])
    result = {
        "state": "Succeeded",
        "engine_version": "alpheon-core-v1",
        "random_seed": random_seed,
        "market_type": config.market_type,
        "settlement_asset": config.settlement_asset,
        "data_hash": frame_hash(assets, benchmark),
        "trade_ledger_hash": file_hash(trades_path),
        "signal_ledger_hash": file_hash(decisions_path),
        "holdout_trade_ledger_hash": file_hash(holdout_trades_path),
        "holdout_signal_ledger_hash": file_hash(holdout_signals_path),
        "metrics": json_safe(report),
        "gates": gates,
        "artifacts": {
            "trades": "trades.csv", "equity": "equity.csv", "signals": "signals.csv",
            "holdout_trades": "holdout-trades.csv", "holdout_equity": "holdout-equity.csv",
            "holdout_signals": "holdout-signals.csv",
        },
        "config": json_safe(asdict(config)),
    }
    temporary = output_dir / "result.json.tmp"
    temporary.write_text(json.dumps(result, ensure_ascii=False, indent=2, default=str), encoding="utf-8")
    temporary.replace(output_dir / "result.json")
    return result


def failure_code(error: Exception) -> str:
    """Translate internal/provider failures to a stable, non-sensitive product code."""
    message = str(error).casefold()
    if isinstance(error, DataQualityError):
        if any(token in message for token in ("yetersiz mum", "ısınması", "verisi boş", "işlem çifti bulunamadı")):
            return "insufficient_market_data"
        if any(token in message for token in ("binance", "api", "pagination")):
            return "market_data_unavailable"
        return "invalid_market_data"
    if isinstance(error, ValueError):
        if "bitiş tarihi başlangıçtan sonra" in message:
            return "invalid_date_range"
        if "gelecek tarih" in message:
            return "future_date_range"
        if "seçili işlem çifti yok" in message:
            return "no_instruments"
        return "invalid_strategy_config"
    return "backtest_internal_error"


def main() -> int:
    parser = argparse.ArgumentParser(description="Alpheon immutable backtest job")
    parser.add_argument("--config", required=True, type=Path)
    parser.add_argument("--start", required=True, type=date.fromisoformat)
    parser.add_argument("--end", required=True, type=date.fromisoformat)
    parser.add_argument("--seed", required=True, type=int)
    parser.add_argument("--output-dir", required=True, type=Path)
    args = parser.parse_args()
    try:
        result = run(load_config(args.config), args.start, args.end, args.output_dir, args.seed)
        print(json.dumps({"state": result["state"], "data_hash": result["data_hash"]}))
        return 0
    except Exception as error:
        args.output_dir.mkdir(parents=True, exist_ok=True)
        (args.output_dir / "failure.json").write_text(json.dumps({"state": "Failed", "code": failure_code(error), "message": str(error)}, ensure_ascii=False), encoding="utf-8")
        print(f"Backtest başarısız: {type(error).__name__}: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
