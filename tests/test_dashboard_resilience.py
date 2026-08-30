from unittest.mock import patch

from dashboard import safe_console_log


def test_console_log_ignores_closed_parent_pipe() -> None:
    with patch("builtins.print", side_effect=BrokenPipeError):
        safe_console_log("parent pipe is closed")


def test_console_log_ignores_closed_console_handle() -> None:
    with patch("builtins.print", side_effect=OSError("closed handle")):
        safe_console_log("console handle is closed")
