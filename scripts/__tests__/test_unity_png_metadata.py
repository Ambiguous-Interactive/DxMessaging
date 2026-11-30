"""Guard package PNG metadata against the Unity 6.6 TextureImporter upgrade warning.

Unity 6.6 reports ``contains a TextureImporter object at version 1, below the
supported minimum (10)`` when a package image still relies on the implicit
default importer. Tracked package PNGs must therefore declare a real
``TextureImporter`` at or above the supported serialized version.
"""

import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PACKAGE_DIRECTORIES = ("Runtime", "Editor", "Tests", "Samples~", "docs")
MINIMUM_SERIALIZED_VERSION = 10
IMPORTER_VERSION = re.compile(r"\n  serializedVersion: (?P<version>\d+)\n")


class PackagePngMetadataTests(unittest.TestCase):
    def test_every_package_png_declares_a_supported_texture_importer(self):
        metas = sorted(
            meta
            for directory in PACKAGE_DIRECTORIES
            for meta in (ROOT / directory).rglob("*.png.meta")
        )
        self.assertTrue(metas, "Expected tracked package PNG metadata.")
        for meta in metas:
            with self.subTest(meta=str(meta.relative_to(ROOT))):
                text = meta.read_text(encoding="utf-8")
                self.assertNotIn(
                    "DefaultImporter:",
                    text,
                    "Unity 6.6 upgrades implicit default PNG importers and warns that the "
                    "serialized TextureImporter is below the supported minimum.",
                )
                self.assertIn(
                    "TextureImporter:",
                    text,
                    "Package PNG metadata must declare an explicit TextureImporter.",
                )
                match = IMPORTER_VERSION.search(text)
                self.assertIsNotNone(match, "Package PNG metadata must declare serializedVersion.")
                version = int(match.group("version"))
                self.assertGreaterEqual(
                    version,
                    MINIMUM_SERIALIZED_VERSION,
                    "Unity 6.6 requires TextureImporter serializedVersion >= "
                    f"{MINIMUM_SERIALIZED_VERSION}, found {version}.",
                )


if __name__ == "__main__":
    unittest.main()
