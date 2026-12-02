"""Exercise the package-owned Unity warning gate without launching the Editor."""

import json
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RUNNER = ROOT / "scripts" / "unity" / "run-ci-tests.ps1"
PWSH = shutil.which("pwsh")
LOAD_FUNCTION = r"""
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    $env:DXM_WARNING_SCAN_SCRIPT, [ref]$tokens, [ref]$parseErrors
)
if ($parseErrors.Count -ne 0) { throw 'Warning scan script parse failed.' }
foreach ($definition in $ast.FindAll({
    param($node)
    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -eq 'Assert-NoPackageOwnedUnityWarnings'
}, $false)) {
    . ([scriptblock]::Create($definition.Extent.Text))
}
Assert-NoPackageOwnedUnityWarnings -LogPath $env:DXM_WARNING_LOG -Label 'fixture' -UnityVersion $env:DXM_WARNING_UNITY
"""

PACKAGE_WARNING = (
    "Packages/com.wallstop-studios.dxmessaging/Editor/Windows/Foo.cs(1,2): "
    "warning UAC0005: package-owned warning"
)
SAMPLE_WARNING = (
    "Assets/DxmCiSamples/Mini Combat/Messages.cs(3,2): "
    "warning CS0618: package-owned sample warning"
)
def importer_warning(quote):
    return (
        f"Serialized file {quote}Packages/com.wallstop-studios.dxmessaging/docs/images/foo.png.meta{quote} "
        "contains a TextureImporter object at version 1, below the supported minimum (10). "
        "Open and re-save the file to upgrade."
    )


@unittest.skipUnless(PWSH, "PowerShell is not available")
class PackageOwnedUnityWarningTests(unittest.TestCase):
    def run_scan(self, log_text, unity_version="6000.6.0f1"):
        with tempfile.TemporaryDirectory(prefix="dxm-package-warning-") as directory:
            log_path = Path(directory) / "unity.log"
            if log_text is not None:
                log_path.write_text(log_text, encoding="utf-8")
            result = subprocess.run(
                [PWSH, "-NoLogo", "-NoProfile", "-Command", LOAD_FUNCTION],
                capture_output=True,
                text=True,
                env={
                    "DXM_WARNING_SCAN_SCRIPT": str(RUNNER),
                    "DXM_WARNING_LOG": str(log_path),
                    "DXM_WARNING_UNITY": unity_version,
                },
            )
            return result.returncode, result.stdout + result.stderr

    def test_package_compiler_warning_fails(self):
        code, output = self.run_scan(PACKAGE_WARNING)
        self.assertNotEqual(code, 0, output)
        self.assertIn("package-owned warning", output)

    def test_copied_sample_warning_fails(self):
        code, output = self.run_scan(SAMPLE_WARNING)
        self.assertNotEqual(code, 0, output)
        self.assertIn("package-owned sample warning", output)

    def test_importer_version_warning_fails(self):
        for quote in ('"', "'"):
            with self.subTest(quote=quote):
                code, output = self.run_scan(importer_warning(quote))
                self.assertNotEqual(code, 0, output)
                self.assertIn("below the supported minimum", output)

    def test_warning_scan_is_scoped_to_the_introducing_editor(self):
        code, output = self.run_scan(PACKAGE_WARNING, unity_version="6000.5.2f1")
        self.assertEqual(code, 0, output)
        self.assertIn("skipped", output)

    def test_unrelated_compiler_warnings_pass(self):
        code, output = self.run_scan(
            "\n".join(
                [
                    "Assets/Plugins/UniTask/Editor/UniTaskTrackerTreeView.cs(54,43): warning CS0619: upstream",
                    "Packages/com.other/package/Editor/Foo.cs(1,2): warning CS0618: not ours",
                    "Assets/Scripts/Example.cs(1,2): warning UAC1018: project code",
                ]
            )
        )
        self.assertEqual(code, 0, output)
        self.assertIn("No package-owned Unity warnings", output)

    def test_package_import_info_passes(self):
        code, output = self.run_scan(
            "Importing 'GUID: 0444ecf4450a9f04489ee917872f6415 - Path: "
            "Packages/com.wallstop-studios.dxmessaging/docs/images/favicon-32.png' "
            "with importer (TextureImporter)"
        )
        self.assertEqual(code, 0, output)

    def test_missing_log_fails_closed(self):
        code, output = self.run_scan(None)
        self.assertNotEqual(code, 0, output)
        self.assertIn("log is missing", output)


    def test_comparison_playmode_keeps_compiler_warnings_without_ci_analyzers(self) -> None:
        assert PWSH is not None
        with tempfile.TemporaryDirectory(prefix="dxm-") as directory:
            workspace = Path(directory)
            project = workspace / "p"
            result = subprocess.run(
                [
                    PWSH,
                    "-NoLogo",
                    "-NoProfile",
                    "-File",
                    str(RUNNER),
                    "-UnityVersion",
                    "6000.6.0f1",
                    "-TestMode",
                    "playmode",
                    "-AssemblyNames",
                    "WallstopStudios.DxMessaging.Tests.00.Runtime.Comparisons",
                    "-ArtifactsPath",
                    str(workspace / "artifacts"),
                    "-RepoRoot",
                    str(ROOT),
                    "-ProjectPath",
                    str(project),
                    "-CachePath",
                    str(workspace / "cache"),
                    "-IncludeComparisons",
                    "-GenerateOnly",
                ],
                capture_output=True,
                text=True,
                timeout=120,
                check=False,
            )
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            response = (project / "Assets" / "csc.rsp").read_text(encoding="utf-8-sig")
            self.assertEqual(response.splitlines(), ["-warnaserror", "-warn:9999"])
            manifest = json.loads(
                (project / "Packages" / "manifest.json").read_text(encoding="utf-8-sig")
            )
            self.assertIn("com.cysharp.messagepipe", manifest["dependencies"])
            self.assertIn("com.unity.ugui", manifest["dependencies"])


    def test_runner_enforces_the_scan_after_test_results(self):
        source = RUNNER.read_text(encoding="utf-8")
        results = source.index("Test-NUnitResults -Path $resultsPath")
        test_scan = source.index("Assert-NoPackageOwnedUnityWarnings -LogPath $logPath")
        self.assertLess(results, test_scan)
        self.assertIn(
            "Assert-NoPackageOwnedUnityWarnings -LogPath $compilerInputLogPath",
            source,
        )


if __name__ == "__main__":
    unittest.main()
