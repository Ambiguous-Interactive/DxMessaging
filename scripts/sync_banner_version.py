"""Synchronize the shipped SVG's version badge with package.json."""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

BANNER_PATH = Path("docs/images/DxMessaging-banner.svg")
VERSION = re.compile(r"^[0-9]+\.[0-9]+\.[0-9]+")
VERSION_MARKER = re.compile(
    r'(<text\b(?=[^>]*\bdata-sync="version")[^>]*>v)'
    r"([0-9]+\.[0-9]+\.[0-9]+[^<]*)(</text>)",
    re.ASCII,
)


def read_version(package: Path) -> str:
    document: object = json.loads(package.read_bytes().decode("utf-8"))
    version: object = document.get("version") if isinstance(document, dict) else None
    if isinstance(version, str) and VERSION.match(version):
        return version
    if isinstance(document, dict) and "version" in document:
        if version is None:
            display = "null"
        elif isinstance(version, bool):
            display = str(version).lower()
        else:
            display = str(version)
    else:
        display = "undefined"
    raise ValueError(
        f"Invalid version format in package.json: {display} (expected semver X.Y.Z)"
    )


def check_or_sync(root: Path, *, check: bool) -> int:
    package = root / "package.json"
    banner = root / BANNER_PATH
    if not package.exists():
        raise ValueError(f"package.json not found at: {package}")
    if not banner.exists():
        raise ValueError(f"SVG banner not found at: {banner}")

    version = read_version(package)
    content = banner.read_bytes().decode("utf-8")
    marker = VERSION_MARKER.search(content)
    if marker is None:
        raise ValueError(f"Could not find version pattern in: {banner}")

    current = marker.group(2)
    if check:
        if current == version:
            print(f"Banner version is current: v{version}")
            return 0
        print(f"ERROR: {BANNER_PATH.as_posix()} is not valid:", file=sys.stderr)
        print(
            f"  - {banner}: version badge is v{current}; expected v{version}.",
            file=sys.stderr,
        )
        print("Run: npm run sync:banner", file=sys.stderr)
        return 1
    if current == version:
        print(f"Banner already has correct version: v{version}")
        return 0

    start, end = marker.span(2)
    banner.write_bytes((content[:start] + version + content[end:]).encode("utf-8"))
    print(f"Updated banner version to: v{version}")
    return 0


def main() -> int:
    check = "--check" in sys.argv[1:]
    try:
        return check_or_sync(Path(__file__).resolve().parent.parent, check=check)
    except (OSError, ValueError) as error:
        operation = "validate" if check else "sync"
        print(f"Failed to {operation} banner: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
