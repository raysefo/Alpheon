"""Read-only Binance market data + persistent spot/perpetual paper trading.

No order endpoint, API key or real-money side effect exists in this file.
Signals and fills use the shared engine from ``alpheon_core.py``.
"""

from __future__ import annotations

import argparse
import json
import logging
import os
import signal as signal_module
import sys
import time
from dataclasses import asdict, replace
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any

import pandas as pd

from alpheon_core import (
    CORE_PORTFOLIO,
    BacktestRunner,
    BotHealth,
    DataQualityError,
    ExecutionSimulator,
    MarketDataProvider,
    Position,
    RiskManager,
    SQLiteLedger,
    StrategyConfig,
    StrategyRunMetadata,
    _bar_exit_and_update,
    apply_entry_fee,
    apply_funding,
    calculate_indicators,
    force_flatten,
    mark_to_market,
    normalize_asset,
    normalize_exchange_symbol,
    prepare_symbol_frame,
    rank_signals,
    report_to_text,
    signal_evaluation_at,
    utc_timestamp,
)
from alpheon_operations import InstanceLock, TelegramNotifier


BASE_DIR = Path(__file__).resolve().parent
DEFAULT_DB_FILE = Path(os.environ.get("ALPHEON_DB_FILE", str(BASE_DIR / "trade_state.db")))
DEFAULT_LOG_FILE = Path(os.environ.get("ALPHEON_LOG_FILE", str(BASE_DIR / "dry_run_bot.log")))


def configure_logging(log_file: Path = DEFAULT_LOG_FILE) -> None:
    log_file.parent.mkdir(parents=True, exist_ok=True)
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s [%(levelname)s] %(message)s",
        handlers=[logging.FileHandler(log_file, encoding="utf-8"), logging.StreamHandler()],
        force=True,
    )


