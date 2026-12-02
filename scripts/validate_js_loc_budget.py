"""Check the tracked JavaScript line budget."""

import argparse
import os
import subprocess
import sys
from pathlib import Path

TOTAL_BUDGET = 24158
LARGEST_FILE_COUNT = 10


def tracked_javascript(root: Path) -> list[str]:
    paths = subprocess.check_output(
        ["git", "ls-files", "-z", "--", "*.js", "*.cjs", "*.mjs"], cwd=root
    )
    return [os.fsdecode(path) for path in paths.split(b"\0") if path]


def line_count(path: Path) -> int:
    payload = path.read_bytes()
    return payload.count(b"\n") + int(bool(payload) and not payload.endswith(b"\n"))


def check(root: Path) -> int:
    counts = [(name, line_count(root / name)) for name in tracked_javascript(root)]
    total = sum(size for _, size in counts)
    if total > TOTAL_BUDGET:
        largest = sorted(counts, key=lambda row: (-row[1], row[0]))[:LARGEST_FILE_COUNT]
        print(
            f"validate-js-loc-budget: tracked JS is {total} lines across {len(counts)} files; "
            f"budget is {TOTAL_BUDGET} ({total - TOTAL_BUDGET} over). "
            "Delete or slim JS instead of raising the budget.\n"
            "Largest tracked JS files:",
            file=sys.stderr,
        )
        for name, size in largest:
            print(f"  {size:5} {name}", file=sys.stderr)
        return 1

    print(
        f"validate-js-loc-budget: OK ({total}/{TOTAL_BUDGET} lines across {len(counts)} files)."
    )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--root", type=Path, default=Path(__file__).resolve().parents[1]
    )
    arguments = parser.parse_args()
    try:
        return check(arguments.root)
    except (OSError, subprocess.CalledProcessError) as failure:
        print(f"validate-js-loc-budget: {failure}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
