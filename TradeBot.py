"""Historical futures backtest and robustness runner for Alpheon.

This file is intentionally a thin runner. Trading rules live in
``alpheon_core.py`` so the historical and paper-trading paths cannot silently
drift apart.
"""

from __future__ import annotations

import argparse
import logging
import math
import sys
from dataclasses import dataclass, replace
from typing import Any, Mapping

import numpy as np
import pandas as pd

from alpheon_core import (
    CORE_PORTFOLIO,
    HISTORICAL_CONTRACT_ARCHIVE,
    BacktestRunner,
    DataQualityError,
    MarketDataProvider,
    StrategyConfig,
    calculate_indicators,
    calculate_report,
    report_to_text,
)


LOGGER = logging.getLogger(__name__)
DEFAULT_CONFIG = StrategyConfig()


def fetch_4h_klines(symbol: str, days_back: int = 1095) -> pd.DataFrame:
    """Compatibility wrapper around the futures data provider."""

    return MarketDataProvider().fetch_historical_klines(symbol, days_back=days_back, interval="4h")


def calculate_metrics(df: pd.DataFrame, adx_period: int = 14) -> pd.DataFrame:
    """Compatibility wrapper used by older notebooks/scripts."""

    config = replace(DEFAULT_CONFIG, adx_period=adx_period)
    return calculate_indicators(df, config)


def simulate_strategy(
    data_map: Mapping[str, pd.DataFrame],
    btc_df: pd.DataFrame,
    adx_th: float = 22,
    ker_th: float = 0.28,
    trail_mult: float = 2.2,
    risk_mult: float = 1.5,
    gap_slip_pct: float = 0.0,
) -> pd.DataFrame:
    """Run the shared portfolio simulator and return the closed trade ledger."""

    config = replace(
        DEFAULT_CONFIG,
        adx_threshold=adx_th,
        efficiency_threshold=ker_th,
        trailing_atr_multiplier=trail_mult,
        stop_atr_multiplier=risk_mult,
        gap_slippage_pct=gap_slip_pct,
    )
    state, _equity = BacktestRunner(config).run(data_map, btc_df)
    return pd.DataFrame(state.closed_trades)


def _load_market_data(
    provider: MarketDataProvider,
    days_back: int,
    interval: str = "4h",
    regime_interval: str | None = None,
    dynamic_universe: bool = False,
) -> tuple[pd.DataFrame, dict[str, pd.DataFrame], dict[str, pd.DataFrame]]:
    regime_interval = regime_interval or interval
    print(f"BTCUSDT için {days_back} günlük {regime_interval} rejim verisi indiriliyor...")
    btc = provider.fetch_historical_klines("BTCUSDT", days_back=days_back, interval=regime_interval)
    assets: dict[str, pd.DataFrame] = {}
    funding: dict[str, pd.DataFrame] = {}
    archive = HISTORICAL_CONTRACT_ARCHIVE if dynamic_universe else CORE_PORTFOLIO
    for symbol in archive:
        print(f"{symbol:<10} verisi indiriliyor...")
        try:
            asset = provider.fetch_historical_klines(symbol, days_back=days_back, interval=interval)
            funding_frame = provider.fetch_historical_funding(symbol, days_back=days_back)
        except DataQualityError as error:
            if dynamic_universe:
                LOGGER.warning("%s tarihsel arşivden atlandı: %s", symbol, error)
                continue
            raise
        if funding_frame.empty:
            if dynamic_universe:
                LOGGER.warning("%s funding verisi boş; tarihsel arşivden atlandı", symbol)
                continue
            raise DataQualityError(f"{symbol} funding verisi boş; futures sonucu güvenilir değil")
        assets[symbol] = asset
        funding[symbol] = funding_frame
    if len(assets) < min(8, len(archive)):
        raise DataQualityError(f"tarihsel coin arşivi yetersiz: {len(assets)}")
    return btc, assets, funding


def _run(
    data: Mapping[str, pd.DataFrame],
    btc: pd.DataFrame,
    funding: Mapping[str, pd.DataFrame],
    config: StrategyConfig,
) -> tuple[dict[str, Any], pd.DataFrame, pd.DataFrame]:
    state, equity = BacktestRunner(config).run(data, btc, funding_frames=funding)
    return calculate_report(state, equity, config), pd.DataFrame(state.closed_trades), equity


