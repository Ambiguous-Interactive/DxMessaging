"""Exercise the Wiki sidebar command with the shared navigation."""

import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SIDEBAR = Path(__file__).resolve().parents[1] / "wiki" / "generate_wiki_sidebar.py"


class WikiSidebarTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.wiki = Path(directory.name)
        (self.wiki / "Getting-Started-Overview.md").touch()

    def run_sidebar(self) -> tuple[str, str]:
        result = subprocess.run(
            [sys.executable, str(SIDEBAR), str(self.wiki)],
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout, "Generated _Sidebar.md\n")
        return (self.wiki / "_Sidebar.md").read_text(encoding="utf-8"), result.stderr

    def test_existing_link_and_missing_children_keep_navigation_order(self) -> None:
        (self.wiki / "Home.md").touch()

        sidebar, notices = self.run_sidebar()

        first_section = (
            "- [[Home|Home]]\n"
            "### Getting Started\n"
            "- [[Getting-Started-Overview|Overview]]\n"
            "- Getting Started Guide *(coming soon)*\n"
            "- Installation *(coming soon)*\n"
        )
        self.assertTrue(sidebar.startswith("# DxMessaging Wiki\n\n" + first_section))
        self.assertEqual(
            notices.splitlines()[:2],
            [
                'Missing page: Getting-Started-Getting-Started.md - marked as "coming soon"',
                'Missing page: Getting-Started-Install.md - marked as "coming soon"',
            ],
        )

    def test_missing_home_is_omitted_without_notice(self) -> None:
        sidebar, notices = self.run_sidebar()

        self.assertTrue(
            sidebar.startswith("# DxMessaging Wiki\n\n### Getting Started\n")
        )
        self.assertNotIn("Home.md", notices)


if __name__ == "__main__":
    unittest.main()
