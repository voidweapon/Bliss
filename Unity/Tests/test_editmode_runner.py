import importlib.util
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET


SCRIPT = Path(__file__).resolve().parent / "run_editmode_tests.py"
SPEC = importlib.util.spec_from_file_location("editmode_runner", SCRIPT)
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class EditModeRunnerTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.results = Path(self.directory.name) / "results"
        self.editor = Path(self.directory.name) / "Unity"
        self.editor.touch()
        self.patches = [
            mock.patch.object(runner, "RESULTS", self.results),
            mock.patch.object(runner, "project_version", return_value="6000.3.6f1"),
            mock.patch("sys.argv", ["runner", "--editor", str(self.editor), "--timeout", "1"]),
        ]
        for patch in self.patches:
            patch.start()
            self.addCleanup(patch.stop)

    def write_report(self, failed=False, skipped=False):
        root = ET.Element(
            "test-run",
            result="Failed" if failed else "Passed",
            total=str(len(runner.REQUIRED_TESTS)),
            passed=str(len(runner.REQUIRED_TESTS) - (1 if failed or skipped else 0)),
            failed="1" if failed else "0",
            skipped="1" if skipped else "0",
            inconclusive="0",
        )
        for index, name in enumerate(sorted(runner.REQUIRED_TESTS)):
            case_result = "Failed" if failed and index == 0 else ("Skipped" if skipped and index == 0 else "Passed")
            ET.SubElement(root, "test-case", fullname=name, result=case_result)
        for fixture_name in sorted(runner.REQUIRED_FIXTURES):
            ET.SubElement(root, "test-suite", name=fixture_name, result="Passed")
        ET.ElementTree(root).write(self.results / "results.xml")

    def test_success_requires_valid_report_and_log(self):
        def run(command, **kwargs):
            if "-version" in command:
                return subprocess.CompletedProcess(command, 0, stdout="6000.3.6f1\n")
            self.write_report()
            (self.results / "editor.log").touch()
            return subprocess.CompletedProcess(command, 0)

        with mock.patch.object(runner.subprocess, "run", side_effect=run):
            runner.main()

    def test_missing_or_failed_or_skipped_results_are_not_success(self):
        for result_name in ("missing", "failed", "skipped"):
            with self.subTest(result=result_name):
                self.results.mkdir(exist_ok=True)
                if result_name == "missing":
                    (self.results / "results.xml").unlink(missing_ok=True)
                    with self.assertRaisesRegex(ValueError, "missing"):
                        runner.validate_report(self.results / "results.xml")
                else:
                    self.write_report(failed=result_name == "failed", skipped=result_name == "skipped")
                    with self.assertRaises(ValueError):
                        runner.validate_report(self.results / "results.xml")

    def test_stale_results_are_removed_for_invalid_inputs_and_version_mismatch(self):
        self.results.mkdir()
        self.write_report()
        version = subprocess.CompletedProcess([], 0, stdout="wrong-version")
        with mock.patch.object(runner.subprocess, "run", return_value=version):
            with self.assertRaisesRegex(RuntimeError, "version mismatch"):
                runner.main()
        self.assertFalse((self.results / "results.xml").exists())

        self.write_report()
        with mock.patch("sys.argv", ["runner"]), self.assertRaises(SystemExit):
            runner.main()
        self.assertFalse((self.results / "results.xml").exists())

    def test_editor_failures_timeout_and_missing_log_are_nonzero(self):
        version = subprocess.CompletedProcess([], 0, stdout="6000.3.6f1")
        for result, exception in (
            (subprocess.CompletedProcess([], 2), RuntimeError),
            (subprocess.TimeoutExpired("Unity", 1), subprocess.TimeoutExpired),
        ):
            with self.subTest(result=result), mock.patch.object(runner.subprocess, "run", side_effect=[version, result]):
                with self.assertRaises(exception):
                    runner.main()

        def run_success_without_log(command, **kwargs):
            if "-version" in command:
                return version
            self.write_report()
            return subprocess.CompletedProcess(command, 0)

        with mock.patch.object(runner.subprocess, "run", side_effect=run_success_without_log):
            with self.assertRaisesRegex(RuntimeError, "did not create"):
                runner.main()

    def test_explicit_results_directory_does_not_use_shared_location(self):
        explicit = Path(self.directory.name) / "local" / "private-results"
        version = subprocess.CompletedProcess([], 0, stdout="6000.3.6f1\n")
        def run(command, **kwargs):
            if "-version" in command:
                return version
            report = explicit / "results.xml"
            cases = "".join(f'<test-case fullname="{name}" result="Passed" />'
                            for name in runner.REQUIRED_TESTS)
            suites = "".join(f'<test-suite name="{name}" />' for name in runner.REQUIRED_FIXTURES)
            report.write_text(
                '<test-run result="Passed" testcasecount="6" total="6" passed="6" '
                'failed="0" skipped="0" inconclusive="0">' + cases + suites + '</test-run>',
                encoding="utf-8")
            (explicit / "editor.log").touch()
            return subprocess.CompletedProcess(command, 0)
        with mock.patch.object(runner, "LOCAL_ARTIFACTS", Path(self.directory.name) / "local"), \
                mock.patch("sys.argv", ["runner", "--editor", str(self.editor), "--timeout", "1",
                                        "--results-dir", str(explicit)]), \
                mock.patch.object(runner.subprocess, "run", side_effect=run):
            runner.main()
        self.assertTrue((explicit / "results.xml").is_file())
        self.assertTrue((explicit / "editor.log").is_file())

    def test_results_directory_cannot_escape_allowed_roots(self):
        with self.assertRaisesRegex(ValueError, "must be inside"):
            runner.validate_results_directory(Path(self.directory.name) / "outside")

    def test_explicit_results_directory_still_uses_project_wide_lock(self):
        self.results.mkdir()
        explicit = Path(self.directory.name) / "local" / "private-results"
        with runner.exclusive_run():
            with mock.patch.object(runner, "LOCAL_ARTIFACTS", Path(self.directory.name) / "local"), \
                    mock.patch("sys.argv", ["runner", "--editor", str(self.editor), "--timeout", "1",
                                            "--results-dir", str(explicit)]), \
                    self.assertRaises(OSError):
                runner.main()
        self.assertFalse((explicit / "run.lock").exists())

    def test_concurrent_runner_cannot_acquire_lock(self):
        self.results.mkdir()
        with runner.exclusive_run():
            with self.assertRaises(OSError):
                with runner.exclusive_run():
                    self.fail("A second runner acquired the lock")


if __name__ == "__main__":
    unittest.main()