def _print_report(label: str, report: Mapping[str, Any]) -> None:
    print(f"{label:<34} | {report_to_text(report)}")


def run_walk_forward(
    data: Mapping[str, pd.DataFrame],
    btc: pd.DataFrame,
    funding: Mapping[str, pd.DataFrame],
    config: StrategyConfig,
    *,
    windows: int = 4,
    progress: bool = False,
) -> list[dict[str, Any]]:
    """Evaluate independent sequential OOS windows with preceding warm-up data."""

    timestamps = sorted(set().union(*(set(frame["timestamp"]) for frame in data.values())))
    if len(timestamps) < config.warmup_bars + windows * 40:
        return []
    test_size = max(40, (len(timestamps) - config.warmup_bars) // windows)
    results: list[dict[str, Any]] = []
    for window in range(windows):
        if progress:
            print(f"Walk-forward pencere {window + 1}/{windows} hesaplanıyor...", flush=True)
        test_start_index = config.warmup_bars + window * test_size
        test_end_index = len(timestamps) if window == windows - 1 else min(len(timestamps), test_start_index + test_size)
        if test_start_index >= len(timestamps) or test_end_index <= test_start_index:
            continue
        context_start_index = max(0, test_start_index - config.warmup_bars)
        context_start = timestamps[context_start_index]
        test_start = timestamps[test_start_index]
        test_end = timestamps[test_end_index - 1]

        window_data = {
            symbol: frame[(frame["timestamp"] >= context_start) & (frame["timestamp"] <= test_end)].copy()
            for symbol, frame in data.items()
        }
        window_btc = btc[(btc["timestamp"] >= context_start) & (btc["timestamp"] <= test_end)].copy()
        window_funding = {
            symbol: frame[(frame["timestamp"] >= context_start) & (frame["timestamp"] <= test_end)].copy()
            for symbol, frame in funding.items()
        }
        state, equity = BacktestRunner(config).run(
            window_data,
            window_btc,
            funding_frames=window_funding,
            trade_start_at=test_start,
        )
        window_report = calculate_report(state, equity, config)
        window_report["window"] = window + 1
        window_report["start"] = str(test_start)
        window_report["end"] = str(test_end)
        results.append(window_report)
    return results


def evaluate_acceptance(
    base_report: Mapping[str, Any],
    walk_forward: list[Mapping[str, Any]],
    moderate_stress: Mapping[str, Any],
    noise_pnls: list[float],
    config: StrategyConfig,
    days_back: int,
) -> dict[str, tuple[bool, str]]:
    """Evaluate every automated backtest gate declared in the project plan."""

    profit_factor = base_report.get("profit_factor")
    moderate_pf = moderate_stress.get("profit_factor")
    positive_windows = sum(float(report.get("net_pnl", 0.0)) > 0 for report in walk_forward)
    positive_window_ratio = positive_windows / len(walk_forward) if walk_forward else 0.0
    positive_window_pnls = [max(0.0, float(report.get("net_pnl", 0.0))) for report in walk_forward]
    total_positive_window_pnl = sum(positive_window_pnls)
    max_period_contribution = (
        max(positive_window_pnls) / total_positive_window_pnl if total_positive_window_pnl > 0 else math.inf
    )
    positive_noise_ratio = sum(value > 0 for value in noise_pnls) / len(noise_pnls) if noise_pnls else 0.0
    symbol_contribution = base_report.get("max_symbol_contribution")

    minimum_trades = 150 if config.dynamic_universe else 100
    minimum_positive_ratio = 0.75 if config.dynamic_universe else (2 / 3)
    return {
        "En az 3 yıllık veri": (days_back >= 1095, f"{days_back} gün"),
        "Kapanmış işlem net PnL pozitif": (
            float(base_report.get("net_pnl", 0.0)) > 0,
            f"{float(base_report.get('net_pnl', 0.0)):+.2f} {config.settlement_asset}",
        ),
        "Portföy MTM PnL pozitif": (
            float(base_report.get("portfolio_net_pnl", 0.0)) > 0,
            f"{float(base_report.get('portfolio_net_pnl', 0.0)):+.2f} {config.settlement_asset}",
        ),
        "Profit factor >= 1.20": (
            profit_factor is not None and float(profit_factor) >= 1.20,
            "N/A" if profit_factor is None else f"{float(profit_factor):.2f}",
        ),
        "Expectancy pozitif": (
            float(base_report.get("expectancy", 0.0)) > 0,
            f"{float(base_report.get('expectancy', 0.0)):+.2f}",
        ),
        "Maksimum drawdown <= %10": (
            float(base_report.get("max_drawdown", 1.0)) <= config.max_drawdown,
            f"%{float(base_report.get('max_drawdown', 0.0)) * 100:.2f}",
        ),
        f"En az {minimum_trades} kapanmış işlem": (
            int(base_report.get("trades", 0)) >= minimum_trades,
            str(int(base_report.get("trades", 0))),
        ),
        "Muhasebe uzlaşma farkı <= 0.01": (
            abs(float(base_report.get("accounting_error", math.inf))) <= 0.01,
            f"{float(base_report.get('accounting_error', math.inf)):+.6f}",
        ),
        "Risk limiti ihlali yok": (
            int(base_report.get("risk_limit_violations", 1)) == 0,
            str(int(base_report.get("risk_limit_violations", 0))),
        ),
        "Tek sembol katkısı <= %50": (
            symbol_contribution is not None and float(symbol_contribution) <= 0.50,
            "N/A" if symbol_contribution is None else f"%{float(symbol_contribution) * 100:.1f}",
        ),
        f"Walk-forward pencerelerinin >= %{minimum_positive_ratio * 100:.0f}'i pozitif": (
            bool(walk_forward) and positive_window_ratio >= minimum_positive_ratio,
            f"{positive_windows}/{len(walk_forward)}",
        ),
        "Tek piyasa dönemi katkısı <= %50": (
            bool(walk_forward) and max_period_contribution <= 0.50,
            "N/A" if not walk_forward else f"%{max_period_contribution * 100:.1f}",
        ),
        "Orta maliyet stresinde pozitif ve PF >= 1.20": (
            float(moderate_stress.get("portfolio_net_pnl", 0.0)) > 0
            and moderate_pf is not None
            and float(moderate_pf) >= 1.20,
            f"MTM {float(moderate_stress.get('portfolio_net_pnl', 0.0)):+.2f}, PF "
            + ("N/A" if moderate_pf is None else f"{float(moderate_pf):.2f}"),
        ),
        "Fiyat gürültüsü evrenlerinin >= %50'si pozitif": (
            bool(noise_pnls) and positive_noise_ratio >= 0.50,
            f"%{positive_noise_ratio * 100:.1f}",
        ),
    }


@dataclass(frozen=True)
class StrategyCandidateEvaluation:
    """One fully costed and robustness-checked strategy candidate."""

    name: str
    config: StrategyConfig
    base_report: Mapping[str, Any]
    walk_forward: list[Mapping[str, Any]]
    moderate_stress: Mapping[str, Any]
    noise_pnls: list[float]
    days_back: int

    @property
    def checks(self) -> dict[str, tuple[bool, str]]:
        return evaluate_acceptance(
            self.base_report,
            self.walk_forward,
            self.moderate_stress,
            self.noise_pnls,
            self.config,
            self.days_back,
        )

    @property
    def accepted(self) -> bool:
        return all(passed for passed, _detail in self.checks.values())

    @property
    def objective(self) -> tuple[float, float, float, float]:
        """Rank return efficiency first, then absolute return and quality."""

        pnl = float(self.base_report.get("portfolio_net_pnl", -math.inf))
        return_ratio = pnl / self.config.initial_capital
        drawdown = max(float(self.base_report.get("max_drawdown", math.inf)), 0.0025)
        profit_factor = self.base_report.get("profit_factor")
        pf = float(profit_factor) if profit_factor is not None else -math.inf
        return (return_ratio / drawdown, return_ratio, pf, -drawdown)


def rank_strategy_candidates(
    candidates: list[StrategyCandidateEvaluation],
) -> list[StrategyCandidateEvaluation]:
    """Return only accepted candidates, best risk-adjusted candidate first."""

    return sorted((candidate for candidate in candidates if candidate.accepted), key=lambda item: item.objective, reverse=True)


def run_advanced_stress_suite(
    days_back: int = 1095,
    seed: int = 42,
    timeframe: str = "1h",
    regime_timeframe: str = "4h",
) -> int:
    print("\n" + "=" * 110)
    print("ALPHEON LONG/SHORT PERPETUAL FUTURES PAPER-BACKTEST VE SAĞLAMLIK SUITI")
    print("=" * 110)
    provider = MarketDataProvider()
    try:
        btc, data, funding = _load_market_data(
            provider, days_back, timeframe, regime_timeframe, dynamic_universe=True
        )
    except Exception as error:
        print(f"Veri yükleme başarısız; sonuç üretilmedi: {error}")
        return 2

    try:
        base = StrategyConfig.paper_candidate(
            timeframe=timeframe,
            signal_timeframe=timeframe,
            regime_timeframe=regime_timeframe,
        )
    except ValueError as error:
        print(f"Geçersiz strateji zaman aralığı: {error}")
        return 2
    print("\nBASELINE")
    try:
        base_report, _base_trades, _base_equity = _run(data, btc, funding, base)
        _print_report("Base 1x long/short", base_report)
    except Exception as error:
        print(f"Baseline backtest başarısız: {error}")
        return 2

    print("\n4H KONTROL GRUBU")
    try:
        control_btc, control_data, control_funding = _load_market_data(
            provider, days_back, "4h", "4h", dynamic_universe=True
        )
        control_config = StrategyConfig.paper_candidate(
            timeframe="4h", signal_timeframe="4h", regime_timeframe="4h"
        )
        control_report, _control_trades, _control_equity = _run(
            control_data, control_btc, control_funding, control_config
        )
        _print_report("4H point-in-time kontrol", control_report)
    except Exception as error:
        print(f"4H kontrol grubu başarısız: {error}")
        return 2

    print("\nYÖN BAZLI SONUÇLAR")
    for direction in ("LONG", "SHORT"):
        direction_config = replace(base, allowed_directions=(direction,))
        direction_report, _, _ = _run(data, btc, funding, direction_config)
        _print_report(f"{direction}-only", direction_report)

    print("\nPARAMETRE DUYARLILIK MATRİSİ")
    print("Not: Bu sonuçlar parametre seçmek için değil, performans platosu aramak için kullanılır.")
    parameter_sets = [
        (18, 1.8, 1.3),
        (18, 2.2, 1.5),
        (22, 2.0, 1.5),
        (22, 2.2, 1.5),
        (22, 2.5, 1.5),
        (25, 2.2, 1.5),
        (25, 2.4, 1.7),
    ]
    for adx, trail, stop in parameter_sets:
        config = replace(base, adx_threshold=adx, trailing_atr_multiplier=trail, stop_atr_multiplier=stop)
        report, _, _ = _run(data, btc, funding, config)
        _print_report(f"ADX {adx} / trail {trail} / stop {stop}", report)

    print("\nMALİYET VE GAP STRESİ")
    stress_reports: dict[str, dict[str, Any]] = {}
    for stress_name, fee_multiplier, slippage_bps, gap in (
        ("base", 1.0, 5.0, 0.0),
        ("moderate", 1.5, 10.0, 0.0025),
        ("high", 2.0, 25.0, 0.005),
        ("extreme", 2.0, 50.0, 0.015),
    ):
        config = replace(
            base,
            taker_fee_rate=base.taker_fee_rate * fee_multiplier,
            slippage_bps=slippage_bps,
            gap_slippage_pct=gap,
        )
        report, _, _ = _run(data, btc, funding, config)
        stress_reports[stress_name] = report
        _print_report(f"Fee x{fee_multiplier} / slip {slippage_bps} / gap {gap:.2%}", report)

    print("\nFİYAT GÜRÜLTÜSÜ")
    rng = np.random.default_rng(seed)
    noise_pnls: list[float] = []
    for universe in range(20):
        noisy_assets: dict[str, pd.DataFrame] = {}
        for symbol, original in data.items():
            noisy = original.copy()
            multiplier = rng.normal(1.0, 0.002, size=len(noisy))
            for column in ("open", "high", "low", "close"):
                noisy[column] = noisy[column] * multiplier
            noisy_assets[symbol] = noisy
        noisy_btc = btc.copy()
        multiplier = rng.normal(1.0, 0.002, size=len(noisy_btc))
        for column in ("open", "high", "low", "close"):
            noisy_btc[column] = noisy_btc[column] * multiplier
        report, _, _ = _run(noisy_assets, noisy_btc, funding, base)
        noise_pnls.append(float(report["portfolio_net_pnl"]))
        if (universe + 1) % 5 == 0:
            print(f"Noise evreni {universe + 1}/20 tamamlandı", flush=True)
    if noise_pnls:
        print(
            f"20 evren | ortalama {np.mean(noise_pnls):+.2f} | en kötü {np.min(noise_pnls):+.2f} | "
            f"en iyi {np.max(noise_pnls):+.2f} | pozitif {np.mean(np.array(noise_pnls) > 0) * 100:.1f}%"
        )
    else:
        print("İşlem oluşmadı; noise sonucu N/A")

    print("\nWALK-FORWARD")
    walk_forward = run_walk_forward(data, btc, funding, base, progress=True)
    if not walk_forward:
        print("Yeterli veri yok; walk-forward sonucu N/A")
    else:
        for report in walk_forward:
            _print_report(f"Pencere {report['window']}", report)

    print("\nKABUL KONTROLÜ")
    checks = evaluate_acceptance(
        base_report,
        walk_forward,
        stress_reports["moderate"],
        noise_pnls,
        base,
        days_back,
    )
    candidate_dd = max(float(base_report.get("max_drawdown", 0.0)), 1e-9)
    control_dd = max(float(control_report.get("max_drawdown", 0.0)), 1e-9)
    candidate_efficiency = float(base_report.get("portfolio_net_pnl", 0.0)) / candidate_dd
    control_efficiency = float(control_report.get("portfolio_net_pnl", 0.0)) / control_dd
    checks["1H+4H işlem sayısı 4H kontrolden yüksek"] = (
        int(base_report.get("trades", 0)) > int(control_report.get("trades", 0)),
        f"{int(base_report.get('trades', 0))} / {int(control_report.get('trades', 0))}",
    )
    checks["Risk-düzeltilmiş sonuç 4H kontrolün en az %90'ı"] = (
        candidate_efficiency >= control_efficiency * 0.90,
        f"{candidate_efficiency:.2f} / {control_efficiency:.2f}",
    )
    for label, (passed, detail) in checks.items():
        print(f"{'GEÇTİ' if passed else 'KALDI':<6} | {label:<48} | {detail}")
    acceptance = all(passed for passed, _detail in checks.values())
    print("PAPER ADAYI" if acceptance else "HENÜZ KABUL EDİLMEDİ")
    print("=" * 110 + "\n")
    return 0 if acceptance else 1


def _noise_test_pnls(
    data: Mapping[str, pd.DataFrame],
    btc: pd.DataFrame,
    funding: Mapping[str, pd.DataFrame],
    config: StrategyConfig,
    *,
    seed: int,
    universes: int = 20,
) -> list[float]:
    rng = np.random.default_rng(seed)
    results: list[float] = []
    for _universe in range(universes):
        noisy_assets: dict[str, pd.DataFrame] = {}
        for symbol, original in data.items():
            noisy = original.copy()
            multiplier = rng.normal(1.0, 0.002, size=len(noisy))
            for column in ("open", "high", "low", "close"):
                noisy[column] = noisy[column] * multiplier
            noisy_assets[symbol] = noisy
        noisy_btc = btc.copy()
        multiplier = rng.normal(1.0, 0.002, size=len(noisy_btc))
        for column in ("open", "high", "low", "close"):
            noisy_btc[column] = noisy_btc[column] * multiplier
        report, _, _ = _run(noisy_assets, noisy_btc, funding, config)
        results.append(float(report["portfolio_net_pnl"]))
    return results


def _evaluate_strategy_candidate(
    name: str,
    data: Mapping[str, pd.DataFrame],
    btc: pd.DataFrame,
    funding: Mapping[str, pd.DataFrame],
    config: StrategyConfig,
    *,
    days_back: int,
    seed: int,
) -> StrategyCandidateEvaluation:
    base_report, _, _ = _run(data, btc, funding, config)
    moderate_config = replace(
        config,
        taker_fee_rate=config.taker_fee_rate * 1.5,
        slippage_bps=10.0,
        gap_slippage_pct=0.0025,
    )
    moderate_report, _, _ = _run(data, btc, funding, moderate_config)
    return StrategyCandidateEvaluation(
        name=name,
        config=config,
        base_report=base_report,
        walk_forward=run_walk_forward(data, btc, funding, config, progress=False),
        moderate_stress=moderate_report,
        noise_pnls=_noise_test_pnls(data, btc, funding, config, seed=seed),
        days_back=days_back,
    )


def run_strategy_selection(timeframes: tuple[str, ...], days_back: int = 1095, seed: int = 42) -> int:
    """Fully test candidates and select only among those passing every gate."""

    parameter_sets = (
        ("baseline", 22.0, 2.2, 1.5),
        ("balanced", 22.0, 2.0, 1.5),
        ("selective", 25.0, 2.2, 1.5),
        ("defensive", 25.0, 2.4, 1.7),
    )
    evaluations: list[StrategyCandidateEvaluation] = []
    provider = MarketDataProvider()
    for timeframe in timeframes:
        try:
            base = StrategyConfig.paper_candidate(
                timeframe=timeframe,
                signal_timeframe=timeframe,
                regime_timeframe="4h",
            )
            btc, data, funding = _load_market_data(
                provider, days_back, timeframe, "4h", dynamic_universe=True
            )
        except Exception as error:
            print(f"{timeframe} aday verisi yüklenemedi: {error}")
            return 2
        for label, adx, trail, stop in parameter_sets:
            config = replace(
                base,
                adx_threshold=adx,
                trailing_atr_multiplier=trail,
                stop_atr_multiplier=stop,
            )
            name = f"{timeframe}/{label}"
            print(f"{name} tam kabul kapılarıyla değerlendiriliyor...", flush=True)
            evaluation = _evaluate_strategy_candidate(
                name,
                data,
                btc,
                funding,
                config,
                days_back=days_back,
                seed=seed,
            )
            evaluations.append(evaluation)
            failed = [label for label, (passed, _detail) in evaluation.checks.items() if not passed]
            status = "KABUL" if not failed else f"RED ({len(failed)} kapı)"
            _print_report(f"{name} | {status}", evaluation.base_report)

    ranked = rank_strategy_candidates(evaluations)
    print("\nRİSK KISITLI STRATEJİ SEÇİMİ")
    if not ranked:
        print("Hiçbir aday bütün kapıları geçmedi; paper bot profili değiştirilmedi.")
        return 1
    for index, candidate in enumerate(ranked, start=1):
        print(
            f"{index}. {candidate.name} | getiri/DD={candidate.objective[0]:.3f} | "
            f"PnL={float(candidate.base_report['portfolio_net_pnl']):+.2f} | "
            f"DD=%{float(candidate.base_report['max_drawdown']) * 100:.2f}"
        )
    winner = ranked[0]
    print(
        "SEÇİLEN PAPER ADAYI | "
        f"timeframe={winner.config.timeframe} adx={winner.config.adx_threshold:g} "
        f"trail={winner.config.trailing_atr_multiplier:g} stop={winner.config.stop_atr_multiplier:g}"
    )
    return 0


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace", line_buffering=True)
    parser = argparse.ArgumentParser(description="Alpheon long/short futures backtest ve stres suite")
    parser.add_argument("--days", type=int, default=1095, help="İndirilecek kapanmış veri süresi")
    parser.add_argument("--seed", type=int, default=42, help="Noise test seed")
    parser.add_argument("--timeframe", default="1h", help="Giriş sinyali mum aralığı (varsayılan: 1h)")
    parser.add_argument("--regime-timeframe", default="4h", help="BTC rejim mum aralığı (varsayılan: 4h)")
    parser.add_argument(
        "--select-timeframes",
        default=None,
        help="Tam kapılarla karşılaştırılacak aralıklar (ör. 1h,4h); uzun sürebilir",
    )
    args = parser.parse_args()
    if args.select_timeframes:
        timeframes = tuple(dict.fromkeys(item.strip() for item in args.select_timeframes.split(",") if item.strip()))
        if not timeframes:
            parser.error("--select-timeframes en az bir aralık içermeli")
        raise SystemExit(run_strategy_selection(timeframes, days_back=args.days, seed=args.seed))
    raise SystemExit(
        run_advanced_stress_suite(
            days_back=args.days,
            seed=args.seed,
            timeframe=args.timeframe,
            regime_timeframe=args.regime_timeframe,
        )
    )


if __name__ == "__main__":
    main()
