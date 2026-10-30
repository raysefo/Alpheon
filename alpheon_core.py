"""Shared long/short futures paper-trading and backtest engine.

The project deliberately keeps the historical runner and the live paper runner
on the same signal, risk, execution and accounting code.  No real order API is
used here; the market-data client is read-only.
"""

from __future__ import annotations

import json
import logging
import math
import re
import sqlite3
import time
import uuid
from contextlib import contextmanager
from dataclasses import asdict, dataclass, field, replace
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Iterable, Literal, Mapping, Protocol, Sequence

import numpy as np
import pandas as pd
import requests


LOGGER = logging.getLogger(__name__)

Direction = Literal["LONG", "SHORT"]
Side = Literal["BUY", "SELL"]

CORE_PORTFOLIO = (
    "ETHUSDT",
    "SOLUSDT",
    "BNBUSDT",
    "XRPUSDT",
    "DOGEUSDT",
    "SUIUSDT",
    "NEARUSDT",
    "INJUSDT",
)

# Broad contract archive used by point-in-time replay. Daily membership is
# still selected from trailing volume; this list is only the raw data archive,
# not a claim that every contract was eligible on every date.
HISTORICAL_CONTRACT_ARCHIVE = (
    "ETHUSDT", "SOLUSDT", "BNBUSDT", "XRPUSDT", "DOGEUSDT", "SUIUSDT", "NEARUSDT", "INJUSDT",
    "ADAUSDT", "AVAXUSDT", "LINKUSDT", "DOTUSDT", "LTCUSDT", "BCHUSDT", "ATOMUSDT", "TRXUSDT",
    "ETCUSDT", "FILUSDT", "APTUSDT", "ARUSDT", "OPUSDT", "ARBUSDT", "SEIUSDT", "TONUSDT",
    "UNIUSDT", "AAVEUSDT", "MKRUSDT", "RUNEUSDT", "FTMUSDT", "EOSUSDT",
)

KLINE_COLUMNS = (
    "timestamp",
    "open",
    "high",
    "low",
    "close",
    "volume",
    "close_time",
    "quote_volume",
    "trades",
    "taker_buy_base_volume",
    "taker_buy_quote_volume",
    "ignore",
)


class DataQualityError(ValueError):
    """Raised when a candle/funding series cannot safely drive a decision."""


class RiskLimitError(ValueError):
    """Raised when an order would violate a portfolio risk rule."""


_FIXED_BINANCE_INTERVAL = re.compile(r"^(?P<amount>[1-9][0-9]*)(?P<unit>[mhdw])$")
_SUPPORTED_FIXED_BINANCE_INTERVALS = {
    "1m", "3m", "5m", "15m", "30m", "1h", "2h", "4h", "6h", "8h", "12h", "1d", "3d", "1w"
}


def interval_to_timedelta(interval: str) -> pd.Timedelta:
    """Convert a fixed Binance kline interval to a precise duration."""

    normalized = str(interval).strip()
    match = _FIXED_BINANCE_INTERVAL.fullmatch(normalized)
    if match is None or normalized not in _SUPPORTED_FIXED_BINANCE_INTERVALS:
        raise ValueError(f"desteklenmeyen veya sabit olmayan mum aralığı: {interval}")
    amount = int(match.group("amount"))
    unit = match.group("unit")
    unit_map = {"m": "minutes", "h": "hours", "d": "days", "w": "weeks"}
    return pd.Timedelta(**{unit_map[unit]: amount})


@dataclass(frozen=True)
class StrategyConfig:
    initial_capital: float = 1_000.0
    market_type: Literal["perpetual", "spot"] = "perpetual"
    quote_asset: str = "USDT"
    settlement_asset: str = "USDT"
    benchmark_symbol: str = "BTCUSDT"
    selected_instruments: tuple[str, ...] = ()
    excluded_instruments: tuple[str, ...] = ()
    timeframe: str = "4h"
    signal_timeframe: str | None = None
    regime_timeframe: str = "4h"
    strategy_version: str = "single-best-v3"
    entry_model: str = "legacy"
    warmup_bars: int = 500
    dynamic_universe: bool = False
    universe_size: int = 20
    universe_lookback_days: int = 30
    universe_min_history_bars: int = 500

    # The product is a single-conviction paper portfolio, not a four-position
    # scanner that leaves most of the account idle.  Allocation and stop risk
    # are deliberately separate: a large position is allowed, but its size is
    # reduced when the volatility-based stop would exceed the risk budget.
    risk_per_trade: float = 0.02
    max_positions: int = 1
    max_total_risk: float = 0.02
    max_gross_notional: float = 0.90
    max_symbol_notional: float = 0.90
    target_position_allocation: float = 0.90
    max_cluster_risk: float = 0.02
    max_cluster_positions: int = 1
    max_drawdown: float = 0.10
    daily_loss_limit: float = 0.025
    daily_loss_halt_hours: int = 24
    max_consecutive_losses: int = 4
    cooldown_bars: int = 2
    # A positive value is kept as a test/legacy override.  The production
    # profile leaves it at zero and derives the bar count from max_hold_hours.
    max_hold_bars: int = 0
    max_hold_hours: float = 72.0

    atr_period: int = 20
    adx_period: int = 14
    stop_atr_multiplier: float = 1.5
    tp1_r_multiple: float = 1.5
    tp1_fraction: float = 0.40
    trailing_atr_multiplier: float = 2.2
    adx_threshold: float = 22.0
    efficiency_threshold: float = 0.28
    continuation_adx_threshold: float = 22.0
    continuation_efficiency_threshold: float = 0.40
    continuation_momentum_atr: float = 0.25
    breakout_lookback: int = 20
    trigger_volume_ratio: float = 1.05
    max_extension_atr: float = 2.75
    regime_atr_floor_ratio: float = 0.50
    beta_min: float = 0.60
    beta_max: float = 2.20
    max_atr_pct: float = 4.8
    min_quote_volume: float = 5_000_000.0
    min_net_r_multiple: float = 1.0

    taker_fee_rate: float = 0.00075
    spread_bps: float = 2.0
    slippage_bps: float = 5.0
    gap_slippage_pct: float = 0.0
    funding_interval_hours: int = 8
    allowed_directions: tuple[Direction, ...] = ("LONG", "SHORT")

    @classmethod
    def paper_candidate(cls, **overrides: Any) -> "StrategyConfig":
        """Return the unpromoted 1H-entry/4H-regime candidate profile.

        Keeping this as an explicit factory preserves older notebooks that
        instantiate ``StrategyConfig()``. Runners must require an explicit
        candidate selection until the historical acceptance gates pass.
        """

        values: dict[str, Any] = {
            "timeframe": "1h",
            "signal_timeframe": "1h",
            "regime_timeframe": "4h",
            "strategy_version": "mtf-liquid-v2",
            "entry_model": "mtf_v2",
            "risk_per_trade": 0.01,
            "max_positions": 2,
            "max_total_risk": 0.02,
            "max_gross_notional": 0.90,
            "max_symbol_notional": 0.50,
            "target_position_allocation": 0.45,
            "max_cluster_risk": 0.01,
            "max_cluster_positions": 1,
            "dynamic_universe": True,
            "universe_min_history_bars": 720,
            "adx_threshold": 18.0,
            "efficiency_threshold": 0.18,
            "continuation_adx_threshold": 18.0,
            "continuation_efficiency_threshold": 0.18,
            "trailing_atr_multiplier": 2.4,
        }
        if "timeframe" in overrides and "signal_timeframe" not in overrides:
            overrides["signal_timeframe"] = overrides["timeframe"]
        if "signal_timeframe" in overrides and "timeframe" not in overrides:
            overrides["timeframe"] = overrides["signal_timeframe"]
        values.update(overrides)
        return cls(**values)

    @classmethod
    def dynamic_4h_control(cls, **overrides: Any) -> "StrategyConfig":
        """Unchanged 4H signal logic under the candidate's risk/universe rules."""

        values: dict[str, Any] = {
            "timeframe": "4h",
            "signal_timeframe": "4h",
            "regime_timeframe": "4h",
            "strategy_version": "dynamic-4h-control-v1",
            "entry_model": "legacy",
            "risk_per_trade": 0.01,
            "max_positions": 2,
            "max_total_risk": 0.02,
            "max_gross_notional": 0.90,
            "max_symbol_notional": 0.50,
            "target_position_allocation": 0.45,
            "max_cluster_risk": 0.01,
            "max_cluster_positions": 1,
            "dynamic_universe": True,
            "universe_min_history_bars": 180,
        }
        values.update(overrides)
        return cls(**values)

    @classmethod
    def paper_candidate_v1(cls, **overrides: Any) -> "StrategyConfig":
        """Reproduce the rejected first 1H+4H profile for diagnostics."""

        values: dict[str, Any] = {
            "timeframe": "1h",
            "signal_timeframe": "1h",
            "regime_timeframe": "4h",
            "strategy_version": "mtf-liquid-v1",
            "entry_model": "legacy",
            "risk_per_trade": 0.01,
            "max_positions": 2,
            "max_total_risk": 0.02,
            "max_gross_notional": 0.90,
            "max_symbol_notional": 0.50,
            "target_position_allocation": 0.45,
            "max_cluster_risk": 0.01,
            "max_cluster_positions": 1,
            "dynamic_universe": True,
        }
        if "timeframe" in overrides and "signal_timeframe" not in overrides:
            overrides["signal_timeframe"] = overrides["timeframe"]
        values.update(overrides)
        return cls(**values)

    def __post_init__(self) -> None:
        normalized_market = self.market_type.strip().lower()
        if normalized_market not in {"perpetual", "spot"}:
            raise ValueError("market_type perpetual veya spot olmalı")
        object.__setattr__(self, "market_type", normalized_market)
        quote_asset = normalize_asset(self.quote_asset)
        settlement_asset = normalize_asset(self.settlement_asset)
        object.__setattr__(self, "quote_asset", quote_asset)
        object.__setattr__(self, "settlement_asset", settlement_asset)
        object.__setattr__(self, "benchmark_symbol", normalize_exchange_symbol(self.benchmark_symbol))
        instruments = tuple(dict.fromkeys(normalize_exchange_symbol(item) for item in self.selected_instruments))
        object.__setattr__(self, "selected_instruments", instruments)
        if any(not item.endswith(quote_asset) or len(item) <= len(quote_asset) for item in instruments):
            raise ValueError("selected_instruments aynı quote_asset ile eşleşmeli")
        excluded = tuple(dict.fromkeys(normalize_exchange_symbol(item) for item in self.excluded_instruments))
        if any(not item.endswith(quote_asset) or len(item) <= len(quote_asset) for item in excluded):
            raise ValueError("excluded_instruments aynı quote_asset ile eşleşmeli")
        if instruments and any(item not in instruments for item in excluded):
            raise ValueError("excluded_instruments, selected_instruments alt kümesi olmalı")
        object.__setattr__(self, "excluded_instruments", excluded)
        normalized_timeframe = (self.signal_timeframe or self.timeframe).strip()
        interval_to_timedelta(normalized_timeframe)
        object.__setattr__(self, "timeframe", normalized_timeframe)
        object.__setattr__(self, "signal_timeframe", normalized_timeframe)
        normalized_regime = self.regime_timeframe.strip()
        interval_to_timedelta(normalized_regime)
        object.__setattr__(self, "regime_timeframe", normalized_regime)
        if self.initial_capital <= 0:
            raise ValueError("initial_capital pozitif olmalı")
        if self.entry_model not in {"legacy", "mtf_v2"}:
            raise ValueError("entry_model legacy veya mtf_v2 olmalı")
        if not 0 < self.risk_per_trade <= self.max_total_risk:
            raise ValueError("risk_per_trade max_total_risk aralığında olmalı")
        if not 0 < self.tp1_fraction < 1:
            raise ValueError("tp1_fraction 0 ile 1 arasında olmalı")
        if self.max_positions < 1:
            raise ValueError("max_positions en az 1 olmalı")
        if self.universe_size < 1 or self.universe_lookback_days < 1 or self.universe_min_history_bars < 1:
            raise ValueError("dinamik evren sınırları pozitif olmalı")
        if self.max_hold_hours <= 0 or self.max_hold_bars < 0:
            raise ValueError("max_hold_hours pozitif olmalı")
        if not 0 < self.target_position_allocation <= self.max_symbol_notional:
            raise ValueError("target_position_allocation, max_symbol_notional aralığında olmalı")
        if self.daily_loss_halt_hours < 1:
            raise ValueError("daily_loss_halt_hours en az 1 olmalı")
        if self.stop_atr_multiplier <= 0 or self.trailing_atr_multiplier <= 0:
            raise ValueError("ATR katsayıları pozitif olmalı")
        if self.continuation_adx_threshold < self.adx_threshold:
            raise ValueError("continuation_adx_threshold, adx_threshold değerinden düşük olamaz")
        if self.continuation_efficiency_threshold < self.efficiency_threshold:
            raise ValueError("continuation_efficiency_threshold, efficiency_threshold değerinden düşük olamaz")
        if self.continuation_momentum_atr <= 0:
            raise ValueError("continuation_momentum_atr pozitif olmalı")
        if self.breakout_lookback < 2 or self.trigger_volume_ratio <= 0 or self.max_extension_atr <= 0:
            raise ValueError("MTF tetikleyici sınırları pozitif olmalı")
        if not 0 < self.regime_atr_floor_ratio <= 2:
            raise ValueError("regime_atr_floor_ratio 0 ile 2 arasında olmalı")
        if self.taker_fee_rate < 0 or self.spread_bps < 0 or self.slippage_bps < 0:
            raise ValueError("işlem maliyetleri negatif olamaz")
        if self.gap_slippage_pct < 0:
            raise ValueError("gap_slippage_pct negatif olamaz")
        if not self.allowed_directions or any(direction not in ("LONG", "SHORT") for direction in self.allowed_directions):
            raise ValueError("allowed_directions LONG ve/veya SHORT içermeli")
        if normalized_market == "spot" and "SHORT" in self.allowed_directions:
            raise ValueError("spot paper modunda SHORT desteklenmez; yalnız LONG seçin")
        if not self.dynamic_universe and quote_asset != "USDT" and not instruments:
            raise ValueError("USDT dışı statik evren için işlem çifti seçilmeli")

    @property
    def execution_impact_rate(self) -> float:
        return (self.spread_bps + self.slippage_bps) / 10_000.0

    @property
    def timeframe_delta(self) -> pd.Timedelta:
        return interval_to_timedelta(self.timeframe)

    @property
    def regime_timeframe_delta(self) -> pd.Timedelta:
        return interval_to_timedelta(self.regime_timeframe)

    @property
    def timeframe_hours(self) -> float:
        return self.timeframe_delta.total_seconds() / 3600.0

    @property
    def timeframe_floor_rule(self) -> str:
        return f"{self.timeframe[:-1]}min" if self.timeframe.endswith("m") else self.timeframe

    def bars_for_hours(self, hours: float, *, minimum: int = 1) -> int:
        return max(minimum, int(math.ceil(hours / self.timeframe_hours)))

    @property
    def effective_max_hold_bars(self) -> int:
        """Keep the production holding period stable when timeframe changes."""

        return self.max_hold_bars or self.bars_for_hours(self.max_hold_hours)

    @property
    def one_way_cost_rate(self) -> float:
        return self.taker_fee_rate + self.execution_impact_rate

    @property
    def round_trip_cost_rate(self) -> float:
        return self.one_way_cost_rate * 2.0


@dataclass(frozen=True)
class Signal:
    symbol: str
    direction: Direction
    timestamp: pd.Timestamp
    reference_price: float
    atr: float
    stop_price: float
    tp1_price: float
    beta: float
    cluster: str
    reason: str = "SQUEEZE_BREAKOUT"
    strategy_version: str = "single-best-v3"
    score: float = 0.0


@dataclass(frozen=True)
class UniverseSnapshot:
    as_of: pd.Timestamp
    symbols: tuple[str, ...]
    lookback_days: int = 30
    source: str = "BINANCE_POINT_IN_TIME_QUOTE_VOLUME"


@dataclass(frozen=True)
class SignalEvaluation:
    timestamp: pd.Timestamp
    symbol: str
    passed: bool
    reasons: tuple[str, ...]
    metrics: Mapping[str, float | str | bool | None]
    score: float | None = None
    risk_reason: str | None = None


@dataclass(frozen=True)
class BotHealth:
    updated_at: pd.Timestamp
    status: str
    engine: str
    strategy_version: str
    last_market_data_at: pd.Timestamp | None = None
    connection_status: str = "UNKNOWN"
    detail: str | None = None


@dataclass(frozen=True)
class StrategyRunMetadata:
    run_id: str
    generated_at: pd.Timestamp
    mode: str
    strategy_version: str
    signal_timeframe: str
    regime_timeframe: str
    data_start: pd.Timestamp | None
    data_end: pd.Timestamp | None
    config: Mapping[str, Any]


class ExecutionGateway(Protocol):
    """Order-execution boundary. Only the paper implementation ships enabled."""

    name: str

    def fill(self, side: Side, raw_price: float, qty: float) -> "Fill": ...


class PaperExecutionGateway:
    name = "PAPER"

    def __init__(self, config: StrategyConfig) -> None:
        self.simulator = ExecutionSimulator(config)

    def fill(self, side: Side, raw_price: float, qty: float) -> "Fill":
        return self.simulator.fill(side, raw_price, qty)


@dataclass
class Position:
    position_id: str
    symbol: str
    direction: Direction
    cluster: str
    entry_time: pd.Timestamp
    entry_price: float
    original_qty: float
    remaining_qty: float
    initial_stop: float
    current_stop: float
    tp1_price: float
    favorable_price: float
    tp1_hit: bool = False
    entry_bar_index: int = 0
    bars_held: int = 0
    last_processed_candle: pd.Timestamp | None = None
    realized_pnl: float = 0.0
    fees: float = 0.0
    funding: float = 0.0
    status: str = "OPEN"
    exit_time: pd.Timestamp | None = None
    exit_price: float | None = None
    exit_reason: str | None = None

    @property
    def is_long(self) -> bool:
        return self.direction == "LONG"

    @property
    def is_short(self) -> bool:
        return self.direction == "SHORT"

    @property
    def signed_qty(self) -> float:
        return self.remaining_qty if self.is_long else -self.remaining_qty

    @property
    def remaining_fraction(self) -> float:
        if self.original_qty == 0:
            return 0.0
        return self.remaining_qty / self.original_qty

    @property
    def stop_risk(self) -> float:
        """Price risk still exposed at the current protective stop.

        Once a stop is on the profitable side of entry, the locked-in profit is
        not open risk.  Fees, spread and gap reserves are handled separately by
        entry sizing and execution simulation.
        """

        if self.is_long:
            risk_per_unit = max(0.0, self.entry_price - self.current_stop)
        else:
            risk_per_unit = max(0.0, self.current_stop - self.entry_price)
        return risk_per_unit * self.remaining_qty


