"""Exercise banner validation and updates through the production command."""

import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SCRIPT = Path("scripts/sync_banner_version.py")
BANNER = Path("docs/images/DxMessaging-banner.svg")
BADGE = b'<text data-sync="version">v0.0.1</text>'


class BannerVersionTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        (self.root / SCRIPT).parent.mkdir()
        shutil.copyfile(REPO / SCRIPT, self.root / SCRIPT)
        self.banner = self.root / BANNER
        self.banner.parent.mkdir(parents=True)
        self.original = b"<svg>\r\n" + BADGE + b"\r\n</svg>\r\n"
        self.banner.write_bytes(self.original)
        self.package = self.root / "package.json"
        self.package.write_bytes(b'{"version":"1.2.3-rc.1+build.2"}')

    def run_banner(self, *args: str, root: Path | None = None) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [sys.executable, str((root or self.root) / SCRIPT), *args],
            cwd=self.root,
            text=True,
            capture_output=True,
            check=False,
        )

    def test_shipped_banner_and_package_version_agree(self) -> None:
        result = self.run_banner("--check", root=REPO)
        self.assertEqual(result.returncode, 0, result.stderr)
        svg = (REPO / BANNER).read_text(encoding="utf-8")
        for text in ("DxKit-family amber DxMessaging banner", "Decoupled, simple systems.", "#f4a836"):
            self.assertIn(text, svg)
        for text in ("Hanken Grotesk", "#6d5ef6"):
            self.assertNotIn(text, svg)

    def test_stale_check_and_repeat_write_preserve_crlf(self) -> None:
        stale = self.run_banner("--check")
        self.assertEqual(stale.returncode, 1)
        self.assertIn("version badge is v0.0.1; expected v1.2.3-rc.1+build.2.", stale.stderr)
        self.assertEqual(self.banner.read_bytes(), self.original)

        expected = self.original.replace(b">v0.0.1<", b">v1.2.3-rc.1+build.2<")
        for arguments, message in [
            ((), "Updated banner version to"),
            (("--check",), "Banner version is current"),
            ((), "Banner already has correct version"),
        ]:
            with self.subTest(arguments=arguments, message=message):
                result = self.run_banner(*arguments)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(result.stdout, f"{message}: v1.2.3-rc.1+build.2\n")
                self.assertEqual(self.banner.read_bytes(), expected)

    def test_invalid_version_leaves_banner_untouched(self) -> None:
        self.package.write_bytes(b'{"version":"bad"}')
        result = self.run_banner()
        self.assertEqual(result.returncode, 1)
        self.assertIn("Invalid version format in package.json: bad", result.stderr)
        self.assertEqual(self.banner.read_bytes(), self.original)

    def test_missing_marker_leaves_banner_untouched(self) -> None:
        unmarked = b"<svg><text>v1.2.3</text></svg>"
        self.banner.write_bytes(unmarked)
        result = self.run_banner()
        self.assertEqual(result.returncode, 1)
        self.assertIn("Could not find version pattern", result.stderr)
        self.assertEqual(self.banner.read_bytes(), unmarked)


if __name__ == "__main__":
    unittest.main()
