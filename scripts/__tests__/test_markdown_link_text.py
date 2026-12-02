"""Exercise the CI Markdown link-text command against small workspaces."""

import subprocess
import sys
import unittest
from codecs import BOM_UTF8
from pathlib import Path
from tempfile import TemporaryDirectory

REPOSITORY = Path(__file__).resolve().parents[2]
CHECKER = REPOSITORY / ".github/scripts/check-markdown-links.py"


class MarkdownLinkTextTests(unittest.TestCase):
    def run_checker(self, files: dict[str, str]) -> subprocess.CompletedProcess[str]:
        with TemporaryDirectory() as directory:
            root = Path(directory) / "Temp" / "repo"
            root.mkdir(parents=True)
            for name, text in files.items():
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(text, encoding="utf-8")

            return subprocess.run(
                [sys.executable, str(CHECKER), "--root", str(root)],
                capture_output=True,
                check=False,
                text=True,
            )

    def test_accepts_single_line_with_readable_text(self) -> None:
        result = self.run_checker({"page.md": "[Readable text](target.md)\n"})
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Scanned 1 markdown file(s)", result.stdout)

    def test_reports_single_line_raw_text_with_annotation(self) -> None:
        result = self.run_checker({"page.md": "[target.md](target.md)\n"})
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn("page.md,line=1::Link text 'target.md'", result.stdout)
        self.assertIn("Found 1 documentation link(s)", result.stdout)

    def test_checks_uppercase_extension_and_local_encoded_targets(self) -> None:
        result = self.run_checker(
            {
                "PAGE.MD": "Title\n[docs/raw](raw.md?param=1#anchor)\n",
                "encoded.md": BOM_UTF8.decode()
                + "Title\n[encoded name.md](encoded%20name.md)\n",
            }
        )
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn("PAGE.MD,line=2::Link text 'docs/raw'", result.stdout)
        self.assertIn("encoded.md,line=2::Link text 'encoded name.md'", result.stdout)
        self.assertIn("Found 2 documentation link(s)", result.stdout)

    def test_ignores_nonlink_context_and_filtered_paths(self) -> None:
        result = self.run_checker(
            {
                "visible.md": (
                    'Title\n[Readable phrase](target.md "title")\n'
                    "[external.md](https://example.test/external.md)\n"
                    "[anchor.md](#anchor)\n"
                    "![visual.md](visual.md)\n`[inline.md](inline.md)`\n"
                    "```md\n[fenced.md](fenced.md)\n```\n"
                    "~~~\n[fenced.md](fenced.md)\n~~~\n"
                ),
                ".hidden.md": "Title\n[excluded.md](ignored.md)\n",
                "LiBrArY/ignored.md": "Title\n[excluded.md](ignored.md)\n",
                "node_modules/vendor.md": "Title\n[excluded.md](ignored.md)\n",
                "Temp/ignored.md": "Title\n[excluded.md](ignored.md)\n",
            }
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertNotIn("::error", result.stdout)
        self.assertIn("Scanned 1 markdown file(s)", result.stdout)


if __name__ == "__main__":
    unittest.main()
