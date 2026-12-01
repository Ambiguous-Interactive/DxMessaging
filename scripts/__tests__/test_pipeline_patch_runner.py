"""Exercise the Pipeline patch runner with a disposable vendor fixture."""

import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "mcp" / "verify_pipeline_patch.py"
GIT = shutil.which("git")
SOURCE = "line one\nline two\n"
PATCH = """--- a/Runtime/Common/BasePipelineServer.cs
+++ b/Runtime/Common/BasePipelineServer.cs
@@ -1,2 +1,2 @@
-line one
+line ONE
 line two
"""
PATCHED = "line ONE\nline two\n"


def digest(value):
    return hashlib.sha256(value.encode("utf-8")).hexdigest()


def digest_file(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


@unittest.skipUnless(GIT, "git is not available")
class PipelinePatchRunnerTests(unittest.TestCase):
    def run_runner(self, source, patch, output, **overrides):
        command = [
            sys.executable,
            str(SCRIPT),
            "--source",
            str(source),
            "--patch",
            str(patch),
            "--output",
            str(output),
            "--expected-source-sha256",
            overrides.get("source_hash", digest(SOURCE)),
            "--expected-patched-sha256",
            overrides.get("patched_hash", digest(PATCHED)),
            "--expected-patch-sha256",
            overrides.get("patch_hash", digest(PATCH)),
        ]
        return subprocess.run(command, capture_output=True, text=True, check=False)

    def fixture(self, directory):
        source = directory / "BasePipelineServer.cs"
        patch = directory / "lifecycle.patch"
        source.write_text(SOURCE, encoding="utf-8", newline="\n")
        patch.write_text(PATCH, encoding="utf-8", newline="\n")
        return source, patch, directory / "output"

    def test_successful_application_retains_both_hashes_and_a_receipt(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            result = self.run_runner(source, patch, output)
            self.assertEqual(result.returncode, 0, result.stderr)
            candidate = output / "Runtime/Common/BasePipelineServer.cs"
            self.assertEqual(candidate.read_text(encoding="utf-8"), PATCHED)
            receipt = json.loads((output / "pipeline-patch-receipt.json").read_text(encoding="utf-8"))
            self.assertEqual(receipt["source"]["sha256"], digest(SOURCE))
            self.assertEqual(receipt["patch"]["sha256"], digest(PATCH))
            self.assertEqual(receipt["candidate"]["sha256"], digest(PATCHED))

    def test_source_hash_mismatch_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            result = self.run_runner(source, patch, output, source_hash="0" * 64)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("source hash mismatch", result.stderr)

    def test_already_patched_source_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            source.write_text(PATCHED, encoding="utf-8", newline="\n")
            result = self.run_runner(source, patch, output, source_hash=digest(PATCHED), patched_hash=digest(PATCHED))
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("already matches the patched candidate", result.stderr)

    def test_non_empty_output_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            output.mkdir()
            (output / "owned.txt").write_text("existing", encoding="utf-8")
            result = self.run_runner(source, patch, output)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("must be empty or absent", result.stderr)

    def test_missing_source_and_patch_are_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            missing = directory / "missing"
            result = self.run_runner(missing, patch, output)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Vendor source is missing", result.stderr)
            result = self.run_runner(source, missing, output)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Retained patch is missing", result.stderr)

    def test_non_matching_patch_is_rejected_by_git_apply(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            patch.write_text(
                "--- a/Runtime/Common/BasePipelineServer.cs\n"
                "+++ b/Runtime/Common/BasePipelineServer.cs\n"
                "@@ -1,2 +1,2 @@\n"
                "-missing line\n"
                "+replacement line\n"
                " line two\n",
                encoding="utf-8",
                newline="\n",
            )
            result = self.run_runner(source, patch, output, patch_hash=digest_file(patch))
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("preflight failed", result.stderr)


if __name__ == "__main__":
    unittest.main()
