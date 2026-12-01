#!/usr/bin/env python3
"""Apply the admitted Pipeline lifecycle patch to a verified vendor source copy.

The local Pipeline host repair in #621 must preserve the exact vendor source,
the patch, and the resulting candidate bytes. This runner performs the hash
checks from docs/runbooks/pipeline-host-repair.md in a disposable output
directory. It does not modify the live host package.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import shutil
import subprocess
import sys
from pathlib import Path

SOURCE_RELATIVE_PATH = Path("Runtime/Common/BasePipelineServer.cs")
DEFAULT_SOURCE_SHA256 = "18dbf11eedefbd355cfdb2fb7dcd1342ecd6a404011ee4bf3f0d84ac0c3d3d1f"
DEFAULT_PATCHED_SHA256 = "3cf8b76e43158994847e993d1fa0cd536b72e53b49bc533105ea4b50d8060a2d"
DEFAULT_PATCH_SHA256 = "75777c97be7b6871556809b9895ef50e77849a791ef908a6677082b8dc2df4b2"
SHA256_HEX = set("0123456789abcdef")


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def require_hash(name: str, value: str) -> str:
    normalized = value.strip().lower()
    if len(normalized) != 64 or set(normalized) - SHA256_HEX:
        raise ValueError(f"{name} must be a lowercase 64-character SHA-256 digest.")
    return normalized


def fail(message: str) -> None:
    raise SystemExit(message)


def run_git_apply(root: Path, patch: Path, check_only: bool) -> None:
    command = ["git", "-c", "core.autocrlf=false", "apply"]
    if check_only:
        command.append("--check")
    command.append(str(patch))
    result = subprocess.run(
        command,
        cwd=root,
        capture_output=True,
        text=True,
        check=False,
    )
    if result.returncode != 0:
        detail = (result.stderr or result.stdout).strip()
        action = "preflight" if check_only else "application"
        fail(f"Pipeline patch {action} failed: {detail or 'git apply returned ' + str(result.returncode)}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", required=True, type=Path, help="Admitted vendor BasePipelineServer.cs")
    parser.add_argument("--patch", required=True, type=Path, help="Retained lifecycle patch")
    parser.add_argument("--output", required=True, type=Path, help="Empty directory for the verified candidate copy")
    parser.add_argument("--expected-source-sha256", default=DEFAULT_SOURCE_SHA256)
    parser.add_argument("--expected-patched-sha256", default=DEFAULT_PATCHED_SHA256)
    parser.add_argument("--expected-patch-sha256", default=DEFAULT_PATCH_SHA256)
    args = parser.parse_args()

    try:
        expected_source = require_hash("expected source", args.expected_source_sha256)
        expected_patched = require_hash("expected patched", args.expected_patched_sha256)
        expected_patch = require_hash("expected patch", args.expected_patch_sha256)
    except ValueError as error:
        fail(str(error))

    source = args.source.resolve()
    patch = args.patch.resolve()
    output = args.output.resolve()
    if not source.is_file():
        fail(f"Vendor source is missing: {source}")
    if not patch.is_file():
        fail(f"Retained patch is missing: {patch}")
    if output.exists() and any(output.iterdir()):
        fail(f"Output directory must be empty or absent: {output}")

    source_hash = sha256(source)
    patch_hash = sha256(patch)
    if source_hash == expected_patched:
        fail("Source already matches the patched candidate hash; refusing to apply twice.")
    if source_hash != expected_source:
        fail(f"Vendor source hash mismatch: expected {expected_source}, found {source_hash}.")
    if patch_hash != expected_patch:
        fail(f"Patch hash mismatch: expected {expected_patch}, found {patch_hash}.")

    output.mkdir(parents=True, exist_ok=True)
    candidate_path = output / SOURCE_RELATIVE_PATH
    candidate_path.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, candidate_path)

    run_git_apply(output, patch, check_only=True)
    run_git_apply(output, patch, check_only=False)

    patched_hash = sha256(candidate_path)
    if patched_hash != expected_patched:
        fail(f"Patched candidate hash mismatch: expected {expected_patched}, found {patched_hash}.")

    receipt = {
        "schemaVersion": 1,
        "source": {"path": str(source), "sha256": source_hash},
        "patch": {"path": str(patch), "sha256": patch_hash},
        "candidate": {"path": str(SOURCE_RELATIVE_PATH).replace("\\", "/"), "sha256": patched_hash},
    }
    receipt_path = output / "pipeline-patch-receipt.json"
    receipt_path.write_text(json.dumps(receipt, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(json.dumps(receipt, sort_keys=True))
    print(f"Receipt: {receipt_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