class PaperTradingBot:
    def __init__(
        self,
        *,
        config: StrategyConfig | None = None,
        db_file: str | Path = DEFAULT_DB_FILE,
        provider: MarketDataProvider | None = None,
    ) -> None:
        # Never promote an unaccepted strategy merely by constructing the bot.
        # StrategyConfig() is the existing 4H control; the 1H+4H profile must be
        # selected explicitly by the command line after validation.
        self.config = config or StrategyConfig()
        self.provider = provider or MarketDataProvider(market_type=self.config.market_type)
        if getattr(self.provider, "market_type", self.config.market_type) != self.config.market_type:
            raise ValueError("veri sağlayıcı piyasa türü strateji ayarıyla eşleşmiyor")
        self.ledger = SQLiteLedger(db_file, initial_capital=self.config.initial_capital)
        self.execution = ExecutionSimulator(self.config)
        self.risk = RiskManager(self.config)
        self.notifier = TelegramNotifier(self.ledger)
        now = pd.Timestamp.now(tz="UTC")
        self.ledger.save_strategy_run(
            StrategyRunMetadata(
                run_id=f"paper-{now.strftime('%Y%m%dT%H%M%SZ')}-{os.getpid()}",
                generated_at=now,
                mode="closed_bar_paper",
                strategy_version=self.config.strategy_version,
                signal_timeframe=str(self.config.signal_timeframe),
                regime_timeframe=self.config.regime_timeframe,
                data_start=None,
                data_end=None,
                config=asdict(self.config),
            )
        )

    def _fetch_frames(self) -> tuple[pd.DataFrame, dict[str, pd.DataFrame], dict[str, pd.DataFrame]]:
        # Binance may include the currently open candle in the requested limit.
        # Ask for one extra row so filtering that candle still leaves the full
        # strategy warmup and allows the latest closed row to be evaluated.
        fetch_limit = self.config.warmup_bars + 1
        regime_limit = self.config.warmup_bars + 1
        btc = self.provider.fetch_klines(
            self.config.benchmark_symbol, interval=self.config.regime_timeframe, limit=regime_limit
        )
        if self.config.dynamic_universe:
            snapshot = self.ledger.latest_universe_snapshot()
            today = pd.Timestamp.now(tz="UTC").date()
            stored_config = self.ledger.get_bot_state().get("runtime", {}).get("strategy_config")
            current_config = json.loads(json.dumps(asdict(self.config)))
            if (
                snapshot is None
                or snapshot.as_of.date() != today
                or any(not symbol.endswith(self.config.quote_asset) for symbol in snapshot.symbols)
                or (stored_config is not None and stored_config != current_config)
            ):
                snapshot = self.provider.select_liquid_universe(
                    top_n=min(self.config.universe_size, len(self.config.selected_instruments)) if self.config.selected_instruments else self.config.universe_size,
                    lookback_days=self.config.universe_lookback_days,
                    quote_assets=(self.config.quote_asset,),
                    excluded_symbols=self.config.excluded_instruments,
                    allowed_symbols=self.config.selected_instruments or None,
                )
                self.ledger.save_universe_snapshot(snapshot)
            symbols = list(snapshot.symbols)
        else:
            symbols = [symbol for symbol in (self.config.selected_instruments or CORE_PORTFOLIO) if symbol not in self.config.excluded_instruments]
        for row in self.ledger.open_positions():
            if row["symbol"] not in symbols:
                symbols.append(row["symbol"])
        assets: dict[str, pd.DataFrame] = {}
        funding: dict[str, pd.DataFrame] = {}
        for symbol in symbols:
            assets[symbol] = self.provider.fetch_klines(
                symbol,
                interval=self.config.signal_timeframe,
                limit=fetch_limit,
            )
        latest_candidates = [frame.iloc[-1]["timestamp"] for frame in assets.values()]
        latest = min(utc_timestamp(value) for value in latest_candidates)
        market_close = latest + self.config.timeframe_delta
        data_age = pd.Timestamp.now(tz="UTC") - market_close
        if data_age > self.config.timeframe_delta * 2:
            raise DataQualityError(
                f"piyasa verisi gecikmiş: son_kapanış={market_close.isoformat()} yaş={data_age}"
            )
        funding_end = int((latest + pd.Timedelta(hours=1)).timestamp() * 1000)
        open_positions = self.ledger.open_positions()
        for row in open_positions:
            last_processed = row.get("last_processed_candle") or row["entry_time"]
            funding_start = int(
                (utc_timestamp(last_processed) - pd.Timedelta(hours=self.config.funding_interval_hours)).timestamp()
                * 1000
            )
            symbol = row["symbol"]
            funding[symbol] = self.provider.fetch_funding_rates(
                symbol,
                start_time_ms=funding_start,
                end_time_ms=funding_end,
            )
        return btc, assets, funding

    def _runtime_state_payload(self, state: Any, cooldowns: dict[str, str]) -> dict[str, Any]:
        """Build persistent runtime state; specialized paper runners may extend it."""

        return {
            "strategy_config": json.loads(json.dumps(asdict(self.config))),
            "high_water_mark": state.high_water_mark,
            "daily_start_equity": state.daily_start_equity,
            "current_day": state.current_day,
            "consecutive_losses": state.consecutive_losses,
            "halted_reason": state.halted_reason,
            "halted_until": state.halted_until.isoformat() if state.halted_until is not None else None,
            "cooldowns": cooldowns,
            "accounting": {
                "cash": state.cash,
                "equity": state.equity,
                "unrealized_pnl": state.unrealized_pnl,
                "realized_pnl": state.realized_total,
                "fees": state.fees,
                "funding": state.funding,
                "open_positions": len(state.positions),
                "gross_notional": state.gross_notional,
                "open_risk": state.open_risk,
                "drawdown": state.drawdown,
            },
        }

    def _save_runtime_state(self, state: Any, cooldowns: dict[str, str]) -> None:
        self.ledger.update_account_snapshot(state)
        self.ledger.set_bot_state("runtime", self._runtime_state_payload(state, cooldowns))

    def _notify_halt(self, reason: str, timestamp: pd.Timestamp) -> None:
        try:
            self.notifier.send(
                f"risk-halt:{reason}:{timestamp.date().isoformat()}",
                f"Alpheon yeni girişleri durdurdu | neden={reason} | zaman={timestamp.isoformat()}",
                "risk_stop",
            )
        except Exception:
            logging.exception("Telegram risk durdurma bildirimi gönderilemedi")

    def _notify_legacy_direct_summaries(self, latest: pd.Timestamp, state: Any) -> None:
        """Keep standalone Telegram summaries without duplicating SaaS period summaries."""
        if self.notifier.outbox_only:
            return
        try:
            self.notifier.send(
                f"daily-summary:{latest.date().isoformat()}",
                f"Alpheon günlük durum | equity={state.equity:.2f} | net={state.realized_total:+.2f} | "
                f"açık={len(state.positions)} | DD=%{state.drawdown * 100:.2f} | {self.config.settlement_asset}",
                "daily_summary",
            )
            if latest.weekday() == 0:
                iso = latest.isocalendar()
                self.notifier.send(
                    f"weekly-summary:{iso.year}-W{iso.week:02d}",
                    f"Alpheon haftalık durum | equity={state.equity:.2f} | net={state.realized_total:+.2f} | "
                    f"açık={len(state.positions)} | DD=%{state.drawdown * 100:.2f} | {self.config.settlement_asset}",
                    "weekly_summary",
                )
        except Exception:
            logging.error("Telegram yerel dönem özeti gönderilemedi; hata_turu=%s", sys.exc_info()[0].__name__)

    def _load_runtime_state(self, state: Any) -> dict[str, str]:
        runtime = self.ledger.get_bot_state().get("runtime", {})
        stored_config = runtime.get("strategy_config")
        current_config = json.loads(json.dumps(asdict(self.config)))
        if stored_config is not None and stored_config != current_config:
            cancelled = self.ledger.delete_all_pending()
            logging.warning(
                "SQLite strateji profili güncelleniyor | eski=%s | yeni=%s | iptal_edilen_bekleyen=%d | açık_pozisyonlar_korundu",
                stored_config.get("strategy_version", "eski"),
                current_config.get("strategy_version", "yeni"),
                cancelled,
            )
        state.high_water_mark = float(runtime.get("high_water_mark", state.high_water_mark))
        state.daily_start_equity = float(runtime.get("daily_start_equity", state.daily_start_equity))
        state.current_day = runtime.get("current_day", state.current_day)
        state.consecutive_losses = int(runtime.get("consecutive_losses", 0))
        state.halted_reason = runtime.get("halted_reason")
        halted_until = runtime.get("halted_until")
        state.halted_until = utc_timestamp(halted_until) if halted_until else None
        return {str(key): str(value) for key, value in runtime.get("cooldowns", {}).items()}

    def _event_sink(self, **event: Any) -> bool:
        history = dict(event.get("history") or {})
        state = getattr(self, "_event_state", None) or getattr(self, "state", None)
        if state is not None:
            prices = getattr(self, "last_prices", {})
            if prices:
                mark_to_market(state, prices)
            history.update(
                {
                    "cash_after": state.cash,
                    "equity_after": state.equity,
                    "unrealized_pnl_after": state.unrealized_pnl,
                    "realized_pnl_after": state.realized_total,
                    "fees_after": state.fees,
                    "funding_after": state.funding,
                    "open_positions_after": sum(
                        1 for position in state.open_positions if position.status == "OPEN" and position.remaining_qty > 0
                    ),
                }
            )
        applied = self.ledger.apply_event(
            event_id=event["event_id"],
            event_type=event["event_type"],
            event_time=event["event_time"],
            payload={"event_type": event["event_type"], "position_id": event["position"].position_id},
            cash_delta=event.get("cash_delta", 0.0),
            position=event["position"],
            history=history,
        )
        action = str(history.get("action", event["event_type"])).upper()
        if applied and action in {"ENTRY", "CLOSE", "PARTIAL_TP1"}:
            symbol = history.get("symbol", event["position"].symbol)
            try:
                self.notifier.send(
                    f"trade:{event['event_id']}",
                    f"Alpheon {action} | {symbol} | fiyat={history.get('price', '-')} | "
                    f"net={float(history.get('net_pnl', 0.0)):+.2f} {self.config.settlement_asset}",
                    "position_lifecycle",
                )
            except Exception:
                logging.exception("Telegram işlem bildirimi gönderilemedi")
        return applied

    def _position_index(self, frame: pd.DataFrame, timestamp: pd.Timestamp) -> int:
        matches = frame.index[frame["timestamp"] == timestamp]
        return int(matches[0]) if len(matches) else 0

    def _process_open_positions(
        self,
        state: Any,
        prepared: dict[str, pd.DataFrame],
        funding: dict[str, pd.DataFrame],
        cooldowns: dict[str, str],
    ) -> None:
        for position in list(state.open_positions):
            frame = prepared.get(position.symbol)
            if frame is None or frame.empty:
                continue
            if position.last_processed_candle is None:
                bars = frame.iloc[-1:]
            else:
                bars = frame[frame["timestamp"] > position.last_processed_candle]
            for _, bar in bars.iterrows():
                timestamp = utc_timestamp(bar["timestamp"])
                rate_frame = funding.get(position.symbol)
                if rate_frame is not None and not rate_frame.empty:
                    for _, rate_row in rate_frame[rate_frame["timestamp"] == timestamp].iterrows():
                        event_id = f"{position.position_id}:funding:{timestamp.isoformat()}"
                        if not self.ledger.has_event(event_id):
                            payment = apply_funding(state, position, float(rate_row["funding_rate"]))
                            self.ledger.apply_event(
                                event_id=event_id,
                                event_type="FUNDING",
                                event_time=timestamp.isoformat(),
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
                                    "timestamp": timestamp.isoformat(),
                                    "reason": "PERPETUAL_FUNDING",
                                },
                            )
                position_id = position.position_id
                _bar_exit_and_update(
                    state,
                    position,
                    bar,
                    self._position_index(frame, timestamp),
                    self.execution,
                    self.risk,
                    self.config,
                    self._event_sink,
                )
                if position_id not in state.positions:
                    cooldowns[position.symbol] = (
                        timestamp + self.config.timeframe_delta * self.config.cooldown_bars
                    ).isoformat()
                    break
                self.ledger.apply_event(
                    event_id=f"{position.position_id}:bar:{timestamp.isoformat()}",
                    event_type="POSITION_MARK",
                    event_time=timestamp.isoformat(),
                    payload={"position_id": position.position_id, "timestamp": timestamp.isoformat()},
                    position=position,
                )

    def _execute_pending(
        self,
        state: Any,
        prepared: dict[str, pd.DataFrame],
        latest: pd.Timestamp,
    ) -> None:
        for signal, scheduled in self.ledger.pending_entries():
            if latest < scheduled:
                continue
            frame = prepared.get(signal.symbol)
            if frame is None:
                self.ledger.delete_pending(signal.symbol)
                continue
            row_frame = frame[frame["timestamp"] == latest]
            if row_frame.empty:
                continue
            row = row_frame.iloc[0]
            allowed, reason = self.risk.can_open(state, signal, timestamp=latest)
            if not allowed:
                logging.info("⏭️ Bekleyen %s sinyali reddedildi: %s", signal.symbol, reason)
                self.ledger.delete_pending(signal.symbol)
                continue
            expected_entry = self.execution.fill(
                self.execution.entry_side(signal.direction),
                float(row["open"]),
                1.0,
            ).execution_price
            qty = self.risk.size_position(state, signal, entry_price=expected_entry)
            if qty <= 0:
                self.ledger.delete_pending(signal.symbol)
                continue
            fill, position = self.execution.entry_from_bar(signal, row, qty)
            position.last_processed_candle = latest
            state.positions[position.position_id] = position
            apply_entry_fee(state, position, fill.fee)
            mark_to_market(state, {signal.symbol: position.entry_price})
            allocation_pct = abs(position.entry_price * qty) / max(state.equity, 1e-12) * 100.0
            self.ledger.apply_event(
                event_id=f"{position.position_id}:entry:{latest.isoformat()}",
                event_type="ENTRY",
                event_time=latest.isoformat(),
                payload={
                    "symbol": signal.symbol,
                    "direction": signal.direction,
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
                    "timestamp": latest.isoformat(),
                    "reason": f"NEXT_BAR_OPEN:{signal.reason}",
                    "signal_score": signal.score,
                    "allocation_pct": allocation_pct,
                    "cash_after": state.cash,
                    "equity_after": state.equity,
                    "unrealized_pnl_after": state.unrealized_pnl,
                    "realized_pnl_after": state.realized_total,
                    "fees_after": state.fees,
                    "funding_after": state.funding,
                    "open_positions_after": len(state.positions),
                },
            )
            self.ledger.delete_pending(signal.symbol)
            logging.info(
                "🚀 PAPER %s %s | rejim=%s | skor=%.2f | nominal=%.2f (tahsis=%.1f%%) | Giriş %.6f | Stop %.6f | TP1 %.6f | Qty %.6f | cash=%.2f | equity=%.2f | unrealized=%+.2f",
                signal.direction,
                signal.symbol,
                signal.reason,
                signal.score,
                abs(position.entry_price * qty),
                allocation_pct,
                position.entry_price,
                position.current_stop,
                position.tp1_price,
                qty,
                state.cash,
                state.equity,
                state.unrealized_pnl,
            )

    def _schedule_signals(
        self,
        state: Any,
        prepared: dict[str, pd.DataFrame],
        latest: pd.Timestamp,
        cooldowns: dict[str, str],
    ) -> None:
        pending_symbols = {signal.symbol for signal, _ in self.ledger.pending_entries()}
        candidates = []
        evaluations = []
        for symbol, frame in prepared.items():
            matches = frame.index[frame["timestamp"] == latest]
            if len(matches) == 0:
                continue
            signal, evaluation = signal_evaluation_at(frame, int(matches[0]), symbol, self.config)
            blocked_reason = None
            if symbol in pending_symbols:
                blocked_reason = "PENDING_ENTRY"
            elif any(position.symbol == symbol for position in state.open_positions):
                blocked_reason = "OPEN_POSITION"
            else:
                cooldown = cooldowns.get(symbol)
                if cooldown and latest < utc_timestamp(cooldown):
                    blocked_reason = "COOLDOWN"
            if blocked_reason:
                evaluation = replace(evaluation, passed=False, reasons=(*evaluation.reasons, blocked_reason))
                signal = None
            evaluations.append(evaluation)
            if signal is None:
                continue
            candidates.append(signal)

        available_slots = max(0, self.config.max_positions - len(state.positions) - len(pending_symbols))
        scheduled_count = 0
        for signal in rank_signals(candidates):
            if scheduled_count >= available_slots:
                break
            allowed, reason = self.risk.can_open(state, signal, timestamp=latest)
            if not allowed:
                evaluations = [
                    replace(item, passed=False, risk_reason=reason)
                    if item.symbol == signal.symbol else item for item in evaluations
                ]
                logging.info("⏭️ %s %s sinyali reddedildi: %s", signal.direction, signal.symbol, reason)
                continue
            scheduled = latest + self.config.timeframe_delta
            self.ledger.save_pending(signal, scheduled)
            try:
                self.notifier.send(
                    f"signal:{signal.symbol}:{latest.isoformat()}:{signal.direction}",
                    f"Alpheon yeni sinyal | {signal.symbol} | {signal.direction} | skor={signal.score:.2f} | "
                    f"planlanan mum={scheduled.isoformat()}",
                    "new_signal",
                )
            except Exception:
                logging.exception("Telegram sinyal bildirimi kuyruğa alınamadı")
            scheduled_count += 1
            logging.info(
                "🏆 EN İYİ ADAY %s %s | skor=%.2f | rejim=%s | bir sonraki mum açılışı=%.1fh sonra",
                signal.direction,
                signal.symbol,
                signal.score,
                signal.reason,
                self.config.timeframe_hours,
            )
        self.ledger.save_signal_evaluations(evaluations)

    def run_cycle(self) -> Any:
        self.ledger.save_bot_health(
            BotHealth(
                updated_at=pd.Timestamp.now(tz="UTC"), status="RUNNING", engine="CLOSED_BAR_PAPER",
                strategy_version=self.config.strategy_version, connection_status="FETCHING",
            )
        )
        btc, assets, funding = self._fetch_frames()
        self.ledger.save_market_candles({self.config.benchmark_symbol: btc, **assets})
        latest_candidates = [frame.iloc[-1]["timestamp"] for frame in assets.values()]
        latest = min(utc_timestamp(value) for value in latest_candidates)
        prepared = {symbol: prepare_symbol_frame(frame, btc, self.config) for symbol, frame in assets.items()}
        state = self.ledger.load_state()
        self._event_state = state
        cooldowns = self._load_runtime_state(state)
        state.refresh_day(latest)
        prices = {
            symbol: float(frame.loc[frame["timestamp"] == latest, "close"].iloc[0])
            for symbol, frame in prepared.items()
            if not frame[frame["timestamp"] == latest].empty
        }
        mark_to_market(state, prices)
        self._process_open_positions(state, prepared, funding, cooldowns)
        mark_to_market(state, prices)
        halted_reason = self.risk.evaluate_halts(state, latest)
        if halted_reason:
            self._notify_halt(halted_reason, latest)
            cancelled = self.ledger.delete_all_pending()
            if cancelled:
                logging.warning(
                    "⛔ %s nedeniyle %d bekleyen giriş iptal edildi",
                    halted_reason,
                    cancelled,
                )
        if state.drawdown >= self.config.max_drawdown and state.positions:
            force_flatten(
                state,
                prices,
                latest,
                self.execution,
                self.risk,
                reason="MAX_DRAWDOWN_FLATTEN",
                event_sink=self._event_sink,
            )
            mark_to_market(state, prices)
        self._execute_pending(state, prepared, latest)
        mark_to_market(state, prices)
        self._schedule_signals(state, prepared, latest, cooldowns)
        self._save_runtime_state(state, cooldowns)
        self.ledger.save_bot_health(
            BotHealth(
                updated_at=pd.Timestamp.now(tz="UTC"), status="HEALTHY", engine="CLOSED_BAR_PAPER",
                strategy_version=self.config.strategy_version, last_market_data_at=latest,
                connection_status="CONNECTED",
            )
        )
        self._notify_legacy_direct_summaries(latest, state)
        self.print_status(state)
        return state

    def print_status(self, state: Any | None = None) -> None:
        current = state or self.ledger.load_state()
        print("\n" + "=" * 100)
        print(
            f"ALPHEON PAPER {self.config.market_type.upper()} | Equity: {current.equity:.2f} {self.config.settlement_asset} | "
            f"Cash: {current.cash:.2f} | Open risk: {current.open_risk:.2f} | "
            f"Unrealized: {current.unrealized_pnl:+.2f} | Fees: {current.fees:.2f} | "
            f"Funding: {current.funding:+.2f} | DD: {current.drawdown * 100:.2f}% | "
            f"Positions: {len(current.positions)} | Halt: {current.halted_reason or '-'}"
        )
        for position in current.open_positions:
            print(
                f"{position.direction:<5} {position.symbol:<10} entry={position.entry_price:.6f} "
                f"stop={position.current_stop:.6f} tp1={position.tp1_price:.6f} "
                f"qty={position.remaining_qty:.6f} tp1_hit={position.tp1_hit}"
            )
        print("=" * 100 + "\n")