@dataclass(frozen=True)
class Fill:
    side: Side
    raw_price: float
    execution_price: float
    qty: float
    fee: float
    execution_cost: float


@dataclass
class PortfolioState:
    initial_capital: float
    cash: float
    realized_pnl: float = 0.0
    fees: float = 0.0
    funding: float = 0.0
    execution_costs: float = 0.0
    unrealized_pnl: float = 0.0
    equity: float = 0.0
    high_water_mark: float = 0.0
    daily_start_equity: float = 0.0
    current_day: str | None = None
    consecutive_losses: int = 0
    halted_reason: str | None = None
    halted_until: pd.Timestamp | None = None
    positions: dict[str, Position] = field(default_factory=dict)
    closed_trades: list[dict[str, Any]] = field(default_factory=list)
    events: list[dict[str, Any]] = field(default_factory=list)

    def __post_init__(self) -> None:
        if self.equity == 0:
            self.equity = self.initial_capital
        if self.high_water_mark == 0:
            self.high_water_mark = self.initial_capital
        if self.daily_start_equity == 0:
            self.daily_start_equity = self.initial_capital

    @property
    def open_positions(self) -> list[Position]:
        return list(self.positions.values())

    @property
    def realized_total(self) -> float:
        """Include realized legs of positions that are still partially open."""

        return self.realized_pnl + sum(
            position.realized_pnl
            for position in self.open_positions
            if position.status == "OPEN" and position.remaining_qty > 0
        )

    @property
    def gross_notional(self) -> float:
        return sum(abs(p.entry_price * p.remaining_qty) for p in self.open_positions)

    @property
    def open_risk(self) -> float:
        return sum(position.stop_risk for position in self.open_positions)

    @property
    def drawdown(self) -> float:
        if self.high_water_mark <= 0:
            return 0.0
        return max(0.0, (self.high_water_mark - self.equity) / self.high_water_mark)

    def refresh_day(self, timestamp: pd.Timestamp) -> None:
        day = timestamp.tz_convert("UTC").date().isoformat() if timestamp.tzinfo else timestamp.date().isoformat()
        if self.current_day != day:
            self.current_day = day
            self.daily_start_equity = self.equity

    def record_equity(self, equity: float) -> None:
        self.equity = float(equity)
        self.high_water_mark = max(self.high_water_mark, self.equity)


def utc_timestamp(value: Any) -> pd.Timestamp:
    timestamp = pd.Timestamp(value)
    if timestamp.tzinfo is None:
        return timestamp.tz_localize("UTC")
    return timestamp.tz_convert("UTC")


def _finite(value: Any) -> bool:
    try:
        return bool(np.isfinite(float(value)))
    except (TypeError, ValueError):
        return False


def _cluster_for_symbol(symbol: str, beta: float | None = None) -> str:
    """Assign a rolling-beta risk bucket with a deterministic legacy fallback."""

    if beta is not None and _finite(beta):
        if beta < 0.90:
            return "LOW_BETA"
        if beta <= 1.30:
            return "MARKET_BETA"
        return "HIGH_BETA"

    fallback_clusters = {
        "ETHUSDT": "LARGE_CAP",
        "BNBUSDT": "LARGE_CAP",
        "SOLUSDT": "HIGH_BETA_L1",
        "SUIUSDT": "HIGH_BETA_L1",
        "NEARUSDT": "HIGH_BETA_L1",
        "XRPUSDT": "PAYMENT_MEME",
        "DOGEUSDT": "PAYMENT_MEME",
        "INJUSDT": "DEFI",
    }
    return fallback_clusters.get(symbol.upper(), "OTHER")


def validate_candles(
    frame: pd.DataFrame,
    *,
    timeframe_hours: float = 4,
    timeframe: str | None = None,
    min_rows: int = 1,
    require_closed: bool = False,
    now: pd.Timestamp | None = None,
) -> pd.DataFrame:
    """Validate and normalize OHLCV data before it reaches strategy code."""

    if frame is None or frame.empty:
        raise DataQualityError("mum verisi boş")
    missing = {"timestamp", "open", "high", "low", "close", "volume"} - set(frame.columns)
    if missing:
        raise DataQualityError(f"eksik mum kolonları: {sorted(missing)}")

    result = frame.copy()
    if pd.api.types.is_numeric_dtype(result["timestamp"]):
        result["timestamp"] = pd.to_datetime(result["timestamp"], unit="ms", utc=True)
    else:
        result["timestamp"] = pd.to_datetime(result["timestamp"], utc=True)
    if "close_time" in result.columns:
        if pd.api.types.is_datetime64_any_dtype(result["close_time"]):
            result["close_time"] = pd.to_datetime(result["close_time"], utc=True, errors="coerce")
        else:
            result["close_time"] = pd.to_datetime(result["close_time"], unit="ms", utc=True, errors="coerce")
    result = result.sort_values("timestamp").drop_duplicates("timestamp", keep="last").reset_index(drop=True)

    if len(result) < min_rows:
        raise DataQualityError(f"yetersiz mum sayısı: {len(result)} < {min_rows}")
    if result["timestamp"].duplicated().any():
        raise DataQualityError("tekrarlanan timestamp bulundu")

    for column in ("open", "high", "low", "close", "volume"):
        result[column] = pd.to_numeric(result[column], errors="coerce")
    numeric = result[["open", "high", "low", "close", "volume"]].to_numpy(dtype=float)
    if not np.isfinite(numeric).all():
        raise DataQualityError("OHLCV içinde NaN/Inf bulundu")
    if (result[["open", "high", "low", "close"]] <= 0).any().any():
        raise DataQualityError("fiyatlar pozitif olmalı")
    if (result["volume"] < 0).any():
        raise DataQualityError("volume negatif olamaz")
    if (result["high"] < result[["open", "close"]].max(axis=1)).any():
        raise DataQualityError("high OHLC sınırlarını ihlal ediyor")
    if (result["low"] > result[["open", "close"]].min(axis=1)).any():
        raise DataQualityError("low OHLC sınırlarını ihlal ediyor")

    if len(result) > 1:
        expected = interval_to_timedelta(timeframe) if timeframe is not None else pd.Timedelta(hours=timeframe_hours)
        gaps = result["timestamp"].diff().dropna()
        if (gaps != expected).any():
            bad = gaps[gaps != expected].iloc[0]
            raise DataQualityError(f"mum aralığı bozuk: beklenen={expected}, bulunan={bad}")

    if require_closed and "close_time" in result.columns:
        reference = utc_timestamp(now or pd.Timestamp.now(tz="UTC"))
        if (result["close_time"] >= reference).any():
            raise DataQualityError("kapanmamış mum bulundu")

    result["quote_volume"] = pd.to_numeric(
        result.get("quote_volume", result["close"] * result["volume"]), errors="coerce"
    )
    result["avg_quote_volume_20"] = result["quote_volume"].rolling(20, min_periods=20).mean()
    return result


def normalize_asset(value: str) -> str:
    normalized = str(value).strip().upper()
    if not 2 <= len(normalized) <= 15 or not normalized.isalnum():
        raise ValueError(f"geçersiz varlık kodu: {value}")
    return normalized


def normalize_exchange_symbol(value: str) -> str:
    normalized = str(value).strip().upper().replace("/", "").replace("-", "").replace("_", "")
    if not 4 <= len(normalized) <= 30 or not normalized.isalnum():
        raise ValueError(f"geçersiz işlem sembolü: {value}")
    return normalized


class MarketDataProvider:
    """Read-only Binance spot or USDⓈ-M provider with fail-closed errors."""

    KLINES_URL = "https://fapi.binance.com/fapi/v1/klines"
    FUNDING_URL = "https://fapi.binance.com/fapi/v1/fundingRate"
    EXCHANGE_INFO_URL = "https://fapi.binance.com/fapi/v1/exchangeInfo"
    TICKER_24H_URL = "https://fapi.binance.com/fapi/v1/ticker/24hr"
    SPOT_KLINES_URL = "https://api.binance.com/api/v3/klines"
    SPOT_EXCHANGE_INFO_URL = "https://api.binance.com/api/v3/exchangeInfo"
    SPOT_TICKER_24H_URL = "https://api.binance.com/api/v3/ticker/24hr"

    def __init__(
        self,
        session: requests.Session | None = None,
        *,
        timeout: float = 10.0,
        max_retries: int = 3,
        retry_sleep: float = 0.5,
        market_type: Literal["perpetual", "spot"] = "perpetual",
    ) -> None:
        self.session = session or requests.Session()
        self.timeout = timeout
        self.max_retries = max_retries
        self.retry_sleep = retry_sleep
        normalized_market = market_type.strip().lower()
        if normalized_market not in {"perpetual", "spot"}:
            raise ValueError("market_type perpetual veya spot olmalı")
        self.market_type = normalized_market

    @property
    def klines_url(self) -> str:
        return self.SPOT_KLINES_URL if self.market_type == "spot" else self.KLINES_URL

    @property
    def exchange_info_url(self) -> str:
        return self.SPOT_EXCHANGE_INFO_URL if self.market_type == "spot" else self.EXCHANGE_INFO_URL

    @property
    def ticker_24h_url(self) -> str:
        return self.SPOT_TICKER_24H_URL if self.market_type == "spot" else self.TICKER_24H_URL

    def _get_json(self, url: str, params: Mapping[str, Any]) -> Any:
        last_error: Exception | None = None
        for attempt in range(self.max_retries):
            try:
                response = self.session.get(url, params=params, timeout=self.timeout)
                response.raise_for_status()
                payload = response.json()
                if isinstance(payload, dict) and payload.get("code") is not None:
                    raise DataQualityError(f"Binance API hatası: {payload}")
                return payload
            except (requests.RequestException, ValueError, DataQualityError) as error:
                last_error = error
                if attempt + 1 < self.max_retries:
                    time.sleep(self.retry_sleep * (2**attempt))
        raise DataQualityError(f"API verisi alınamadı: {last_error}")

    def fetch_klines(
        self,
        symbol: str,
        *,
        interval: str = "4h",
        limit: int = 500,
        end_time_ms: int | None = None,
    ) -> pd.DataFrame:
        params: dict[str, Any] = {"symbol": normalize_exchange_symbol(symbol), "interval": interval, "limit": min(limit, 1000 if self.market_type == "spot" else 1500)}
        if end_time_ms is not None:
            params["endTime"] = int(end_time_ms)
        payload = self._get_json(self.klines_url, params)
        if not isinstance(payload, list) or not payload:
            raise DataQualityError(f"{symbol} için {self.market_type} mum verisi boş")
        frame = pd.DataFrame(payload, columns=KLINE_COLUMNS)
        current_ms = int(datetime.now(timezone.utc).timestamp() * 1000)
        frame = frame[pd.to_numeric(frame["close_time"], errors="coerce") < current_ms]
        return validate_candles(
            frame,
            timeframe=interval,
            min_rows=2,
            require_closed=True,
        )

    def fetch_current_kline(self, symbol: str, *, interval: str = "4h") -> pd.DataFrame:
        """Fetch the current forming kline without filtering its close time.

        The normal ``fetch_klines`` path intentionally excludes an open candle
        for the closed-bar strategy.  Tick paper mode needs one explicit live
        candle seed so it can add subsequent aggTrade volume/price updates.
        """

        params: dict[str, Any] = {"symbol": normalize_exchange_symbol(symbol), "interval": interval, "limit": 1}
        payload = self._get_json(self.klines_url, params)
        if not isinstance(payload, list) or not payload:
            raise DataQualityError(f"{symbol} için güncel {self.market_type} mumu boş")
        frame = pd.DataFrame(payload, columns=KLINE_COLUMNS)
        return validate_candles(
            frame,
            timeframe=interval,
            min_rows=1,
            require_closed=False,
        )

    def fetch_historical_klines(self, symbol: str, *, days_back: int = 1095, interval: str = "4h") -> pd.DataFrame:
        end_ms = int(datetime.now(timezone.utc).timestamp() * 1000)
        start_ms = int((datetime.now(timezone.utc) - timedelta(days=days_back)).timestamp() * 1000)
        rows: list[list[Any]] = []
        cursor = start_ms
        while cursor < end_ms:
            payload = self._get_json(
                self.klines_url,
                {"symbol": normalize_exchange_symbol(symbol), "interval": interval, "startTime": cursor, "endTime": end_ms, "limit": 1000},
            )
            if not isinstance(payload, list) or not payload:
                break
            rows.extend(payload)
            last_close_time = int(payload[-1][6])
            if last_close_time < cursor:
                raise DataQualityError(f"{symbol} pagination ilerlemedi")
            cursor = last_close_time + 1
            if len(payload) < 1000:
                break
        if not rows:
            raise DataQualityError(f"{symbol} için tarihsel {self.market_type} verisi boş")
        frame = pd.DataFrame(rows, columns=KLINE_COLUMNS)
        current_ms = int(datetime.now(timezone.utc).timestamp() * 1000)
        frame = frame[pd.to_numeric(frame["close_time"], errors="coerce") < current_ms]
        return validate_candles(frame, timeframe=interval, min_rows=100, require_closed=True)

    def fetch_funding_rates(
        self,
        symbol: str,
        *,
        start_time_ms: int | None = None,
        end_time_ms: int | None = None,
    ) -> pd.DataFrame:
        if self.market_type == "spot":
            return pd.DataFrame(columns=["timestamp", "funding_rate"])
        params: dict[str, Any] = {"symbol": normalize_exchange_symbol(symbol), "limit": 1000}
        if start_time_ms is not None:
            params["startTime"] = int(start_time_ms)
        if end_time_ms is not None:
            params["endTime"] = int(end_time_ms)
        payload = self._get_json(self.FUNDING_URL, params)
        if not isinstance(payload, list):
            raise DataQualityError(f"{symbol} funding verisi liste değil")
        result = pd.DataFrame(payload)
        if result.empty:
            return pd.DataFrame(columns=["timestamp", "funding_rate"])
        result["timestamp"] = pd.to_datetime(result["fundingTime"], unit="ms", utc=True)
        result["funding_rate"] = pd.to_numeric(result["fundingRate"], errors="coerce")
        result = result[["timestamp", "funding_rate"]].dropna().sort_values("timestamp")
        if not np.isfinite(result["funding_rate"].to_numpy(dtype=float)).all():
            raise DataQualityError(f"{symbol} funding içinde NaN/Inf bulundu")
        return result.reset_index(drop=True)

    def fetch_historical_funding(self, symbol: str, *, days_back: int = 1095) -> pd.DataFrame:
        if self.market_type == "spot":
            return pd.DataFrame(columns=["timestamp", "funding_rate"])
        end_ms = int(datetime.now(timezone.utc).timestamp() * 1000)
        start_ms = int((datetime.now(timezone.utc) - timedelta(days=days_back)).timestamp() * 1000)
        rows: list[dict[str, Any]] = []
        cursor = start_ms
        while cursor < end_ms:
            payload = self._get_json(
                self.FUNDING_URL,
                {"symbol": symbol.upper(), "startTime": cursor, "endTime": end_ms, "limit": 1000},
            )
            if not isinstance(payload, list) or not payload:
                break
            rows.extend(payload)
            last_time = int(payload[-1]["fundingTime"])
            if last_time < cursor:
                raise DataQualityError(f"{symbol} funding pagination ilerlemedi")
            cursor = last_time + 1
            if len(payload) < 1000:
                break
        if not rows:
            return pd.DataFrame(columns=["timestamp", "funding_rate"])
        result = pd.DataFrame(rows)
        result["timestamp"] = pd.to_datetime(result["fundingTime"], unit="ms", utc=True)
        result["funding_rate"] = pd.to_numeric(result["fundingRate"], errors="coerce")
        return result[["timestamp", "funding_rate"]].drop_duplicates("timestamp").sort_values("timestamp").reset_index(drop=True)

    def fetch_active_instruments(self, *, quote_assets: Iterable[str] | None = None) -> list[dict[str, Any]]:
        """Return active instruments for selected quote assets without suffix assumptions."""

        quotes = None if quote_assets is None else {normalize_asset(item) for item in quote_assets}
        payload = self._get_json(self.exchange_info_url, {})
        if not isinstance(payload, dict) or not isinstance(payload.get("symbols"), list):
            raise DataQualityError("Binance exchangeInfo sembol listesi geçersiz")
        eligible: list[dict[str, Any]] = []
        for raw in payload["symbols"]:
            item = dict(raw)
            symbol = str(item.get("symbol", "")).upper()
            quote = str(item.get("quoteAsset", "")).upper()
            active = item.get("status") == "TRADING"
            correct_contract = self.market_type == "spot" or item.get("contractType") == "PERPETUAL"
            if active and correct_contract and symbol and (quotes is None or quote in quotes):
                eligible.append(item)
        return eligible

    def fetch_active_usdt_perpetuals(self) -> list[dict[str, Any]]:
        """Return currently tradeable linear perpetual contracts, never BTC."""

        if self.market_type != "perpetual":
            return []
        return [item for item in self.fetch_active_instruments(quote_assets=("USDT",)) if item.get("symbol") != "BTCUSDT"]

    def fetch_24h_quote_volumes(self) -> dict[str, float]:
        payload = self._get_json(self.ticker_24h_url, {})
        if not isinstance(payload, list):
            raise DataQualityError("Binance 24 saatlik ticker listesi geçersiz")
        result: dict[str, float] = {}
        for item in payload:
            symbol = str(item.get("symbol", "")).upper()
            try:
                volume = float(item.get("quoteVolume", 0.0))
            except (TypeError, ValueError):
                continue
            if volume > 0 and math.isfinite(volume):
                result[symbol] = volume
        return result

    def select_liquid_universe(
        self,
        *,
        top_n: int = 20,
        lookback_days: int = 30,
        prefilter_size: int = 40,
        now: pd.Timestamp | None = None,
        quote_assets: Iterable[str] = ("USDT",),
        excluded_symbols: Iterable[str] = ("BTCUSDT",),
        allowed_symbols: Iterable[str] | None = None,
    ) -> UniverseSnapshot:
        """Select liquid contracts from *closed* daily quote-volume history.

        The 24-hour ticker is only a request-cost prefilter. Final ranking uses
        the sum of preceding closed daily candles, so the current partial day
        cannot promote a coin.
        """

        as_of = utc_timestamp(now or pd.Timestamp.now(tz="UTC"))
        excluded = {normalize_exchange_symbol(item) for item in excluded_symbols}
        allowed = None if allowed_symbols is None else {normalize_exchange_symbol(item) for item in allowed_symbols}
        normalized_quotes = {normalize_asset(item) for item in quote_assets}
        catalog = self.fetch_active_instruments(quote_assets=normalized_quotes)
        active = {
            str(item["symbol"]).upper(): item
            for item in catalog
            if str(item["symbol"]).upper() not in excluded and
               (allowed is None or str(item["symbol"]).upper() in allowed)
        }
        volumes_24h = self.fetch_24h_quote_volumes()
        candidates = sorted(active, key=lambda symbol: volumes_24h.get(symbol, 0.0), reverse=True)[:prefilter_size]
        ranked: list[tuple[float, str]] = []
        minimum_onboard = as_of - pd.Timedelta(days=max(lookback_days, 30))
        for symbol in candidates:
            onboard_ms = active[symbol].get("onboardDate")
            if onboard_ms is not None and pd.to_datetime(onboard_ms, unit="ms", utc=True) > minimum_onboard:
                continue
            try:
                daily = self.fetch_klines(symbol, interval="1d", limit=lookback_days + 2)
            except DataQualityError:
                continue
            daily = daily[daily["close_time"] < as_of]
            if len(daily) < lookback_days:
                continue
            score = float(daily.tail(lookback_days)["quote_volume"].sum())
            if math.isfinite(score) and score > 0:
                ranked.append((score, symbol))
        symbols = tuple(symbol for _score, symbol in sorted(ranked, reverse=True)[:top_n])
        if not symbols:
            raise DataQualityError(f"30 günlük hacim filtresinden geçen {self.market_type} işlem çifti bulunamadı")
        return UniverseSnapshot(as_of=as_of, symbols=symbols, lookback_days=lookback_days, source=f"BINANCE_{self.market_type.upper()}_POINT_IN_TIME_QUOTE_VOLUME")


