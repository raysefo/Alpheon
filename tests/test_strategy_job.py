from __future__ import annotations

import json
from datetime import date
from pathlib import Path

import numpy as np
import pandas as pd
import pytest

import strategy_job
from alpheon_core import DataQualityError, StrategyConfig
from strategy_job import (
    acceptance_gates,
    failure_code,
    holdout_evidence,
    load_config,
    stress_evidence,
    stress_scenario_configs,
    walk_forward_evidence,
)


def test_load_config_preserves_spot_try_contract(tmp_path: Path) -> None:
    path = tmp_path / "config.json"
    path.write_text(json.dumps({
        "market_type": "spot",
        "quote_asset": "TRY",
        "settlement_asset": "TRY",
        "benchmark_symbol": "BTC/TRY",
        "selected_instruments": ["ETH/TRY", "SOL/TRY"],
        "allowed_directions": ["LONG"],
        "unknown_ui_field": "ignored",
    }), encoding="utf-8")

    config = load_config(path)

    assert config.market_type == "spot"
    assert config.settlement_asset == "TRY"
    assert config.benchmark_symbol == "BTCTRY"
    assert config.selected_instruments == ("ETHTRY", "SOLTRY")
    assert config.allowed_directions == ("LONG",)


def test_load_config_rejects_mixed_settlement(tmp_path: Path) -> None:
    path = tmp_path / "config.json"
    path.write_text(json.dumps({
        "market_type": "spot",
        "quote_asset": "TRY",
        "settlement_asset": "TRY",
        "selected_instruments": ["ETH/USDC"],
        "allowed_directions": ["LONG"],
    }), encoding="utf-8")

    with pytest.raises(ValueError, match="aynı quote_asset"):
        load_config(path)


@pytest.mark.parametrize(("error", "expected"), [
    (ValueError("backtest bitiş tarihi başlangıçtan sonra olmalı"), "invalid_date_range"),
    (ValueError("gelecek tarih için backtest çalıştırılamaz"), "future_date_range"),
    (ValueError("backtest için seçili işlem çifti yok"), "no_instruments"),
    (ValueError("risk_per_trade max_total_risk aralığında olmalı"), "invalid_strategy_config"),
    (DataQualityError("seçilen tarih aralığında indikatör ısınması için yeterli mum yok"), "insufficient_market_data"),
    (DataQualityError("Binance API hatası"), "market_data_unavailable"),
    (DataQualityError("tekrarlanan timestamp bulundu"), "invalid_market_data"),
    (RuntimeError("secret internal detail"), "backtest_internal_error"),
])
def test_failure_code_exposes_only_stable_product_codes(error: Exception, expected: str) -> None:
    assert failure_code(error) == expected
    assert "secret" not in failure_code(error)


def test_acceptance_gates_require_cost_adjusted_quality() -> None:
    gates = acceptance_gates({
        "trades": 151,
        "net_pnl": 120.0,
        "expectancy": 2.8,
        "profit_factor": 1.35,
        "max_drawdown": 0.08,
        "accounting_error": 0.001,
        "risk_limit_violations": 0,
    })

    assert gates
    assert all(gates.values())


def test_acceptance_gates_reject_small_profitable_samples() -> None:
    gates = acceptance_gates({
        "trades": 149,
        "net_pnl": 120.0,
        "expectancy": 2.8,
        "profit_factor": 1.35,
        "max_drawdown": 0.08,
        "accounting_error": 0.001,
        "risk_limit_violations": 0,
    })

    assert gates["minimum_150_trades"] is False
    assert not all(gates.values())


def test_acceptance_gates_fail_closed_when_metrics_are_missing() -> None:
    assert not all(acceptance_gates({}).values())


