#!/usr/bin/env python3
"""Replay the process-cold launch distribution from retained player results (#512)."""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import math
import re
import sys
from typing import Any


COMMIT = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})\Z")
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
CANONICAL_DECIMAL = r"(?:0|[1-9][0-9]*)"
MARKER = re.compile(
    rf"DXM_PROCESS_COLD_FIRST_DISPATCH_V1 firstDispatchTicks=({CANONICAL_DECIMAL}) "
    rf"frequency=({CANONICAL_DECIMAL}) launchIndex=({CANONICAL_DECIMAL}) launchCount=({CANONICAL_DECIMAL})\Z"
)
DISTRIBUTION_FIELDS = {
    "buildCount", "calibrationStatus", "frequency", "launchIndices",
    "meanIntervalHighTicks", "meanIntervalLowTicks", "meanTicks", "medianTicks",
    "minimumCalibratedSamples", "observations", "p95Ticks", "p99Ticks",
    "sampleCount", "schemaVersion", "sourceRevision", "sources", "unityVersion",
}
OBSERVATION_FIELDS = {
    "firstDispatchTicks", "frequency", "launchIndex", "observationSha256", "source",
}
MINIMUM_CALIBRATED_SAMPLES = 5


def _parse_json(raw: bytes | str) -> Any:
    def unique(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
        value: dict[str, Any] = {}
        for key, item in pairs:
            if key in value:
                raise ValueError(f"duplicate JSON key: {key}")
            value[key] = item
        return value

    return json.loads(raw, object_pairs_hook=unique)


def _require(condition: Any, message: str) -> None:
    if not condition:
        raise ValueError(message)


def _fields(value: Any, expected: set[str], label: str) -> dict[str, Any]:
    _require(isinstance(value, dict) and set(value) == expected, f"{label} has missing or unexpected fields")
    return value


def _integer(value: Any, label: str, minimum: int = 0) -> int:
    _require(isinstance(value, int) and not isinstance(value, bool) and value >= minimum, f"{label} must be an integer at least {minimum}")
    return value


def _median(sorted_ticks: list[int]) -> int:
    middle = len(sorted_ticks) // 2
    if len(sorted_ticks) % 2 == 1:
        return sorted_ticks[middle]
    return sorted_ticks[middle - 1] + (sorted_ticks[middle] - sorted_ticks[middle - 1]) // 2


def _quantile(sorted_ticks: list[int], percentile: int) -> int:
    rank = min(len(sorted_ticks) - 1, max(0, (percentile * len(sorted_ticks) + 99) // 100 - 1))
    return sorted_ticks[rank]


def _marker_hash(ticks: int, frequency: int, launch_index: int, launch_count: int) -> str:
    canonical = (
        "DXM_PROCESS_COLD_FIRST_DISPATCH_V1 "
        f"firstDispatchTicks={ticks} frequency={frequency} "
        f"launchIndex={launch_index} launchCount={launch_count}"
    )
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def reduce_contents(contents: dict[str, bytes], source_commit: str) -> dict[str, Any]:
    _require(isinstance(source_commit, str) and COMMIT.fullmatch(source_commit) is not None, "sourceCommit must be a lowercase commit ID")
    _require("distribution.json" in contents, "distribution.json is required by this reducer but is not in the bundle")
    distribution = _fields(_parse_json(contents["distribution.json"].decode("utf-8")), DISTRIBUTION_FIELDS, "distribution.json")
    _require(distribution["schemaVersion"] == 4, "distribution.json must use process-cold schema version 4")
    _require(COMMIT.fullmatch(str(distribution["sourceRevision"])) is not None, "distribution.json sourceRevision must be a lowercase commit ID")
    _require(distribution["sourceRevision"] == source_commit, "distribution.json sourceRevision must match the bundle source commit")
    _require(isinstance(distribution["unityVersion"], str) and distribution["unityVersion"].strip() != "", "distribution.json unityVersion must be nonblank")
    _require(distribution["minimumCalibratedSamples"] == MINIMUM_CALIBRATED_SAMPLES, "distribution.json minimumCalibratedSamples must be 5")
    observations = distribution["observations"]
    _require(isinstance(observations, list) and 1 <= len(observations) <= 5, "distribution.json observations must contain one to five launches")
    launch_count = len(observations)
    _require(_integer(distribution["sampleCount"], "distribution.json sampleCount", 1) == launch_count, "distribution.json sampleCount must equal the observation count")
    _require(_integer(distribution["buildCount"], "distribution.json buildCount", 1) == launch_count, "distribution.json buildCount must equal the observation count")
    indices = distribution["launchIndices"]
    _require(isinstance(indices, list) and len(indices) == launch_count, "distribution.json launchIndices must be 1..launchCount in order")
    for index, value in enumerate(indices):
        _require(_integer(value, f"distribution.json launchIndices[{index}]", 1) == index + 1, "distribution.json launchIndices must be 1..launchCount in order")
    frequency = _integer(distribution["frequency"], "distribution.json frequency", 1)
    expected_files = {"distribution.json"}
    ticks: list[int] = []
    sources: list[str] = []
    retained: list[dict[str, Any]] = []
    for index, raw in enumerate(observations):
        label = f"distribution.json observations[{index}]"
        observation = _fields(raw, OBSERVATION_FIELDS, label)
        launch_index = _integer(observation["launchIndex"], f"{label}.launchIndex", 1)
        _require(launch_index == index + 1, f"{label}.launchIndex must be ordered 1..launchCount")
        first_dispatch = _integer(observation["firstDispatchTicks"], f"{label}.firstDispatchTicks")
        _require(_integer(observation["frequency"], f"{label}.frequency", 1) == frequency, f"{label}.frequency must match distribution.json frequency")
        source = observation["source"]
        _require(isinstance(source, str), f"{label}.source must be a path string")
        normalized = source.replace("\\", "/")
        relative_path = "/".join(normalized.split("/")[-2:])
        expected_path = f"build-{launch_index:02d}/results.xml"
        _require(relative_path == expected_path, f"{label}.source must identify {expected_path}")
        _require(SHA256.fullmatch(str(observation["observationSha256"])) is not None, f"{label}.observationSha256 must be a lowercase SHA-256 hex digest")
        expected_hash = _marker_hash(first_dispatch, frequency, launch_index, launch_count)
        _require(observation["observationSha256"] == expected_hash, f"{label}.observationSha256 does not match its canonical timing observation")
        _require(relative_path in contents, f"{relative_path} is required by this reducer but is not in the bundle")
        expected_files.add(relative_path)
        text = contents[relative_path].decode("utf-8")
        markers = []
        for line in text.splitlines():
            occurrences = line.count("DXM_PROCESS_COLD_FIRST_DISPATCH_V1")
            if occurrences == 0:
                continue
            _require(occurrences == 1, f"{relative_path} must retain exactly one marker per line")
            index = line.find("DXM_PROCESS_COLD_FIRST_DISPATCH_V1")
            _require(line[:index].strip() in ("", "<output><![CDATA["), f"{relative_path} marker has an unexpected prefix")
            candidate = line[index:]
            for suffix in ("]]></output>", "]]>"):
                if candidate.endswith(suffix):
                    candidate = candidate[: -len(suffix)]
                    break
            matched = MARKER.fullmatch(candidate)
            _require(matched is not None, f"{relative_path} marker is not the complete canonical line")
            markers.append(matched)
        _require(len(markers) == 1, f"{relative_path} must retain exactly one process-cold marker")
        marker = markers[0]
        _require(
            (int(marker.group(1)), int(marker.group(2)), int(marker.group(3)), int(marker.group(4)))
            == (first_dispatch, frequency, launch_index, launch_count),
            f"{relative_path} process-cold marker disagrees with distribution.json",
        )
        ticks.append(first_dispatch)
        sources.append(source)
        retained.append(
            {
                "launchIndex": launch_index,
                "firstDispatchTicks": first_dispatch,
                "frequency": frequency,
                "observationSha256": observation["observationSha256"],
            }
        )
    _require(set(contents) == expected_files, f"process-cold bundles may declare only {', '.join(sorted(expected_files))}")
    _require(isinstance(distribution["sources"], list) and sorted(distribution["sources"]) == sorted(sources), "distribution.json sources must match the retained observations")
    sorted_ticks = sorted(ticks)
    median_ticks = _median(sorted_ticks)
    p95_ticks = _quantile(sorted_ticks, 95)
    calibrated = launch_count >= MINIMUM_CALIBRATED_SAMPLES
    p99_ticks = None
    mean_ticks = None
    mean_low = None
    mean_high = None
    if calibrated:
        p99_ticks = _quantile(sorted_ticks, 99)
        mean = sum(sorted_ticks) / len(sorted_ticks)
        sum_squares = sum((value - mean) ** 2 for value in sorted_ticks)
        variance = sum_squares / (len(sorted_ticks) - 1)
        standard_error = math.sqrt(variance / len(sorted_ticks))
        mean_ticks = round(mean)
        mean_low = round(mean - 1.96 * standard_error)
        mean_high = round(mean + 1.96 * standard_error)
    expected_status = "eligible" if calibrated else "insufficient-samples"
    _require(distribution["calibrationStatus"] == expected_status, f"distribution.json calibrationStatus must be {expected_status}")
    for field, expected in (
        ("medianTicks", median_ticks),
        ("p95Ticks", p95_ticks),
        ("p99Ticks", p99_ticks),
        ("meanTicks", mean_ticks),
        ("meanIntervalLowTicks", mean_low),
        ("meanIntervalHighTicks", mean_high),
    ):
        if expected is None:
            _require(distribution[field] is None, f"distribution.json {field} must be null below the calibration minimum")
        else:
            _require(
                isinstance(distribution[field], int) and not isinstance(distribution[field], bool),
                f"distribution.json {field} must be an integer",
            )
            _require(distribution[field] == expected, f"distribution.json {field} does not match the raw launch observations")
    return {
        "schemaVersion": 1,
        "reducer": "process-cold-launches-v1",
        "measurementClass": "descriptive-cold-launch-distribution",
        "sourceCommit": source_commit,
        "unityVersion": distribution["unityVersion"],
        "launchCount": launch_count,
        "frequency": frequency,
        "minimumCalibratedSamples": MINIMUM_CALIBRATED_SAMPLES,
        "calibrationStatus": expected_status,
        "medianTicks": median_ticks,
        "p95Ticks": p95_ticks,
        "p99Ticks": p99_ticks,
        "meanTicks": mean_ticks,
        "meanIntervalLowTicks": mean_low,
        "meanIntervalHighTicks": mean_high,
        "observations": retained,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bundle-stdin", action="store_true", help="read the bundle request from stdin")
    args = parser.parse_args()
    _require(args.bundle_stdin, "this reducer accepts only --bundle-stdin")
    request = _fields(_parse_json(sys.stdin.buffer.read()), {"sourceCommit", "contents"}, "bundle request")
    _require(isinstance(request["contents"], dict), "contents must be an object")
    contents = {name: base64.b64decode(raw, validate=True) for name, raw in request["contents"].items()}
    print(json.dumps(reduce_contents(contents, request["sourceCommit"]), sort_keys=True))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, TypeError, UnicodeError) as error:
        print(f"process-cold evidence error: {error}", file=sys.stderr)
        raise SystemExit(1) from None
