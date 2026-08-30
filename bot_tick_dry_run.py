"""Tick-level Binance futures paper trader.

The default ``forming`` mode builds the selected current candle from a REST seed plus
read-only Binance futures ``trade`` updates, remembers squeeze transitions
inside that candle, and evaluates signals while the candle is open.
The optional ``closed`` mode keeps the conservative completed-candle signal
behavior.  In both modes paper stops, TP1, breakeven, trailing and
mark-to-market are evaluated on every observed trade instead of waiting for the
next selected candle.

No API key, order endpoint, leverage change or real-money side effect exists in
this file.
"""

from __future__ import annotations

import argparse
import json
import logging
import os
import signal as signal_module
import sys
import threading
import time
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Callable

import pandas as pd
import numpy as np

from alpheon_core import (
    BotHealth,
    CORE_PORTFOLIO,
    DataQualityError,
    ExecutionSimulator,
    MarketDataProvider,
    RiskManager,
    SQLiteLedger,
    StrategyConfig,
    apply_entry_fee,
    apply_funding,
    close_position_at_price,
    force_flatten,
    mark_to_market,
    prepare_symbol_frame,
    rank_signals,
    signal_at,
    squeeze_released_at,
    tick_exit_and_update,
    utc_timestamp,
    validate_candles,
)
from bot_dry_run import (
    DEFAULT_DB_FILE,
    DEFAULT_LOG_FILE,
    InstanceLock,
    PaperTradingBot,
    configure_logging,
    paper_test_deadline,
)


LOGGER = logging.getLogger(__name__)
WS_URL = "wss://fstream.binance.com/public/stream"


class BinanceAggTradeStream:
    """Reconnectable read-only Binance USDⓈ-M individual-trade stream.

    Binance's current USDⓈ-M public stream reliably emits ``@trade`` frames
    on the ``/public/stream`` endpoint.  The parser still accepts legacy
    ``@aggTrade`` payloads so stored fixtures and compatibility tests remain
    valid, but the live URL deliberately uses the finer-grained trade stream.
    """

    def __init__(
        self,
        symbols: tuple[str, ...],
        *,
        reconnect_seconds: float = 5.0,
        ping_interval_seconds: float = 60.0,
        ping_timeout_seconds: float = 30.0,
        idle_timeout_seconds: float = 45.0,
    ) -> None:
        if not symbols:
            raise ValueError("WebSocket için en az bir sembol gerekli")
        self.symbols = tuple(dict.fromkeys(symbol.upper() for symbol in symbols))
        self.reconnect_seconds = max(1.0, float(reconnect_seconds))
        self.ping_interval_seconds = max(1.0, float(ping_interval_seconds))
        self.ping_timeout_seconds = max(1.0, float(ping_timeout_seconds))
        if self.ping_interval_seconds <= self.ping_timeout_seconds:
            raise ValueError("WebSocket ping interval, ping timeout değerinden büyük olmalı")
        self.idle_timeout_seconds = max(10.0, float(idle_timeout_seconds))
        self.url = self._build_url(self.symbols)
        self._socket: Any | None = None
        self.connection_count = 0
        self.reconnect_count = 0
        self.last_connected_at: datetime | None = None
        self.last_disconnected_at: datetime | None = None
        self.last_disconnect_reason: str | None = None

    @staticmethod
    def _build_url(symbols: tuple[str, ...]) -> str:
        streams = "/".join(f"{symbol.lower()}@trade" for symbol in symbols)
        return f"{WS_URL}?streams={streams}"

    @staticmethod
    def parse_message(raw_message: str | bytes) -> tuple[str, float, float, pd.Timestamp, str] | None:
        """Parse a combined raw/aggregate trade into symbol/price/qty/time/id."""

        if isinstance(raw_message, bytes):
            raw_message = raw_message.decode("utf-8")
        payload = json.loads(raw_message)
        data = payload.get("data", payload)
        if not isinstance(data, dict) or data.get("e") not in {"trade", "aggTrade"}:
            return None
        symbol = str(data.get("s", "")).upper()
        price = float(data["p"])
        quantity = float(data["q"])
        trade_time = pd.to_datetime(int(data["T"]), unit="ms", utc=True)
        trade_id = str(data.get("t", data.get("a", data.get("E", trade_time.value))))
        if not symbol or price <= 0 or quantity <= 0:
            return None
        return symbol, price, quantity, trade_time, trade_id

    def close(self) -> None:
        socket = self._socket
        if socket is not None:
            try:
                socket.close()
            except Exception:
                LOGGER.debug("WebSocket kapatılırken hata", exc_info=True)

    def run(
        self,
        on_tick: Callable[[str, float, float, pd.Timestamp, str], None],
        stop_event: threading.Event,
        *,
        on_connected: Callable[[bool], None] | None = None,
        on_disconnected: Callable[[str], None] | None = None,
    ) -> None:
        try:
            import websocket  # type: ignore[import-not-found]
        except ImportError as error:  # pragma: no cover - depends on local environment
            raise RuntimeError(
                "Tick paper için websocket-client gerekli. "
                "Kurulum: python -m pip install websocket-client"
            ) from error

        while not stop_event.is_set():
            opened_monotonic: float | None = None
            close_logged = False
            self.last_disconnect_reason = None
            self._last_message_monotonic: float | None = None

            def handle_message(_ws: Any, raw_message: str) -> None:
                try:
                    self._last_message_monotonic = time.monotonic()
                    parsed = self.parse_message(raw_message)
                    if parsed is not None:
                        on_tick(*parsed)
                except Exception:
                    LOGGER.exception("Tick mesajı işlenemedi; bağlantı açık tutuluyor")

            def handle_error(_ws: Any, error: Any) -> None:
                self.last_disconnect_reason = str(error)
                LOGGER.warning("Binance tick WebSocket hatası: %s", error)

            def handle_close(_ws: Any, code: Any, message: Any) -> None:
                nonlocal close_logged
                self.last_disconnected_at = datetime.now(timezone.utc)
                reason = self.last_disconnect_reason or f"code={code} message={message}"
                active_seconds = time.monotonic() - opened_monotonic if opened_monotonic is not None else 0.0
                LOGGER.warning(
                    "Binance tick WebSocket kapandı | bağlantı_no=%d | aktif_süre=%.1fs | neden=%s",
                    self.connection_count,
                    active_seconds,
                    reason,
                )
                if on_disconnected is not None:
                    try:
                        on_disconnected(reason)
                    except Exception:
                        LOGGER.exception("WebSocket kopma callback'i başarısız")
                close_logged = True

            def handle_open(_ws: Any) -> None:
                nonlocal opened_monotonic
                opened_monotonic = time.monotonic()
                self._last_message_monotonic = opened_monotonic
                self.connection_count += 1
                is_reconnect = self.connection_count > 1
                if is_reconnect:
                    self.reconnect_count += 1
                self.last_connected_at = datetime.now(timezone.utc)
                self.last_disconnect_reason = None
                LOGGER.info(
                    "Binance futures trade WebSocket bağlandı | %s | bağlantı_no=%d | reconnect=%s | ping=%ss/%ss | idle=%ss",
                    ",".join(self.symbols),
                    self.connection_count,
                    is_reconnect,
                    self.ping_interval_seconds,
                    self.ping_timeout_seconds,
                    self.idle_timeout_seconds,
                )
                if on_connected is not None:
                    try:
                        on_connected(is_reconnect)
                    except Exception:
                        LOGGER.exception("WebSocket bağlantı callback'i başarısız")

            socket = websocket.WebSocketApp(
                self.url,
                on_open=handle_open,
                on_message=handle_message,
                on_error=handle_error,
                on_close=handle_close,
            )
            self._socket = socket

            def monitor_idle() -> None:
                while not stop_event.is_set() and self._socket is socket:
                    last_message = self._last_message_monotonic
                    if (
                        last_message is not None
                        and time.monotonic() - last_message >= self.idle_timeout_seconds
                    ):
                        LOGGER.warning(
                            "Binance futures trade WebSocket veri akışı %.1fs sustu; reconnect zorlanıyor",
                            self.idle_timeout_seconds,
                        )
                        try:
                            socket.close()
                        except Exception:
                            LOGGER.debug("Idle timeout sonrası WebSocket kapatılamadı", exc_info=True)
                        return
                    stop_event.wait(min(5.0, self.idle_timeout_seconds / 3.0))

            threading.Thread(
                target=monitor_idle,
                name="alpheon-ws-idle-watch",
                daemon=True,
            ).start()
            try:
                socket.run_forever(
                    ping_interval=self.ping_interval_seconds,
                    ping_timeout=self.ping_timeout_seconds,
                )
            except Exception:
                LOGGER.exception("Tick WebSocket döngüsü başarısız")
            finally:
                if opened_monotonic is not None and not close_logged:
                    self.last_disconnected_at = datetime.now(timezone.utc)
                    LOGGER.warning(
                        "Binance tick WebSocket kapandı | bağlantı_no=%d | aktif_süre=%.1fs | neden=%s",
                        self.connection_count,
                        time.monotonic() - opened_monotonic,
                        self.last_disconnect_reason or "run_forever sonlandı",
                    )
                self._socket = None
            if not stop_event.is_set():
                LOGGER.info("Tick WebSocket %.1f saniye sonra yeniden denenecek", self.reconnect_seconds)
                stop_event.wait(self.reconnect_seconds)


