from __future__ import annotations

import unittest
from datetime import datetime, timedelta, timezone

from bot_dry_run import paper_test_deadline


class TimedPaperTestTests(unittest.TestCase):
    def test_duration_days_builds_utc_deadline(self) -> None:
        started_at = datetime(2026, 8, 22, 9, 30, tzinfo=timezone.utc)
        self.assertEqual(
            paper_test_deadline(2, now=started_at),
            started_at + timedelta(days=2),
        )
        self.assertEqual(
            paper_test_deadline(3, now=started_at),
            started_at + timedelta(days=3),
        )

    def test_missing_duration_keeps_continuous_mode(self) -> None:
        self.assertIsNone(paper_test_deadline(None))

    def test_non_positive_duration_is_rejected(self) -> None:
        with self.assertRaises(ValueError):
            paper_test_deadline(0)


if __name__ == "__main__":
    unittest.main()