def calculate_indicators(frame: pd.DataFrame, config: StrategyConfig = StrategyConfig()) -> pd.DataFrame:
    """Calculate all indicators used by both the historical and paper runners."""

    result = frame.copy().reset_index(drop=True)
    if "timestamp" in result.columns:
        result["timestamp"] = pd.to_datetime(result["timestamp"], utc=True)
    result["quote_volume"] = pd.to_numeric(
        result.get("quote_volume", result["close"] * result["volume"]), errors="coerce"
    )
    # Recompute this after any live forming-candle volume update.  Relying on a
    # precomputed validation column would leave the current tick invisible to
    # the liquidity gate in forming-signal mode.
    liquidity_bars = config.bars_for_hours(80)
    result["avg_quote_volume_20"] = (
        result["quote_volume"].rolling(liquidity_bars, min_periods=liquidity_bars).mean()
        * (4.0 / config.timeframe_hours)
    )

    result["sma20"] = result["close"].rolling(20, min_periods=20).mean()
    result["std20"] = result["close"].rolling(20, min_periods=20).std()
    result["bb_upper"] = result["sma20"] + result["std20"] * 2.0
    result["bb_lower"] = result["sma20"] - result["std20"] * 2.0

    tr1 = result["high"] - result["low"]
    tr2 = (result["high"] - result["close"].shift(1)).abs()
    tr3 = (result["low"] - result["close"].shift(1)).abs()
    true_range = pd.concat([tr1, tr2, tr3], axis=1).max(axis=1)
    result["atr"] = true_range.rolling(config.atr_period, min_periods=config.atr_period).mean()
    result["keltner_upper"] = result["sma20"] + result["atr"] * 1.5
    result["keltner_lower"] = result["sma20"] - result["atr"] * 1.5
    result["squeeze_on"] = (result["bb_lower"] > result["keltner_lower"]) & (
        result["bb_upper"] < result["keltner_upper"]
    )
    result["momentum"] = result["close"] - result["sma20"]
    result["ema20"] = result["close"].ewm(span=20, adjust=False, min_periods=20).mean()
    result["ema50"] = result["close"].ewm(span=50, adjust=False, min_periods=50).mean()
    result["ema200"] = result["close"].ewm(span=200, adjust=False, min_periods=200).mean()
    result["prior_breakout_high"] = result["high"].shift(1).rolling(
        config.breakout_lookback, min_periods=config.breakout_lookback
    ).max()
    result["prior_breakout_low"] = result["low"].shift(1).rolling(
        config.breakout_lookback, min_periods=config.breakout_lookback
    ).min()
    baseline_quote_volume = result["quote_volume"].shift(1).rolling(20, min_periods=20).mean()
    result["trigger_volume_ratio"] = result["quote_volume"] / (baseline_quote_volume + 1e-12)

    # Wilder-style directional movement and ADX.  ATR used for stops remains
    # the strategy's 20-bar rolling ATR; ADX has its own canonical smoothing.
    up_move = result["high"].diff()
    down_move = -result["low"].diff()
    plus_dm = pd.Series(np.where((up_move > down_move) & (up_move > 0), up_move, 0.0), index=result.index)
    minus_dm = pd.Series(np.where((down_move > up_move) & (down_move > 0), down_move, 0.0), index=result.index)
    tr_wilder = true_range.ewm(alpha=1 / config.adx_period, adjust=False, min_periods=config.adx_period).mean()
    plus_di = 100 * (plus_dm.ewm(alpha=1 / config.adx_period, adjust=False).mean() / (tr_wilder + 1e-12))
    minus_di = 100 * (minus_dm.ewm(alpha=1 / config.adx_period, adjust=False).mean() / (tr_wilder + 1e-12))
    dx = 100 * ((plus_di - minus_di).abs() / (plus_di + minus_di + 1e-12))
    result["adx"] = dx.ewm(alpha=1 / config.adx_period, adjust=False, min_periods=config.adx_period).mean()

    net_change = (result["close"] - result["close"].shift(20)).abs()
    individual_change = result["close"].diff().abs().rolling(20, min_periods=20).sum()
    result["efficiency_ratio"] = net_change / (individual_change + 1e-12)
    result["atr_pct"] = result["atr"] / result["close"] * 100.0
    result["returns"] = np.log(result["close"] / result["close"].shift(1))
    result["perf_72h"] = result["close"].pct_change(config.bars_for_hours(72))
    result["perf_14d"] = result["close"].pct_change(config.bars_for_hours(24 * 14))
    return result


def _resample_closed_candles(frame: pd.DataFrame, target_timeframe: str) -> pd.DataFrame:
    """Aggregate signal candles into complete higher-timeframe candles."""

    target_delta = interval_to_timedelta(target_timeframe)
    source = frame.sort_values("timestamp").copy()
    source_delta = source["timestamp"].diff().dropna().mode().iloc[0]
    expected_count = int(target_delta / source_delta)
    if expected_count < 1 or target_delta % source_delta != pd.Timedelta(0):
        raise DataQualityError("rejim aralığı sinyal aralığının tam katı olmalı")
    indexed = source.set_index("timestamp")
    grouped = indexed.resample(target_timeframe, origin="epoch", label="left", closed="left")
    result = grouped.agg(
        open=("open", "first"),
        high=("high", "max"),
        low=("low", "min"),
        close=("close", "last"),
        volume=("volume", "sum"),
        quote_volume=("quote_volume", "sum"),
    )
    counts = grouped["close"].count()
    result = result[counts == expected_count].dropna().reset_index()
    result["close_time"] = result["timestamp"] + target_delta - pd.Timedelta(milliseconds=1)
    return validate_candles(result, timeframe=target_timeframe)


def prepare_symbol_frame(
    asset_frame: pd.DataFrame,
    btc_frame: pd.DataFrame,
    config: StrategyConfig = StrategyConfig(),
) -> pd.DataFrame:
    """Create an aligned signal/BTC-regime frame without look-ahead.

    A 1H signal row is allowed to see a 4H regime row only after that 4H row's
    close time.  ``merge_asof`` makes that boundary explicit and testable.
    """

    asset = calculate_indicators(validate_candles(asset_frame, timeframe=config.signal_timeframe), config)
    regime_config = replace(
        config,
        timeframe=config.regime_timeframe,
        signal_timeframe=config.regime_timeframe,
        dynamic_universe=False,
    )
    btc = calculate_indicators(validate_candles(btc_frame, timeframe=config.regime_timeframe), regime_config)
    if config.signal_timeframe == config.regime_timeframe:
        asset_regime_source = validate_candles(asset_frame, timeframe=config.signal_timeframe)
    else:
        asset_regime_source = _resample_closed_candles(asset, config.regime_timeframe)
    asset_regime = calculate_indicators(asset_regime_source, regime_config)
    asset["_decision_time"] = (
        pd.to_datetime(asset["close_time"], utc=True)
        if "close_time" in asset.columns
        else pd.to_datetime(asset["timestamp"], utc=True) + config.timeframe_delta
    )
    asset["_decision_time"] = asset["_decision_time"].astype("datetime64[ns, UTC]")
    btc["_regime_known_at"] = (
        pd.to_datetime(btc["close_time"], utc=True)
        if "close_time" in btc.columns
        else pd.to_datetime(btc["timestamp"], utc=True) + config.regime_timeframe_delta
    )
    btc["_regime_known_at"] = btc["_regime_known_at"].astype("datetime64[ns, UTC]")
    asset_regime["_asset_regime_known_at"] = (
        pd.to_datetime(asset_regime["close_time"], utc=True)
        if "close_time" in asset_regime.columns
        else pd.to_datetime(asset_regime["timestamp"], utc=True) + config.regime_timeframe_delta
    ).astype("datetime64[ns, UTC]")
    # Beta must compare like-for-like returns. Aggregate the asset to the same
    # closed regime boundary instead of correlating 1H returns with repeated
    # 4H BTC returns.
    asset_beta = asset[["_decision_time", "close"]].copy()
    asset_beta["_regime_known_at"] = (
        (asset_beta["_decision_time"] + pd.Timedelta(milliseconds=1)).dt.ceil(config.regime_timeframe)
        - pd.Timedelta(milliseconds=1)
    )
    asset_beta["_regime_known_at"] = asset_beta["_regime_known_at"].astype("datetime64[ns, UTC]")
    asset_beta = asset_beta.groupby("_regime_known_at", as_index=False)["close"].last()
    btc_beta = btc[["_regime_known_at", "close"]].rename(columns={"close": "btc_beta_close"})
    beta_frame = asset_beta.merge(btc_beta, on="_regime_known_at", how="inner").sort_values("_regime_known_at")
    beta_frame["asset_beta_return"] = np.log(beta_frame["close"] / beta_frame["close"].shift(1))
    beta_frame["btc_beta_return"] = np.log(
        beta_frame["btc_beta_close"] / beta_frame["btc_beta_close"].shift(1)
    )
    beta_cov = beta_frame["asset_beta_return"].rolling(30, min_periods=30).cov(beta_frame["btc_beta_return"])
    beta_var = beta_frame["btc_beta_return"].rolling(30, min_periods=30).var()
    beta_frame["beta"] = beta_cov / (beta_var + 1e-12)
    btc = btc[
        ["_regime_known_at", "close", "ema50", "ema200", "perf_72h", "perf_14d", "returns"]
    ].rename(
        columns={
            "close": "btc_close",
            "ema50": "btc_ema50",
            "ema200": "btc_ema200",
            "perf_72h": "btc_perf_72h",
            "perf_14d": "btc_perf_14d",
            "returns": "btc_returns",
        }
    )
    merged = pd.merge_asof(
        asset.sort_values("_decision_time"),
        btc.sort_values("_regime_known_at"),
        left_on="_decision_time",
        right_on="_regime_known_at",
        direction="backward",
        allow_exact_matches=True,
    ).sort_values("timestamp").reset_index(drop=True)
    asset_regime_columns = asset_regime[
        ["_asset_regime_known_at", "close", "ema20", "ema50", "ema200", "atr", "adx", "efficiency_ratio"]
    ].rename(
        columns={
            "close": "asset_regime_close",
            "ema20": "asset_regime_ema20",
            "ema50": "asset_regime_ema50",
            "ema200": "asset_regime_ema200",
            "atr": "asset_regime_atr",
            "adx": "asset_regime_adx",
            "efficiency_ratio": "asset_regime_efficiency",
        }
    )
    merged = pd.merge_asof(
        merged.sort_values("_decision_time"),
        asset_regime_columns.dropna(subset=["asset_regime_atr"]).sort_values("_asset_regime_known_at"),
        left_on="_decision_time",
        right_on="_asset_regime_known_at",
        direction="backward",
        allow_exact_matches=True,
    ).sort_values("timestamp").reset_index(drop=True)
    merged["risk_atr"] = np.maximum(
        pd.to_numeric(merged["atr"], errors="coerce"),
        pd.to_numeric(merged["asset_regime_atr"], errors="coerce") * config.regime_atr_floor_ratio,
    )
    merged = pd.merge_asof(
        merged.sort_values("_decision_time"),
        beta_frame[["_regime_known_at", "beta"]].dropna().sort_values("_regime_known_at"),
        left_on="_decision_time",
        right_on="_regime_known_at",
        direction="backward",
        allow_exact_matches=True,
        suffixes=("", "_beta"),
    ).sort_values("timestamp").reset_index(drop=True)
    if "_regime_known_at_beta" in merged.columns:
        merged.drop(columns=["_regime_known_at_beta"], inplace=True)
    return merged


def build_point_in_time_universe(
    asset_frames: Mapping[str, pd.DataFrame],
    config: StrategyConfig,
) -> dict[str, frozenset[str]]:
    """Build daily membership using only volume known before each UTC day.

    This prevents today's liquid winners from being retroactively inserted into
    older simulations. The supplied frame collection still defines the raw
    contract archive, so run metadata must identify that archive's source.
    """

    if not asset_frames:
        return {}
    lookback_bars = config.bars_for_hours(config.universe_lookback_days * 24)
    scores: dict[str, pd.Series] = {}
    all_days: set[pd.Timestamp] = set()
    for symbol, source in asset_frames.items():
        if normalize_exchange_symbol(symbol) in config.excluded_instruments:
            continue
        frame = validate_candles(source, timeframe=config.signal_timeframe).sort_values("timestamp").reset_index(drop=True)
        quote_volume = pd.to_numeric(frame.get("quote_volume", frame["close"] * frame["volume"]), errors="coerce")
        minimum_history_bars = min(lookback_bars, config.universe_min_history_bars)
        rolling = quote_volume.rolling(
            lookback_bars,
            min_periods=minimum_history_bars,
        ).sum().shift(1)
        index = pd.DatetimeIndex(pd.to_datetime(frame["timestamp"], utc=True))
        scores[symbol] = pd.Series(rolling.to_numpy(), index=index)
        all_days.update(index.floor("D"))

    result: dict[str, frozenset[str]] = {}
    for day in sorted(all_days):
        ranked: list[tuple[float, str]] = []
        for symbol, series in scores.items():
            position = int(series.index.searchsorted(day, side="left")) - 1
            if position < 0:
                continue
            last_timestamp = series.index[position]
            last_value = series.iloc[position]
            if not _finite(last_value):
                continue
            if last_timestamp < day - config.timeframe_delta * 2:
                continue
            ranked.append((float(last_value), symbol))
        members = tuple(symbol for _score, symbol in sorted(ranked, reverse=True)[: config.universe_size])
        result[day.date().isoformat()] = frozenset(members)
    return result


def signal_evaluation_at(
    frame: pd.DataFrame,
    index: int,
    symbol: str,
    config: StrategyConfig,
) -> tuple[Signal | None, SignalEvaluation]:
    """Return the normal signal plus compact, persistent gate evidence."""

    timestamp = utc_timestamp(frame.iloc[index]["timestamp"])
    row = frame.iloc[index]
    reasons: list[str] = []
    metric_names = (
        "adx", "efficiency_ratio", "beta", "avg_quote_volume_20", "atr_pct",
        "momentum", "btc_close", "btc_ema50", "btc_ema200", "close", "ema50", "ema200",
    )
    metrics: dict[str, float | str | bool | None] = {
        name: float(row[name]) if name in row and _finite(row[name]) else None for name in metric_names
    }
    if index < max(2, config.warmup_bars - 1):
        reasons.append("WARMUP")
    if metrics["avg_quote_volume_20"] is None or float(metrics["avg_quote_volume_20"] or 0) < config.min_quote_volume:
        reasons.append("LOW_VOLUME")
    beta = metrics["beta"]
    if beta is None or not config.beta_min <= float(beta) <= config.beta_max:
        reasons.append("BETA")
    atr_pct = metrics["atr_pct"]
    if atr_pct is None or float(atr_pct) > config.max_atr_pct:
        reasons.append("VOLATILITY")
    signal = signal_at(frame, index, symbol, config)
    if signal is None and not reasons:
        reasons.append("NO_ENTRY_REGIME")
    if signal is not None:
        metrics["entry_regime"] = signal.reason
    evaluation = SignalEvaluation(
        timestamp=timestamp,
        symbol=symbol,
        passed=signal is not None,
        reasons=tuple(reasons),
        metrics=metrics,
        score=None if signal is None else signal.score,
    )
    return signal, evaluation


def squeeze_released_at(
    frame: pd.DataFrame,
    index: int,
    *,
    additional_release: bool = False,
) -> bool:
    """Return whether the selected row is in a valid squeeze-release window.

    Historical/closed-bar behavior remains a release from either of the two
    preceding bars.  A live runner may additionally supply a release observed
    inside the still-forming row; the selected row must still currently be out
    of squeeze.
    """

    if index < 2 or index >= len(frame):
        return False
    row = frame.iloc[index]
    prev1 = frame.iloc[index - 1]
    prev2 = frame.iloc[index - 2]
    current_is_released = not bool(row["squeeze_on"])
    closed_bar_release = current_is_released and (
        bool(prev1["squeeze_on"]) or bool(prev2["squeeze_on"])
    )
    return closed_bar_release or (current_is_released and bool(additional_release))


