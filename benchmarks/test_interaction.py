"""Regression tests for the command-line interpretation of the synthetic input budgets."""

import csv
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


class InteractionBudgetTests(unittest.TestCase):
    def setUp(self):
        """Generate independent, deterministic samples at exactly the accepted boundaries."""
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        rows = [["cycles", "managed_bytes_after_gc", "working_set_bytes", "os_handles"]]
        rows.extend([i, 1, 2, 0] for i in range(0, 10_001, 1_000))
        rows.extend([["operation", "count", "p50_ms", "p95_ms", "max_ms"],
                     ["open", 10_000, 30, 50, 80], ["search", 100, 40, 100, 130]])
        self.write("panel-endurance.csv", rows)
        events = [["pair", "turn", "operation", "results_ms", "frame_ms"]]
        for pair in range(100):
            for turn in range(4):
                prefix = "routed_" if (turn >= 2) != bool(pair % 2) else ""
                query = "whole_query" if pair % 2 == turn % 2 else "last_character"
                for name in (query, "clear", "reenter"):
                    events.append([pair, turn, prefix + name, 90, 100])
        self.write("search-stages.csv", events)
        self.capture = [["pair", "mode", "width", "height", "construction_ms", "source_ms", "host_ms", "frame_ms", "selection_ms"]]
        for pair in range(100):
            self.capture.extend([[pair, "Live", 1920, 1280, 5, 25, 32, 101 if pair < 5 else 100, 54],
                                 [pair, "Frozen", 1920, 1280, 5, 25, 37, 40, 61]])
        self.write("capture-worker.csv", self.capture)

    def write(self, name, rows):
        """Write one fixture in the same CSV dialect used by the headless measurements."""
        with (self.root / name).open("w", newline="", encoding="utf-8") as file:
            csv.writer(file).writerows(rows)

    def check_run(self, expected):
        """Exercise the CLI without external input or native window activation."""
        self.write("capture.csv", self.capture)
        result = subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("interaction.py")),
                                 *([str(self.root)] * 3)], capture_output=True, timeout=10)
        self.assertEqual(expected, result.returncode)
        return result.stdout

    def test_exact_limit_and_six_slow_frames(self):
        """Five outliers are above p95. A sixth crosses the limit for Live only."""
        self.assertEqual(14, self.check_run(0).count(b"PASS "))
        self.capture[11][7] = 101
        report = self.check_run(1)
        self.assertIn(b"MISS Live", report)
        self.assertIn(b"PASS Frozen", report)

    def test_duplicate_missing_and_non_finite_samples(self):
        """Do not publish partial successes from a malformed series."""
        self.capture[-1][7] = "nan"
        self.assertEqual(b"", self.check_run(2))
        self.capture[-1] = self.capture[1]
        self.assertEqual(b"", self.check_run(2))
        self.capture.pop()
        self.assertEqual(b"", self.check_run(2))

    def test_incomplete_endurance_report(self):
        """A missing summary after a short run must fail the acceptance check."""
        self.write("panel-endurance.csv", [["cycles"]])
        self.assertEqual(b"", self.check_run(2))

    def test_worker_samples_are_checked_independently(self):
        """A stalled worker cannot be hidden by a fast synchronous capture, or vice versa."""
        self.capture[11][7] = 101
        self.write("capture-worker.csv", self.capture)
        self.capture[11][7] = 100
        report = self.check_run(1)
        self.assertIn(b"PASS Live", report)
        self.assertIn(b"MISS worker_Live", report)
        self.write("capture-worker.csv", self.capture[:-1])
        self.assertEqual(b"", self.check_run(2))

    def test_only_legacy_reports_can_omit_the_worker(self):
        """Do not downgrade a partial current run to the original twelve targets."""
        (self.root / "capture-worker.csv").unlink()
        self.assertEqual(b"", self.check_run(2))
        self.capture[0].pop()
        self.assertEqual(b"", self.check_run(2))
        for row in self.capture[1:]:
            row.pop()
        self.assertEqual(12, self.check_run(0).count(b"PASS "))

    def test_inconsistent_capture_samples(self):
        """A different display, missing toolbar timing or impossible ordering invalidates the run."""
        for field, value in (("width", 1280), ("source_ms", 50), ("host_ms", 45), ("selection_ms", "")):
            with self.subTest(field=field):
                row = self.capture[-1]
                index = self.capture[0].index(field)
                previous = row[index]
                row[index] = value
                self.assertEqual(b"", self.check_run(2))
                row[index] = previous

    def test_ambiguous_and_incomplete_rows(self):
        """A duplicated timing column or an extra cell must not be silently discarded by DictReader."""
        for row in self.capture:
            row.append("frame_ms" if row is self.capture[0] else 100)
        self.assertEqual(b"", self.check_run(2))
        self.capture[0].pop()
        self.assertEqual(b"", self.check_run(2))
        self.capture[1] = self.capture[1][:-2]
        self.assertEqual(b"", self.check_run(2))

    def test_checkpoints_need_real_memory_samples(self):
        """A valid cycle number alone is insufficient to prove that memory was measured."""
        path = self.root / "panel-endurance.csv"
        with path.open(newline="", encoding="utf-8") as file:
            rows = list(csv.reader(file))
        rows[6][1] = ""
        self.write(path.name, rows)
        self.assertEqual(b"", self.check_run(2))


if __name__ == "__main__":
    unittest.main()
