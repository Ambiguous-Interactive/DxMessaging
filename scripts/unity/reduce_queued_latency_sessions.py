#!/usr/bin/env python3
"""Queued-latency session reduction for #512.

One complete player session is the independent replication unit. Within-session message
quantiles are descriptive only; a percentile over session-level p99 values estimates a
session-level distribution and is not a pooled-message p99. Population intervals remain
N/A until the exact order-statistic rank bounds have both endpoints.
"""

from __future__ import annotations

import argparse
import importlib.util
import json
import re
import sys
from pathlib import Path
from typing import Any


DECIMAL = re.compile(r"(?:0|[1-9][0-9]*)\Z")
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
FIELDS = (
    "sessionId",
    "playerSha256",
    "profileSha256",
    "experimentSha256",
    "frequencyHz",
    "offeredCount",
    "completedCount",
    "droppedCount",
    "capacity",
    "drainBudget",
    "p50Ticks",
    "p95Ticks",
    "p99Ticks",
)
MINIMUM_P99_INTERVAL_UNITS = 368


def _load_latency_reducer() -> Any:
    path = Path(__file__).with_name("reduce_latency_samples.py")
    spec = importlib.util.spec_from_file_location("reduce_latency_samples", path)
    if spec is None or spec.loader is None:
        raise RuntimeError("could not load reduce_latency_samples.py")
    module = importlib.util.module_from_spec(spec)
    sys.modules.setdefault("reduce_latency_samples", module)
    spec.loader.exec_module(module)
    return module


LATENCY = _load_latency_reducer()