def _score_component(value: float, low: float, high: float) -> float:
    if high <= low:
        return 0.0
    return max(0.0, min(1.0, (float(value) - low) / (high - low)))


def signal_strength_score(
    row: pd.Series,
    direction: Direction,
    regime: str,
    config: StrategyConfig,
) -> float:
    """Rank already-valid signals so the portfolio can choose one best coin.

    This is not a new entry gate. ``signal_at`` still decides whether a setup
    is safe enough to trade; this score only compares setups that survived
    those gates.
    """

    if direction == "LONG":
        trend_flags = (
            row["btc_close"] > row["btc_ema50"],
            row["btc_close"] > row["btc_ema200"],
            row["close"] > row["ema50"],
            row["close"] > row["ema200"],
        )
        relative_strength = max(
            float(row["perf_72h"]) - float(row["btc_perf_72h"]),
            float(row["perf_14d"]) - float(row["btc_perf_14d"]),
        )
    else:
        trend_flags = (
            row["btc_close"] < row["btc_ema50"],
            row["btc_close"] < row["btc_ema200"],
            row["close"] < row["ema50"],
            row["close"] < row["ema200"],
        )
        relative_strength = max(
            float(row["btc_perf_72h"]) - float(row["perf_72h"]),
            float(row["btc_perf_14d"]) - float(row["perf_14d"]),
        )

    atr = max(float(row["atr"]), 1e-12)
    regime_adx = config.adx_threshold if regime == "SQUEEZE_BREAKOUT" else config.continuation_adx_threshold
    regime_efficiency = (
        config.efficiency_threshold
        if regime == "SQUEEZE_BREAKOUT"
        else config.continuation_efficiency_threshold
    )
    trend_score = sum(bool(flag) for flag in trend_flags) / len(trend_flags)
    relative_score = _score_component(relative_strength, 0.0, 0.10)
    momentum_score = _score_component(abs(float(row["momentum"])) / atr, config.continuation_momentum_atr, 1.50)
    adx_score = _score_component(float(row["adx"]), regime_adx, regime_adx + 20.0)
    efficiency_score = _score_component(float(row["efficiency_ratio"]), regime_efficiency, regime_efficiency + 0.40)
    volume_score = _score_component(
        float(row["avg_quote_volume_20"]) / max(config.min_quote_volume, 1e-12),
        1.0,
        5.0,
    )
    volatility_quality = 1.0 - _score_component(float(row["atr_pct"]), 0.0, config.max_atr_pct)

    score = 100.0 * (
        0.30 * trend_score
        + 0.20 * relative_score
        + 0.18 * momentum_score
        + 0.14 * adx_score
        + 0.12 * efficiency_score
        + 0.06 * volume_score
    )
    score *= 0.85 + 0.15 * volatility_quality
    if regime == "SQUEEZE_BREAKOUT":
        score += 3.0
    return round(score, 2)


def rank_signals(signals: Iterable[Signal]) -> list[Signal]:
    """Return deterministic best-first candidates for single-coin selection."""

    return sorted(signals, key=lambda signal: (float(signal.score), signal.symbol), reverse=True)


def signal_at(
    frame: pd.DataFrame,
    index: int,
    symbol: str,
    config: StrategyConfig = StrategyConfig(),
    *,
    additional_squeeze_release: bool = False,
) -> Signal | None:
    """Evaluate a signal at one closed or live-forming strategy row."""

    if config.entry_model == "mtf_v2":
        return _mtf_v2_signal_at(frame, index, symbol, config)

    if index < max(2, config.warmup_bars - 1) or index >= len(frame):
        return None
    row = frame.iloc[index]
    prev1 = frame.iloc[index - 1]
    required = (
        "atr",
        "adx",
        "efficiency_ratio",
        "atr_pct",
        "beta",
        "btc_close",
        "btc_ema50",
        "btc_ema200",
        "btc_perf_72h",
        "btc_perf_14d",
        "avg_quote_volume_20",
        "ema50",
        "ema200",
        "perf_72h",
        "perf_14d",
        "momentum",
    )
    if not all(_finite(row[column]) for column in required):
        return None
    if not _finite(row["close"]) or not _finite(row["open"]):
        return None
    if row["avg_quote_volume_20"] < config.min_quote_volume:
        return None
    if not _finite(row["avg_quote_volume_20"]):
        return None

    squeeze_released = squeeze_released_at(
        frame,
        index,
        additional_release=additional_squeeze_release,
    )
    if not config.beta_min <= row["beta"] <= config.beta_max or row["atr_pct"] > config.max_atr_pct:
        return None

    long_signal = (
        row["btc_close"] > row["btc_ema50"]
        and row["btc_close"] > row["btc_ema200"]
        and row["close"] > row["ema50"]
        and row["close"] > row["ema200"]
        and ((row["perf_14d"] > row["btc_perf_14d"]) or (row["perf_72h"] > row["btc_perf_72h"]))
        and row["momentum"] > 0
        and row["momentum"] > prev1["momentum"]
    )
    short_signal = (
        row["btc_close"] < row["btc_ema50"]
        and row["btc_close"] < row["btc_ema200"]
        and row["close"] < row["ema50"]
        and row["close"] < row["ema200"]
        and ((row["perf_14d"] < row["btc_perf_14d"]) or (row["perf_72h"] < row["btc_perf_72h"]))
        and row["momentum"] < 0
        and row["momentum"] < prev1["momentum"]
    )
    if not long_signal and not short_signal:
        return None

    direction: Direction = "LONG" if long_signal else "SHORT"
    if direction not in config.allowed_directions:
        return None
    squeeze_breakout = (
        squeeze_released
        and row["adx"] >= config.adx_threshold
        and row["efficiency_ratio"] >= config.efficiency_threshold
    )
    momentum_floor = float(row["atr"]) * config.continuation_momentum_atr
    if direction == "LONG":
        continuation_structure = (
            row["ema50"] > row["ema200"]
            and row["btc_ema50"] > row["btc_ema200"]
            and row["momentum"] >= momentum_floor
        )
    else:
        continuation_structure = (
            row["ema50"] < row["ema200"]
            and row["btc_ema50"] < row["btc_ema200"]
            and row["momentum"] <= -momentum_floor
        )
    trend_continuation = (
        not squeeze_released
        and row["adx"] >= config.continuation_adx_threshold
        and row["efficiency_ratio"] >= config.continuation_efficiency_threshold
        and continuation_structure
    )
    if not squeeze_breakout and not trend_continuation:
        return None
    entry_regime = "SQUEEZE_BREAKOUT" if squeeze_breakout else "TREND_CONTINUATION"
    reference = float(row["close"])
    stop_distance = float(row["atr"]) * config.stop_atr_multiplier
    if not _finite(stop_distance) or stop_distance <= 0:
        return None
    if direction == "LONG":
        stop = reference - stop_distance
        tp1 = reference + stop_distance * config.tp1_r_multiple
    else:
        stop = reference + stop_distance
        tp1 = reference - stop_distance * config.tp1_r_multiple
    if stop <= 0 or tp1 <= 0:
        return None

    estimated_round_trip_cost = reference * config.round_trip_cost_rate
    net_reward = abs(tp1 - reference) - estimated_round_trip_cost
    if net_reward / stop_distance < config.min_net_r_multiple:
        return None

    return Signal(
        symbol=symbol,
        direction=direction,
        timestamp=utc_timestamp(row["timestamp"]),
        reference_price=reference,
        atr=float(row["atr"]),
        stop_price=stop,
        tp1_price=tp1,
        beta=float(row["beta"]),
        cluster=_cluster_for_symbol(symbol, float(row["beta"])),
        reason=entry_regime,
        strategy_version=config.strategy_version,
        score=signal_strength_score(row, direction, entry_regime, config),
    )


def _mtf_v2_signal_at(
    frame: pd.DataFrame,
    index: int,
    symbol: str,
    config: StrategyConfig,
) -> Signal | None:
    """Time-horizon-correct 4H regime with a discrete 1H entry trigger.

    The higher timeframe owns market direction and risk scale. The lower
    timeframe only chooses a breakout or pullback-reclaim entry; it cannot
    reverse the closed 4H regime by itself.
    """

    if index < max(2, config.warmup_bars - 1) or index >= len(frame):
        return None
    row = frame.iloc[index]
    previous = frame.iloc[index - 1]
    required = (
        "atr", "risk_atr", "adx", "efficiency_ratio", "atr_pct", "beta",
        "btc_close", "btc_ema50", "btc_ema200", "ema20", "ema50", "ema200",
        "asset_regime_close", "asset_regime_ema50", "asset_regime_ema200",
        "asset_regime_atr", "prior_breakout_high", "prior_breakout_low",
        "trigger_volume_ratio", "avg_quote_volume_20", "perf_72h", "perf_14d",
        "btc_perf_72h", "btc_perf_14d", "momentum",
    )
    if not all(column in row and _finite(row[column]) for column in required):
        return None
    if row["avg_quote_volume_20"] < config.min_quote_volume:
        return None
    if not config.beta_min <= row["beta"] <= config.beta_max or row["atr_pct"] > config.max_atr_pct:
        return None
    if row["adx"] < config.continuation_adx_threshold:
        return None
    if row["efficiency_ratio"] < config.continuation_efficiency_threshold:
        return None

    long_regime = (
        row["btc_close"] > row["btc_ema200"]
        and row["btc_ema50"] > row["btc_ema200"]
        and row["asset_regime_close"] > row["asset_regime_ema50"] > row["asset_regime_ema200"]
    )
    short_regime = (
        row["btc_close"] < row["btc_ema200"]
        and row["btc_ema50"] < row["btc_ema200"]
        and row["asset_regime_close"] < row["asset_regime_ema50"] < row["asset_regime_ema200"]
    )
    if not long_regime and not short_regime:
        return None

    risk_atr = float(row["risk_atr"])
    if risk_atr <= 0:
        return None
    long_structure = row["close"] > row["ema20"] > row["ema50"] > row["ema200"]
    short_structure = row["close"] < row["ema20"] < row["ema50"] < row["ema200"]
    long_not_extended = (float(row["close"]) - float(row["ema20"])) / risk_atr <= config.max_extension_atr
    short_not_extended = (float(row["ema20"]) - float(row["close"])) / risk_atr <= config.max_extension_atr
    long_breakout = (
        long_regime and long_structure and long_not_extended
        and row["close"] > row["prior_breakout_high"]
        and row["trigger_volume_ratio"] >= config.trigger_volume_ratio
        and row["perf_72h"] > -0.02
    )
    short_breakout = (
        short_regime and short_structure and short_not_extended
        and row["close"] < row["prior_breakout_low"]
        and row["trigger_volume_ratio"] >= config.trigger_volume_ratio
        and row["perf_72h"] < 0.02
    )
    long_reclaim = (
        long_regime and long_structure and long_not_extended
        and _finite(previous.get("ema20"))
        and previous["close"] <= previous["ema20"]
        and row["close"] > row["open"]
        and row["trigger_volume_ratio"] >= 0.75
    )
    short_reclaim = (
        short_regime and short_structure and short_not_extended
        and _finite(previous.get("ema20"))
        and previous["close"] >= previous["ema20"]
        and row["close"] < row["open"]
        and row["trigger_volume_ratio"] >= 0.75
    )
    if not any((long_breakout, short_breakout, long_reclaim, short_reclaim)):
        return None

    direction: Direction = "LONG" if long_breakout or long_reclaim else "SHORT"
    if direction not in config.allowed_directions:
        return None
    entry_regime = "MTF_BREAKOUT" if long_breakout or short_breakout else "MTF_PULLBACK_RECLAIM"
    reference = float(row["close"])
    stop_distance = risk_atr * config.stop_atr_multiplier
    if direction == "LONG":
        stop = reference - stop_distance
        tp1 = reference + stop_distance * config.tp1_r_multiple
    else:
        stop = reference + stop_distance
        tp1 = reference - stop_distance * config.tp1_r_multiple
    if stop <= 0 or tp1 <= 0:
        return None
    net_reward = abs(tp1 - reference) - reference * config.round_trip_cost_rate
    if net_reward / stop_distance < config.min_net_r_multiple:
        return None
    score = signal_strength_score(row, direction, "TREND_CONTINUATION", config)
    if entry_regime == "MTF_BREAKOUT":
        score += 3.0
    return Signal(
        symbol=symbol,
        direction=direction,
        timestamp=utc_timestamp(row["timestamp"]),
        reference_price=reference,
        atr=risk_atr,
        stop_price=stop,
        tp1_price=tp1,
        beta=float(row["beta"]),
        cluster=_cluster_for_symbol(symbol, float(row["beta"])),
        reason=entry_regime,
        strategy_version=config.strategy_version,
        score=round(score, 2),
    )


class ExecutionSimulator:
    """Conservative fill model shared by backtest and paper trading."""

    def __init__(self, config: StrategyConfig = StrategyConfig()) -> None:
        self.config = config

    def fill(self, side: Side, raw_price: float, qty: float) -> Fill:
        if not _finite(raw_price) or raw_price <= 0 or not _finite(qty) or qty <= 0:
            raise ValueError("fill fiyatı ve miktarı pozitif/sonlu olmalı")
        # Spread/slippage worsen the execution price.  Exchange commission is
        # charged separately below and must not be embedded in price as well.
        cost_rate = self.config.execution_impact_rate
        sign = 1.0 if side == "BUY" else -1.0
        execution_price = raw_price * (1.0 + sign * cost_rate)
        fee = abs(execution_price * qty) * self.config.taker_fee_rate
        execution_cost = abs(execution_price - raw_price) * qty
        return Fill(side, raw_price, execution_price, qty, fee, execution_cost)

    @staticmethod
    def entry_side(direction: Direction) -> Side:
        return "BUY" if direction == "LONG" else "SELL"

    @staticmethod
    def exit_side(direction: Direction) -> Side:
        return "SELL" if direction == "LONG" else "BUY"

    def stop_hit(self, position: Position, bar: pd.Series) -> bool:
        return bool(bar["low"] <= position.current_stop) if position.is_long else bool(bar["high"] >= position.current_stop)

    def target_hit(self, position: Position, bar: pd.Series) -> bool:
        return bool(bar["high"] >= position.tp1_price) if position.is_long else bool(bar["low"] <= position.tp1_price)

    def gap_or_level_price(self, position: Position, bar: pd.Series) -> float:
        if position.is_long and float(bar["open"]) < position.current_stop:
            return float(bar["open"])
        if position.is_short and float(bar["open"]) > position.current_stop:
            return float(bar["open"])
        if self.config.gap_slippage_pct == 0:
            return position.current_stop
        if position.is_long:
            return position.current_stop * (1.0 - self.config.gap_slippage_pct)
        return position.current_stop * (1.0 + self.config.gap_slippage_pct)

    def entry_from_bar(self, signal: Signal, bar: pd.Series, qty: float) -> tuple[Fill, Position]:
        fill = self.fill(self.entry_side(signal.direction), float(bar["open"]), qty)
        stop_distance = abs(signal.stop_price - signal.reference_price)
        target_distance = abs(signal.tp1_price - signal.reference_price)
        if signal.direction == "LONG":
            stop_price = fill.execution_price - stop_distance
            tp1_price = fill.execution_price + target_distance
        else:
            stop_price = fill.execution_price + stop_distance
            tp1_price = fill.execution_price - target_distance
        position = Position(
            position_id=uuid.uuid4().hex,
            symbol=signal.symbol,
            direction=signal.direction,
            cluster=signal.cluster,
            entry_time=utc_timestamp(bar["timestamp"]),
            entry_price=fill.execution_price,
            original_qty=qty,
            remaining_qty=qty,
            initial_stop=stop_price,
            current_stop=stop_price,
            tp1_price=tp1_price,
            favorable_price=fill.execution_price,
        )
        return fill, position

    def exit_fill(self, position: Position, raw_price: float, qty: float) -> Fill:
        return self.fill(self.exit_side(position.direction), raw_price, qty)


