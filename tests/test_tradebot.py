from __future__ import annotations

import unittest

import numpy as np
import pandas as pd

from TradeBot import StrategyCandidateEvaluation, evaluate_acceptance, rank_strategy_candidates, run_walk_forward
from alpheon_core import StrategyConfig


def passing_report() -> dict[str, float | int]:
    return {
        "net_pnl": 100.0,
        "portfolio_net_pnl": 98.0,
        "expectancy": 1.0,
        "max_drawdown": 0.05,
        "trades": 120,
        "profit_factor": 1.5,
        "accounting_error": 0.0,
        "risk_limit_violations": 0,
        "max_symbol_contribution": 0.40,
    }


class AcceptanceTests(unittest.TestCase):
    def candidate(
        self,
        name: str,
        *,
        pnl: float,
        drawdown: float,
        accepted: bool = True,
    ) -> StrategyCandidateEvaluation:
        report = passing_report()
        report["portfolio_net_pnl"] = pnl
        report["max_drawdown"] = drawdown
        if not accepted:
            report["risk_limit_violations"] = 1
        return StrategyCandidateEvaluation(
            name=name,
            config=StrategyConfig(),
            base_report=report,
            walk_forward=[{"net_pnl": 25.0}, {"net_pnl": 20.0}, {"net_pnl": 15.0}, {"net_pnl": -2.0}],
            moderate_stress={"portfolio_net_pnl": 25.0, "profit_factor": 1.3},
            noise_pnls=[5.0, 2.0, -1.0, 3.0],
            days_back=1095,
        )

    def test_candidate_selection_rejects_high_profit_risk_violation(self) -> None:
        ranked = rank_strategy_candidates(
            [
                self.candidate("unsafe", pnl=500.0, drawdown=0.04, accepted=False),
                self.candidate("safe", pnl=100.0, drawdown=0.04),
            ]
        )
        self.assertEqual([candidate.name for candidate in ranked], ["safe"])

    def test_candidate_selection_prefers_return_per_drawdown(self) -> None:
        ranked = rank_strategy_candidates(
            [
                self.candidate("high-raw", pnl=180.0, drawdown=0.09),
                self.candidate("efficient", pnl=140.0, drawdown=0.04),
            ]
        )
        self.assertEqual(ranked[0].name, "efficient")

    def test_walk_forward_windows_are_independent_and_reconciled(self) -> None:
        timestamps = pd.date_range("2025-01-01", periods=120, freq="4h", tz="UTC")
        close = 100.0 + np.linspace(0.0, 2.0, len(timestamps))
        frame = pd.DataFrame(
            {
                "timestamp": timestamps,
                "open": close,
                "high": close + 1.0,
                "low": close - 1.0,
                "close": close,
                "volume": np.full(len(timestamps), 100_000.0),
            }
        )
        config = StrategyConfig(warmup_bars=20, min_quote_volume=1.0)
        reports = run_walk_forward({"ETHUSDT": frame}, frame, {}, config, windows=2)
        self.assertEqual(len(reports), 2)
        for report in reports:
            self.assertEqual(report["final_equity"], config.initial_capital)
            self.assertAlmostEqual(report["accounting_error"], 0.0, places=8)

    def test_complete_acceptance_gate_passes(self) -> None:
        walk_forward = [
            {"net_pnl": 25.0},
            {"net_pnl": 20.0},
            {"net_pnl": 15.0},
            {"net_pnl": -2.0},
        ]
        moderate = {"portfolio_net_pnl": 25.0, "profit_factor": 1.3}
        checks = evaluate_acceptance(
            passing_report(),
            walk_forward,
            moderate,
            [5.0, 2.0, -1.0, 3.0],
            StrategyConfig(),
            1095,
        )
        self.assertTrue(all(passed for passed, _detail in checks.values()), checks)

    def test_acceptance_details_use_configured_settlement_asset(self) -> None:
        config = StrategyConfig(
            market_type="spot",
            quote_asset="TRY",
            settlement_asset="TRY",
            benchmark_symbol="BTCTRY",
            selected_instruments=("ETHTRY",),
            allowed_directions=("LONG",),
        )
        checks = evaluate_acceptance(
            passing_report(),
            [{"net_pnl": 25.0}, {"net_pnl": 20.0}, {"net_pnl": 15.0}, {"net_pnl": -2.0}],
            {"portfolio_net_pnl": 25.0, "profit_factor": 1.3},
            [5.0, 2.0, -1.0, 3.0],
            config,
            1095,
        )

        self.assertEqual(checks["Kapanmış işlem net PnL pozitif"][1], "+100.00 TRY")
        self.assertEqual(checks["Portföy MTM PnL pozitif"][1], "+98.00 TRY")

    def test_gate_rejects_unreconciled_or_fragile_result(self) -> None:
        report = passing_report()
        report["accounting_error"] = 4.0
        checks = evaluate_acceptance(
            report,
            [{"net_pnl": 10.0}, {"net_pnl": -5.0}, {"net_pnl": -2.0}],
            {"portfolio_net_pnl": -1.0, "profit_factor": 0.9},
            [-1.0, -2.0],
            StrategyConfig(),
            365,
        )
        self.assertFalse(all(passed for passed, _detail in checks.values()))
        self.assertFalse(checks["Muhasebe uzlaşma farkı <= 0.01"][0])
        self.assertFalse(checks["Orta maliyet stresinde pozitif ve PF >= 1.20"][0])


if __name__ == "__main__":
    unittest.main()
