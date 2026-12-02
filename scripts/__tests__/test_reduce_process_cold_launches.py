#!/usr/bin/env python3
"""Process-cold evidence replay contract for issue #512."""

from __future__ import annotations

import base64
import hashlib
import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


SCRIPT = Path(__file__).resolve().parents[1] / "unity" / "reduce_process_cold_launches.py"
SPEC = importlib.util.spec_from_file_location("reduce_process_cold_launches", SCRIPT)
assert SPEC is not None and SPEC.loader is not None
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)

SOURCE = "132fb5a0746847aaf22bf9bc83babd2f7754000c"
FREQUENCY = 10_000_000


def marker(ticks: int, index: int, count: int) -> str:
    return (
        "DXM_PROCESS_COLD_FIRST_DISPATCH_V1 "
        f"firstDispatchTicks={ticks} frequency={FREQUENCY} "
        f"launchIndex={index} launchCount={count}"
    )


def fixture(ticks: list[int]) -> dict[str, bytes]:
    count = len(ticks)
    observations = []
    contents: dict[str, bytes] = {}
    for offset, value in enumerate(ticks):
        index = offset + 1
        text = f'<test-run host="fixture">\n<output><![CDATA[{marker(value, index, count)}\n]]></output>\n</test-run>\n'
        contents[f"build-{index:02d}/results.xml"] = text.encode()
        observations.append(
            {
                "launchIndex": index,
                "firstDispatchTicks": value,
                "frequency": FREQUENCY,
                "source": f"D:\\actions-runner\\_work\\DxMessaging\\build-{index:02d}\\results.xml",
                "observationSha256": hashlib.sha256(marker(value, index, count).encode()).hexdigest(),
            }
        )
    ordered = sorted(ticks)
    median = (
        ordered[len(ordered) // 2]
        if len(ordered) % 2 == 1
        else ordered[len(ordered) // 2 - 1] + (ordered[len(ordered) // 2] - ordered[len(ordered) // 2 - 1]) // 2
    )
    p95 = ordered[min(len(ordered) - 1, (95 * len(ordered) + 99) // 100 - 1)]
    calibrated = count >= 5
    distribution = {
        "schemaVersion": 4,
        "sourceRevision": SOURCE,
        "unityVersion": "6000.6.0f1",
        "sampleCount": count,
        "buildCount": count,
        "minimumCalibratedSamples": 5,
        "calibrationStatus": "eligible" if calibrated else "insufficient-samples",
        "frequency": FREQUENCY,
        "medianTicks": median,
        "p95Ticks": p95,
        "p99Ticks": None,
        "meanTicks": None,
        "meanIntervalLowTicks": None,
        "meanIntervalHighTicks": None,
        "launchIndices": list(range(1, count + 1)),
        "sources": [observation["source"] for observation in observations],
        "observations": observations,
    }
    if calibrated:
        mean = sum(ordered) / count
        variance = sum((value - mean) ** 2 for value in ordered) / (count - 1)
        error = (variance / count) ** 0.5
        distribution.update(
            p99Ticks=ordered[min(count - 1, (99 * count + 99) // 100 - 1)],
            meanTicks=round(mean),
            meanIntervalLowTicks=round(mean - 1.96 * error),
            meanIntervalHighTicks=round(mean + 1.96 * error),
        )
    contents["distribution.json"] = json.dumps(distribution).encode()
    return contents


class ReduceProcessColdLaunchesTests(unittest.TestCase):
    def test_three_launches_replay_and_report_na_below_the_calibration_minimum(self) -> None:
        result = MODULE.reduce_contents(fixture([3457, 3386, 3373]), SOURCE)
        self.assertEqual(result["reducer"], "process-cold-launches-v1")
        self.assertEqual(result["launchCount"], 3)
        self.assertEqual(result["medianTicks"], 3386)
        self.assertEqual(result["p95Ticks"], 3457)
        self.assertIsNone(result["p99Ticks"])
        self.assertEqual(result["calibrationStatus"], "insufficient-samples")
        self.assertEqual([row["launchIndex"] for row in result["observations"]], [1, 2, 3])

    def test_five_launches_report_the_descriptive_mean_interval(self) -> None:
        result = MODULE.reduce_contents(fixture([100, 200, 300, 400, 500]), SOURCE)
        self.assertEqual(result["calibrationStatus"], "eligible")
        self.assertEqual(result["medianTicks"], 300)
        self.assertEqual(result["p95Ticks"], 500)
        self.assertEqual(result["p99Ticks"], 500)
        self.assertEqual(result["meanTicks"], 300)
        self.assertEqual(result["meanIntervalLowTicks"], 161)
        self.assertEqual(result["meanIntervalHighTicks"], 439)

    def test_even_launch_count_floors_the_median(self) -> None:
        result = MODULE.reduce_contents(fixture([100, 103]), SOURCE)
        self.assertEqual(result["medianTicks"], 101)
        self.assertEqual(result["p95Ticks"], 103)
        self.assertIsNone(result["p99Ticks"])

    def test_duplicate_markers_on_one_line_are_rejected(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/results.xml"] = (
            b"<test-run><output><![CDATA[" + marker(100, 1, 3).encode() + b"]]></output>"
            b"<output><![CDATA[" + marker(100, 1, 3).encode() + b"]]></output></test-run>"
        )
        with self.assertRaisesRegex(ValueError, "exactly one marker per line"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_arbitrary_marker_suffix_is_rejected(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
            b"launchCount=3\n]]>", b"launchCount=3<altered\n]]>"
        )
        with self.assertRaisesRegex(ValueError, "canonical line"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_boolean_tick_summaries_are_rejected(self) -> None:
        contents = fixture([100, 200, 300])
        distribution = json.loads(contents["distribution.json"])
        distribution["medianTicks"] = True
        contents["distribution.json"] = json.dumps(distribution).encode()
        with self.assertRaisesRegex(ValueError, "medianTicks must be an integer"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_leading_zero_marker_tokens_are_rejected(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
            b"firstDispatchTicks=100", b"firstDispatchTicks=0100"
        )
        with self.assertRaisesRegex(ValueError, "canonical line|exactly one process-cold marker"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_marker_must_be_the_complete_canonical_line(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
            b"launchCount=3\n]]>", b"launchCount=3 altered\n]]>"
        )
        with self.assertRaisesRegex(ValueError, "canonical line"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_same_line_xml_closing_tags_are_accepted(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
            b"launchCount=3\n]]></output>", b"launchCount=3]]></output>"
        )
        result = MODULE.reduce_contents(contents, SOURCE)
        self.assertEqual(result["launchCount"], 3)

    def test_fractional_and_extra_marker_tokens_are_rejected(self) -> None:
        for replacement in (b"launchCount=3.5", b"launchCount=3 altered"):
            contents = fixture([100, 200, 300])
            contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
                b"launchCount=3", replacement
            )
            with self.assertRaisesRegex(ValueError, "canonical line|exactly one process-cold marker"):
                MODULE.reduce_contents(contents, SOURCE)

    def test_boolean_counter_metadata_is_rejected(self) -> None:
        for field in ("sampleCount", "buildCount"):
            contents = fixture([100, 200, 300])
            distribution = json.loads(contents["distribution.json"])
            distribution[field] = True
            contents["distribution.json"] = json.dumps(distribution).encode()
            with self.assertRaisesRegex(ValueError, f"{field} must be an integer"):
                MODULE.reduce_contents(contents, SOURCE)
        contents = fixture([100, 200, 300])
        distribution = json.loads(contents["distribution.json"])
        distribution["launchIndices"][0] = True
        contents["distribution.json"] = json.dumps(distribution).encode()
        with self.assertRaisesRegex(ValueError, "launchIndices\\[0\\] must be an integer"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_redaction_outside_the_marker_does_not_change_the_binding(self) -> None:
        contents = fixture([100, 200, 300])
        before = MODULE.reduce_contents(contents, SOURCE)
        contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
            b'host="fixture"', b'host="[redacted:private-host]"'
        )
        self.assertEqual(MODULE.reduce_contents(contents, SOURCE), before)

    def test_changed_marker_summary_and_hash_are_rejected(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/results.xml"] = contents["build-01/results.xml"].replace(
            b"firstDispatchTicks=100", b"firstDispatchTicks=999"
        )
        with self.assertRaisesRegex(ValueError, "marker disagrees"):
            MODULE.reduce_contents(contents, SOURCE)
        contents = fixture([100, 200, 300])
        distribution = json.loads(contents["distribution.json"])
        distribution["medianTicks"] = 1
        contents["distribution.json"] = json.dumps(distribution).encode()
        with self.assertRaisesRegex(ValueError, "medianTicks does not match"):
            MODULE.reduce_contents(contents, SOURCE)
        contents = fixture([100, 200, 300])
        distribution = json.loads(contents["distribution.json"])
        distribution["observations"][0]["observationSha256"] = "0" * 64
        contents["distribution.json"] = json.dumps(distribution).encode()
        with self.assertRaisesRegex(ValueError, "observationSha256 does not match"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_inventory_schema_and_commit_mismatch_are_rejected(self) -> None:
        contents = fixture([100, 200, 300])
        contents["build-01/player.log"] = b"undeclared\n"
        with self.assertRaisesRegex(ValueError, "may declare only"):
            MODULE.reduce_contents(contents, SOURCE)
        contents = fixture([100, 200, 300])
        distribution = json.loads(contents["distribution.json"])
        distribution["schemaVersion"] = 3
        contents["distribution.json"] = json.dumps(distribution).encode()
        with self.assertRaisesRegex(ValueError, "schema version 4"):
            MODULE.reduce_contents(contents, SOURCE)
        contents = fixture([100, 200, 300])
        with self.assertRaisesRegex(ValueError, "must match the bundle source commit"):
            MODULE.reduce_contents(contents, "a" * 40)
        contents = fixture([100, 200, 300])
        del contents["build-02/results.xml"]
        with self.assertRaisesRegex(ValueError, "is required by this reducer"):
            MODULE.reduce_contents(contents, SOURCE)

    def test_more_than_five_builds_are_rejected(self) -> None:
        with self.assertRaisesRegex(ValueError, "one to five launches"):
            MODULE.reduce_contents(fixture([100, 200, 300, 400, 500, 600]), SOURCE)

    def test_cli_round_trip_and_duplicate_key_rejection(self) -> None:
        contents = fixture([100, 200, 300])
        request = {
            "sourceCommit": SOURCE,
            "contents": {name: base64.b64encode(raw).decode() for name, raw in contents.items()},
        }
        with tempfile.TemporaryDirectory() as directory:
            valid = Path(directory) / "request.json"
            valid.write_text(json.dumps(request), encoding="utf-8")
            completed = subprocess.run(
                [sys.executable, str(SCRIPT), "--bundle-stdin"],
                input=valid.read_text(encoding="utf-8"),
                capture_output=True,
                text=True,
                check=True,
            )
            self.assertEqual(json.loads(completed.stdout), MODULE.reduce_contents(contents, SOURCE))
            invalid = Path(directory) / "duplicate.json"
            invalid.write_text('{"sourceCommit":"a","sourceCommit":"b","contents":{}}', encoding="utf-8")
            failure = subprocess.run(
                [sys.executable, str(SCRIPT), "--bundle-stdin"],
                input=invalid.read_text(encoding="utf-8"),
                capture_output=True,
                text=True,
            )
        self.assertNotEqual(failure.returncode, 0)
        self.assertIn("duplicate JSON key", failure.stderr)


if __name__ == "__main__":
    unittest.main()