def test_acceptance_gates_fail_closed_for_null_or_nan_metrics() -> None:
    null_metrics = acceptance_gates({"trades": 150, "profit_factor": None})
    nan_metrics = acceptance_gates({"trades": 150, "profit_factor": float("nan")})

    assert null_metrics["profit_factor_at_least_1_20"] is False
    assert nan_metrics["profit_factor_at_least_1_20"] is False


def test_acceptance_gates_reject_reported_risk_limit_violation() -> None:
    gates = acceptance_gates({
        "trades": 150,
        "net_pnl": 1.0,
        "expectancy": 0.1,
        "profit_factor": 1.2,
        "max_drawdown": 0.1,
        "accounting_error": 0.0,
        "risk_limit_violations": 1,
    })

    assert gates["zero_risk_violations"] is False


@pytest.mark.parametrize("value", [None, True, False, float("inf"), float("-inf"), float("nan"), "invalid"])
@pytest.mark.parametrize("metric,gate", [
    ("net_pnl", "positive_net_pnl"), ("expectancy", "positive_expectancy"),
    ("profit_factor", "profit_factor_at_least_1_20"),
    ("max_drawdown", "max_drawdown_at_most_10_percent"),
    ("accounting_error", "accounting_error_at_most_0_01"),
])
def test_acceptance_rejects_invalid_numeric_evidence(metric: str, gate: str, value: object) -> None:
    assert acceptance_gates({metric: value})[gate] is False


@pytest.mark.parametrize("value", [0.5, -0.5, -1, False, True, "0.5", float("inf"), None])
def test_fractional_negative_or_boolean_risk_counts_cannot_become_zero(value: object) -> None:
    assert acceptance_gates({"risk_limit_violations": value})["zero_risk_violations"] is False


def test_drawdown_must_be_nonnegative_and_trade_count_integral() -> None:
    assert acceptance_gates({"max_drawdown": -0.1})["max_drawdown_at_most_10_percent"] is False
    assert acceptance_gates({"trades": 150.5})["minimum_150_trades"] is False


@pytest.mark.parametrize("metric,value", [
    ("net_pnl", None), ("net_pnl", float("inf")), ("net_pnl", "invalid"),
    ("trades", 10.5), ("trades", None), ("accounting_error", False),
    ("accounting_error", None), ("risk_limit_violations", 0.5), ("risk_limit_violations", False),
])
def test_walk_forward_invalid_window_cannot_pass(metric: str, value: object) -> None:
    reports = [dict(trades=10, net_pnl=10.0, accounting_error=0.0, risk_limit_violations=0) for _ in range(4)]
    reports[0][metric] = value
    assert walk_forward_evidence(reports)["passed"] is False


def test_walk_forward_rejects_overflowed_positive_pnl_sum() -> None:
    reports = [dict(trades=10, net_pnl=1e308, accounting_error=0.0, risk_limit_violations=0) for _ in range(4)]
    assert walk_forward_evidence(reports)["passed"] is False


def test_walk_forward_evidence_accepts_distributed_reconciled_windows() -> None:
    evidence = walk_forward_evidence([
        {"trades": 10, "net_pnl": 10.0, "accounting_error": 0.0, "risk_limit_violations": 0},
        {"trades": 10, "net_pnl": 8.0, "accounting_error": 0.0, "risk_limit_violations": 0},
        {"trades": 10, "net_pnl": 7.0, "accounting_error": 0.0, "risk_limit_violations": 0},
        {"trades": 5, "net_pnl": -2.0, "accounting_error": 0.0, "risk_limit_violations": 0},
    ])

    assert evidence["available"] is True
    assert evidence["passed"] is True
    assert evidence["positive_ratio"] == 0.75
    assert evidence["total_trades"] == 35
    assert all(evidence["gates"].values())