def seconds_until_next_candle(timeframe: str = "4h") -> tuple[int, datetime]:
    config = StrategyConfig(timeframe=timeframe)
    now = pd.Timestamp.now(tz="UTC")
    target = now.floor(config.timeframe_floor_rule) + config.timeframe_delta + pd.Timedelta(seconds=15)
    return max(5, int((target - now).total_seconds())), target.to_pydatetime()


def paper_test_deadline(duration_days: float | None, *, now: datetime | None = None) -> datetime | None:
    if duration_days is None:
        return None
    if duration_days <= 0:
        raise ValueError("duration_days pozitif olmalı")
    started_at = now or datetime.now(timezone.utc)
    return started_at + timedelta(days=duration_days)


def main() -> None:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace", line_buffering=True)
    parser = argparse.ArgumentParser(description="Alpheon parametrik spot/perpetual paper trader")
    parser.add_argument("--once", action="store_true", help="Tek bir paper cycle çalıştır")
    parser.add_argument(
        "--duration-days",
        type=float,
        default=None,
        help="Paper testi belirtilen gün sonunda güvenli biçimde durdur (ör. 2 veya 3)",
    )
    parser.add_argument("--db", default=str(DEFAULT_DB_FILE), help="SQLite ledger yolu")
    parser.add_argument("--log", default=str(DEFAULT_LOG_FILE), help="Log yolu")
    parser.add_argument(
        "--profile",
        choices=("control", "candidate"),
        default="control",
        help="control: doğrulanmış mevcut 4H profil; candidate: kabul edilmemiş 1H+4H shadow profil",
    )
    parser.add_argument("--timeframe", default=None, help="Profilin giriş mum aralığını açıkça değiştir")
    parser.add_argument("--regime-timeframe", default=None, help="Profilin BTC rejim aralığını açıkça değiştir")
    parser.add_argument(
        "--risk-per-trade",
        type=float,
        default=None,
        help="İşlem başına equity riski (0.005, 0.0075, 0.01, 0.015 veya 0.02)",
    )
    parser.add_argument("--static-universe", action="store_true", help="Dinamik ilk-20 yerine eski çekirdek listeyi kullan")
    parser.add_argument("--market-type", choices=("perpetual", "spot"), default="perpetual", help="Paper piyasa türü")
    parser.add_argument("--quote-asset", default="USDT", help="Evrenin kotasyon varlığı: USDT, USDC, TRY vb.")
    parser.add_argument("--settlement-asset", default=None, help="Paper bakiye ve PnL varlığı; varsayılan quote asset")
    parser.add_argument("--benchmark-symbol", default=None, help="Rejim referansı; ör. BTCUSDC veya BTC/TRY")
    parser.add_argument("--symbols", default=None, help="Virgülle işlem çiftleri; ör. ETH/USDC,SOL/USDC")
    parser.add_argument("--config", type=Path, default=None, help="Sürümlü strateji JSON dosyası; SaaS deployment worker kullanır")
    args = parser.parse_args()
    if args.once and args.duration_days is not None:
        parser.error("--once ve --duration-days birlikte kullanılamaz")
    try:
        deadline = paper_test_deadline(args.duration_days)
    except ValueError as error:
        parser.error(str(error))
    configure_logging(Path(args.log))
    try:
        if args.config is not None:
            from strategy_job import load_config

            config = load_config(args.config)
        else:
            config = None
        normalized_quote = normalize_asset(args.quote_asset)
        settlement_asset = normalize_asset(args.settlement_asset or normalized_quote)
        benchmark_symbol = normalize_exchange_symbol(args.benchmark_symbol or f"BTC{normalized_quote}")
        selected_instruments = tuple(
            normalize_exchange_symbol(item) for item in args.symbols.split(",") if item.strip()
        ) if args.symbols else ()
        allowed_directions = ("LONG",) if args.market_type == "spot" else ("LONG", "SHORT")
        if config is not None:
            pass
        elif args.profile == "candidate":
            signal_timeframe = args.timeframe or "1h"
            config = StrategyConfig.paper_candidate(
                timeframe=signal_timeframe,
                signal_timeframe=signal_timeframe,
                regime_timeframe=args.regime_timeframe or "4h",
                dynamic_universe=not args.static_universe,
                market_type=args.market_type,
                quote_asset=normalized_quote,
                settlement_asset=settlement_asset,
                benchmark_symbol=benchmark_symbol,
                selected_instruments=selected_instruments,
                allowed_directions=allowed_directions,
            )
        else:
            signal_timeframe = args.timeframe or "4h"
            config = StrategyConfig(
                timeframe=signal_timeframe,
                signal_timeframe=signal_timeframe,
                regime_timeframe=args.regime_timeframe or "4h",
                dynamic_universe=False,
                market_type=args.market_type,
                quote_asset=normalized_quote,
                settlement_asset=settlement_asset,
                benchmark_symbol=benchmark_symbol,
                selected_instruments=selected_instruments,
                allowed_directions=allowed_directions,
            )
        if args.risk_per_trade is not None:
            allowed_risks = (0.005, 0.0075, 0.01, 0.015, 0.02)
            if not any(abs(args.risk_per_trade - value) < 1e-9 for value in allowed_risks):
                raise ValueError("risk-per-trade yalnızca %0,50, %0,75, %1,00, %1,50 veya %2,00 olabilir")
            config = replace(config, risk_per_trade=args.risk_per_trade)
    except ValueError as error:
        parser.error(str(error))
    bot = PaperTradingBot(config=config, db_file=args.db)
    if args.once:
        with InstanceLock(Path(args.db).with_suffix(".lock"), engine="closed-bar-paper-once"):
            try:
                bot.run_cycle()
            except Exception as error:
                bot.ledger.save_bot_health(
                    BotHealth(
                        updated_at=pd.Timestamp.now(tz="UTC"), status="ERROR", engine="CLOSED_BAR_PAPER",
                        strategy_version=config.strategy_version, connection_status="ERROR", detail="paper_cycle_failed",
                    )
                )
                logging.error("Tek paper cycle başarısız; yeni işlem açılmadı. hata_turu=%s", type(error).__name__)
                raise
        return

    stop_requested = False

    def request_stop(_signum: int, _frame: Any) -> None:
        nonlocal stop_requested
        stop_requested = True
        logging.info("Kapatma sinyali alındı; mevcut cycle tamamlanacak.")

    signal_module.signal(signal_module.SIGINT, request_stop)
    if hasattr(signal_module, "SIGTERM"):
        signal_module.signal(signal_module.SIGTERM, request_stop)

    lock_path = Path(args.db).with_suffix(".lock")
    with InstanceLock(lock_path, engine="closed-bar-paper") as instance_lock:
        if instance_lock.recovered_pid is not None:
            logging.warning("Bayat lock güvenle yenilendi | eski_pid=%s", instance_lock.recovered_pid)
        logging.info("ALPHEON LONG/SHORT 1x FUTURES PAPER BOT BAŞLADI | DB=%s", args.db)
        if deadline is not None:
            logging.info("Süreli paper test bitişi: %s UTC", deadline.strftime("%Y-%m-%d %H:%M:%S"))
        last_state: Any | None = None
        while not stop_requested and (deadline is None or datetime.now(timezone.utc) < deadline):
            try:
                last_state = bot.run_cycle()
                bot.ledger.resolve_notification_incident("paper_cycle_failure")
            except Exception as error:
                bot.ledger.save_bot_health(
                    BotHealth(
                        updated_at=pd.Timestamp.now(tz="UTC"), status="ERROR", engine="CLOSED_BAR_PAPER",
                        strategy_version=config.strategy_version, connection_status="ERROR", detail="paper_cycle_failed",
                    )
                )
                try:
                    incident_key = bot.ledger.notification_incident_event_key(
                        "paper_cycle_failure", datetime.now(timezone.utc)
                    )
                    bot.notifier.send(
                        incident_key,
                        "Alpheon piyasa verisini veya paper işlem çevrimini doğrulayamadı. "
                        "Yeni girişler güvenli biçimde durduruldu; Sistem Sağlığı ekranını kontrol edin.",
                        "data_connection_issue",
                    )
                except Exception:
                    logging.error("Telegram hata bildirimi kuyruğa alınamadı; hata_turu=%s", sys.exc_info()[0].__name__)
                logging.error("Paper cycle başarısız; yeni işlem açılmadı. hata_turu=%s", type(error).__name__)
            if deadline is not None and datetime.now(timezone.utc) >= deadline:
                break
            seconds, target = seconds_until_next_candle(config.timeframe)
            if deadline is not None:
                until_deadline = max(0, int((deadline - datetime.now(timezone.utc)).total_seconds()))
                seconds = min(seconds, until_deadline)
                if seconds <= 0:
                    break
            logging.info(
                "Sonraki %s kapanışı bekleniyor: %s UTC (%ss)",
                config.timeframe,
                target.strftime("%Y-%m-%d %H:%M:%S"),
                seconds,
            )
            remaining = seconds
            while remaining > 0:
                if stop_requested or (deadline is not None and datetime.now(timezone.utc) >= deadline):
                    break
                sleep_for = min(5, remaining)
                time.sleep(sleep_for)
                remaining -= sleep_for
        if deadline is not None and not stop_requested:
            logging.info("Süreli paper test tamamlandı.")
        if last_state is not None:
            bot.print_status(last_state)


if __name__ == "__main__":
    main()