def _unique_fields(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    value: dict[str, Any] = {}
    for key, item in pairs:
        if key in value:
            raise ValueError(f"duplicate JSON key: {key}")
        value[key] = item
    return value


def _decimal(value: Any, field: str) -> int:
    if not isinstance(value, str) or DECIMAL.fullmatch(value) is None:
        raise ValueError(f"{field} must be a canonical nonnegative decimal string")
    return int(value)


def _count(value: Any, field: str, minimum: int) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or value < minimum:
        raise ValueError(f"{field} must be an integer at least {minimum}")
    return value


def reduce_sessions(records: Any) -> dict[str, Any]:
    """Return a descriptive-only session-p99 distribution with exact rank bounds."""
    if not isinstance(records, list) or not records:
        raise ValueError("records must be a nonempty array of independent sessions")
    seen: set[str] = set()
    cohort_player = None
    cohort_profile = None
    cohort_experiment = None
    cohort_frequency = None
    descriptive: list[dict[str, Any]] = []
    units: list[dict[str, str]] = []
    for index, record in enumerate(records):
        if not isinstance(record, dict) or set(record) != set(FIELDS):
            raise ValueError(f"records[{index}] must have exactly the required fields")
        session = record["sessionId"]
        if not isinstance(session, str) or not session.strip() or session != session.strip():
            raise ValueError(f"records[{index}].sessionId must be a nonblank trimmed string")
        if session in seen:
            raise ValueError(f"duplicate independent sessionId: {session}")
        seen.add(session)
        for field in ("playerSha256", "profileSha256", "experimentSha256"):
            if not isinstance(record[field], str) or SHA256.fullmatch(record[field]) is None:
                raise ValueError(f"records[{index}].{field} must be a SHA-256 hex digest")
        if cohort_player is None:
            cohort_player = record["playerSha256"]
            cohort_profile = record["profileSha256"]
            cohort_experiment = record["experimentSha256"]
        elif (
            record["playerSha256"] != cohort_player
            or record["profileSha256"] != cohort_profile
            or record["experimentSha256"] != cohort_experiment
        ):
            raise ValueError("all sessions must share playerSha256, profileSha256 and experimentSha256")
        frequency = _decimal(record["frequencyHz"], f"records[{index}].frequencyHz")
        if frequency == 0:
            raise ValueError(f"records[{index}].frequencyHz must be positive")
        if cohort_frequency is None:
            cohort_frequency = frequency
        elif frequency != cohort_frequency:
            raise ValueError("all sessions must share one clock frequency cohort")
        offered = _count(record["offeredCount"], f"records[{index}].offeredCount", 1)
        completed = _count(record["completedCount"], f"records[{index}].completedCount", 1)
        dropped = _count(record["droppedCount"], f"records[{index}].droppedCount", 0)
        capacity = _count(record["capacity"], f"records[{index}].capacity", 1)
        drain_budget = _count(record["drainBudget"], f"records[{index}].drainBudget", 1)
        if completed + dropped != offered:
            raise ValueError(f"records[{index}] must satisfy completedCount + droppedCount == offeredCount")
        p50 = _decimal(record["p50Ticks"], f"records[{index}].p50Ticks")
        p95 = _decimal(record["p95Ticks"], f"records[{index}].p95Ticks")
        p99 = _decimal(record["p99Ticks"], f"records[{index}].p99Ticks")
        if not (p50 <= p95 <= p99):
            raise ValueError(f"records[{index}] must satisfy p50Ticks <= p95Ticks <= p99Ticks")
        if completed == 1 and not (p50 == p95 == p99):
            raise ValueError(f"records[{index}] must have equal percentiles for one completed message")
        descriptive.append(
            {
                "sessionId": session,
                "playerSha256": record["playerSha256"],
                "offeredCount": offered,
                "completedCount": completed,
                "droppedCount": dropped,
                "capacity": capacity,
                "drainBudget": drain_budget,
                "p50Ticks": str(p50),
                "p95Ticks": str(p95),
                "p99Ticks": str(p99),
            }
        )
        units.append(
            {
                "unitId": session,
                "playerSha256": record["playerSha256"],
                "profileSha256": record["profileSha256"],
                "experimentSha256": record["experimentSha256"],
                "startTick": "0",
                "endTick": str(p99),
                "frequencyHz": str(frequency),
            }
        )
    reduced = LATENCY.reduce_samples(units)
    interval = reduced["conditionalRankBounds95"]["p99"]

    def compact(sample: dict[str, Any]) -> dict[str, Any]:
        return {
            "sessionId": sample["unitId"],
            "playerSha256": sample["playerSha256"],
            "p99Ticks": sample["endTick"],
            "nanosecondsNumerator": sample["nanosecondsNumerator"],
            "nanosecondsDenominator": sample["nanosecondsDenominator"],
            "roundedNanoseconds": sample["roundedNanoseconds"],
        }

    return {
        "schemaVersion": 1,
        "reducer": "queued-latency-sessions-v1",
        "resultClass": "descriptive-only",
        "unitRule": "one-complete-player-session",
        "withinSessionUnit": "message",
        "pooledMessageInference": "rejected",
        "sessionP99AcrossSessions": True,
        "independentSessionCount": len(units),
        "playerSha256": cohort_player,
        "profileSha256": cohort_profile,
        "experimentSha256": cohort_experiment,
        "frequencyHz": cohort_frequency,
        "minimumP99IntervalSessions": MINIMUM_P99_INTERVAL_UNITS,
        "effectiveSampleStatus": (
            "finite-p99-interval" if interval["status"] == "finite" else "insufficient-for-p99-interval"
        ),
        "populationP99Interval": interval,
        "quantileConvention": reduced["quantileConvention"],
        "nanosecondRounding": reduced["nanosecondRounding"],
        "rankBoundAssumptions": reduced["rankBoundAssumptions"],
        "independenceEvidence": "unverified-caller-declared-session-ids",
        "sessionP99Distribution": {name: compact(sample) for name, sample in reduced["quantiles"].items()},
        "sessionP99OrderedSamples": [compact(sample) for sample in reduced["orderedSamples"]],
        "withinSessionDescriptive": descriptive,
        "overallP99Verdict": "N/A",
        "verdictReason": "calibrated acceptance and session independence belong to #510",
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="JSON array of one summary per independent session")
    args = parser.parse_args()
    result = reduce_sessions(json.loads(args.input.read_text(encoding="utf-8"), object_pairs_hook=_unique_fields))
    print(json.dumps(result, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