def test_walk_forward_evidence_fails_closed_for_concentrated_or_missing_windows() -> None:
    concentrated = walk_forward_evidence([
        {"trades": 20, "net_pnl": 100.0, "accounting_error": 0.0, "risk_limit_violations": 0},
        {"trades": 10, "net_pnl": 1.0, "accounting_error": 0.0, "risk_limit_violations": 0},
        {"trades": 10, "net_pnl": 1.0, "accounting_error": 0.0, "risk_limit_violations": 0},
        {"trades": 10, "net_pnl": -1.0, "accounting_error": 0.0, "risk_limit_violations": 0},
    ])
    missing = walk_forward_evidence([])

    assert concentrated["passed"] is False
    assert concentrated["gates"]["walk_forward_period_contribution_at_most_60_percent"] is False
    assert missing["available"] is False
    assert missing["passed"] is False
    assert not all(missing["gates"].values())


def test_holdout_evidence_accepts_cost_adjusted_reconciled_sample() -> None:
    evidence = holdout_evidence({
        "trades": 24,
        "net_pnl": 18.0,
        "expectancy": 0.75,
        "profit_factor": 1.22,
        "max_drawdown": 0.07,
        "accounting_error": 0.001,
        "risk_limit_violations": 0,
    })

    assert evidence["available"] is True
    assert evidence["passed"] is True
    assert all(evidence["gates"].values())


@pytest.mark.parametrize(("metric", "value", "gate"), [
    ("trades", 19, "holdout_minimum_20_trades"),
    ("net_pnl", 0.0, "holdout_positive_net_pnl"),
    ("expectancy", float("nan"), "holdout_positive_expectancy"),
    ("profit_factor", 1.09, "holdout_profit_factor_at_least_1_10"),
    ("max_drawdown", -0.01, "holdout_max_drawdown_at_most_10_percent"),
    ("accounting_error", 0.02, "holdout_accounting_error_at_most_0_01"),
    ("risk_limit_violations", 1, "holdout_zero_risk_violations"),
])
def test_holdout_evidence_fails_closed_per_required_metric(metric: str, value: object, gate: str) -> None:
    report = {
        "trades": 24,
        "net_pnl": 18.0,
        "expectancy": 0.75,
        "profit_factor": 1.22,
        "max_drawdown": 0.07,
        "accounting_error": 0.001,
        "risk_limit_violations": 0,
    }
    report[metric] = value

    evidence = holdout_evidence(report)

    assert evidence["passed"] is False
    assert evidence["gates"][gate] is False


def test_holdout_evidence_is_unavailable_without_separate_run() -> None:
    evidence = holdout_evidence(None)

    assert evidence["available"] is False
    assert evidence["passed"] is False
    assert not any(evidence["gates"].values())


def test_stress_scenarios_are_seeded_adverse_and_do_not_mutate_version() -> None:
    config = StrategyConfig(taker_fee_rate=0.0005, spread_bps=2.0, slippage_bps=4.0)

    first = stress_scenario_configs(config, 8675309)
    repeated = stress_scenario_configs(config, 8675309)
    different = stress_scenario_configs(config, 42)

    assert first == repeated
    assert first[0][2] != different[0][2]
    assert first[0][1].taker_fee_rate > config.taker_fee_rate
    assert first[0][1].spread_bps > config.spread_bps
    assert first[0][1].slippage_bps > config.slippage_bps
    assert first[1][1].adx_threshold > config.adx_threshold
    assert first[2][1].stop_atr_multiplier > config.stop_atr_multiplier
    assert first[3][0] == "latency_partial_fill_stress"
    assert 1 <= first[3][3].entry_delay_bars <= 3
    assert 0.55 <= first[3][3].entry_fill_ratio <= 0.80
    assert first[3][2]["entry_delay_bars"] == first[3][3].entry_delay_bars
    assert first[3][2]["entry_fill_ratio"] == first[3][3].entry_fill_ratio
    assert config.taker_fee_rate == 0.0005


