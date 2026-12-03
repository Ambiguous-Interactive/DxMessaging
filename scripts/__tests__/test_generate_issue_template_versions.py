"""Exercise the issue-template generator's normal check and write modes."""

from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "generate_issue_template_versions.py"
REPO = SCRIPT.parents[1]
TEMPLATE = Path(".github/ISSUE_TEMPLATE/bug_report.yml")
BEGIN = "  # <!-- AUTO-UPDATED: package-versions -->"
END = "  # <!-- END AUTO-UPDATED: package-versions -->"


class IssueTemplateVersionTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.template = self.root / TEMPLATE
        self.template.parent.mkdir(parents=True)
        self.package = self.root / "package.json"
        self.package.write_text('{"version":"3.1.0"}', encoding="utf-8")
        self.changelog = self.root / "CHANGELOG.md"
        self.changelog.write_text("## [3.1.0]\n", encoding="utf-8")

    def render(self, *versions: str, eol: str = "\n") -> bytes:
        options = [f"  - {version}" for version in versions]
        return eol.join(
            ["options:", BEGIN, *options, END, "required: true", ""]
        ).encode()

    def run_script(
        self, *args: str, tags: str = ""
    ) -> subprocess.CompletedProcess[str]:
        env = {
            **os.environ,
            "DX_ISSUE_TEMPLATE": str(self.template),
            "DX_PACKAGE_JSON": str(self.package),
            "DX_CHANGELOG": str(self.changelog),
            "DX_GIT_TAGS": tags,
        }
        return subprocess.run(
            [sys.executable, str(SCRIPT), *args],
            cwd=self.root,
            env=env,
            capture_output=True,
            text=True,
            check=False,
        )

    def test_tracked_dropdown_passes_check(self) -> None:
        self.template.write_bytes((REPO / TEMPLATE).read_bytes())
        self.package.write_bytes((REPO / "package.json").read_bytes())
        self.changelog.write_bytes((REPO / "CHANGELOG.md").read_bytes())
        result = self.run_script("--check")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_rewrite_uses_all_sources_preserves_old_versions_and_converges(
        self,
    ) -> None:
        previous = self.render("3.1.0", "2.0.0", "Other", eol="\r\n")
        self.template.write_bytes(previous)
        self.package.write_text(json.dumps({"version": "3.2.0"}), encoding="utf-8")
        self.changelog.write_text(
            "## [3.1.0]\n## [3.2.0]\n## [3.1.1]\n", encoding="utf-8"
        )
        tags = "v4.9.0,4.10.0,v4.10.0,v5.0.0-rc.1,3.1.1,bad"
        check = self.run_script("--check", tags=tags)
        self.assertEqual(check.returncode, 1)
        self.assertIn("missing version option: 4.10.0", check.stderr)
        self.assertEqual(self.template.read_bytes(), previous)
        write = self.run_script(tags=tags)
        self.assertEqual(write.returncode, 0, write.stderr)
        expected = self.render(
            "4.10.0", "4.9.0", "3.2.0", "3.1.1", "3.1.0", "2.0.0", "Other", eol="\r\n"
        )
        self.assertEqual(self.template.read_bytes(), expected)
        self.assertEqual(self.run_script("--check", tags=tags).returncode, 0)
        self.assertIn("already up to date", self.run_script(tags=tags).stdout)
        self.assertEqual(self.template.read_bytes(), expected)

    def test_missing_fallback_and_stale_order_are_reported(self) -> None:
        self.template.write_bytes(self.render("3.0.0", "3.1.0"))
        check = self.run_script("--check")
        self.assertEqual(check.returncode, 1)
        self.assertIn(
            "out of order or missing the trailing Other fallback", check.stderr
        )
        self.assertEqual(self.run_script().returncode, 0)
        self.assertEqual(
            self.template.read_bytes(), self.render("3.1.0", "3.0.0", "Other")
        )

    def test_invalid_markers_never_rewrite_the_template(self) -> None:
        ordinary = self.render("3.1.0", "Other").decode()
        for text, diagnostic in (
            (ordinary.replace(BEGIN, ""), "missing"),
            (
                ordinary.replace(BEGIN, "placeholder")
                .replace(END, BEGIN)
                .replace("placeholder", END),
                "precedes",
            ),
        ):
            with self.subTest(diagnostic=diagnostic):
                original = text.encode()
                self.template.write_bytes(original)
                check = self.run_script()
                self.assertEqual(check.returncode, 1)
                self.assertIn(diagnostic, check.stderr)
                self.assertEqual(self.template.read_bytes(), original)

    def test_malformed_package_documents_never_rewrite_the_template(self) -> None:
        original = self.render("2.0.0", "Other")
        self.template.write_bytes(original)
        for payload in ('{"version":', "null", '{"version": NaN}'):
            with self.subTest(payload=payload):
                self.package.write_text(payload, encoding="utf-8")
                error = self.run_script()
                self.assertEqual(error.returncode, 1)
                self.assertTrue(error.stderr.startswith("ERROR:"))
                self.assertEqual(self.template.read_bytes(), original)


if __name__ == "__main__":
    unittest.main()
