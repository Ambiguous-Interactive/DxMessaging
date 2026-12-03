#!/usr/bin/env python3
"""Generate the GitHub Wiki sidebar from the shared navigation."""

from __future__ import annotations

import json
import sys
from os.path import abspath
from pathlib import Path
from typing import TypedDict, cast


class Page(TypedDict):
    title: str
    page: str


class Section(TypedDict):
    title: str
    children: list[Page]


def generate_sidebar(wiki_dir: Path, navigation: list[Page | Section]) -> str:
    lines = ["# DxMessaging Wiki", ""]
    for item in navigation:
        if "children" in item:
            section = cast(Section, item)
            lines.append(f"### {section['title']}")
            for page in section["children"]:
                name, title = page["page"], page["title"]
                if (wiki_dir / f"{name}.md").exists():
                    lines.append(f"- [[{name}|{title}]]")
                else:
                    print(
                        f'Missing page: {name}.md - marked as "coming soon"',
                        file=sys.stderr,
                    )
                    lines.append(f"- {title} *(coming soon)*")
            lines.append("")
        else:
            page = item
            name, title = page["page"], page["title"]
            if (wiki_dir / f"{name}.md").exists():
                lines.append(f"- [[{name}|{title}]]")

    lines.extend(
        (
            "---",
            "",
            "**Links**",
            "- [📦 GitHub](https://github.com/Ambiguous-Interactive/DxMessaging)",
            "- [📖 Documentation](https://ambiguous-interactive.github.io/DxMessaging/)",
        )
    )
    return "\n".join(lines)


def main(args: list[str]) -> int:
    if not args:
        print("Usage: python3 generate_wiki_sidebar.py <wiki-dir>", file=sys.stderr)
        return 1

    try:
        nav_path = Path(__file__).with_name("wiki-navigation.json")
        navigation = cast(
            list[Page | Section], json.loads(nav_path.read_text(encoding="utf-8"))
        )
        wiki_dir = Path(abspath(args[0]))
        sidebar = generate_sidebar(wiki_dir, navigation)
        (wiki_dir / "_Sidebar.md").write_text(sidebar, encoding="utf-8", newline="\n")
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(f"Error generating wiki sidebar: {error}", file=sys.stderr)
        return 1

    print("Generated _Sidebar.md")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