class RiskManager:
    def __init__(self, config: StrategyConfig = StrategyConfig()) -> None:
        self.config = config

    def evaluate_halts(self, state: PortfolioState, timestamp: pd.Timestamp) -> str | None:
        """Refresh time-bound halts and proactively evaluate portfolio breakers."""

        state.refresh_day(timestamp)
        if (
            state.halted_reason in {"CONSECUTIVE_LOSSES", "DAILY_LOSS_LIMIT"}
            and state.halted_until is not None
            and utc_timestamp(timestamp) >= utc_timestamp(state.halted_until)
        ):
            state.halted_reason = None
            state.halted_until = None
            state.consecutive_losses = 0
        if state.halted_reason:
            return state.halted_reason
        daily_loss = max(0.0, (state.daily_start_equity - state.equity) / state.daily_start_equity)
        if daily_loss >= self.config.daily_loss_limit:
            state.halted_reason = "DAILY_LOSS_LIMIT"
            state.halted_until = utc_timestamp(timestamp) + pd.Timedelta(hours=self.config.daily_loss_halt_hours)
            return state.halted_reason
        if state.drawdown >= self.config.max_drawdown:
            state.halted_reason = "MAX_DRAWDOWN"
            return state.halted_reason
        return None

    def can_open(self, state: PortfolioState, signal: Signal, *, timestamp: pd.Timestamp) -> tuple[bool, str]:
        halted_reason = self.evaluate_halts(state, timestamp)
        if halted_reason:
            return False, halted_reason
        if any(position.symbol == signal.symbol for position in state.open_positions):
            return False, "SYMBOL_ALREADY_OPEN"
        if len(state.positions) >= self.config.max_positions:
            return False, "MAX_POSITIONS"
        cluster_positions = [p for p in state.open_positions if p.cluster == signal.cluster]
        if len(cluster_positions) >= self.config.max_cluster_positions:
            return False, "MAX_CLUSTER_POSITIONS"
        if state.open_risk >= state.equity * self.config.max_total_risk:
            return False, "MAX_TOTAL_RISK"
        cluster_risk = sum(position.stop_risk for position in cluster_positions)
        if cluster_risk >= state.equity * self.config.max_cluster_risk:
            return False, "MAX_CLUSTER_RISK"
        if sum(abs(p.entry_price * p.remaining_qty) for p in state.open_positions) >= state.equity * self.config.max_gross_notional:
            return False, "MAX_GROSS_NOTIONAL"
        return True, "OK"

    def size_position(
        self,
        state: PortfolioState,
        signal: Signal,
        *,
        entry_price: float | None = None,
    ) -> float:
        entry = float(entry_price if entry_price is not None else signal.reference_price)
        stop_distance = abs(signal.stop_price - signal.reference_price)
        estimated_stop = entry - stop_distance if signal.direction == "LONG" else entry + stop_distance
        estimated_cost = (entry + estimated_stop) * self.config.one_way_cost_rate
        risk_per_unit = stop_distance + estimated_cost
        if risk_per_unit <= 0:
            return 0.0
        cluster_open_risk = sum(
            p.stop_risk
            for p in state.open_positions
            if p.cluster == signal.cluster
        )
        risk_budget = min(
            state.equity * self.config.risk_per_trade,
            max(0.0, state.equity * self.config.max_total_risk - state.open_risk),
            max(0.0, state.equity * self.config.max_cluster_risk - cluster_open_risk),
        )
        qty = risk_budget / risk_per_unit

        current_gross = sum(abs(p.entry_price * p.remaining_qty) for p in state.open_positions)
        # Reserve enough equity for every open stop plus the candidate's risk.
        # This prevents a portfolio opened exactly at the gross cap from
        # breaching it immediately after fees or an adverse move toward stops.
        projected_equity_floor = max(0.0, state.equity - state.open_risk - risk_budget)
        gross_limit_at_risk = projected_equity_floor * self.config.max_gross_notional
        gross_room = max(0.0, gross_limit_at_risk - current_gross)
        symbol_cap_qty = state.equity * self.config.max_symbol_notional / entry
        allocation_cap_qty = state.equity * self.config.target_position_allocation / entry
        gross_cap_qty = gross_room / entry
        return max(0.0, min(qty, symbol_cap_qty, allocation_cap_qty, gross_cap_qty))

    def register_close(self, state: PortfolioState, net_pnl: float, timestamp: pd.Timestamp | None = None) -> None:
        state.realized_pnl += net_pnl
        if net_pnl < 0:
            state.consecutive_losses += 1
            if state.consecutive_losses >= self.config.max_consecutive_losses:
                state.halted_reason = "CONSECUTIVE_LOSSES"
                close_time = utc_timestamp(timestamp or pd.Timestamp.now(tz="UTC"))
                state.halted_until = close_time + pd.Timedelta(days=1)
        else:
            state.consecutive_losses = 0


def signed_gross_pnl(position: Position, exit_price: float, qty: float) -> float:
    if position.is_long:
        return (exit_price - position.entry_price) * qty
    return (position.entry_price - exit_price) * qty


def apply_entry_fee(state: PortfolioState, position: Position, fee: float) -> None:
    """Charge an entry fee once and include it in position-level net PnL."""

    if not _finite(fee) or fee < 0:
        raise ValueError("giriş komisyonu negatif veya geçersiz olamaz")
    position.fees += fee
    position.realized_pnl -= fee
    state.cash -= fee
    state.fees += fee


def apply_execution_cost(state: PortfolioState, fill: Fill) -> None:
    """Track spread/slippage impact already embedded in an execution price."""

    if not _finite(fill.execution_cost) or fill.execution_cost < 0:
        raise ValueError("execution maliyeti negatif veya geçersiz olamaz")
    state.execution_costs += fill.execution_cost


def apply_funding(state: PortfolioState, position: Position, funding_rate: float) -> float:
    notional = abs(position.entry_price * position.remaining_qty)
    payment = notional * funding_rate if position.is_long else -notional * funding_rate
    position.funding += payment
    # A positive payment is a cost; a negative payment is income.  Carry it
    # into the position ledger so closed-trade net PnL reconciles with cash.
    position.realized_pnl -= payment
    state.funding += payment
    state.cash -= payment
    state.events.append(
        {
            "event": "FUNDING",
            "position_id": position.position_id,
            "timestamp": position.last_processed_candle.isoformat() if position.last_processed_candle else None,
            "amount": payment,
        }
    )
    return payment


def mark_to_market(state: PortfolioState, prices: Mapping[str, float]) -> float:
    unrealized = 0.0
    for position in state.open_positions:
        price = prices.get(position.symbol)
        if price is None:
            continue
        unrealized += signed_gross_pnl(position, float(price), position.remaining_qty)
    state.unrealized_pnl = unrealized
    equity = state.cash + unrealized
    state.record_equity(equity)
    return equity


def _bar_exit_and_update(
    state: PortfolioState,
    position: Position,
    bar: pd.Series,
    bar_index: int,
    execution: ExecutionSimulator,
    risk: RiskManager,
    config: StrategyConfig,
    event_sink: Any | None = None,
) -> None:
    """Process one closed bar, with conservative stop-first ordering."""

    timestamp = utc_timestamp(bar["timestamp"])
    tp1_was_hit = position.tp1_hit
    position.last_processed_candle = timestamp
    position.bars_held += 1

    # If both stop and target are touched in the same OHLC bar, stop wins.
    if execution.stop_hit(position, bar):
        exit_qty = position.remaining_qty
        raw_exit = execution.gap_or_level_price(position, bar)
        fill = execution.exit_fill(position, raw_exit, exit_qty)
        apply_execution_cost(state, fill)
        gross = signed_gross_pnl(position, fill.execution_price, exit_qty)
        net = gross - fill.fee + position.realized_pnl
        position.fees += fill.fee
        position.realized_pnl = net
        position.remaining_qty = 0.0
        position.status = "CLOSED"
        position.exit_time = timestamp
        position.exit_price = fill.execution_price
        position.exit_reason = "TRAILING_STOP_EXIT" if position.tp1_hit else "STOP_LOSS_EXIT"
        state.cash += gross - fill.fee
        state.fees += fill.fee
        risk.register_close(state, net, timestamp)
        if event_sink is not None:
            event_sink(
                event_id=f"{position.position_id}:exit:{timestamp.isoformat()}",
                event_type="EXIT",
                event_time=timestamp.isoformat(),
                position=position,
                cash_delta=gross - fill.fee,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "CLOSE",
                    "price": fill.execution_price,
                    "qty": exit_qty,
                    "net_pnl": gross - fill.fee,
                    "fees": fill.fee,
                    "funding": position.funding,
                    "timestamp": timestamp.isoformat(),
                    "reason": position.exit_reason,
                },
            )
        state.closed_trades.append(position_to_trade(position))
        state.events.append({"event": "EXIT", "reason": position.exit_reason, "position_id": position.position_id})
        del state.positions[position.position_id]
        return

    # Favorable excursion is only used for future bars after the stop-first
    # decision above, avoiding same-bar optimistic trailing.
    if position.is_long:
        position.favorable_price = max(position.favorable_price, float(bar["high"]))
    else:
        position.favorable_price = min(position.favorable_price, float(bar["low"]))

    if not position.tp1_hit and execution.target_hit(position, bar):
        sold_qty = position.original_qty * config.tp1_fraction
        raw_tp = position.tp1_price
        fill = execution.exit_fill(position, raw_tp, sold_qty)
        apply_execution_cost(state, fill)
        gross = signed_gross_pnl(position, fill.execution_price, sold_qty)
        net = gross - fill.fee
        position.remaining_qty -= sold_qty
        position.tp1_hit = True
        position.realized_pnl += net
        position.fees += fill.fee
        state.cash += net
        state.fees += fill.fee
        if event_sink is not None:
            event_sink(
                event_id=f"{position.position_id}:tp1:{timestamp.isoformat()}",
                event_type="PARTIAL_TP1",
                event_time=timestamp.isoformat(),
                position=position,
                cash_delta=net,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "PARTIAL_TP1",
                    "price": fill.execution_price,
                    "qty": sold_qty,
                    "net_pnl": net,
                    "fees": fill.fee,
                    "funding": 0.0,
                    "timestamp": timestamp.isoformat(),
                    "reason": "TP1_1.5R_HIT",
                },
            )
        state.events.append(
            {
                "event": "PARTIAL_TP1",
                "position_id": position.position_id,
                "timestamp": timestamp.isoformat(),
                "price": fill.execution_price,
                "qty": sold_qty,
                "net_pnl": net,
            }
        )
        # Fee-adjusted breakeven for the remaining leg.
        remaining_cost = position.entry_price * config.round_trip_cost_rate
        if position.is_long:
            position.current_stop = max(position.current_stop, position.entry_price + remaining_cost)
        else:
            position.current_stop = min(position.current_stop, position.entry_price - remaining_cost)

    # TP1 moves the stop to cost-adjusted breakeven first.  ATR trailing starts
    # from the next closed bar, keeping the two state transitions explicit.
    if tp1_was_hit and position.remaining_qty > 0:
        trailing_atr = float(bar.get("risk_atr", bar["atr"]))
        if position.is_long:
            candidate = position.favorable_price - trailing_atr * config.trailing_atr_multiplier
            position.current_stop = max(position.current_stop, candidate)
        else:
            candidate = position.favorable_price + trailing_atr * config.trailing_atr_multiplier
            position.current_stop = min(position.current_stop, candidate)

    if position.bars_held >= config.effective_max_hold_bars:
        exit_qty = position.remaining_qty
        fill = execution.exit_fill(position, float(bar["close"]), exit_qty)
        apply_execution_cost(state, fill)
        gross = signed_gross_pnl(position, fill.execution_price, exit_qty)
        net = gross - fill.fee + position.realized_pnl
        position.fees += fill.fee
        position.realized_pnl = net
        state.cash += gross - fill.fee
        state.fees += fill.fee
        position.remaining_qty = 0.0
        position.status = "CLOSED"
        position.exit_time = timestamp
        position.exit_price = fill.execution_price
        position.exit_reason = "TIME_EXIT"
        risk.register_close(state, net, timestamp)
        if event_sink is not None:
            event_sink(
                event_id=f"{position.position_id}:time-exit:{timestamp.isoformat()}",
                event_type="TIME_EXIT",
                event_time=timestamp.isoformat(),
                position=position,
                cash_delta=gross - fill.fee,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "CLOSE",
                    "price": fill.execution_price,
                    "qty": exit_qty,
                    "net_pnl": gross - fill.fee,
                    "fees": fill.fee,
                    "funding": position.funding,
                    "timestamp": timestamp.isoformat(),
                    "reason": "TIME_EXIT",
                },
            )
        state.closed_trades.append(position_to_trade(position))
        state.events.append({"event": "EXIT", "reason": "TIME_EXIT", "position_id": position.position_id})
        del state.positions[position.position_id]


def tick_exit_and_update(
    state: PortfolioState,
    position: Position,
    price: float,
    timestamp: pd.Timestamp,
    execution: ExecutionSimulator,
    risk: RiskManager,
    config: StrategyConfig,
    *,
    atr: float | None = None,
    event_key: str | None = None,
    event_sink: Any | None = None,
) -> str | None:
    """Process one live trade tick using the same accounting as bar exits.

    Signals remain candle-close based, but an open paper position must be able to
    react between candle closes.  The tick model is deliberately conservative:
    stop checks happen before favorable-price/TP updates, TP1 is filled at the
    observed tick, and ATR trailing begins on the tick after TP1 (not on the same
    tick).  ``atr`` is the latest completed strategy-candle ATR, never an
    intrabar value.
    """

    timestamp = utc_timestamp(timestamp)
    if not _finite(price) or float(price) <= 0:
        raise ValueError("tick fiyatı pozitif ve sonlu olmalı")
    price = float(price)
    tick_key = event_key or timestamp.isoformat()
    tp1_was_hit = position.tp1_hit

    # A single trade tick has an unambiguous order.  Protective stop wins when
    # the observed price is already beyond it.
    stop_hit = price <= position.current_stop if position.is_long else price >= position.current_stop
    if stop_hit:
        exit_qty = position.remaining_qty
        fill = execution.exit_fill(position, price, exit_qty)
        apply_execution_cost(state, fill)
        gross = signed_gross_pnl(position, fill.execution_price, exit_qty)
        net = gross - fill.fee + position.realized_pnl
        position.fees += fill.fee
        position.realized_pnl = net
        position.remaining_qty = 0.0
        position.status = "CLOSED"
        position.exit_time = timestamp
        position.exit_price = fill.execution_price
        position.exit_reason = "TRAILING_STOP_EXIT" if position.tp1_hit else "STOP_LOSS_EXIT"
        state.cash += gross - fill.fee
        state.fees += fill.fee
        risk.register_close(state, net, timestamp)
        if event_sink is not None:
            event_sink(
                event_id=f"{position.position_id}:tick-exit:{tick_key}",
                event_type="EXIT",
                event_time=timestamp.isoformat(),
                position=position,
                cash_delta=gross - fill.fee,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "CLOSE",
                    "price": fill.execution_price,
                    "qty": exit_qty,
                    "net_pnl": gross - fill.fee,
                    "fees": fill.fee,
                    "funding": position.funding,
                    "timestamp": timestamp.isoformat(),
                    "reason": position.exit_reason,
                },
            )
        state.closed_trades.append(position_to_trade(position))
        state.events.append({"event": "EXIT", "reason": position.exit_reason, "position_id": position.position_id})
        del state.positions[position.position_id]
        return position.exit_reason

    if position.is_long:
        position.favorable_price = max(position.favorable_price, price)
    else:
        position.favorable_price = min(position.favorable_price, price)

    if not position.tp1_hit:
        target_hit = price >= position.tp1_price if position.is_long else price <= position.tp1_price
        if target_hit:
            sold_qty = min(position.remaining_qty, position.original_qty * config.tp1_fraction)
            fill = execution.exit_fill(position, price, sold_qty)
            apply_execution_cost(state, fill)
            gross = signed_gross_pnl(position, fill.execution_price, sold_qty)
            net = gross - fill.fee
            position.remaining_qty -= sold_qty
            position.tp1_hit = True
            position.realized_pnl += net
            position.fees += fill.fee
            state.cash += net
            state.fees += fill.fee
            if event_sink is not None:
                event_sink(
                    event_id=f"{position.position_id}:tick-tp1:{tick_key}",
                    event_type="PARTIAL_TP1",
                    event_time=timestamp.isoformat(),
                    position=position,
                    cash_delta=net,
                    history={
                        "position_id": position.position_id,
                        "symbol": position.symbol,
                        "direction": position.direction,
                        "action": "PARTIAL_TP1",
                        "price": fill.execution_price,
                        "qty": sold_qty,
                        "net_pnl": net,
                        "fees": fill.fee,
                        "funding": 0.0,
                        "timestamp": timestamp.isoformat(),
                        "reason": "TP1_1.5R_HIT_TICK",
                    },
                )
            state.events.append(
                {
                    "event": "PARTIAL_TP1",
                    "position_id": position.position_id,
                    "timestamp": timestamp.isoformat(),
                    "price": fill.execution_price,
                    "qty": sold_qty,
                    "net_pnl": net,
                }
            )
            remaining_cost = position.entry_price * config.round_trip_cost_rate
            if position.is_long:
                position.current_stop = max(position.current_stop, position.entry_price + remaining_cost)
            else:
                position.current_stop = min(position.current_stop, position.entry_price - remaining_cost)
            # The caller persists the breakeven snapshot after this transition.
            return "PARTIAL_TP1"

    # Do not trail on the same tick that first touches TP1.  The ATR comes from
    # the latest closed 4H frame and therefore cannot peek into the current tick.
    if tp1_was_hit and position.remaining_qty > 0 and atr is not None and _finite(atr) and float(atr) > 0:
        if position.is_long:
            candidate = position.favorable_price - float(atr) * config.trailing_atr_multiplier
            position.current_stop = max(position.current_stop, candidate)
        else:
            candidate = position.favorable_price + float(atr) * config.trailing_atr_multiplier
            position.current_stop = min(position.current_stop, candidate)
    return None


def position_to_trade(position: Position) -> dict[str, Any]:
    data = asdict(position)
    data["entry_time"] = utc_timestamp(position.entry_time).isoformat()
    data["last_processed_candle"] = (
        utc_timestamp(position.last_processed_candle).isoformat() if position.last_processed_candle is not None else None
    )
    data["exit_time"] = utc_timestamp(position.exit_time).isoformat() if position.exit_time is not None else None
    data["net_pnl"] = position.realized_pnl
    return data


def close_position_at_price(
    state: PortfolioState,
    position: Position,
    price: float,
    timestamp: pd.Timestamp,
    execution: ExecutionSimulator,
    risk: RiskManager,
    *,
    reason: str,
    event_key: str | None = None,
    event_sink: Any | None = None,
) -> str:
    """Close one position at an observed market price and reconcile it."""

    timestamp = utc_timestamp(timestamp)
    if not _finite(price) or float(price) <= 0:
        raise ValueError("kapanış fiyatı pozitif ve sonlu olmalı")
    price = float(price)
    exit_qty = position.remaining_qty
    fill = execution.exit_fill(position, price, exit_qty)
    apply_execution_cost(state, fill)
    gross = signed_gross_pnl(position, fill.execution_price, exit_qty)
    net = gross - fill.fee + position.realized_pnl
    position.fees += fill.fee
    position.realized_pnl = net
    position.remaining_qty = 0.0
    position.status = "CLOSED"
    position.exit_time = timestamp
    position.exit_price = fill.execution_price
    position.exit_reason = reason
    state.cash += gross - fill.fee
    state.fees += fill.fee
    risk.register_close(state, net, timestamp)
    if event_sink is not None:
        event_sink(
            event_id=f"{position.position_id}:{reason}:{event_key or timestamp.isoformat()}",
            event_type=reason,
            event_time=timestamp.isoformat(),
            position=position,
            cash_delta=gross - fill.fee,
            history={
                "position_id": position.position_id,
                "symbol": position.symbol,
                "direction": position.direction,
                "action": "CLOSE",
                "price": fill.execution_price,
                "qty": exit_qty,
                "net_pnl": gross - fill.fee,
                "fees": fill.fee,
                "funding": position.funding,
                "timestamp": timestamp.isoformat(),
                "reason": reason,
            },
        )
    state.closed_trades.append(position_to_trade(position))
    state.events.append({"event": reason, "position_id": position.position_id})
    del state.positions[position.position_id]
    return reason


