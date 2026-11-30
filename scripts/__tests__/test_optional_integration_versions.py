"""Guard the Unity 6.6 optional integration floors recorded for #813."""

import json
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONFIG = ROOT / ".github/comparison-packages.json"
MIGRATION_GUIDE = ROOT / "docs/guides/migration-guide.md"
DOCS_START = "<!-- unity66-optional-integration-floors:start -->"
DOCS_END = "<!-- unity66-optional-integration-floors:end -->"

# Older versions emit CS0619 from their own editor assemblies before consumer code compiles.
FLOORS = [
    ("com.cysharp.unitask", "UniTask", (2, 5, 11), "non-generic TreeView, TreeViewItem, or TreeViewState in UniTaskTrackerTreeView.cs"),
    ("com.cysharp.messagepipe", "MessagePipe", (1, 8, 2), "non-generic TreeView, TreeViewItem, or TreeViewState in MessagePipeDiagnosticsInfoTreeView.cs"),
    ("com.gustavopsantos.reflex", "Reflex", (14, 4, 0), "non-generic TreeView, TreeViewItem, or TreeViewState in TreeViewWithTreeModel.cs or MultiColumnTreeView.cs"),
    ("jp.hadashikick.vcontainer", "VContainer", (1, 19, 0), "'Object.GetInstanceID()' is obsolete: 'Use GetEntityId instead.' in LifetimeScope.cs"),
]


def parse_version(value):
    match = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)", value)
    if not match:
        raise AssertionError(f"Expected a numeric X.Y.Z version, received {value!r}.")
    return tuple(int(part) for part in match.groups())


class OptionalIntegrationVersionTests(unittest.TestCase):
    def test_pins_stay_at_or_above_the_unity_66_floors(self):
        config = json.loads(CONFIG.read_text(encoding="utf-8"))
        pins = {**config["packages"], **config["integrationPackages"]}
        for package, label, floor, symptom in FLOORS:
            with self.subTest(package=package):
                actual = pins.get(package)
                self.assertIsInstance(actual, str, f"{package} must stay pinned in .github/comparison-packages.json.")
                self.assertGreaterEqual(parse_version(actual), floor, f"{label} {actual} is below the Unity 6.6-safe floor {'.'.join(map(str, floor))}: {symptom}")

    def test_migration_guide_documents_every_floor(self):
        guide = MIGRATION_GUIDE.read_text(encoding="utf-8")
        start = guide.find(DOCS_START)
        end = guide.find(DOCS_END)
        self.assertTrue(0 <= start < end, "The migration guide must contain the Unity 6.6 optional integration floor block.")
        block = guide[start:end]
        for package, label, floor, _ in FLOORS:
            version = ".".join(map(str, floor))
            pattern = re.compile(r"\|\s*[^|]*" + re.escape(package) + r"[^|]*\|\s*" + re.escape(version) + r"\s*\|")
            self.assertRegex(block, pattern, f"{label} {version} must stay in the Unity 6.6 optional integration table.")


if __name__ == "__main__":
    unittest.main()
