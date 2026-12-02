"""Check visible Markdown-to-Markdown link text on the Linux CI caller."""

import argparse
import os
import re
import sys
from collections import Counter
from collections.abc import Iterator
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import unquote

EXCLUDED = frozenset(
    {
        ".git",
        "node_modules",
        ".vs",
        ".venv",
        ".artifacts",
        "site",
        "library",
        "obj",
        "temp",
        "samples~",
    }
)
FENCE = re.compile(r"^(`{3,}|~{3,})")
INLINE_CODE = re.compile(r"`[^`]+`")
LINK = re.compile(r'(?<!\!)\[([^\]]+)\]\(([^)\s]+)(?:\s+"[^"]*")?\)')
EXTERNAL = re.compile(r"^(#|https?://|mailto:|tel:|data:)", re.IGNORECASE)
QUERY_OR_FRAGMENT = re.compile(r"[?#].*$")
RAW_PATH = re.compile(r"[/\\]")
SPACE = re.compile(r"\s")


@dataclass(frozen=True)
class Finding:
    line: int
    text: str
    target: str


def raise_walk_error(error: OSError) -> None:
    raise error


def markdown_files(root: Path) -> Iterator[Path]:
    if any(part.casefold() in EXCLUDED for part in root.parts):
        return

    for directory, children, filenames in os.walk(root, onerror=raise_walk_error):
        children[:] = sorted(
            child
            for child in children
            if not child.startswith(".") and child.casefold() not in EXCLUDED
        )
        for name in sorted(filenames, key=str.casefold):
            if not name.startswith(".") and name.lower().endswith(".md"):
                yield Path(directory) / name


def findings(path: Path) -> Iterator[Finding]:
    active_fence = ""
    with path.open(encoding="utf-8-sig", errors="replace") as source:
        for number, line in enumerate(source, 1):
            trimmed = line.strip()
            fence_match = FENCE.match(trimmed)
            if fence_match is not None:
                if not active_fence:
                    active_fence = fence_match[1]
                elif trimmed == active_fence:
                    active_fence = ""
                continue

            if active_fence:
                continue

            for match in LINK.finditer(INLINE_CODE.sub("", line.rstrip("\n"))):
                visible, raw_target = (part.strip() for part in match.groups())
                if EXTERNAL.match(raw_target):
                    continue

                target_path = unquote(QUERY_OR_FRAGMENT.sub("", raw_target))
                if not target_path.lower().endswith(".md"):
                    continue

                raw_name = visible.casefold() == Path(target_path).name.casefold()
                raw_path = RAW_PATH.search(visible) and not SPACE.search(visible)
                if raw_name or raw_path or visible.lower().endswith(".md"):
                    yield Finding(number, visible, raw_target)


def check(root_arg: str) -> int:
    counts: Counter[Path] = Counter()
    scanned = 0
    for path in markdown_files(Path(root_arg).resolve()):
        scanned += 1
        for finding in findings(path):
            counts[path] += 1
            print(
                f"::error file={path},line={finding.line}::Link text '{finding.text}' "
                "should be human-readable, not a raw file name or path "
                f"(target: {finding.target})"
            )

    if counts:
        print(f"Scanned {scanned} markdown file(s) under '{root_arg}'.")
        print("Issue count by file:")
        for path in sorted(counts, key=lambda entry: str(entry).casefold()):
            print(f"  - {path}: {counts[path]}")
        print(
            f"Found {counts.total()} documentation link(s) "
            "with non-human-readable text."
        )
        print("Use a descriptive phrase instead of the raw file name.")
        return 1

    print(
        f"Scanned {scanned} markdown file(s); "
        "all markdown-to-markdown links use human-readable text."
    )
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", default=".")
    args = parser.parse_args()
    try:
        return check(args.root)
    except OSError as exc:
        print(exc, file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