def test_stress_evidence_requires_same_holdout_and_positive_worst_case() -> None:
    evaluation_hash = "e" * 64
    scenarios = [
        {
            "name": name,
            "available": True,
            "evaluation_data_hash": evaluation_hash,
            "metrics": {"net_pnl": pnl, "max_drawdown": drawdown, "accounting_error": 0.0, "risk_limit_violations": 0},
        }
        for name, pnl, drawdown, overrides in (
            ("seeded_execution_cost_shock", 1.0, 0.14, {}),
            ("stricter_entry_thresholds", 2.0, 0.10, {}),
            ("wider_stop_sensitivity", 3.0, 0.08, {}),
            ("latency_partial_fill_stress", 1.5, 0.12, {"entry_delay_bars": 2, "entry_fill_ratio": 0.65}),
        )
    ]
    for scenario, (_name, _pnl, _drawdown, overrides) in zip(scenarios, (
        ("seeded_execution_cost_shock", 1.0, 0.14, {}),
        ("stricter_entry_thresholds", 2.0, 0.10, {}),
        ("wider_stop_sensitivity", 3.0, 0.08, {}),
        ("latency_partial_fill_stress", 1.5, 0.12, {"entry_delay_bars": 2, "entry_fill_ratio": 0.65}),
    ), strict=True):
        scenario["overrides"] = overrides

    passed = stress_evidence(scenarios, random_seed=42, expected_evaluation_data_hash=evaluation_hash)
    scenarios[0]["metrics"]["net_pnl"] = 0.0
    scenarios[1]["evaluation_data_hash"] = "f" * 64
    failed = stress_evidence(scenarios, random_seed=42, expected_evaluation_data_hash=evaluation_hash)

    assert passed["passed"] is True
    assert all(passed["gates"].values())
    assert failed["passed"] is False
    assert failed["gates"]["stress_same_evaluation_data"] is False
    assert failed["gates"]["stress_worst_case_net_pnl_positive"] is False


@pytest.mark.parametrize("bad_name", [None, True, ["seeded_execution_cost_shock"]])
def test_stress_evidence_fails_closed_for_malformed_scenario_name(bad_name: object) -> None:
    evaluation_hash = "e" * 64
    scenarios = [
        {
            "name": name,
            "available": True,
            "evaluation_data_hash": evaluation_hash,
            "metrics": {"net_pnl": 1.0, "max_drawdown": 0.1, "accounting_error": 0.0, "risk_limit_violations": 0},
        }
        for name in strategy_job.STRESS_SCENARIO_NAMES
    ]
    scenarios[0]["name"] = bad_name

    evidence = stress_evidence(scenarios, random_seed=42, expected_evaluation_data_hash=evaluation_hash)

    assert evidence["passed"] is False
    assert evidence["gates"]["stress_required_4_scenarios"] is False


@pytest.mark.parametrize("overrides", [
    {},
    {"entry_delay_bars": 0, "entry_fill_ratio": 0.65},
    {"entry_delay_bars": 2, "entry_fill_ratio": 0.90},
])
def test_stress_evidence_rejects_invalid_latency_assumptions(overrides: dict[str, object]) -> None:
    evaluation_hash = "e" * 64
    scenarios = [
        {
            "name": name,
            "available": True,
            "overrides": ({"entry_delay_bars": 2, "entry_fill_ratio": 0.65} if name == "latency_partial_fill_stress" else {}),
            "evaluation_data_hash": evaluation_hash,
            "metrics": {"net_pnl": 1.0, "max_drawdown": 0.1, "accounting_error": 0.0, "risk_limit_violations": 0},
        }
        for name in strategy_job.STRESS_SCENARIO_NAMES
    ]
    next(item for item in scenarios if item["name"] == "latency_partial_fill_stress")["overrides"] = overrides

    evidence = stress_evidence(scenarios, random_seed=42, expected_evaluation_data_hash=evaluation_hash)

    assert evidence["passed"] is False
    assert evidence["gates"]["stress_required_4_scenarios"] is False