class TickPaperTradingBot(PaperTradingBot):
    """Shared strategy/risk ledger with tick-level live paper execution."""

    def __init__(
        self,
        *,
        config: StrategyConfig | None = None,
        db_file: str | Path = DEFAULT_DB_FILE,
        provider: MarketDataProvider | None = None,
        snapshot_interval_seconds: float = 1.0,
        deadline: datetime | None = None,
        signal_mode: str = "forming",
        signal_interval_seconds: float = 1.0,
    ) -> None:
        super().__init__(config=config or StrategyConfig(), db_file=db_file, provider=provider)
        if signal_mode not in {"forming", "closed"}:
            raise ValueError("signal_mode 'forming' veya 'closed' olmalı")
        self._lock = threading.RLock()
        self._intrabar_squeeze_seen: set[tuple[str, pd.Timestamp]] = set()
        self._intrabar_squeeze_released: set[tuple[str, pd.Timestamp]] = set()
        self.state = self.ledger.load_state()
        self.cooldowns = self._load_runtime_state(self.state)
        self.prepared: dict[str, pd.DataFrame] = {}
        self.live_frames: dict[str, pd.DataFrame] = {}
        self.atr_by_symbol: dict[str, float] = {}
        self.latest_candle: pd.Timestamp | None = None
        self.last_prices: dict[str, float] = {}
        self.pending: dict[str, tuple[Any, pd.Timestamp]] = {}
        self.snapshot_interval_seconds = max(0.25, float(snapshot_interval_seconds))
        self.signal_mode = signal_mode
        self.signal_interval_seconds = max(0.25, float(signal_interval_seconds))
        self._last_signal_eval_monotonic: dict[str, float] = {}
        self._live_signal_candle: dict[str, pd.Timestamp] = {}
        self._live_signal_triggered: set[tuple[str, pd.Timestamp]] = set()
        self._forming_candidates: dict[str, Any] = {}
        self._last_snapshot_monotonic = 0.0
        self._refresh_in_progress = False
        self._last_refresh_request_at: pd.Timestamp | None = None
        self._last_successful_live_candle_start: pd.Timestamp | None = None
        self._refresh_thread: threading.Thread | None = None
        self._live_resync_in_progress = False
        self._live_resync_thread: threading.Thread | None = None
        self.deadline = deadline
        self.stop_event: threading.Event | None = None
        self.stream: BinanceAggTradeStream | None = None
        self.last_tick_time: pd.Timestamp | None = None
        self._last_tick_received_monotonic: float | None = None
        self._tick_count = 0
        self._tick_counts: dict[str, int] = {}
        self._last_tick_heartbeat_monotonic = 0.0
        self._last_forming_wait_log_monotonic: dict[str, float] = {}
        self._last_forming_wait_signature: dict[str, tuple[Any, ...]] = {}

    def _price_map(self, closed_prices: dict[str, float] | None = None) -> dict[str, float]:
        prices = dict(closed_prices or {})
        prices.update(self.last_prices)
        return {symbol: price for symbol, price in prices.items() if price > 0}

    def _runtime_state_payload(self, state: Any, cooldowns: dict[str, str]) -> dict[str, Any]:
        payload = super()._runtime_state_payload(state, cooldowns)

        def serialize(markers: set[tuple[str, pd.Timestamp]]) -> list[dict[str, str]]:
            return [
                {"symbol": symbol, "candle": candle.isoformat()}
                for symbol, candle in sorted(markers, key=lambda item: (item[0], item[1]))
            ]

        payload["intrabar_squeeze_seen"] = serialize(self._intrabar_squeeze_seen)
        payload["intrabar_squeeze_released"] = serialize(self._intrabar_squeeze_released)
        return payload

    def _load_runtime_state(self, state: Any) -> dict[str, str]:
        cooldowns = super()._load_runtime_state(state)
        runtime = self.ledger.get_bot_state().get("runtime", {})

        def restore(name: str) -> set[tuple[str, pd.Timestamp]]:
            restored: set[tuple[str, pd.Timestamp]] = set()
            for item in runtime.get(name, []):
                if not isinstance(item, dict):
                    continue
                symbol = str(item.get("symbol", "")).upper()
                candle = item.get("candle")
                if not symbol or not candle:
                    continue
                try:
                    restored.add((symbol, utc_timestamp(candle)))
                except (TypeError, ValueError):
                    LOGGER.warning("Geçersiz %s kaydı atlandı: %s", name, item)
            return restored

        self._intrabar_squeeze_seen = restore("intrabar_squeeze_seen")
        self._intrabar_squeeze_released = restore("intrabar_squeeze_released")
        return cooldowns

    def _observe_intrabar_squeeze(
        self,
        symbol: str,
        candle: pd.Timestamp,
        squeeze_on: bool,
    ) -> bool:
        """Remember a forming candle's squeeze and expose its live release."""

        candle = utc_timestamp(candle)
        key = (symbol, candle)
        self._intrabar_squeeze_seen = {
            marker for marker in self._intrabar_squeeze_seen if marker[0] != symbol or marker == key
        }
        self._intrabar_squeeze_released = {
            marker for marker in self._intrabar_squeeze_released if marker[0] != symbol or marker == key
        }
        if squeeze_on:
            if key not in self._intrabar_squeeze_seen:
                LOGGER.info("🟡 INTRABAR SQUEEZE ALGILANDI | %s | candle=%s", symbol, candle.isoformat())
            self._intrabar_squeeze_seen.add(key)
            return False
        if key not in self._intrabar_squeeze_seen:
            return False
        if key not in self._intrabar_squeeze_released:
            LOGGER.info("🟢 INTRABAR SQUEEZE RELEASE | %s | candle=%s", symbol, candle.isoformat())
            self._intrabar_squeeze_released.add(key)
        return True

    def _refresh_pending_cache(self) -> None:
        self.pending = {signal.symbol: (signal, scheduled) for signal, scheduled in self.ledger.pending_entries()}

    def _build_live_frames(
        self,
        btc: pd.DataFrame,
        assets: dict[str, pd.DataFrame],
    ) -> dict[str, pd.DataFrame]:
        """Append the current forming kline to closed warmup frames."""

        raw_frames: dict[str, pd.DataFrame] = {"BTCUSDT": btc.copy()}
        raw_frames.update({symbol: frame.copy() for symbol, frame in assets.items()})
        for symbol in tuple(raw_frames):
            try:
                current = self.provider.fetch_current_kline(symbol, interval=self.config.timeframe)
            except (DataQualityError, ValueError):
                LOGGER.warning("%s için oluşan mum alınamadı; son kapanmış frame kullanılacak", symbol)
                continue
            if current.empty:
                continue
            closed_frame = raw_frames[symbol]
            current_timestamp = utc_timestamp(current.iloc[-1]["timestamp"])
            closed_timestamp = utc_timestamp(closed_frame.iloc[-1]["timestamp"])
            if current_timestamp <= closed_timestamp:
                continue
            if current_timestamp - closed_timestamp != self.config.timeframe_delta:
                LOGGER.warning(
                    "%s oluşan mumda boşluk bulundu: kapalı=%s canlı=%s",
                    symbol,
                    closed_timestamp.isoformat(),
                    current_timestamp.isoformat(),
                )
                continue
            merged = pd.concat([closed_frame, current.iloc[-1:].copy()], ignore_index=True)
            try:
                raw_frames[symbol] = validate_candles(
                    merged,
                    timeframe_hours=self.config.timeframe_hours,
                    min_rows=2,
                    require_closed=False,
                )
            except DataQualityError:
                LOGGER.warning("%s oluşan mum frame'i doğrulanamadı; kapalı frame korunacak", symbol)
        return raw_frames

    def _update_live_candle(
        self,
        symbol: str,
        price: float,
        quantity: float,
        timestamp: pd.Timestamp,
    ) -> pd.Timestamp | None:
        """Merge one futures trade tick into the current raw OHLCV candle."""

        frame = self.live_frames.get(symbol)
        if frame is None or frame.empty:
            return None
        timestamp = utc_timestamp(timestamp)
        candle_start = timestamp.floor(self.config.timeframe_floor_rule)
        last_index = frame.index[-1]
        last_start = utc_timestamp(frame.loc[last_index, "timestamp"])
        quote_quantity = float(price) * float(quantity)
        if candle_start < last_start:
            return last_start
        if candle_start > last_start:
            if candle_start - last_start != self.config.timeframe_delta:
                LOGGER.warning("%s tick akışında kline boşluğu: %s -> %s", symbol, last_start, candle_start)
                return last_start
            row = frame.iloc[-1].copy()
            row["timestamp"] = candle_start
            row["open"] = float(price)
            row["high"] = float(price)
            row["low"] = float(price)
            row["close"] = float(price)
            row["volume"] = float(quantity)
            row["quote_volume"] = quote_quantity
            row["trades"] = 1
            row["close_time"] = candle_start + self.config.timeframe_delta - pd.Timedelta(milliseconds=1)
            row["avg_quote_volume_20"] = np.nan if "avg_quote_volume_20" in row else row.get("avg_quote_volume_20")
            self.live_frames[symbol] = pd.concat([frame, pd.DataFrame([row])], ignore_index=True)
            return candle_start

        frame.at[last_index, "high"] = max(float(frame.loc[last_index, "high"]), float(price))
        frame.at[last_index, "low"] = min(float(frame.loc[last_index, "low"]), float(price))
        frame.at[last_index, "close"] = float(price)
        frame.at[last_index, "volume"] = float(frame.loc[last_index, "volume"]) + float(quantity)
        frame.at[last_index, "quote_volume"] = float(frame.loc[last_index, "quote_volume"]) + quote_quantity
        if "trades" in frame.columns:
            frame.at[last_index, "trades"] = float(frame.loc[last_index, "trades"]) + 1
        return candle_start

    @staticmethod
    def _finite_value(value: Any) -> bool:
        try:
            return bool(pd.notna(value) and np.isfinite(float(value)))
        except (TypeError, ValueError):
            return False

    def _forming_signal_rejection_reasons(
        self,
        frame: pd.DataFrame,
        index: int,
        *,
        additional_squeeze_release: bool = False,
    ) -> list[str]:
        """Return human-readable gates that currently block a forming signal."""

        if index < max(2, self.config.warmup_bars - 1) or index >= len(frame):
            return ["WARMUP"]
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
        missing = [column for column in required if not self._finite_value(row.get(column))]
        if missing:
            return [f"INDICATOR_NA({','.join(missing)})"]

        reasons: list[str] = []
        if float(row["avg_quote_volume_20"]) < self.config.min_quote_volume:
            reasons.append("LOW_VOLUME")
        if not self.config.beta_min <= float(row["beta"]) <= self.config.beta_max:
            reasons.append("BETA")
        if float(row["atr_pct"]) > self.config.max_atr_pct:
            reasons.append("ATR_PCT")

        long_failures: list[str] = []
        if not float(row["btc_close"]) > float(row["btc_ema50"]):
            long_failures.append("BTC_EMA50")
        if not float(row["btc_close"]) > float(row["btc_ema200"]):
            long_failures.append("BTC_EMA200")
        if not float(row["close"]) > float(row["ema50"]):
            long_failures.append("ASSET_EMA50")
        if not float(row["close"]) > float(row["ema200"]):
            long_failures.append("ASSET_EMA200")
        if not (
            float(row["perf_14d"]) > float(row["btc_perf_14d"])
            or float(row["perf_72h"]) > float(row["btc_perf_72h"])
        ):
            long_failures.append("LONG_RELATIVE_STRENGTH")
        if not float(row["momentum"]) > 0:
            long_failures.append("LONG_MOMENTUM_SIGN")
        if not float(row["momentum"]) > float(prev1["momentum"]):
            long_failures.append("LONG_MOMENTUM_SLOPE")

        short_failures: list[str] = []
        if not float(row["btc_close"]) < float(row["btc_ema50"]):
            short_failures.append("BTC_EMA50")
        if not float(row["btc_close"]) < float(row["btc_ema200"]):
            short_failures.append("BTC_EMA200")
        if not float(row["close"]) < float(row["ema50"]):
            short_failures.append("ASSET_EMA50")
        if not float(row["close"]) < float(row["ema200"]):
            short_failures.append("ASSET_EMA200")
        if not (
            float(row["perf_14d"]) < float(row["btc_perf_14d"])
            or float(row["perf_72h"]) < float(row["btc_perf_72h"])
        ):
            short_failures.append("SHORT_RELATIVE_STRENGTH")
        if not float(row["momentum"]) < 0:
            short_failures.append("SHORT_MOMENTUM_SIGN")
        if not float(row["momentum"]) < float(prev1["momentum"]):
            short_failures.append("SHORT_MOMENTUM_SLOPE")
        direction: str | None = None
        if not long_failures:
            direction = "LONG"
        elif not short_failures:
            direction = "SHORT"
        else:
            reasons.append("LONG/SHORT_TREND")
        if direction is not None:
            squeeze_released = squeeze_released_at(
                frame,
                index,
                additional_release=additional_squeeze_release,
            )
            if squeeze_released:
                if float(row["adx"]) < self.config.adx_threshold:
                    reasons.append("ADX")
                if float(row["efficiency_ratio"]) < self.config.efficiency_threshold:
                    reasons.append("EFFICIENCY")
            else:
                continuation_reasons: list[str] = []
                if float(row["adx"]) < self.config.continuation_adx_threshold:
                    continuation_reasons.append("CONTINUATION_ADX")
                if float(row["efficiency_ratio"]) < self.config.continuation_efficiency_threshold:
                    continuation_reasons.append("CONTINUATION_EFFICIENCY")
                long_structure = (
                    float(row["ema50"]) > float(row["ema200"])
                    and float(row["btc_ema50"]) > float(row["btc_ema200"])
                )
                short_structure = (
                    float(row["ema50"]) < float(row["ema200"])
                    and float(row["btc_ema50"]) < float(row["btc_ema200"])
                )
                if (direction == "LONG" and not long_structure) or (direction == "SHORT" and not short_structure):
                    continuation_reasons.append("CONTINUATION_EMA_STACK")
                momentum_floor = float(row["atr"]) * self.config.continuation_momentum_atr
                momentum = float(row["momentum"])
                if (direction == "LONG" and momentum < momentum_floor) or (
                    direction == "SHORT" and momentum > -momentum_floor
                ):
                    continuation_reasons.append("CONTINUATION_MOMENTUM")
                if continuation_reasons:
                    reasons.append("NO_ENTRY_REGIME")
                    reasons.extend(continuation_reasons)
        if not reasons:
            reasons.append("SIGNAL_AT_OTHER_GATE")
        return reasons

    def _log_forming_wait(
        self,
        symbol: str,
        frame: pd.DataFrame,
        now: float,
        *,
        additional_squeeze_release: bool = False,
        intrabar_squeeze_seen: bool = False,
    ) -> None:
        last_log = self._last_forming_wait_log_monotonic.get(symbol, 0.0)
        if frame.empty:
            return
        row = frame.iloc[-1]
        prev1 = frame.iloc[-2] if len(frame) >= 2 else row
        index = len(frame) - 1
        reasons = self._forming_signal_rejection_reasons(
            frame,
            index,
            additional_squeeze_release=additional_squeeze_release,
        )
        closed_bar_release = squeeze_released_at(frame, index)
        release_source = "CLOSED_BAR" if closed_bar_release else (
            "INTRABAR" if additional_squeeze_release else "NONE"
        )
        signature = (
            utc_timestamp(row["timestamp"]),
            tuple(reasons),
            bool(row.get("squeeze_on", False)),
            bool(prev1.get("squeeze_on", False)),
            bool(frame.iloc[-3].get("squeeze_on", False)) if len(frame) >= 3 else False,
            intrabar_squeeze_seen,
            release_source,
        )
        if self._last_forming_wait_signature.get(symbol) == signature and now - last_log < 300.0:
            return
        self._last_forming_wait_log_monotonic[symbol] = now
        self._last_forming_wait_signature[symbol] = signature

        def number(column: str) -> float:
            value = row.get(column, np.nan)
            try:
                return float(value)
            except (TypeError, ValueError):
                return float("nan")

        LOGGER.info(
            "⏳ FORMING bekliyor | %s | candle=%s | neden=%s | close=%.6f | ADX=%.2f/sq%.2f/cont%.2f | "
            "ER=%.3f/sq%.2f/cont%.2f | "
            "beta=%.2f[%.2f..%.2f] | ATR%%=%.2f/%.2f | quote=%.0f/%.0f | "
            "squeeze=%s prev=%s/%s | intrabar_seen=%s | release=%s",
            symbol,
            utc_timestamp(row["timestamp"]).isoformat(),
            ",".join(reasons),
            number("close"),
            number("adx"),
            self.config.adx_threshold,
            self.config.continuation_adx_threshold,
            number("efficiency_ratio"),
            self.config.efficiency_threshold,
            self.config.continuation_efficiency_threshold,
            number("beta"),
            self.config.beta_min,
            self.config.beta_max,
            number("atr_pct"),
            self.config.max_atr_pct,
            number("avg_quote_volume_20"),
            self.config.min_quote_volume,
            bool(row.get("squeeze_on", False)),
            bool(prev1.get("squeeze_on", False)),
            bool(frame.iloc[-3].get("squeeze_on", False)) if len(frame) >= 3 else False,
            intrabar_squeeze_seen,
            release_source,
        )

    def _evaluate_forming_signal(
        self,
        symbol: str,
        price: float,
        timestamp: pd.Timestamp,
        trade_id: str,
    ) -> None:
        """Evaluate the current forming candle at a bounded tick cadence."""

        if self.signal_mode != "forming" or symbol == "BTCUSDT":
            return
        now = time.monotonic()
        last_eval = self._last_signal_eval_monotonic.get(symbol, 0.0)
        if now - last_eval < self.signal_interval_seconds:
            return
        self._last_signal_eval_monotonic[symbol] = now
        asset_frame = self.live_frames.get(symbol)
        btc_frame = self.live_frames.get("BTCUSDT")
        if asset_frame is None or btc_frame is None or asset_frame.empty or btc_frame.empty:
            return
        try:
            prepared = prepare_symbol_frame(asset_frame, btc_frame, self.config)
        except (DataQualityError, ValueError):
            LOGGER.debug("%s forming signal frame'i henüz hazır değil", symbol, exc_info=True)
            return
        if prepared.empty:
            return
        current_candle = utc_timestamp(prepared.iloc[-1]["timestamp"])
        self._live_signal_candle[symbol] = current_candle
        current_squeeze_on = bool(prepared.iloc[-1].get("squeeze_on", False))
        intrabar_squeeze_release = self._observe_intrabar_squeeze(
            symbol,
            current_candle,
            current_squeeze_on,
        )
        intrabar_squeeze_seen = (symbol, current_candle) in self._intrabar_squeeze_seen
        current_atr = prepared.iloc[-1].get("atr")
        if current_atr is not None and pd.notna(current_atr) and float(current_atr) > 0:
            self.atr_by_symbol[symbol] = float(current_atr)
        if (symbol, current_candle) in self._live_signal_triggered:
            return
        if any(position.symbol == symbol for position in self.state.open_positions):
            return
        cooldown = self.cooldowns.get(symbol)
        if cooldown and timestamp < utc_timestamp(cooldown):
            return
        if symbol in self.pending:
            return
        signal = signal_at(
            prepared,
            len(prepared) - 1,
            symbol,
            self.config,
            additional_squeeze_release=intrabar_squeeze_release,
        )
        if signal is None:
            self._forming_candidates.pop(symbol, None)
            self._log_forming_wait(
                symbol,
                prepared,
                now,
                additional_squeeze_release=intrabar_squeeze_release,
                intrabar_squeeze_seen=intrabar_squeeze_seen,
            )
            return
        self._forming_candidates[symbol] = signal
        ranked_candidates = rank_signals(self._forming_candidates.values())
        if not ranked_candidates:
            return
        best_signal = ranked_candidates[0]
        best_price = self.last_prices.get(best_signal.symbol)
        if best_price is None or best_price <= 0:
            return
        allowed, reason = self.risk.can_open(self.state, best_signal, timestamp=timestamp)
        if not allowed:
            LOGGER.debug(
                "⏭️ EN İYİ %s %s forming sinyali reddedildi: %s | skor=%.2f",
                best_signal.direction,
                best_signal.symbol,
                reason,
                best_signal.score,
            )
            return
        # Reuse the same risk sizing/fill/ledger path as a pending tick entry,
        # but make it due immediately at this observed tick.
        self.pending[best_signal.symbol] = (best_signal, timestamp)
        if self._execute_pending_tick(
            best_signal.symbol,
            float(best_price),
            timestamp,
            f"ranked-{trade_id}-{best_signal.symbol}",
            entry_reason=f"LIVE_FORMING_SIGNAL:{best_signal.reason}",
        ):
            best_candle = self._live_signal_candle.get(best_signal.symbol, current_candle)
            self._live_signal_triggered.add((best_signal.symbol, best_candle))
            self._forming_candidates.pop(best_signal.symbol, None)

    def _persist_snapshots(self, *, force: bool = False) -> None:
        now = time.monotonic()
        if not force and now - self._last_snapshot_monotonic < self.snapshot_interval_seconds:
            return
        for position in self.state.open_positions:
            self.ledger.update_position_snapshot(position)
        self._save_runtime_state(self.state, self.cooldowns)
        self._last_snapshot_monotonic = now

    def _apply_funding(self, funding: dict[str, pd.DataFrame]) -> None:
        for position in list(self.state.open_positions):
            rate_frame = funding.get(position.symbol)
            if rate_frame is None or rate_frame.empty:
                continue
            for _, rate_row in rate_frame.iterrows():
                funding_timestamp = utc_timestamp(rate_row["timestamp"])
                # The REST lookback intentionally starts before the last
                # candle so an event near the boundary is not missed.  Never
                # charge a position for a funding timestamp at/before entry.
                if funding_timestamp <= utc_timestamp(position.entry_time):
                    continue
                event_id = f"{position.position_id}:funding:{funding_timestamp.isoformat()}"
                if self.ledger.has_event(event_id):
                    continue
                payment = apply_funding(self.state, position, float(rate_row["funding_rate"]))
                self._event_sink(
                    event_id=event_id,
                    event_type="FUNDING",
                    event_time=funding_timestamp.isoformat(),
                    payload={"position_id": position.position_id, "amount": payment},
                    cash_delta=-payment,
                    position=position,
                    history={
                        "position_id": position.position_id,
                        "symbol": position.symbol,
                        "direction": position.direction,
                        "action": "FUNDING",
                        "price": position.entry_price,
                        "qty": position.remaining_qty,
                        "net_pnl": -payment,
                        "funding": payment,
                        "timestamp": funding_timestamp.isoformat(),
                        "reason": "PERPETUAL_FUNDING_TICK",
                    },
                )

    def _advance_candle_age(self, latest: pd.Timestamp) -> None:
        bar_delta = self.config.timeframe_delta
        for position in list(self.state.open_positions):
            previous = position.last_processed_candle
            if previous is None:
                position.last_processed_candle = latest
                continue
            previous = utc_timestamp(previous)
            if latest <= previous:
                continue
            bars = max(1, int((latest - previous) / bar_delta))
            position.bars_held += bars
            position.last_processed_candle = latest
            if position.bars_held < self.config.effective_max_hold_bars:
                continue
            close_price = self.last_prices.get(position.symbol)
            if close_price is None:
                close_price = float(self.prepared[position.symbol].iloc[-1]["close"])
            close_position_at_price(
                self.state,
                position,
                close_price,
                self.last_tick_time or latest,
                self.execution,
                self.risk,
                reason="TIME_EXIT",
                event_key=f"candle-{latest.isoformat()}",
                event_sink=self._event_sink,
            )
            self.cooldowns[position.symbol] = (
                latest + self.config.timeframe_delta * self.config.cooldown_bars
            ).isoformat()

    def refresh_strategy(self, *, force: bool = False) -> bool:
        """Refresh closed context and, in forming mode, seed the live candle."""

        btc, assets, funding = self._fetch_frames()
        latest_candidates = [frame.iloc[-1]["timestamp"] for frame in assets.values()]
        latest = min(utc_timestamp(value) for value in latest_candidates)
        live_frames = self._build_live_frames(btc, assets) if self.signal_mode == "forming" else {}
        with self._lock:
            if not force and self.latest_candle is not None and latest <= self.latest_candle:
                return False
            prepared = {symbol: prepare_symbol_frame(frame, btc, self.config) for symbol, frame in assets.items()}
            self.prepared = prepared
            live_candle_text = "-"
            if self.signal_mode == "forming":
                self.live_frames = live_frames
                self._live_signal_triggered.clear()
                self._forming_candidates.clear()
                btc_live = live_frames.get("BTCUSDT")
                if btc_live is not None and not btc_live.empty:
                    self._last_successful_live_candle_start = utc_timestamp(btc_live.iloc[-1]["timestamp"])
                    live_candle_text = self._last_successful_live_candle_start.isoformat()
            self.latest_candle = latest
            self.atr_by_symbol = {
                symbol: float(frame.iloc[-1]["atr"])
                for symbol, frame in prepared.items()
                if not frame.empty and pd.notna(frame.iloc[-1]["atr"])
            }
            self.state.refresh_day(latest)
            closed_prices = {
                symbol: float(frame.loc[frame["timestamp"] == latest, "close"].iloc[0])
                for symbol, frame in prepared.items()
                if not frame[frame["timestamp"] == latest].empty
            }
            mark_to_market(self.state, self._price_map(closed_prices))
            self._apply_funding(funding)
            self._advance_candle_age(latest)
            mark_to_market(self.state, self._price_map(closed_prices))
            halted_reason = self.risk.evaluate_halts(self.state, latest)
            if halted_reason:
                self._notify_halt(halted_reason, latest)
                cancelled = self.ledger.delete_all_pending()
                self.pending.clear()
                if cancelled:
                    LOGGER.warning("⛔ %s nedeniyle %d bekleyen giriş iptal edildi", halted_reason, cancelled)
            if self.state.drawdown >= self.config.max_drawdown and self.state.positions:
                force_flatten(
                    self.state,
                    self._price_map(closed_prices),
                    latest,
                    self.execution,
                    self.risk,
                    reason="MAX_DRAWDOWN_FLATTEN",
                    event_sink=self._event_sink,
                )
                self.pending.clear()
                mark_to_market(self.state, self._price_map(closed_prices))
            if not self.state.halted_reason and self.signal_mode == "closed":
                self._schedule_signals(self.state, prepared, latest, self.cooldowns)
            self._refresh_pending_cache()
            self._persist_snapshots(force=True)
            LOGGER.info(
                "%s strateji yenilendi | candle=%s | pending=%d | open=%d | mode=%s | live_candle=%s",
                self.config.timeframe,
                latest.isoformat(),
                len(self.pending),
                len(self.state.positions),
                self.signal_mode,
                live_candle_text,
            )
            self.print_status(self.state)
            return True

    def request_strategy_refresh(self) -> None:
        with self._lock:
            if self._refresh_in_progress:
                return
            self._refresh_in_progress = True
        LOGGER.info("%s strateji REST yenilemesi istendi", self.config.timeframe)

        def worker() -> None:
            started = time.monotonic()
            try:
                refreshed = self.refresh_strategy()
                LOGGER.info(
                    "%s strateji REST yenilemesi tamamlandı | değişti=%s | süre=%.1fs",
                    self.config.timeframe,
                    refreshed,
                    time.monotonic() - started,
                )
            except Exception:
                LOGGER.exception(
                    "%s canlı strateji yenilemesi başarısız; eski strateji durumu korunuyor",
                    self.config.timeframe,
                )
            finally:
                with self._lock:
                    self._refresh_in_progress = False

        self._refresh_thread = threading.Thread(target=worker, name="alpheon-candle-refresh", daemon=True)
        self._refresh_thread.start()

    def resync_live_candles(self) -> bool:
        """Repair forming candles after a WebSocket gap from REST's OHLCV truth.

        The stream can reconnect successfully while the connection was down for
        several seconds or minutes.  In forming mode, trade updates alone
        cannot reconstruct highs/lows/volume that arrived during that gap.  A
        one-row REST kline refresh is therefore merged into the existing live
        frame without resetting signal-trigger state or the closed strategy
        context. Crossing a whole candle boundary is escalated to the normal full
        strategy refresh so warmup and funding state are rebuilt consistently.
        """

        if self.signal_mode != "forming":
            return False
        with self._lock:
            symbols = tuple(self.live_frames)
        if not symbols:
            LOGGER.info("Reconnect REST senkronizasyonu atlandı | canlı frame henüz hazır değil")
            return False

        fetched: dict[str, pd.Series] = {}
        fetch_errors = 0
        for symbol in symbols:
            try:
                current = self.provider.fetch_current_kline(symbol, interval=self.config.timeframe)
                if current.empty:
                    continue
                fetched[symbol] = current.iloc[-1].copy()
            except (DataQualityError, ValueError):
                fetch_errors += 1
                LOGGER.warning("%s reconnect REST mum senkronizasyonunda alınamadı", symbol, exc_info=True)

        merged_symbols: list[str] = []
        boundary_symbols: list[str] = []
        with self._lock:
            bar_delta = self.config.timeframe_delta
            for symbol, current_row in fetched.items():
                frame = self.live_frames.get(symbol)
                if frame is None or frame.empty:
                    continue
                current_timestamp = utc_timestamp(current_row["timestamp"])
                last_index = frame.index[-1]
                last_timestamp = utc_timestamp(frame.loc[last_index, "timestamp"])
                if current_timestamp < last_timestamp:
                    LOGGER.warning(
                        "%s reconnect REST mumu eski: mevcut=%s REST=%s",
                        symbol,
                        last_timestamp.isoformat(),
                        current_timestamp.isoformat(),
                    )
                    continue
                if current_timestamp - last_timestamp > bar_delta:
                    boundary_symbols.append(symbol)
                    continue

                merged = frame.copy()
                current_row = current_row.copy()
                if current_timestamp == last_timestamp:
                    # Replace only the last row's exchange-owned OHLCV fields;
                    # validation below recalculates quote/rolling volume fields
                    # from the complete warmup + forming frame.
                    for column in current_row.index:
                        if column in merged.columns:
                            merged.at[last_index, column] = current_row[column]
                else:
                    merged = pd.concat([merged, current_row.to_frame().T], ignore_index=True)
                try:
                    self.live_frames[symbol] = validate_candles(
                        merged,
                        timeframe_hours=self.config.timeframe_hours,
                        min_rows=2,
                        require_closed=False,
                    )
                    merged_symbols.append(symbol)
                except DataQualityError:
                    LOGGER.warning("%s reconnect REST mum frame'i doğrulanamadı", symbol, exc_info=True)

            btc_live = self.live_frames.get("BTCUSDT")
            if btc_live is not None and not btc_live.empty:
                self._last_successful_live_candle_start = utc_timestamp(btc_live.iloc[-1]["timestamp"])

        if boundary_symbols:
            LOGGER.warning(
                "Reconnect sonrası %s kline sınırı aşıldı | semboller=%s | tam strateji yenilemesi istenecek",
                self.config.timeframe,
                ",".join(boundary_symbols),
            )
            self.request_strategy_refresh()

        if merged_symbols or fetch_errors:
            LOGGER.info(
                "Reconnect REST mum senkronizasyonu tamamlandı | güncellenen=%d | alınamayan=%d | sınır_aşan=%d",
                len(merged_symbols),
                fetch_errors,
                len(boundary_symbols),
            )
        return bool(merged_symbols)

    def request_live_resync(self) -> None:
        """Start at most one non-blocking REST resync for a reconnect gap."""

        if self.signal_mode != "forming":
            return
        with self._lock:
            if self._live_resync_in_progress:
                LOGGER.debug("Reconnect REST senkronizasyonu zaten çalışıyor")
                return
            self._live_resync_in_progress = True

        def worker() -> None:
            try:
                self.resync_live_candles()
            except Exception:
                LOGGER.exception("Reconnect sonrası oluşan mum REST senkronizasyonu başarısız")
            finally:
                with self._lock:
                    self._live_resync_in_progress = False

        self._live_resync_thread = threading.Thread(
            target=worker,
            name="alpheon-live-candle-resync",
            daemon=True,
        )
        self._live_resync_thread.start()

    def handle_stream_connected(self, is_reconnect: bool) -> None:
        """Handle WebSocket open without blocking the websocket-client thread."""

        if not is_reconnect:
            return
        with self._lock:
            last_tick_monotonic = self._last_tick_received_monotonic
            last_tick = self.last_tick_time
        gap_seconds = (
            max(0.0, time.monotonic() - last_tick_monotonic)
            if last_tick_monotonic is not None
            else None
        )
        if gap_seconds is None:
            LOGGER.warning("Tick WebSocket reconnect oldu | önceki tick zamanı yok")
        else:
            LOGGER.warning(
                "Tick WebSocket reconnect oldu | yaklaşık tick boşluğu=%.1fs | son_tick=%s",
                gap_seconds,
                last_tick.isoformat() if last_tick is not None else "-",
            )
        self.request_live_resync()

    def handle_stream_disconnected(self, reason: str) -> None:
        now = pd.Timestamp.now(tz="UTC")
        self.ledger.save_bot_health(
            BotHealth(
                updated_at=now,
                status="DEGRADED",
                engine=f"TICK_PAPER_{self.signal_mode.upper()}",
                strategy_version=self.config.strategy_version,
                last_market_data_at=self.last_tick_time,
                connection_status="DISCONNECTED",
                detail=reason,
            )
        )
        try:
            self.notifier.send(
                f"websocket-disconnect:{now.strftime('%Y-%m-%dT%H')}",
                f"Alpheon WebSocket bağlantısı koptu: {reason}",
            )
        except Exception:
            LOGGER.exception("Telegram WebSocket bildirimi gönderilemedi")

    def _execute_pending_tick(
        self,
        symbol: str,
        price: float,
        timestamp: pd.Timestamp,
        trade_id: str,
        *,
        entry_reason: str = "LIVE_AGGTRADE_ENTRY",
    ) -> bool:
        pending = self.pending.get(symbol)
        if pending is None:
            return False
        signal, scheduled = pending
        if timestamp < scheduled:
            return False
        allowed, reason = self.risk.can_open(self.state, signal, timestamp=timestamp)
        if not allowed:
            LOGGER.info("⏭️ Bekleyen %s %s tick girişi reddedildi: %s", signal.direction, symbol, reason)
            self.ledger.delete_pending(symbol)
            self.pending.pop(symbol, None)
            return False
        expected_entry = self.execution.fill(
            self.execution.entry_side(signal.direction),
            price,
            1.0,
        ).execution_price
        qty = self.risk.size_position(self.state, signal, entry_price=expected_entry)
        if qty <= 0:
            LOGGER.info("⏭️ %s %s tick girişi risk boyutu sıfır olduğu için açılmadı", signal.direction, symbol)
            self.ledger.delete_pending(symbol)
            self.pending.pop(symbol, None)
            return False
        bar = pd.Series({"timestamp": timestamp, "open": price})
        fill, position = self.execution.entry_from_bar(signal, bar, qty)
        position.last_processed_candle = self.latest_candle
        self.state.positions[position.position_id] = position
        apply_entry_fee(self.state, position, fill.fee)
        mark_to_market(self.state, {symbol: position.entry_price})
        allocation_pct = abs(position.entry_price * qty) / max(self.state.equity, 1e-12) * 100.0
        self.ledger.apply_event(
            event_id=f"{position.position_id}:tick-entry:{trade_id}",
            event_type="ENTRY",
            event_time=timestamp.isoformat(),
            payload={
                "symbol": symbol,
                "direction": signal.direction,
                "trade_id": trade_id,
                "entry_regime": signal.reason,
                "signal_score": signal.score,
                "allocation_pct": allocation_pct,
            },
            cash_delta=-fill.fee,
            position=position,
            history={
                "position_id": position.position_id,
                "symbol": position.symbol,
                "direction": position.direction,
                "action": "ENTRY",
                "price": fill.execution_price,
                "qty": qty,
                "net_pnl": -fill.fee,
                "fees": fill.fee,
                "timestamp": timestamp.isoformat(),
                "reason": entry_reason,
                "signal_score": signal.score,
                "allocation_pct": allocation_pct,
                "cash_after": self.state.cash,
                "equity_after": self.state.equity,
                "unrealized_pnl_after": self.state.unrealized_pnl,
                "realized_pnl_after": self.state.realized_total,
                "fees_after": self.state.fees,
                "funding_after": self.state.funding,
                "open_positions_after": len(self.state.positions),
            },
        )
        self.ledger.delete_pending(symbol)
        self.pending.pop(symbol, None)
        LOGGER.info(
            "🚀 TICK PAPER %s %s | rejim=%s | skor=%.2f | trade=%s | nominal=%.2f (tahsis=%.1f%%) | Giriş %.6f | Stop %.6f | TP1 %.6f | Qty %.6f | cash=%.2f | equity=%.2f | unrealized=%+.2f",
            signal.direction,
            symbol,
            signal.reason,
            signal.score,
            trade_id,
            abs(position.entry_price * qty),
            allocation_pct,
            position.entry_price,
            position.current_stop,
            position.tp1_price,
            qty,
            self.state.cash,
            self.state.equity,
            self.state.unrealized_pnl,
        )
        return True

    def handle_tick(
        self,
        symbol: str,
        price: float,
        quantity: float,
        timestamp: pd.Timestamp,
        trade_id: str,
    ) -> None:
        if self.deadline is not None and datetime.now(timezone.utc) >= self.deadline:
            if self.stop_event is not None:
                self.stop_event.set()
            if self.stream is not None:
                self.stream.close()
            return
        timestamp = utc_timestamp(timestamp)
        with self._lock:
            self.last_tick_time = timestamp
            now_monotonic = time.monotonic()
            self._last_tick_received_monotonic = now_monotonic
            self._tick_count += 1
            self._tick_counts[symbol] = self._tick_counts.get(symbol, 0) + 1
            self.last_prices[symbol] = float(price)
            mark_to_market(self.state, self._price_map({symbol: float(price)}))
            if now_monotonic - self._last_tick_heartbeat_monotonic >= 30.0:
                tick_summary = ",".join(
                    f"{name}:{count}" for name, count in sorted(self._tick_counts.items())
                )
                LOGGER.info(
                    "📡 TICK HEARTBEAT | total=%d | semboller=%s | son=%s %.6f | open=%d | pending=%d | cash=%.2f | equity=%.2f | unrealized=%+.2f | realized=%+.2f | fees=%.2f | funding=%+.2f | allocation=%.1f%%",
                    self._tick_count,
                    tick_summary or "-",
                    symbol,
                    float(price),
                    len(self.state.positions),
                    len(self.pending),
                    self.state.cash,
                    self.state.equity,
                    self.state.unrealized_pnl,
                    self.state.realized_total,
                    self.state.fees,
                    self.state.funding,
                    self.state.gross_notional / max(self.state.equity, 1e-12) * 100.0,
                )
                self.ledger.save_bot_health(
                    BotHealth(
                        updated_at=timestamp, status="HEALTHY", engine=f"TICK_PAPER_{self.signal_mode.upper()}",
                        strategy_version=self.config.strategy_version, last_market_data_at=timestamp,
                        connection_status="CONNECTED",
                    )
                )
                self._last_tick_heartbeat_monotonic = now_monotonic
            if self.signal_mode == "forming":
                self._update_live_candle(symbol, float(price), float(quantity), timestamp)
            current_candle_start = timestamp.floor(self.config.timeframe_floor_rule)
            refresh_reference = (
                self._last_successful_live_candle_start
                if self.signal_mode == "forming"
                else self.latest_candle
            )
            refresh_due = refresh_reference is None or current_candle_start > refresh_reference
            retry_allowed = (
                self._last_refresh_request_at is None
                or timestamp - self._last_refresh_request_at >= pd.Timedelta(minutes=1)
            )
            if refresh_due and retry_allowed:
                self._last_refresh_request_at = timestamp
                self.request_strategy_refresh()

            existing = next((position for position in self.state.open_positions if position.symbol == symbol), None)
            if existing is not None:
                reason = tick_exit_and_update(
                    self.state,
                    existing,
                    price,
                    timestamp,
                    self.execution,
                    self.risk,
                    self.config,
                    atr=self.atr_by_symbol.get(symbol),
                    event_key=trade_id,
                    event_sink=self._event_sink,
                )
                if reason in {"STOP_LOSS_EXIT", "TRAILING_STOP_EXIT"}:
                    self.cooldowns[symbol] = (
                        timestamp + self.config.timeframe_delta * self.config.cooldown_bars
                    ).isoformat()
                    mark_to_market(self.state, self._price_map({symbol: float(price)}))
                    LOGGER.info(
                        "🛑 TICK %s %s | fiyat=%.6f | sebep=%s | cash=%.2f | equity=%.2f | unrealized=%+.2f | realized=%+.2f | fees=%.2f | funding=%+.2f",
                        existing.direction,
                        symbol,
                        price,
                        reason,
                        self.state.cash,
                        self.state.equity,
                        self.state.unrealized_pnl,
                        self.state.realized_total,
                        self.state.fees,
                        self.state.funding,
                    )
                if reason == "PARTIAL_TP1":
                    # The event persists the cash change; this forced snapshot
                    # persists the immediately-following breakeven stop move.
                    mark_to_market(self.state, self._price_map({symbol: float(price)}))
                    LOGGER.info(
                        "💰 TICK TP1 %s | fiyat=%.6f | cash=%.2f | equity=%.2f | unrealized=%+.2f | realized=%+.2f | fees=%.2f | funding=%+.2f",
                        symbol,
                        price,
                        self.state.cash,
                        self.state.equity,
                        self.state.unrealized_pnl,
                        self.state.realized_total,
                        self.state.fees,
                        self.state.funding,
                    )
                    self._persist_snapshots(force=True)

            mark_to_market(self.state, self._price_map())
            halted_reason = self.risk.evaluate_halts(self.state, timestamp)
            if halted_reason:
                self._notify_halt(halted_reason, timestamp)
                cancelled = self.ledger.delete_all_pending()
                self.pending.clear()
                if cancelled:
                    LOGGER.warning("⛔ %s nedeniyle %d bekleyen giriş tick akışında iptal edildi", halted_reason, cancelled)
            if self.state.drawdown >= self.config.max_drawdown and self.state.positions:
                force_flatten(
                    self.state,
                    self._price_map(),
                    timestamp,
                    self.execution,
                    self.risk,
                    reason="MAX_DRAWDOWN_FLATTEN",
                    event_sink=self._event_sink,
                )
                self.pending.clear()
            elif not self.state.halted_reason:
                self._execute_pending_tick(symbol, float(price), timestamp, trade_id)
                self._evaluate_forming_signal(symbol, float(price), timestamp, trade_id)
            mark_to_market(self.state, self._price_map())
            self._persist_snapshots()

    def run(
        self,
        stream: BinanceAggTradeStream,
        stop_event: threading.Event,
    ) -> None:
        self.stop_event = stop_event
        self.stream = stream
        self.refresh_strategy(force=True)
        if self.deadline is not None:
            seconds = max(0.0, (self.deadline - datetime.now(timezone.utc)).total_seconds())

            def stop_at_deadline() -> None:
                if not stop_event.wait(seconds):
                    LOGGER.info("Süreli tick paper test tamamlandı.")
                    stop_event.set()
                    stream.close()

            threading.Thread(target=stop_at_deadline, name="alpheon-tick-deadline", daemon=True).start()
        LOGGER.info("ALPHEON TICK PAPER BAŞLADI | DB=%s | URL=%s", self.ledger.db_file, stream.url)
        stream.run(
            self.handle_tick,
            stop_event,
            on_connected=self.handle_stream_connected,
            on_disconnected=self.handle_stream_disconnected,
        )
        stop_event.set()
        if self._refresh_thread is not None and self._refresh_thread.is_alive():
            self._refresh_thread.join(timeout=5.0)
        if self._live_resync_thread is not None and self._live_resync_thread.is_alive():
            self._live_resync_thread.join(timeout=5.0)
        with self._lock:
            mark_to_market(self.state, self._price_map())
            self._persist_snapshots(force=True)
            self.print_status(self.state)


