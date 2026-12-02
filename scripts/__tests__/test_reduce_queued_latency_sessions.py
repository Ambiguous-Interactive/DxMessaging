#!/usr/bin/env python3
"""Queued-latency session unit and N/A rules for issue #512."""

from __future__ import annotations

import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


SCRIPT = Path(__file__).resolve().parents[1] / "unity" / "reduce_queued_latency_sessions.py"
SPEC = importlib.util.spec_from_file_location("reduce_queued_latency_sessions", SCRIPT)
assert SPEC is not None and SPEC.loader is not None
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


def session(
    session_id: str,
    p99: int,
    *,
    p50: int = 0,
    p95: int = 0,
    offered: int = 200,
    completed: int = 200,
    dropped: int = 0,
    capacity: int = 256,
    drain: int = 8,
    frequency: int = 10_000_000,
) -> dict:
    return {
        "sessionId": session_id,
        "playerSha256": "a" * 64,
        "profileSha256": "b" * 64,
        "experimentSha256": "c" * 64,
        "frequencyHz": str(frequency),
        "offeredCount": offered,
        "completedCount": completed,
        "droppedCount": dropped,
        "capacity": capacity,
        "drainBudget": drain,
        "p50Ticks": str(p50),
        "p95Ticks": str(p95),
        "p99Ticks": str(p99),
    }


class ReduceQueuedLatencySessionsTests(unittest.TestCase):
    def test_three_sessions_are_descriptive_only_and_p99_interval_is_na(self) -> None:
        records = [session("session-3", 3_000), session("session-1", 1_000), session("session-2", 2_000)]
        result = MODULE.reduce_sessions(records)
        self.assertEqual(result["resultClass"], "descriptive-only")
        self.assertEqual(result["unitRule"], "one-complete-player-session")
        self.assertEqual(result["pooledMessageInference"], "rejected")
        self.assertEqual(result["independentSessionCount"], 3)
        self.assertEqual(result["sessionP99Distribution"]["p50"]["p99Ticks"], "2000")
        self.assertEqual(result["sessionP99Distribution"]["p99"]["p99Ticks"], "3000")
        self.assertEqual(result["populationP99Interval"]["status"], "N/A")
        self.assertEqual(result["effectiveSampleStatus"], "insufficient-for-p99-interval")
        self.assertEqual(result["overallP99Verdict"], "N/A")
        self.assertEqual(result["rankBoundAssumptions"], "iid-independent-units-unverified")
        self.assertEqual(result["independenceEvidence"], "unverified-caller-declared-session-ids")
        self.assertEqual(result["withinSessionDescriptive"][0]["sessionId"], "session-3")
        self.assertEqual(result["playerSha256"], "a" * 64)
        self.assertEqual(result["withinSessionDescriptive"][0]["playerSha256"], "a" * 64)
        self.assertEqual(result["sessionP99OrderedSamples"][0]["playerSha256"], "a" * 64)
        self.assertEqual(result["withinSessionDescriptive"][0]["droppedCount"], 0)

    def test_368_sessions_reach_a_finite_p99_interval_but_keep_the_verdict_na(self) -> None:
        records = [session(f"session-{index:03d}", index) for index in range(1, 369)]
        result = MODULE.reduce_sessions(records)
        self.assertEqual(result["independentSessionCount"], 368)
        self.assertEqual(result["populationP99Interval"]["status"], "finite")
        self.assertEqual(result["populationP99Interval"]["lowerRank"], 360)
        self.assertEqual(result["populationP99Interval"]["upperRank"], 368)
        self.assertEqual(result["effectiveSampleStatus"], "finite-p99-interval")
        self.assertEqual(result["overallP99Verdict"], "N/A")

    def test_duplicate_session_and_mixed_cohort_are_rejected(self) -> None:
        with self.assertRaisesRegex(ValueError, "duplicate independent sessionId"):
            MODULE.reduce_sessions([session("same", 1), session("same", 2)])
        mixed = session("other", 2)
        mixed["profileSha256"] = "d" * 64
        with self.assertRaisesRegex(ValueError, "share playerSha256, profileSha256 and experimentSha256"):
            MODULE.reduce_sessions([session("first", 1), mixed])
        mixed_player = session("other", 2)
        mixed_player["playerSha256"] = "e" * 64
        with self.assertRaisesRegex(ValueError, "share playerSha256, profileSha256 and experimentSha256"):
            MODULE.reduce_sessions([session("first", 1), mixed_player])
        mixed_frequency = session("other", 2, frequency=20_000_000)
        with self.assertRaisesRegex(ValueError, "share one clock frequency cohort"):
            MODULE.reduce_sessions([session("first", 1), mixed_frequency])

    def test_queue_accounting_and_tick_order_are_rejected(self) -> None:
        with self.assertRaisesRegex(ValueError, "completedCount \\+ droppedCount == offeredCount"):
            MODULE.reduce_sessions([session("overflow", 2, offered=10, completed=7, dropped=2)])
        with self.assertRaisesRegex(ValueError, "p50Ticks <= p95Ticks <= p99Ticks"):
            MODULE.reduce_sessions([session("order", 1000, p50=3000, p95=2000)])
        with self.assertRaisesRegex(ValueError, "canonical nonnegative decimal string"):
            MODULE.reduce_sessions([session("decimal", -1)])
        with self.assertRaisesRegex(ValueError, "frequencyHz must be positive"):
            MODULE.reduce_sessions([session("zero-clock", 2, frequency=0)])
        with self.assertRaisesRegex(ValueError, "completedCount must be an integer at least 1"):
            MODULE.reduce_sessions([session("all-dropped", 2, offered=200, completed=0, dropped=200)])
        with self.assertRaisesRegex(ValueError, "equal percentiles for one completed message"):
            MODULE.reduce_sessions([session("single", 100, p50=0, p95=0, offered=1, completed=1, dropped=0)])
        with self.assertRaisesRegex(ValueError, "capacity must be an integer at least 1"):
            MODULE.reduce_sessions([session("capacity", 2, capacity=0)])
        with self.assertRaisesRegex(ValueError, "must have exactly the required fields"):
            unknown = session("unknown", 2)
            unknown["populationVerdict"] = "publish"
            MODULE.reduce_sessions([unknown])

    def test_cli_matches_pure_reducer(self) -> None:
        records = [session("session-1", 1_000), session("session-2", 3_000), session("session-3", 2_000)]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "sessions.json"
            path.write_text(json.dumps(records), encoding="utf-8")
            completed = subprocess.run(
                [sys.executable, str(SCRIPT), str(path)],
                check=True,
                capture_output=True,
                text=True,
            )
        self.assertEqual(json.loads(completed.stdout), MODULE.reduce_sessions(records))

    def test_cli_rejects_duplicate_raw_json_keys(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "duplicate.json"
            path.write_text('[{"sessionId":"a","sessionId":"b"}]', encoding="utf-8")
            completed = subprocess.run(
                [sys.executable, str(SCRIPT), str(path)],
                capture_output=True,
                text=True,
            )
        self.assertNotEqual(completed.returncode, 0)
        self.assertIn("duplicate JSON key", completed.stderr)


if __name__ == "__main__":
    unittest.main()
