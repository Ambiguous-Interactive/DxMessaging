"""Keep the bug-report package-version dropdown current."""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
from collections.abc import Iterable
from pathlib import Path
from typing import NoReturn

TEMPLATE_PATH = Path(".github/ISSUE_TEMPLATE/bug_report.yml")
VERSION_SHAPE = r"[0-9]+\.[0-9]+\.[0-9]+"
VERSION = re.compile(VERSION_SHAPE)
CHANGELOG_VERSION = re.compile(rf"^##\s*\[({VERSION_SHAPE})\]", re.MULTILINE)
BEGIN = re.compile(r"<!--\s*AUTO-UPDATED:\s*package-versions\b")
END = re.compile(r"<!--\s*END\s+AUTO-UPDATED:\s*package-versions\s*-->")
OPTION = re.compile(rf"^\s*-\s*({VERSION_SHAPE})\s*$")


def normalize_to_lf(text: str) -> str:
    return text.replace("\r\n", "\n").replace("\r", "\n")


def version_key(version: str) -> tuple[int, int, int]:
    major, minor, patch = version.split(".")
    return int(major), int(minor), int(patch)


def normalize_versions(sources: Iterable[str]) -> list[str]:
    versions: dict[str, None] = {}
    for source in sources:
        value = source.strip().removeprefix("v")
        if VERSION.fullmatch(value):
            versions[value] = None
    return sorted(versions, key=version_key, reverse=True)


def reject_json_constant(value: str) -> NoReturn:
    raise ValueError(f"Invalid JSON numeric constant: {value}")


def read_package_version(path: Path) -> list[str]:
    document: object = json.loads(
        path.read_text(encoding="utf-8"), parse_constant=reject_json_constant
    )
    if document is None:
        raise ValueError("package.json must contain a package document")
    version: object = document.get("version") if isinstance(document, dict) else None
    return [version] if isinstance(version, str) else []


def read_git_tags(root: Path) -> list[str]:
    override = os.environ.get("DX_GIT_TAGS")
    if override is not None:
        return [tag for tag in override.split(",") if tag]
    try:
        output = subprocess.run(
            ["git", "tag", "--list"],
            cwd=root,
            check=True,
            stdout=subprocess.PIPE,
            encoding="utf-8",
            errors="replace",
        )
    except (OSError, subprocess.CalledProcessError):
        return []
    return output.stdout.splitlines()


def analyze(
    template: Path, package: Path, changelog: Path, tags: list[str]
) -> tuple[str, str, list[str]]:
    original = template.read_bytes().decode("utf-8")
    lines = normalize_to_lf(original).split("\n")
    begin = next((index for index, line in enumerate(lines) if BEGIN.search(line)), -1)
    end = next((index for index, line in enumerate(lines) if END.search(line)), -1)
    if begin == -1 or end == -1:
        raise ValueError(
            "bug_report.yml is missing the AUTO-UPDATED: package-versions sentinel comments"
        )
    if end <= begin:
        raise ValueError(
            "bug_report.yml package-versions END sentinel precedes its BEGIN sentinel"
        )

    current = lines[begin + 1 : end]
    committed = [match[1] for line in current if (match := OPTION.fullmatch(line))]
    versions = normalize_versions(
        [
            *read_package_version(package),
            *CHANGELOG_VERSION.findall(
                normalize_to_lf(changelog.read_bytes().decode("utf-8"))
            ),
            *tags,
            *committed,
        ],
    )
    indent = lines[begin][: len(lines[begin]) - len(lines[begin].lstrip())]
    expected = [f"{indent}- {version}" for version in [*versions, "Other"]]
    eol = "\r\n" if "\r\n" in original else "\n"
    updated = eol.join([*lines[: begin + 1], *expected, *lines[end:]])
    if current == expected:
        return original, updated, []

    known = set(committed)
    drift = [
        f"missing version option: {version}"
        for version in versions
        if version not in known
    ]
    if not drift:
        drift.append(
            "package-version options are out of order or missing the trailing Other fallback"
        )
    return original, updated, drift


def main() -> int:
    root = Path(__file__).resolve().parent.parent
    template = Path(os.environ.get("DX_ISSUE_TEMPLATE") or root / TEMPLATE_PATH)
    package = Path(os.environ.get("DX_PACKAGE_JSON") or root / "package.json")
    changelog = Path(os.environ.get("DX_CHANGELOG") or root / "CHANGELOG.md")
    check = "--check" in sys.argv[1:]
    try:
        original, updated, drift = analyze(
            template, package, changelog, read_git_tags(root)
        )
        if check and drift:
            print(
                "ERROR: .github/ISSUE_TEMPLATE/bug_report.yml package-version dropdown is out of date:",
                file=sys.stderr,
            )
            for entry in drift:
                print(f"  - {entry}", file=sys.stderr)
            print("Run: npm run update:issue-template-versions", file=sys.stderr)
            return 1
        if check:
            print("[ok] bug_report.yml package-version dropdown is up to date")
        elif updated != original:
            template.write_bytes(updated.encode("utf-8"))
            print(
                f"[ok] Updated bug_report.yml package-version dropdown ({len(drift)} change(s)); run prettier to align."
            )
        else:
            print("[ok] bug_report.yml package-version dropdown already up to date")
    except (OSError, ValueError) as error:
        print(f"ERROR: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