def parse_symbols(raw: str | None) -> tuple[str, ...]:
    if not raw:
        return ("BTCUSDT", *CORE_PORTFOLIO)
    requested = tuple(dict.fromkeys(part.strip().upper() for part in raw.split(",") if part.strip()))
    allowed = {"BTCUSDT", *CORE_PORTFOLIO}
    unknown = sorted(set(requested) - allowed)
    if unknown:
        raise ValueError(f"desteklenmeyen semboller: {', '.join(unknown)}")
    if "BTCUSDT" not in requested:
        requested = ("BTCUSDT", *requested)
    return requested


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace", line_buffering=True)
    parser = argparse.ArgumentParser(description="Alpheon Binance futures trade tick-level paper trader")
    parser.add_argument(
        "--duration-days",
        type=float,
        default=None,
        help="Tick paper testi belirtilen gün sonunda güvenli biçimde durdur (ör. 2 veya 3)",
    )
    parser.add_argument("--db", default=str(DEFAULT_DB_FILE), help="SQLite ledger yolu")
    parser.add_argument("--log", default=str(DEFAULT_LOG_FILE), help="Log yolu")
    parser.add_argument(
        "--profile",
        choices=("control", "candidate"),
        default="control",
        help="control: mevcut 4H profil; candidate: kabul edilmemiş 1H+4H shadow profil",
    )
    parser.add_argument("--timeframe", default=None, help="Profilin giriş mum aralığını açıkça değiştir")
    parser.add_argument("--regime-timeframe", default=None, help="Profilin BTC rejim aralığını açıkça değiştir")
    parser.add_argument(
        "--symbols",
        default=None,
        help="Virgülle sembol seçimi; BTCUSDT otomatik eklenir (varsayılan: BTC + CORE_PORTFOLIO)",
    )
    parser.add_argument(
        "--snapshot-interval",
        type=float,
        default=1.0,
        help="Tick pozisyon durumunun SQLite snapshot aralığı (saniye)",
    )
    parser.add_argument(
        "--signal-mode",
        choices=("forming", "closed"),
        default="closed",
        help=(
            "forming: oluşan mumda canlı squeeze-breakout veya güçlü trend-continuation sinyali; "
            "closed: yalnızca kapanmış mum (varsayılan closed; forming shadow-paper içindir)"
        ),
    )
    parser.add_argument(
        "--signal-interval",
        type=float,
        default=1.0,
        help="Forming sinyal hesabı için sembol başına minimum aralık (saniye)",
    )
    args = parser.parse_args()
    try:
        deadline = paper_test_deadline(args.duration_days)
        symbols = parse_symbols(args.symbols)
        if args.profile == "candidate":
            signal_timeframe = args.timeframe or "1h"
            config = StrategyConfig.paper_candidate(
                timeframe=signal_timeframe,
                signal_timeframe=signal_timeframe,
                regime_timeframe=args.regime_timeframe or "4h",
                dynamic_universe=False,
            )
        else:
            signal_timeframe = args.timeframe or "4h"
            config = StrategyConfig(
                timeframe=signal_timeframe,
                signal_timeframe=signal_timeframe,
                regime_timeframe=args.regime_timeframe or "4h",
                dynamic_universe=False,
            )
    except ValueError as error:
        parser.error(str(error))
    configure_logging(Path(args.log))
    stop_event = threading.Event()
    stream_holder: BinanceAggTradeStream | None = None

    def request_stop(_signum: int, _frame: Any) -> None:
        LOGGER.info("Kapatma sinyali alındı; tick stream güvenli biçimde kapatılıyor.")
        stop_event.set()
        if stream_holder is not None:
            stream_holder.close()

    signal_module.signal(signal_module.SIGINT, request_stop)
    if hasattr(signal_module, "SIGTERM"):
        signal_module.signal(signal_module.SIGTERM, request_stop)

    lock_path = Path(args.db).with_suffix(".lock")
    with InstanceLock(lock_path, engine=f"tick-paper-{args.signal_mode}") as instance_lock:
        if instance_lock.recovered_pid is not None:
            LOGGER.warning("Bayat lock güvenle yenilendi | eski_pid=%s", instance_lock.recovered_pid)
        bot = TickPaperTradingBot(
            config=config,
            db_file=args.db,
            snapshot_interval_seconds=args.snapshot_interval,
            deadline=deadline,
            signal_mode=args.signal_mode,
            signal_interval_seconds=args.signal_interval,
        )
        stream = BinanceAggTradeStream(symbols)
        stream_holder = stream
        try:
            bot.run(stream, stop_event)
        except KeyboardInterrupt:
            stop_event.set()
            stream.close()
        except (DataQualityError, RuntimeError):
            LOGGER.exception("Tick paper test başlatılamadı")
            raise


if __name__ == "__main__":
    main()
