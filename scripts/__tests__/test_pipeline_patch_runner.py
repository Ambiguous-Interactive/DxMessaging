"""Exercise the Pipeline patch runner with a disposable vendor fixture."""

import hashlib
import importlib.util
import io
import json
import shutil
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest import mock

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


def load_runner():
    spec = importlib.util.spec_from_file_location("verify_pipeline_patch", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


@unittest.skipUnless(GIT, "git is not available")
class PipelinePatchRunnerTests(unittest.TestCase):
    def setUp(self):
        self.runner = load_runner()

    def call(self, source, patch, output):
        with mock.patch.multiple(
            self.runner,
            DEFAULT_SOURCE_SHA256=digest(SOURCE),
            DEFAULT_PATCHED_SHA256=digest(PATCHED),
            DEFAULT_PATCH_SHA256=digest(PATCH),
        ):
            return self.runner.main(
                ["--source", str(source), "--patch", str(patch), "--output", str(output)]
            )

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
            with redirect_stdout(io.StringIO()):
                self.assertEqual(self.call(source, patch, output), 0)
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
            with mock.patch.object(self.runner, "DEFAULT_SOURCE_SHA256", "0" * 64):
                with self.assertRaises(SystemExit) as raised:
                    self.runner.main(["--source", str(source), "--patch", str(patch), "--output", str(output)])
            self.assertIn("source hash mismatch", str(raised.exception))

    def test_already_patched_source_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            source.write_text(PATCHED, encoding="utf-8", newline="\n")
            with mock.patch.multiple(
                self.runner,
                DEFAULT_SOURCE_SHA256=digest(PATCHED),
                DEFAULT_PATCHED_SHA256=digest(PATCHED),
                DEFAULT_PATCH_SHA256=digest(PATCH),
            ):
                with self.assertRaises(SystemExit) as raised:
                    self.runner.main(["--source", str(source), "--patch", str(patch), "--output", str(output)])
            self.assertIn("already matches the patched candidate", str(raised.exception))

    def test_non_empty_output_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            output.mkdir()
            (output / "owned.txt").write_text("existing", encoding="utf-8")
            with self.assertRaises(SystemExit) as raised:
                self.call(source, patch, output)
            self.assertIn("must be empty or absent", str(raised.exception))

    def test_file_output_is_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            output.write_text("not a directory", encoding="utf-8")
            with self.assertRaises(SystemExit) as raised:
                self.call(source, patch, output)
            self.assertIn("not a directory", str(raised.exception))

    def test_missing_source_and_patch_are_rejected(self):
        with tempfile.TemporaryDirectory(prefix="dxm-pipeline-patch-") as temp:
            directory = Path(temp)
            source, patch, output = self.fixture(directory)
            missing = directory / "missing"
            with self.assertRaises(SystemExit) as raised:
                self.call(missing, patch, output)
            self.assertIn("Vendor source is missing", str(raised.exception))
            with self.assertRaises(SystemExit) as raised:
                self.call(source, missing, output)
            self.assertIn("Retained patch is missing", str(raised.exception))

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
            with mock.patch.multiple(
                self.runner,
                DEFAULT_SOURCE_SHA256=digest(SOURCE),
                DEFAULT_PATCHED_SHA256=digest(PATCHED),
                DEFAULT_PATCH_SHA256=digest_file(patch),
            ):
                with self.assertRaises(SystemExit) as raised:
                    self.runner.main(["--source", str(source), "--patch", str(patch), "--output", str(output)])
            self.assertIn("preflight failed", str(raised.exception))


if __name__ == "__main__":
    unittest.main()
