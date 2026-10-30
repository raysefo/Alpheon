"""Operational safety, health and notification helpers for Alpheon."""

from __future__ import annotations

import json
import os
import socket
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import requests

from alpheon_core import SQLiteLedger


def process_is_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    except OSError:
        return False
    return True


class InstanceLock:
    """Atomic single-writer lock with verified stale-lock recovery."""

    def __init__(self, path: str | Path, *, engine: str = "paper") -> None:
        self.path = Path(path).resolve()
        self.engine = engine
        self.handle: int | None = None
        self.recovered_pid: int | None = None

    @staticmethod
    def _read_pid(path: Path) -> int | None:
        try:
            raw = path.read_text(encoding="utf-8").strip()
            if raw.isdigit():
                return int(raw)
            payload = json.loads(raw)
            return int(payload["pid"])
        except (OSError, ValueError, TypeError, KeyError, json.JSONDecodeError):
            return None

    def __enter__(self) -> "InstanceLock":
        self.path.parent.mkdir(parents=True, exist_ok=True)
        for _attempt in range(2):
            try:
                self.handle = os.open(str(self.path), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                payload = {
                    "pid": os.getpid(),
                    "engine": self.engine,
                    "host": socket.gethostname(),
                    "started_at": datetime.now(timezone.utc).isoformat(),
                }
                os.write(self.handle, json.dumps(payload).encode("utf-8"))
                return self
            except FileExistsError as error:
                pid = self._read_pid(self.path)
                if pid is not None and process_is_alive(pid):
                    raise RuntimeError(f"paper bot zaten çalışıyor: PID={pid} lock={self.path}") from error
                self.recovered_pid = pid
                try:
                    self.path.unlink()
                except FileNotFoundError:
                    pass
        raise RuntimeError(f"paper bot lock alınamadı: {self.path}")

    def __exit__(self, *_args: object) -> None:
        if self.handle is not None:
            os.close(self.handle)
            self.handle = None
        try:
            if self._read_pid(self.path) == os.getpid():
                self.path.unlink()
        except FileNotFoundError:
            pass


class TelegramNotifier:
    """Idempotent Telegram alerts; silently disabled without credentials."""

    def __init__(
        self,
        ledger: SQLiteLedger,
        *,
        token: str | None = None,
        chat_id: str | None = None,
        timeout: float = 10.0,
        session: requests.Session | None = None,
    ) -> None:
        self.ledger = ledger
        self.token = token or os.environ.get("ALPHEON_TELEGRAM_BOT_TOKEN")
        self.chat_id = chat_id or os.environ.get("ALPHEON_TELEGRAM_CHAT_ID")
        self.timeout = timeout
        self.session = session or requests.Session()
        self.outbox_only = os.environ.get("ALPHEON_NOTIFICATION_OUTBOX_ONLY", "").strip() == "1"

    @property
    def enabled(self) -> bool:
        return self.outbox_only or bool(self.token and self.chat_id)

    def send(self, event_key: str, message: str, notification_kind: str = "position_lifecycle") -> bool:
        if self.outbox_only:
            return self.ledger.queue_notification(event_key, notification_kind, message)
        if not self.enabled or self.ledger.alert_was_sent(event_key):
            return False
        try:
            response = self.session.post(
                f"https://api.telegram.org/bot{self.token}/sendMessage",
                json={"chat_id": self.chat_id, "text": message, "disable_web_page_preview": True},
                timeout=self.timeout,
            )
            response.raise_for_status()
            payload: Any = response.json()
        except (requests.RequestException, ValueError):
            # Request exceptions can contain the full bot-token URL and provider
            # payloads are untrusted. Never let either cross the module interface.
            raise RuntimeError("telegram_delivery_failed") from None
        if not isinstance(payload, dict) or not payload.get("ok"):
            raise RuntimeError("telegram_delivery_rejected")
        self.ledger.mark_alert_sent(event_key, "TELEGRAM", message)
        return True

