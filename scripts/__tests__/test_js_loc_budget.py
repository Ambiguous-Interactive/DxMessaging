"""Exercise the JavaScript line budget command against temporary Git indexes."""

import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

CHECKER = Path(__file__).resolve().parents[1] / "validate_js_loc_budget.py"


class JsLocBudgetTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        subprocess.run(["git", "init", "--quiet"], cwd=self.root, check=True)

    def track(self, name: str, contents: bytes) -> None:
        (self.root / name).write_bytes(contents)
        subprocess.run(["git", "add", "--", name], cwd=self.root, check=True)

    def run_checker(self) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str(CHECKER), "--root", str(self.root)],
            capture_output=True,
            text=True,
            check=False,
        )

    def test_accepts_exact_budget_with_quoted_path_and_unterminated_line(self) -> None:
        self.track("main.js", b"x\r\n" * 24157)
        self.track("caf\u00e9.mjs", b"x")
        self.track("empty.cjs", b"")
        self.track("notes.txt", b"x\n")
        (self.root / "untracked.js").write_bytes(b"x\n")

        result = self.run_checker()

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(
            result.stdout,
            "validate-js-loc-budget: OK (24158/24158 lines across 3 files).\n",
        )
        self.assertEqual(result.stderr, "")

    def test_rejects_one_line_over_budget(self) -> None:
        self.track("main.js", b"x\n" * 24158)
        self.track("other.cjs", b"x\n")

        result = self.run_checker()

        self.assertEqual(result.returncode, 1)
        self.assertEqual(result.stdout, "")
        self.assertIn("budget is 24158 (1 over).", result.stderr)
        self.assertTrue(
            result.stderr.endswith(
                "Largest tracked JS files:\n  24158 main.js\n      1 other.cjs\n"
            ),
            result.stderr,
        )


if __name__ == "__main__":
    unittest.main()