def force_flatten(
    state: PortfolioState,
    prices: Mapping[str, float],
    timestamp: pd.Timestamp,
    execution: ExecutionSimulator,
    risk: RiskManager,
    *,
    reason: str = "MAX_DRAWDOWN_FLATTEN",
    event_sink: Any | None = None,
) -> None:
    """Close all positions at the next available conservative market price."""

    timestamp = utc_timestamp(timestamp)
    for position in list(state.open_positions):
        price = prices.get(position.symbol)
        if price is None:
            continue
        exit_qty = position.remaining_qty
        fill = execution.exit_fill(position, float(price), exit_qty)
        apply_execution_cost(state, fill)
        gross = signed_gross_pnl(position, fill.execution_price, exit_qty)
        leg_net = gross - fill.fee
        total_net = position.realized_pnl + leg_net
        position.fees += fill.fee
        position.realized_pnl = total_net
        position.remaining_qty = 0.0
        position.status = "CLOSED"
        position.exit_time = timestamp
        position.exit_price = fill.execution_price
        position.exit_reason = reason
        state.cash += leg_net
        state.fees += fill.fee
        risk.register_close(state, total_net, timestamp)
        if event_sink is not None:
            event_sink(
                event_id=f"{position.position_id}:flatten:{timestamp.isoformat()}",
                event_type=reason,
                event_time=timestamp.isoformat(),
                position=position,
                cash_delta=leg_net,
                history={
                    "position_id": position.position_id,
                    "symbol": position.symbol,
                    "direction": position.direction,
                    "action": "CLOSE",
                    "price": fill.execution_price,
                    "qty": exit_qty,
                    "net_pnl": leg_net,
                    "fees": fill.fee,
                    "funding": position.funding,
                    "timestamp": timestamp.isoformat(),
                    "reason": reason,
                },
            )
        state.closed_trades.append(position_to_trade(position))
        state.events.append({"event": reason, "position_id": position.position_id})
        del state.positions[position.position_id]
    state.halted_reason = reason


@dataclass(frozen=True)
class BacktestExecutionAssumptions:
    """Server-owned execution stress inputs; never part of the customer strategy."""

    entry_delay_bars: int = 0
    entry_fill_ratio: float = 1.0

    def __post_init__(self) -> None:
        if isinstance(self.entry_delay_bars, bool) or not isinstance(self.entry_delay_bars, int):
            raise ValueError("entry_delay_bars tamsayı olmalı")
        if not 0 <= self.entry_delay_bars <= 10:
            raise ValueError("entry_delay_bars 0 ile 10 arasında olmalı")
        if isinstance(self.entry_fill_ratio, bool) or not _finite(self.entry_fill_ratio) or not 0 < self.entry_fill_ratio <= 1:
            raise ValueError("entry_fill_ratio 0 ile 1 arasında olmalı")


class BacktestRunner:
    """Chronological portfolio backtester using the same execution model as paper trading."""

    def __init__(
        self,
        config: StrategyConfig = StrategyConfig(),
        execution_assumptions: BacktestExecutionAssumptions | None = None,
    ) -> None:
        self.config = config
        self.execution = ExecutionSimulator(config)
        self.risk = RiskManager(config)
        self.execution_assumptions = execution_assumptions or BacktestExecutionAssumptions()
        self.last_decisions = pd.DataFrame()

    def run(
        self,
        asset_frames: Mapping[str, pd.DataFrame],
        btc_frame: pd.DataFrame,
        *,
        funding_frames: Mapping[str, pd.DataFrame] | None = None,
        universe_by_day: Mapping[str, frozenset[str]] | None = None,
        trade_start_at: pd.Timestamp | datetime | str | None = None,
    ) -> tuple[PortfolioState, pd.DataFrame]:
        if not asset_frames:
            raise DataQualityError("backtest için asset verisi yok")
        funding_frames = funding_frames or {}
        if universe_by_day is None and self.config.dynamic_universe:
            universe_by_day = build_point_in_time_universe(asset_frames, self.config)
        universe_by_day = universe_by_day or {}
        prepared: dict[str, pd.DataFrame] = {}
        for symbol, frame in asset_frames.items():
            prepared[symbol] = prepare_symbol_frame(frame, btc_frame, self.config)
        indexed_prepared = {
            symbol: frame.set_index("timestamp", drop=False) for symbol, frame in prepared.items()
        }
        frame_indices = {
            symbol: {utc_timestamp(timestamp): int(index) for index, timestamp in enumerate(frame["timestamp"])}
            for symbol, frame in prepared.items()
        }
        timestamps = sorted({timestamp for frame in prepared.values() for timestamp in frame["timestamp"]})
        state = PortfolioState(self.config.initial_capital, self.config.initial_capital)
        pending: dict[str, tuple[Signal, int]] = {}
        cooldown_until: dict[str, pd.Timestamp] = {}
        equity_rows: list[dict[str, Any]] = []
        decision_rows: list[dict[str, Any]] = []
        trade_start = utc_timestamp(trade_start_at) if trade_start_at is not None else None

        for global_index, timestamp_value in enumerate(timestamps):
            timestamp = utc_timestamp(timestamp_value)
            trading_enabled = trade_start is None or timestamp >= trade_start
            state.refresh_day(timestamp)
            rows_at_time: dict[str, pd.Series] = {}
            for symbol, indexed_frame in indexed_prepared.items():
                if timestamp in indexed_frame.index:
                    rows_at_time[symbol] = indexed_frame.loc[timestamp]

            # Manage existing positions first.  A stopped position cannot be
            # replaced by a same-candle signal.
            for position in list(state.open_positions):
                bar = rows_at_time.get(position.symbol)
                if bar is None:
                    continue
                position_id = position.position_id
                position_symbol = position.symbol
                funding = funding_frames.get(position.symbol)
                if funding is not None and not funding.empty:
                    rates = funding[funding["timestamp"] == timestamp]
                    for _, funding_row in rates.iterrows():
                        apply_funding(state, position, float(funding_row["funding_rate"]))
                _bar_exit_and_update(state, position, bar, global_index, self.execution, self.risk, self.config)
                if position_id not in state.positions:
                    cooldown_until[position_symbol] = timestamp + self.config.timeframe_delta * self.config.cooldown_bars

            prices = {symbol: float(row["close"]) for symbol, row in rows_at_time.items()}
            mark_to_market(state, prices)
            halted_reason = self.risk.evaluate_halts(state, timestamp)
            if halted_reason:
                pending.clear()
            if state.drawdown >= self.config.max_drawdown and state.positions:
                force_flatten(
                    state,
                    prices,
                    timestamp,
                    self.execution,
                    self.risk,
                    reason="MAX_DRAWDOWN_FLATTEN",
                )
                mark_to_market(state, prices)
            permanent_halt = (
                state.halted_reason in {"MAX_DRAWDOWN", "MAX_DRAWDOWN_FLATTEN"}
                and not state.positions
            )

            # Pending next-bar entries are executed at the next bar open.
            for symbol, (signal, eligible_bar_index) in list(pending.items()):
                bar = rows_at_time.get(symbol)
                if bar is None or signal.timestamp >= timestamp or global_index < eligible_bar_index:
                    continue
                allowed, _reason = self.risk.can_open(state, signal, timestamp=timestamp)
                if not allowed:
                    del pending[symbol]
                    continue
                expected_entry = self.execution.fill(
                    self.execution.entry_side(signal.direction),
                    float(bar["open"]),
                    1.0,
                ).execution_price
                requested_qty = self.risk.size_position(state, signal, entry_price=expected_entry)
                qty = requested_qty * self.execution_assumptions.entry_fill_ratio
                if qty <= 0:
                    del pending[symbol]
                    continue
                fill, position = self.execution.entry_from_bar(signal, bar, qty)
                apply_execution_cost(state, fill)
                position.entry_bar_index = global_index
                position.last_processed_candle = timestamp
                state.positions[position.position_id] = position
                apply_entry_fee(state, position, fill.fee)
                state.events.append(
                    {
                        "event": "ENTRY",
                        "position_id": position.position_id,
                        "symbol": symbol,
                        "direction": position.direction,
                        "entry_regime": signal.reason,
                        "timestamp": timestamp.isoformat(),
                        "price": fill.execution_price,
                        "qty": qty,
                        "requested_qty": requested_qty,
                        "fill_ratio": self.execution_assumptions.entry_fill_ratio,
                        "entry_delay_bars": self.execution_assumptions.entry_delay_bars,
                    }
                )
                del pending[symbol]

            # Signals are evaluated only after the current bar is closed.  Rank
            # all valid candidates first, then schedule the best available one
            # (the default portfolio has one slot).
            available_slots = (
                0
                if permanent_halt
                else max(0, self.config.max_positions - len(state.positions) - len(pending))
            )
            if available_slots > 0 and trading_enabled:
                candidates: list[Signal] = []
                daily_members = universe_by_day.get(timestamp.date().isoformat())
                for symbol, frame in prepared.items():
                    if daily_members is not None and symbol not in daily_members:
                        continue
                    row = rows_at_time.get(symbol)
                    if row is None or symbol in pending:
                        continue
                    frame_index = frame_indices[symbol][timestamp]
                    signal, evaluation = signal_evaluation_at(frame, frame_index, symbol, self.config)
                    decision_rows.append({
                        "timestamp": timestamp.isoformat(),
                        "symbol": symbol,
                        "passed": bool(evaluation.passed),
                        "reasons": json.dumps(list(evaluation.reasons), separators=(",", ":")),
                        "score": evaluation.score,
                        "risk_reason": evaluation.risk_reason,
                    })
                    if signal is None:
                        continue
                    if symbol in cooldown_until and timestamp < cooldown_until[symbol]:
                        continue
                    if any(position.symbol == symbol for position in state.open_positions):
                        continue
                    candidates.append(signal)

                for signal in rank_signals(candidates):
                    if len(pending) >= self.config.max_positions - len(state.positions):
                        break
                    allowed, risk_reason = self.risk.can_open(state, signal, timestamp=timestamp)
                    if allowed:
                        pending[signal.symbol] = (
                            signal,
                            global_index + 1 + self.execution_assumptions.entry_delay_bars,
                        )
                    else:
                        decision_rows.append({
                            "timestamp": timestamp.isoformat(),
                            "symbol": signal.symbol,
                            "passed": False,
                            "reasons": "[]",
                            "score": signal.score,
                            "risk_reason": risk_reason,
                        })

            mark_to_market(state, prices)
            if trading_enabled:
                equity_rows.append(
                    {
                        "timestamp": timestamp,
                        "equity": state.equity,
                        "cash": state.cash,
                        "realized_pnl": state.realized_total,
                        "fees": state.fees,
                        "funding": state.funding,
                        "open_positions": len(state.positions),
                        "gross_notional": state.gross_notional,
                        "open_risk": state.open_risk,
                        "drawdown": state.drawdown,
                    }
                )
            # MAX_DRAWDOWN has no expiry. Once all positions are flat, later
            # market bars cannot change accounting or restore eligibility.
            if permanent_halt:
                break

        # Mark open positions at the final available close.  They remain open
        # in the report instead of being silently omitted.
        if prepared:
            final_prices = {
                symbol: float(frame.iloc[-1]["close"]) for symbol, frame in prepared.items() if not frame.empty
            }
            mark_to_market(state, final_prices)
        self.last_decisions = pd.DataFrame(decision_rows)
        return state, pd.DataFrame(equity_rows)


def calculate_report(
    state: PortfolioState,
    equity_curve: pd.DataFrame,
    config: StrategyConfig = StrategyConfig(),
) -> dict[str, Any]:
    """Build a cost-complete report and prove portfolio/accounting reconciliation."""

    trades = pd.DataFrame(state.closed_trades)
    initial_capital = float(getattr(state, "initial_capital", config.initial_capital))
    final_equity = float(state.equity)
    portfolio_net_pnl = final_equity - initial_capital
    open_positions = list(getattr(state, "positions", {}).values())
    open_realized_pnl = float(sum(position.realized_pnl for position in open_positions))
    open_unrealized_pnl = float(getattr(state, "unrealized_pnl", 0.0))
    open_net_pnl = open_realized_pnl + open_unrealized_pnl
    fees = float(getattr(state, "fees", 0.0))
    funding = float(getattr(state, "funding", 0.0))
    execution_costs = float(getattr(state, "execution_costs", 0.0))

    risk_limit_violations = 0
    if not equity_curve.empty:
        tolerance = 1e-8
        risk_limit_violations = int(
            (
                (equity_curve["open_positions"] > config.max_positions)
                | (equity_curve["gross_notional"] > equity_curve["equity"] * config.max_gross_notional + tolerance)
                | (equity_curve["open_risk"] > equity_curve["equity"] * config.max_total_risk + tolerance)
            ).sum()
        )

    if trades.empty:
        accounting_error = portfolio_net_pnl - open_net_pnl
        return {
            "trades": 0,
            "net_pnl": 0.0,
            "closed_net_pnl": 0.0,
            "portfolio_net_pnl": portfolio_net_pnl,
            "open_net_pnl": open_net_pnl,
            "win_rate": 0.0,
            "profit_factor": None,
            "expectancy": 0.0,
            "max_drawdown": float(equity_curve["drawdown"].max()) if not equity_curve.empty else 0.0,
            "open_positions": len(open_positions),
            "fees": fees,
            "funding": funding,
            "execution_costs": execution_costs,
            "gross_pnl_before_costs": portfolio_net_pnl + fees + funding + execution_costs,
            "settlement_asset": config.settlement_asset,
            "final_equity": final_equity,
            "accounting_error": accounting_error,
            "risk_limit_violations": risk_limit_violations,
            "max_symbol_contribution": None,
        }
    pnl = pd.to_numeric(trades["net_pnl"], errors="coerce").fillna(0.0)
    gross_profit = float(pnl[pnl > 0].sum())
    gross_loss = abs(float(pnl[pnl < 0].sum()))
    closed_net_pnl = float(pnl.sum())
    symbol_net = trades.assign(_net_pnl=pnl).groupby("symbol")["_net_pnl"].sum()
    # Concentration is a share of positive symbol contributions. Dividing by
    # total net PnL made the metric undefined for losing portfolios and could
    # exceed 100% when profitable symbols were offset by other symbols.
    positive_symbol_net = symbol_net[symbol_net > 0]
    max_symbol_contribution = (
        float(positive_symbol_net.max() / positive_symbol_net.sum())
        if not positive_symbol_net.empty and float(positive_symbol_net.sum()) > 0
        else None
    )
    accounting_error = portfolio_net_pnl - (closed_net_pnl + open_net_pnl)
    return {
        "trades": int(len(trades)),
        "net_pnl": closed_net_pnl,
        "closed_net_pnl": closed_net_pnl,
        "portfolio_net_pnl": portfolio_net_pnl,
        "open_net_pnl": open_net_pnl,
        "win_rate": float((pnl > 0).mean()),
        "profit_factor": (gross_profit / gross_loss) if gross_loss > 0 else math.inf if gross_profit > 0 else None,
        "expectancy": float(pnl.mean()),
        "max_drawdown": float(equity_curve["drawdown"].max()) if not equity_curve.empty else 0.0,
        "open_positions": len(open_positions),
        "fees": fees,
        "funding": funding,
        "execution_costs": execution_costs,
        "gross_pnl_before_costs": portfolio_net_pnl + fees + funding + execution_costs,
        "settlement_asset": config.settlement_asset,
        "final_equity": final_equity,
        "accounting_error": accounting_error,
        "risk_limit_violations": risk_limit_violations,
        "max_symbol_contribution": max_symbol_contribution,
    }