@pytest.mark.parametrize("seed", [0, -1, True, 1.5, "42"])
def test_run_rejects_invalid_random_seed_before_market_access(tmp_path: Path, seed: object) -> None:
    with pytest.raises(ValueError, match="random seed pozitif tamsayı"):
        strategy_job.run(
            StrategyConfig(selected_instruments=("BTCUSDT",)),
            date(2025, 1, 1),
            date(2025, 2, 1),
            tmp_path,
            random_seed=seed,  # type: ignore[arg-type]
        )


def test_job_embeds_walk_forward_evidence_and_gates(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> None:
    timestamps = pd.date_range("2025-01-01", periods=320, freq="4h", tz="UTC")
    close = 100.0 + np.linspace(0.0, 4.0, len(timestamps))
    candles = pd.DataFrame({
        "timestamp": timestamps,
        "open": close,
        "high": close + 1.0,
        "low": close - 1.0,
        "close": close,
        "volume": np.full(len(timestamps), 100_000.0),
        "quote_volume": np.full(len(timestamps), 10_000_000.0),
    })

    class FakeProvider:
        def __init__(self, market_type: str) -> None:
            assert market_type == "spot"

        def fetch_historical_klines(self, symbol: str, **_kwargs: object) -> pd.DataFrame:
            return candles.copy()

        def fetch_historical_funding(self, _symbol: str, **_kwargs: object) -> pd.DataFrame:
            return pd.DataFrame(columns=["timestamp", "funding_rate"])

    monkeypatch.setattr(strategy_job, "MarketDataProvider", FakeProvider)
    result = strategy_job.run(
        StrategyConfig(
            market_type="spot",
            benchmark_symbol="BTCUSDT",
            selected_instruments=("ETHUSDT",),
            allowed_directions=("LONG",),
            warmup_bars=20,
            min_quote_volume=1.0,
        ),
        date(2025, 1, 1),
        date(2025, 2, 23),
        tmp_path,
        random_seed=8675309,
    )

    evidence = result["metrics"]["walk_forward"]
    assert evidence["available"] is True
    assert evidence["window_count"] == 4
    assert len(evidence["windows"]) == 4
    assert set(evidence["gates"]).issubset(result["gates"])
    holdout = result["metrics"]["holdout"]
    assert holdout["available"] is True
    assert holdout["evaluation_bars"] >= 40
    assert holdout["start"] > str(timestamps[20])
    assert evidence["windows"][-1]["end"] < holdout["start"]
    assert set(holdout["gates"]).issubset(result["gates"])
    assert len(holdout["context_data_hash"]) == 64
    assert len(holdout["evaluation_data_hash"]) == 64
    assert result["holdout_trade_ledger_hash"] == holdout["trade_ledger_hash"]
    assert result["holdout_signal_ledger_hash"] == holdout["signal_ledger_hash"]
    assert result["random_seed"] == 8675309
    stress = result["metrics"]["stress"]
    assert stress["available"] is True
    assert stress["random_seed"] == 8675309
    assert stress["scenario_count"] == 4
    assert {scenario["name"] for scenario in stress["scenarios"]} == {
        "seeded_execution_cost_shock", "stricter_entry_thresholds", "wider_stop_sensitivity",
        "latency_partial_fill_stress",
    }
    latency = next(scenario for scenario in stress["scenarios"] if scenario["name"] == "latency_partial_fill_stress")
    assert 1 <= latency["overrides"]["entry_delay_bars"] <= 3
    assert 0.55 <= latency["overrides"]["entry_fill_ratio"] <= 0.80
    assert all(scenario["evaluation_data_hash"] == holdout["evaluation_data_hash"] for scenario in stress["scenarios"])
    assert set(stress["gates"]).issubset(result["gates"])
    assert (tmp_path / "holdout-trades.csv").is_file()
    assert (tmp_path / "holdout-equity.csv").is_file()
    assert (tmp_path / "holdout-signals.csv").is_file()
    assert (tmp_path / "result.json").is_file()