class SQLiteLedger:
    """Persistent, idempotent paper ledger for the same Position model."""

    def __init__(self, db_file: str | Path = "trade_state.db", initial_capital: float = 1_000.0) -> None:
        self.db_file = str(Path(db_file).resolve())
        self.initial_capital = initial_capital
        self._legacy_tables: dict[str, str] = {}
        self._init_db()

    def connect(self) -> sqlite3.Connection:
        connection = sqlite3.connect(self.db_file, timeout=30.0)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA journal_mode=WAL")
        connection.execute("PRAGMA foreign_keys=ON")
        return connection

    @contextmanager
    def connection_scope(self) -> Any:
        connection = self.connect()
        try:
            yield connection
            connection.commit()
        except Exception:
            connection.rollback()
            raise
        finally:
            connection.close()

    def _init_db(self) -> None:
        Path(self.db_file).parent.mkdir(parents=True, exist_ok=True)
        with self.connection_scope() as connection:
            self._migrate_legacy_tables(connection)
            connection.executescript(
                """
                CREATE TABLE IF NOT EXISTS wallet (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    initial_capital REAL NOT NULL,
                    cash REAL NOT NULL,
                    equity REAL NOT NULL DEFAULT 0,
                    unrealized_pnl REAL NOT NULL DEFAULT 0,
                    realized_pnl REAL NOT NULL DEFAULT 0,
                    fees REAL NOT NULL DEFAULT 0,
                    funding REAL NOT NULL DEFAULT 0,
                    execution_costs REAL NOT NULL DEFAULT 0,
                    open_positions INTEGER NOT NULL DEFAULT 0,
                    gross_notional REAL NOT NULL DEFAULT 0,
                    open_risk REAL NOT NULL DEFAULT 0,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS positions (
                    position_id TEXT PRIMARY KEY,
                    symbol TEXT NOT NULL,
                    direction TEXT NOT NULL CHECK (direction IN ('LONG','SHORT')),
                    cluster TEXT NOT NULL,
                    entry_time TEXT NOT NULL,
                    entry_price REAL NOT NULL,
                    original_qty REAL NOT NULL,
                    remaining_qty REAL NOT NULL,
                    initial_stop REAL NOT NULL,
                    current_stop REAL NOT NULL,
                    tp1_price REAL NOT NULL,
                    favorable_price REAL NOT NULL,
                    tp1_hit INTEGER NOT NULL DEFAULT 0,
                    entry_bar_index INTEGER NOT NULL DEFAULT 0,
                    bars_held INTEGER NOT NULL DEFAULT 0,
                    last_processed_candle TEXT,
                    realized_pnl REAL NOT NULL DEFAULT 0,
                    fees REAL NOT NULL DEFAULT 0,
                    funding REAL NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'OPEN',
                    exit_time TEXT,
                    exit_price REAL,
                    exit_reason TEXT
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ux_open_symbol
                    ON positions(symbol) WHERE status = 'OPEN';
                CREATE TABLE IF NOT EXISTS ledger_events (
                    event_id TEXT PRIMARY KEY,
                    position_id TEXT,
                    event_type TEXT NOT NULL,
                    event_time TEXT NOT NULL,
                    payload TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS trade_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    position_id TEXT NOT NULL,
                    symbol TEXT NOT NULL,
                    direction TEXT NOT NULL,
                    action TEXT NOT NULL,
                    price REAL NOT NULL,
                    qty REAL NOT NULL,
                    net_pnl REAL NOT NULL DEFAULT 0,
                    fees REAL NOT NULL DEFAULT 0,
                    funding REAL NOT NULL DEFAULT 0,
                    timestamp TEXT NOT NULL,
                    reason TEXT NOT NULL,
                    signal_score REAL,
                    allocation_pct REAL,
                    cash_after REAL,
                    equity_after REAL,
                    unrealized_pnl_after REAL,
                    realized_pnl_after REAL,
                    fees_after REAL,
                    funding_after REAL,
                    open_positions_after INTEGER
                );
                CREATE TABLE IF NOT EXISTS pending_entries (
                    symbol TEXT PRIMARY KEY,
                    scheduled_timestamp TEXT NOT NULL,
                    payload TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS bot_state (
                    state_key TEXT PRIMARY KEY,
                    state_value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS bot_heartbeat (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    updated_at TEXT NOT NULL,
                    status TEXT NOT NULL,
                    engine TEXT NOT NULL,
                    strategy_version TEXT NOT NULL,
                    last_market_data_at TEXT,
                    connection_status TEXT NOT NULL,
                    detail TEXT
                );
                CREATE TABLE IF NOT EXISTS universe_snapshots (
                    as_of TEXT PRIMARY KEY,
                    symbols TEXT NOT NULL,
                    lookback_days INTEGER NOT NULL,
                    source TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS signal_evaluations (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp TEXT NOT NULL,
                    symbol TEXT NOT NULL,
                    passed INTEGER NOT NULL,
                    reasons TEXT NOT NULL,
                    metrics TEXT NOT NULL,
                    score REAL,
                    risk_reason TEXT,
                    UNIQUE(timestamp, symbol)
                );
                CREATE INDEX IF NOT EXISTS ix_signal_evaluations_time
                    ON signal_evaluations(timestamp DESC);
                CREATE TABLE IF NOT EXISTS strategy_runs (
                    run_id TEXT PRIMARY KEY,
                    generated_at TEXT NOT NULL,
                    mode TEXT NOT NULL,
                    strategy_version TEXT NOT NULL,
                    signal_timeframe TEXT NOT NULL,
                    regime_timeframe TEXT NOT NULL,
                    data_start TEXT,
                    data_end TEXT,
                    config TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS alert_events (
                    event_key TEXT PRIMARY KEY,
                    sent_at TEXT NOT NULL,
                    channel TEXT NOT NULL,
                    message TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS notification_outbox (
                    outbox_sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                    event_key TEXT NOT NULL UNIQUE,
                    notification_kind TEXT NOT NULL,
                    message TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS market_candles (
                    symbol TEXT NOT NULL,
                    timestamp TEXT NOT NULL,
                    open REAL NOT NULL,
                    high REAL NOT NULL,
                    low REAL NOT NULL,
                    close REAL NOT NULL,
                    volume REAL NOT NULL,
                    PRIMARY KEY(symbol, timestamp)
                );
                CREATE INDEX IF NOT EXISTS ix_market_candles_symbol_time
                    ON market_candles(symbol, timestamp DESC);
                """
            )
            self._ensure_notification_outbox_schema(connection)
            self._ensure_accounting_columns(connection)
            row = connection.execute("SELECT id FROM wallet WHERE id = 1").fetchone()
            if row is None:
                connection.execute(
                    "INSERT INTO wallet(id, initial_capital, cash, updated_at) VALUES(1, ?, ?, ?)",
                    (self.initial_capital, self.initial_capital, datetime.now(timezone.utc).isoformat()),
                )
            self._import_legacy_state(connection)
            self._repair_pre_entry_funding(connection)
            self._backfill_accounting_snapshot(connection)

    @staticmethod
    def _ensure_notification_outbox_schema(connection: sqlite3.Connection) -> None:
        """Upgrade the legacy timestamp cursor outbox without losing queued events."""

        columns = {
            str(row[1])
            for row in connection.execute("PRAGMA table_info(notification_outbox)").fetchall()
        }
        if "outbox_sequence" in columns:
            return

        connection.execute("ALTER TABLE notification_outbox RENAME TO notification_outbox_legacy")
        connection.execute(
            """
            CREATE TABLE notification_outbox (
                outbox_sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                event_key TEXT NOT NULL UNIQUE,
                notification_kind TEXT NOT NULL,
                message TEXT NOT NULL,
                created_at TEXT NOT NULL
            )
            """
        )
        connection.execute(
            """
            INSERT INTO notification_outbox(event_key,notification_kind,message,created_at)
            SELECT event_key,notification_kind,message,created_at
            FROM notification_outbox_legacy
            ORDER BY created_at,event_key
            """
        )
        connection.execute("DROP TABLE notification_outbox_legacy")

    @staticmethod
    def _ensure_accounting_columns(connection: sqlite3.Connection) -> None:
        """Add balance/equity fields without rewriting an existing paper DB."""

        additions = {
            "wallet": {
                "equity": "REAL NOT NULL DEFAULT 0",
                "unrealized_pnl": "REAL NOT NULL DEFAULT 0",
                "realized_pnl": "REAL NOT NULL DEFAULT 0",
                "fees": "REAL NOT NULL DEFAULT 0",
                "funding": "REAL NOT NULL DEFAULT 0",
                "execution_costs": "REAL NOT NULL DEFAULT 0",
                "open_positions": "INTEGER NOT NULL DEFAULT 0",
                "gross_notional": "REAL NOT NULL DEFAULT 0",
                "open_risk": "REAL NOT NULL DEFAULT 0",
            },
            "trade_history": {
                "signal_score": "REAL",
                "allocation_pct": "REAL",
                "cash_after": "REAL",
                "equity_after": "REAL",
                "unrealized_pnl_after": "REAL",
                "realized_pnl_after": "REAL",
                "fees_after": "REAL",
                "funding_after": "REAL",
                "open_positions_after": "INTEGER",
            },
        }
        for table, columns in additions.items():
            existing = {row[1] for row in connection.execute(f"PRAGMA table_info({table})").fetchall()}
            for column, definition in columns.items():
                if column not in existing:
                    connection.execute(f"ALTER TABLE {table} ADD COLUMN {column} {definition}")

    @staticmethod
    def _repair_pre_entry_funding(connection: sqlite3.Connection) -> None:
        """Reverse funding events that predate the position they were attached to.

        The funding fetch intentionally looks back one funding interval around a
        candle boundary.  Older versions could therefore charge the first rate
        before entry.  Preserve that original event for auditability and append
        an idempotent compensating event instead of deleting history.
        """

        import json

        candidates = connection.execute(
            """
            SELECT
                event.event_id,
                event.position_id,
                event.event_time,
                event.payload,
                position.entry_time,
                position.symbol,
                position.direction,
                position.entry_price,
                position.remaining_qty
            FROM ledger_events AS event
            JOIN positions AS position ON position.position_id = event.position_id
            WHERE event.event_type = 'FUNDING'
            """
        ).fetchall()
        for row in candidates:
            if utc_timestamp(row["event_time"]) > utc_timestamp(row["entry_time"]):
                continue
            correction_id = f"{row['event_id']}:pre-entry-reversal"
            if connection.execute(
                "SELECT 1 FROM ledger_events WHERE event_id = ?", (correction_id,)
            ).fetchone():
                continue
            try:
                payload = json.loads(row["payload"])
                payment = float(payload["amount"])
            except (KeyError, TypeError, ValueError, json.JSONDecodeError):
                continue
            if not _finite(payment):
                continue

            wallet = connection.execute(
                "SELECT cash, equity, unrealized_pnl FROM wallet WHERE id = 1"
            ).fetchone()
            if wallet is None:
                continue
            cash_after = float(wallet["cash"]) + payment
            unrealized_after = float(wallet["unrealized_pnl"] or 0.0)
            equity_after = cash_after + unrealized_after
            realized_after = float(
                connection.execute("SELECT COALESCE(SUM(net_pnl), 0.0) FROM trade_history").fetchone()[0]
            ) + payment
            fees_after = float(
                connection.execute("SELECT COALESCE(SUM(fees), 0.0) FROM trade_history").fetchone()[0]
            )
            funding_after = float(
                connection.execute("SELECT COALESCE(SUM(funding), 0.0) FROM trade_history").fetchone()[0]
            ) - payment
            open_positions_after = int(
                connection.execute("SELECT COUNT(*) FROM positions WHERE status = 'OPEN'").fetchone()[0]
            )
            correction_time = datetime.now(timezone.utc).isoformat()
            connection.execute(
                """
                UPDATE positions
                SET realized_pnl = realized_pnl + ?, funding = funding - ?
                WHERE position_id = ?
                """,
                (payment, payment, row["position_id"]),
            )
            connection.execute(
                """
                UPDATE wallet
                SET cash = ?, equity = ?, realized_pnl = ?, fees = ?, funding = ?,
                    open_positions = ?, updated_at = ?
                WHERE id = 1
                """,
                (
                    cash_after,
                    equity_after,
                    realized_after,
                    fees_after,
                    funding_after,
                    open_positions_after,
                    correction_time,
                ),
            )
            connection.execute(
                """
                INSERT INTO ledger_events(event_id, position_id, event_type, event_time, payload)
                VALUES(?,?,?,?,?)
                """,
                (
                    correction_id,
                    row["position_id"],
                    "FUNDING_CORRECTION",
                    correction_time,
                    json.dumps(
                        {
                            "corrects_event_id": row["event_id"],
                            "reversed_payment": payment,
                        },
                        ensure_ascii=False,
                    ),
                ),
            )
            connection.execute(
                """
                INSERT INTO trade_history(
                    position_id,symbol,direction,action,price,qty,net_pnl,fees,funding,timestamp,reason,
                    signal_score,allocation_pct,cash_after,equity_after,unrealized_pnl_after,
                    realized_pnl_after,fees_after,funding_after,open_positions_after
                ) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
                """,
                (
                    row["position_id"],
                    row["symbol"],
                    row["direction"],
                    "FUNDING_CORRECTION",
                    float(row["entry_price"]),
                    float(row["remaining_qty"]),
                    payment,
                    0.0,
                    -payment,
                    correction_time,
                    "PRE_ENTRY_FUNDING_REVERSED",
                    None,
                    None,
                    cash_after,
                    equity_after,
                    unrealized_after,
                    realized_after,
                    fees_after,
                    funding_after,
                    open_positions_after,
                ),
            )

    @staticmethod
    def _backfill_accounting_snapshot(connection: sqlite3.Connection) -> None:
        """Give older DBs a useful settled snapshot before the next live tick."""

        connection.execute(
            """
            UPDATE wallet
            SET equity = CASE WHEN equity = 0 THEN cash ELSE equity END,
                realized_pnl = COALESCE((SELECT SUM(net_pnl) FROM trade_history), realized_pnl),
                fees = COALESCE((SELECT SUM(fees) FROM trade_history), fees),
                funding = COALESCE((SELECT SUM(funding) FROM trade_history), funding),
                open_positions = (SELECT COUNT(*) FROM positions WHERE status = 'OPEN'),
                gross_notional = COALESCE((
                    SELECT SUM(ABS(entry_price * remaining_qty))
                    FROM positions WHERE status = 'OPEN'
                ), 0),
                open_risk = COALESCE((
                    SELECT SUM(
                        CASE
                            WHEN direction = 'LONG' THEN MAX(0, entry_price - current_stop) * remaining_qty
                            ELSE MAX(0, current_stop - entry_price) * remaining_qty
                        END
                    )
                    FROM positions WHERE status = 'OPEN'
                ), 0)
            WHERE id = 1
            """
        )

    def _migrate_legacy_tables(self, connection: sqlite3.Connection) -> None:
        """Preserve the original schema before creating the new event ledger."""

        stamp = datetime.now(timezone.utc).strftime("%Y%m%d%H%M%S")
        for table, required_column in (("positions", "position_id"), ("trade_history", "position_id")):
            columns = [row[1] for row in connection.execute(f"PRAGMA table_info({table})").fetchall()]
            if columns and required_column not in columns:
                legacy_name = f"{table}_legacy_{stamp}"
                connection.execute(f"ALTER TABLE {table} RENAME TO {legacy_name}")
                self._legacy_tables[table] = legacy_name
        wallet_columns = [row[1] for row in connection.execute("PRAGMA table_info(wallet)").fetchall()]
        if wallet_columns and "cash" not in wallet_columns:
            legacy_name = f"wallet_legacy_{stamp}"
            connection.execute(f"ALTER TABLE wallet RENAME TO {legacy_name}")
            self._legacy_tables["wallet"] = legacy_name

    def _import_legacy_state(self, connection: sqlite3.Connection) -> None:
        legacy_wallet = self._legacy_tables.get("wallet")
        if legacy_wallet:
            wallet = connection.execute(f"SELECT balance, initial_capital FROM {legacy_wallet} WHERE id = 1").fetchone()
            if wallet is not None:
                connection.execute(
                    "UPDATE wallet SET initial_capital = ?, cash = ?, updated_at = ? WHERE id = 1",
                    (float(wallet[1]), float(wallet[0]), datetime.now(timezone.utc).isoformat()),
                )

        legacy_positions = self._legacy_tables.get("positions")
        if not legacy_positions:
            return
        rows = connection.execute(f"SELECT * FROM {legacy_positions} WHERE status = 'OPEN'").fetchall()
        for row in rows:
            position_id = f"legacy-{row['id']}"
            if connection.execute("SELECT 1 FROM positions WHERE position_id = ?", (position_id,)).fetchone():
                continue
            tp1_hit = bool(row["tp1_hit"])
            remaining_qty = float(row["qty"]) * (0.60 if tp1_hit else 1.0)
            connection.execute(
                """
                INSERT INTO positions(
                    position_id,symbol,direction,cluster,entry_time,entry_price,original_qty,
                    remaining_qty,initial_stop,current_stop,tp1_price,favorable_price,tp1_hit,
                    entry_bar_index,bars_held,last_processed_candle,realized_pnl,fees,funding,status
                ) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
                """,
                (
                    position_id,
                    row["symbol"],
                    "LONG",
                    _cluster_for_symbol(row["symbol"]),
                    row["entry_time"],
                    float(row["entry_price"]),
                    float(row["qty"]),
                    remaining_qty,
                    float(row["initial_sl"]),
                    float(row["current_sl"]),
                    float(row["tp1_price"]),
                    float(row["highest_price"]),
                    int(tp1_hit),
                    0,
                    0,
                    None,
                    0.0,
                    0.0,
                    0.0,
                    "OPEN",
                ),
            )

    def cash(self) -> float:
        with self.connection_scope() as connection:
            row = connection.execute("SELECT cash FROM wallet WHERE id = 1").fetchone()
            if row is None:
                raise DataQualityError("wallet kaydı yok")
            return float(row[0])

    def update_account_snapshot(self, state: PortfolioState, timestamp: str | None = None) -> None:
        """Persist the current cash and mark-to-market balance for inspection."""

        updated_at = timestamp or datetime.now(timezone.utc).isoformat()
        with self.connection_scope() as connection:
            connection.execute(
                """
                UPDATE wallet
                SET cash = ?, equity = ?, unrealized_pnl = ?, realized_pnl = ?,
                    fees = ?, funding = ?, execution_costs = ?, open_positions = ?, gross_notional = ?,
                    open_risk = ?, updated_at = ?
                WHERE id = 1
                """,
                (
                    state.cash,
                    state.equity,
                    state.unrealized_pnl,
                    state.realized_total,
                    state.fees,
                    state.funding,
                    state.execution_costs,
                    len(state.positions),
                    state.gross_notional,
                    state.open_risk,
                    updated_at,
                ),
            )

    def open_positions(self) -> list[dict[str, Any]]:
        with self.connection_scope() as connection:
            return [dict(row) for row in connection.execute("SELECT * FROM positions WHERE status = 'OPEN'").fetchall()]

    def load_state(self) -> PortfolioState:
        with self.connection_scope() as connection:
            wallet = connection.execute(
                "SELECT initial_capital, cash, equity, unrealized_pnl, execution_costs FROM wallet WHERE id = 1"
            ).fetchone()
            if wallet is None:
                raise DataQualityError("wallet kaydı yok")
            state = PortfolioState(
                float(wallet[0]),
                float(wallet[1]),
                unrealized_pnl=float(wallet[3] or 0.0),
                equity=float(wallet[2] or 0.0),
                execution_costs=float(wallet[4] or 0.0),
            )
            totals = connection.execute(
                """
                SELECT
                    COALESCE(SUM(fees), 0.0) AS fees,
                    COALESCE(SUM(funding), 0.0) AS funding
                FROM trade_history
                """
            ).fetchone()
            state.fees = float(totals["fees"])
            state.funding = float(totals["funding"])
            closed_total = connection.execute(
                "SELECT COALESCE(SUM(realized_pnl), 0.0) FROM positions WHERE status = 'CLOSED'"
            ).fetchone()
            state.realized_pnl = float(closed_total[0])
            for row in connection.execute("SELECT * FROM positions WHERE status = 'OPEN'").fetchall():
                state.positions[row["position_id"]] = Position(
                    position_id=row["position_id"],
                    symbol=row["symbol"],
                    direction=row["direction"],
                    cluster=row["cluster"],
                    entry_time=utc_timestamp(row["entry_time"]),
                    entry_price=float(row["entry_price"]),
                    original_qty=float(row["original_qty"]),
                    remaining_qty=float(row["remaining_qty"]),
                    initial_stop=float(row["initial_stop"]),
                    current_stop=float(row["current_stop"]),
                    tp1_price=float(row["tp1_price"]),
                    favorable_price=float(row["favorable_price"]),
                    tp1_hit=bool(row["tp1_hit"]),
                    entry_bar_index=int(row["entry_bar_index"]),
                    bars_held=int(row["bars_held"]),
                    last_processed_candle=utc_timestamp(row["last_processed_candle"])
                    if row["last_processed_candle"]
                    else None,
                    realized_pnl=float(row["realized_pnl"]),
                    fees=float(row["fees"]),
                    funding=float(row["funding"]),
                    status=row["status"],
                )
            return state

    def save_pending(self, signal: Signal, scheduled_timestamp: pd.Timestamp) -> None:
        import json

        payload = asdict(signal)
        payload["timestamp"] = utc_timestamp(signal.timestamp).isoformat()
        with self.connection_scope() as connection:
            connection.execute(
                """
                INSERT INTO pending_entries(symbol, scheduled_timestamp, payload) VALUES(?,?,?)
                ON CONFLICT(symbol) DO UPDATE SET scheduled_timestamp=excluded.scheduled_timestamp, payload=excluded.payload
                """,
                (signal.symbol, utc_timestamp(scheduled_timestamp).isoformat(), json.dumps(payload, default=str)),
            )

    def pending_entries(self) -> list[tuple[Signal, pd.Timestamp]]:
        import json

        result: list[tuple[Signal, pd.Timestamp]] = []
        with self.connection_scope() as connection:
            rows = connection.execute("SELECT * FROM pending_entries").fetchall()
            for row in rows:
                payload = json.loads(row["payload"])
                result.append(
                    (
                        Signal(
                            symbol=payload["symbol"],
                            direction=payload["direction"],
                            timestamp=utc_timestamp(payload["timestamp"]),
                            reference_price=float(payload["reference_price"]),
                            atr=float(payload["atr"]),
                            stop_price=float(payload["stop_price"]),
                            tp1_price=float(payload["tp1_price"]),
                            beta=float(payload["beta"]),
                            cluster=payload["cluster"],
                            reason=payload.get("reason", "SQUEEZE_BREAKOUT"),
                            strategy_version=payload.get("strategy_version", "single-best-v3"),
                            score=float(payload.get("score", 0.0)),
                        ),
                        utc_timestamp(row["scheduled_timestamp"]),
                    )
                )
        return result

    def delete_pending(self, symbol: str) -> None:
        with self.connection_scope() as connection:
            connection.execute("DELETE FROM pending_entries WHERE symbol = ?", (symbol,))

    def delete_all_pending(self) -> int:
        """Cancel every pending entry signal while preserving protective positions."""

        with self.connection_scope() as connection:
            cursor = connection.execute("DELETE FROM pending_entries")
            return max(0, int(cursor.rowcount))

    def get_bot_state(self) -> dict[str, Any]:
        import json

        with self.connection_scope() as connection:
            rows = connection.execute("SELECT state_key, state_value FROM bot_state").fetchall()
            result: dict[str, Any] = {}
            for row in rows:
                try:
                    result[row["state_key"]] = json.loads(row["state_value"])
                except json.JSONDecodeError:
                    result[row["state_key"]] = row["state_value"]
            return result

    def set_bot_state(self, key: str, value: Any) -> None:
        with self.connection_scope() as connection:
            connection.execute(
                """
                INSERT INTO bot_state(state_key, state_value) VALUES(?,?)
                ON CONFLICT(state_key) DO UPDATE SET state_value=excluded.state_value
                """,
                (key, json.dumps(value, default=str)),
            )

    def notification_incident_event_key(self, kind: str, occurred_at: Any) -> str:
        """Return one stable event key until the incident is explicitly resolved."""
        normalized_kind = str(kind).strip().lower()
        if not re.fullmatch(r"[a-z0-9_]{1,64}", normalized_kind):
            raise ValueError("bildirim arıza türü geçersiz")
        state_key = f"notification_incident:{normalized_kind}"
        with self.connection_scope() as connection:
            connection.execute("BEGIN IMMEDIATE")
            row = connection.execute(
                "SELECT state_value FROM bot_state WHERE state_key=?",
                (state_key,),
            ).fetchone()
            if row is not None:
                try:
                    current = json.loads(row["state_value"])
                except (TypeError, json.JSONDecodeError):
                    current = None
                if isinstance(current, dict):
                    event_key = current.get("event_key")
                    if isinstance(event_key, str) and event_key.startswith(f"incident:{normalized_kind}:"):
                        return event_key
            started_at = utc_timestamp(occurred_at).strftime("%Y%m%dT%H%M%SZ")
            event_key = f"incident:{normalized_kind}:{started_at}:{uuid.uuid4().hex[:12]}"
            connection.execute(
                """
                INSERT INTO bot_state(state_key, state_value) VALUES(?,?)
                ON CONFLICT(state_key) DO UPDATE SET state_value=excluded.state_value
                """,
                (state_key, json.dumps({"event_key": event_key, "started_at": started_at})),
            )
            return event_key

    def resolve_notification_incident(self, kind: str) -> bool:
        normalized_kind = str(kind).strip().lower()
        if not re.fullmatch(r"[a-z0-9_]{1,64}", normalized_kind):
            raise ValueError("bildirim arıza türü geçersiz")
        with self.connection_scope() as connection:
            cursor = connection.execute(
                "DELETE FROM bot_state WHERE state_key=?",
                (f"notification_incident:{normalized_kind}",),
            )
            return cursor.rowcount == 1

    def save_bot_health(self, health: BotHealth) -> None:
        with self.connection_scope() as connection:
            connection.execute(
                """
                INSERT INTO bot_heartbeat(
                    id,updated_at,status,engine,strategy_version,last_market_data_at,connection_status,detail
                ) VALUES(1,?,?,?,?,?,?,?)
                ON CONFLICT(id) DO UPDATE SET
                    updated_at=excluded.updated_at,status=excluded.status,engine=excluded.engine,
                    strategy_version=excluded.strategy_version,last_market_data_at=excluded.last_market_data_at,
                    connection_status=excluded.connection_status,detail=excluded.detail
                """,
                (
                    utc_timestamp(health.updated_at).isoformat(), health.status, health.engine,
                    health.strategy_version,
                    None if health.last_market_data_at is None else utc_timestamp(health.last_market_data_at).isoformat(),
                    health.connection_status, health.detail,
                ),
            )

    def save_universe_snapshot(self, snapshot: UniverseSnapshot) -> None:
        with self.connection_scope() as connection:
            connection.execute(
                """
                INSERT INTO universe_snapshots(as_of,symbols,lookback_days,source) VALUES(?,?,?,?)
                ON CONFLICT(as_of) DO UPDATE SET
                    symbols=excluded.symbols,lookback_days=excluded.lookback_days,source=excluded.source
                """,
                (utc_timestamp(snapshot.as_of).isoformat(), json.dumps(list(snapshot.symbols)),
                 snapshot.lookback_days, snapshot.source),
            )

    def latest_universe_snapshot(self) -> UniverseSnapshot | None:
        with self.connection_scope() as connection:
            row = connection.execute(
                "SELECT as_of,symbols,lookback_days,source FROM universe_snapshots ORDER BY as_of DESC LIMIT 1"
            ).fetchone()
        if row is None:
            return None
        return UniverseSnapshot(
            as_of=utc_timestamp(row["as_of"]), symbols=tuple(json.loads(row["symbols"])),
            lookback_days=int(row["lookback_days"]), source=str(row["source"]),
        )

    def save_signal_evaluations(self, evaluations: Iterable[SignalEvaluation]) -> None:
        rows = list(evaluations)
        if not rows:
            return
        with self.connection_scope() as connection:
            connection.executemany(
                """
                INSERT INTO signal_evaluations(timestamp,symbol,passed,reasons,metrics,score,risk_reason)
                VALUES(?,?,?,?,?,?,?)
                ON CONFLICT(timestamp,symbol) DO UPDATE SET
                    passed=excluded.passed,reasons=excluded.reasons,metrics=excluded.metrics,
                    score=excluded.score,risk_reason=excluded.risk_reason
                """,
                [(utc_timestamp(item.timestamp).isoformat(), item.symbol, int(item.passed),
                  json.dumps(list(item.reasons)), json.dumps(dict(item.metrics), default=str),
                  item.score, item.risk_reason) for item in rows],
            )

    def save_strategy_run(self, metadata: StrategyRunMetadata) -> None:
        with self.connection_scope() as connection:
            connection.execute(
                """
                INSERT OR REPLACE INTO strategy_runs(
                    run_id,generated_at,mode,strategy_version,signal_timeframe,regime_timeframe,
                    data_start,data_end,config
                ) VALUES(?,?,?,?,?,?,?,?,?)
                """,
                (metadata.run_id, utc_timestamp(metadata.generated_at).isoformat(), metadata.mode,
                 metadata.strategy_version, metadata.signal_timeframe, metadata.regime_timeframe,
                 None if metadata.data_start is None else utc_timestamp(metadata.data_start).isoformat(),
                 None if metadata.data_end is None else utc_timestamp(metadata.data_end).isoformat(),
                 json.dumps(dict(metadata.config), default=str, sort_keys=True)),
            )

    def alert_was_sent(self, event_key: str) -> bool:
        with self.connection_scope() as connection:
            return connection.execute("SELECT 1 FROM alert_events WHERE event_key=?", (event_key,)).fetchone() is not None

    def mark_alert_sent(self, event_key: str, channel: str, message: str) -> None:
        with self.connection_scope() as connection:
            connection.execute(
                "INSERT OR IGNORE INTO alert_events(event_key,sent_at,channel,message) VALUES(?,?,?,?)",
                (event_key, datetime.now(timezone.utc).isoformat(), channel, message),
            )

    def queue_notification(self, event_key: str, notification_kind: str, message: str) -> bool:
        with self.connection_scope() as connection:
            cursor = connection.execute(
                "INSERT OR IGNORE INTO notification_outbox(event_key,notification_kind,message,created_at) VALUES(?,?,?,?)",
                (event_key, notification_kind, message, datetime.now(timezone.utc).isoformat()),
            )
            return cursor.rowcount == 1

    def save_market_candles(self, frames: dict[str, pd.DataFrame], keep_per_symbol: int = 2000) -> None:
        keep = max(100, min(int(keep_per_symbol), 10_000))
        with self.connection_scope() as connection:
            for symbol, frame in frames.items():
                if frame.empty:
                    continue
                rows = []
                for _, candle in frame.tail(500).iterrows():
                    rows.append((
                        normalize_exchange_symbol(symbol),
                        utc_timestamp(candle["timestamp"]).isoformat(),
                        float(candle["open"]),
                        float(candle["high"]),
                        float(candle["low"]),
                        float(candle["close"]),
                        float(candle.get("volume", 0.0)),
                    ))
                connection.executemany(
                    """
                    INSERT INTO market_candles(symbol,timestamp,open,high,low,close,volume)
                    VALUES(?,?,?,?,?,?,?)
                    ON CONFLICT(symbol,timestamp) DO UPDATE SET
                        open=excluded.open,high=excluded.high,low=excluded.low,
                        close=excluded.close,volume=excluded.volume
                    """,
                    rows,
                )
                connection.execute(
                    """
                    DELETE FROM market_candles
                    WHERE symbol=? AND timestamp NOT IN (
                        SELECT timestamp FROM market_candles WHERE symbol=? ORDER BY timestamp DESC LIMIT ?
                    )
                    """,
                    (normalize_exchange_symbol(symbol), normalize_exchange_symbol(symbol), keep),
                )

    def update_position_snapshot(self, position: Position) -> None:
        """Persist mutable open-position fields without creating a ledger event.

        Tick streams can produce many updates per second.  Recording every mark
        in ``ledger_events`` would grow the database unnecessarily, so the tick
        runner uses this idempotent snapshot for favorable-price/trailing state
        and reserves ``apply_event`` for cash-changing transitions.
        """

        with self.connection_scope() as connection:
            connection.execute(
                """
                UPDATE positions SET
                    remaining_qty=?,
                    current_stop=?,
                    favorable_price=?,
                    tp1_hit=?,
                    bars_held=?,
                    last_processed_candle=?,
                    realized_pnl=?,
                    fees=?,
                    funding=?,
                    status=?,
                    exit_time=?,
                    exit_price=?,
                    exit_reason=?
                WHERE position_id=? AND status='OPEN'
                """,
                (
                    position.remaining_qty,
                    position.current_stop,
                    position.favorable_price,
                    int(position.tp1_hit),
                    position.bars_held,
                    utc_timestamp(position.last_processed_candle).isoformat()
                    if position.last_processed_candle is not None
                    else None,
                    position.realized_pnl,
                    position.fees,
                    position.funding,
                    position.status,
                    utc_timestamp(position.exit_time).isoformat() if position.exit_time is not None else None,
                    position.exit_price,
                    position.exit_reason,
                    position.position_id,
                ),
            )

    def has_event(self, event_id: str) -> bool:
        with self.connection_scope() as connection:
            return connection.execute("SELECT 1 FROM ledger_events WHERE event_id = ?", (event_id,)).fetchone() is not None

    def apply_event(
        self,
        event_id: str,
        event_type: str,
        event_time: str,
        payload: Mapping[str, Any],
        *,
        cash_delta: float = 0.0,
        position: Position | None = None,
        history: Mapping[str, Any] | None = None,
    ) -> bool:
        """Apply an event exactly once, atomically updating position and wallet."""

        import json

        with self.connection_scope() as connection:
            if connection.execute("SELECT 1 FROM ledger_events WHERE event_id = ?", (event_id,)).fetchone():
                return False
            connection.execute(
                "INSERT INTO ledger_events(event_id, position_id, event_type, event_time, payload) VALUES(?,?,?,?,?)",
                (event_id, position.position_id if position else None, event_type, event_time, json.dumps(dict(payload), default=str)),
            )
            if cash_delta:
                connection.execute(
                    "UPDATE wallet SET cash = cash + ?, updated_at = ? WHERE id = 1",
                    (cash_delta, event_time),
                )
            if position is not None:
                connection.execute(
                    """
                    INSERT INTO positions(
                        position_id,symbol,direction,cluster,entry_time,entry_price,original_qty,
                        remaining_qty,initial_stop,current_stop,tp1_price,favorable_price,tp1_hit,
                        entry_bar_index,bars_held,last_processed_candle,realized_pnl,fees,funding,status,
                        exit_time,exit_price,exit_reason
                    ) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
                    ON CONFLICT(position_id) DO UPDATE SET
                        remaining_qty=excluded.remaining_qty,
                        current_stop=excluded.current_stop,
                        favorable_price=excluded.favorable_price,
                        tp1_hit=excluded.tp1_hit,
                        bars_held=excluded.bars_held,
                        last_processed_candle=excluded.last_processed_candle,
                        realized_pnl=excluded.realized_pnl,
                        fees=excluded.fees,
                        funding=excluded.funding,
                        status=excluded.status,
                        exit_time=excluded.exit_time,
                        exit_price=excluded.exit_price,
                        exit_reason=excluded.exit_reason
                    """,
                    (
                        position.position_id,
                        position.symbol,
                        position.direction,
                        position.cluster,
                        utc_timestamp(position.entry_time).isoformat(),
                        position.entry_price,
                        position.original_qty,
                        position.remaining_qty,
                        position.initial_stop,
                        position.current_stop,
                        position.tp1_price,
                        position.favorable_price,
                        int(position.tp1_hit),
                        position.entry_bar_index,
                        position.bars_held,
                        utc_timestamp(position.last_processed_candle).isoformat()
                        if position.last_processed_candle is not None
                        else None,
                        position.realized_pnl,
                        position.fees,
                        position.funding,
                        position.status,
                        utc_timestamp(position.exit_time).isoformat() if position.exit_time is not None else None,
                        position.exit_price,
                        position.exit_reason,
                    ),
                )
            if history is not None:
                connection.execute(
                    """
                    INSERT INTO trade_history(
                        position_id,symbol,direction,action,price,qty,net_pnl,fees,funding,timestamp,reason,
                        signal_score,allocation_pct,cash_after,equity_after,unrealized_pnl_after,
                        realized_pnl_after,fees_after,funding_after,open_positions_after
                    ) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
                    """,
                    (
                        history["position_id"],
                        history["symbol"],
                        history["direction"],
                        history["action"],
                        history["price"],
                        history["qty"],
                        history.get("net_pnl", 0.0),
                        history.get("fees", 0.0),
                        history.get("funding", 0.0),
                        history["timestamp"],
                        history.get("reason", event_type),
                        history.get("signal_score"),
                        history.get("allocation_pct"),
                        history.get("cash_after"),
                        history.get("equity_after"),
                        history.get("unrealized_pnl_after"),
                        history.get("realized_pnl_after"),
                        history.get("fees_after"),
                        history.get("funding_after"),
                        history.get("open_positions_after"),
                    ),
                )
            return True


def report_to_text(report: Mapping[str, Any]) -> str:
    pf = report.get("profit_factor")
    pf_text = "∞" if pf == math.inf else ("N/A" if pf is None else f"{pf:.2f}")
    settlement = str(report.get("settlement_asset") or "QUOTE").upper()
    return (
        f"Trades: {report.get('trades', 0)} | Closed net: {report.get('net_pnl', 0.0):+.2f} {settlement} | "
        f"Portfolio MTM: {report.get('portfolio_net_pnl', 0.0):+.2f} | "
        f"Win rate: {report.get('win_rate', 0.0) * 100:.1f}% | PF: {pf_text} | "
        f"Expectancy: {report.get('expectancy', 0.0):+.2f} | "
        f"Max DD: {report.get('max_drawdown', 0.0) * 100:.2f}% | "
        f"Fees: {report.get('fees', 0.0):.2f} | Funding: {report.get('funding', 0.0):+.2f} | "
        f"Spread/slippage: {report.get('execution_costs', 0.0):.2f} | "
        f"Open: {report.get('open_positions', 0)} ({report.get('open_net_pnl', 0.0):+.2f}) | "
        f"Final equity: {report.get('final_equity', 0.0):.2f} | "
        f"Reconcile: {report.get('accounting_error', 0.0):+.6f}"
    )
