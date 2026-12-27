#!/usr/bin/env python3
"""Focused self-tests for the #98 Windows Server E2E evidence wrapper."""

from __future__ import annotations

import importlib.util
import json
import os
from pathlib import Path
import sys
import tempfile
import time
import unittest
from unittest import mock

WRAPPER_PATH = Path(__file__).with_name("server_e2e.py")
SPEC = importlib.util.spec_from_file_location("issue98_server_e2e_wrapper_test_target", WRAPPER_PATH)
if SPEC is None or SPEC.loader is None:
    raise RuntimeError(f"Unable to load {WRAPPER_PATH}")
wrapper = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = wrapper
SPEC.loader.exec_module(wrapper)
E2E = wrapper.E2E


def environment(**overrides):
    value = {
        "server_process_id": 1,
        "run_status": "passed",
        "build_configuration": "Debug",
        "capture_status": "complete",
        "server_resources": {"configuration_sha256": {"tbserverprocess.json": "abc"}},
        "os": "Windows-10-10.0.26100-SP0",
        "architecture": "AMD64",
        "dotnet_sdk": "11.0.101",
        "unity_mathematics": {"version": "1.3.3", "path_source": "Unity\\Library\\PackageCache"},
    }
    value.update(overrides)
    return value


def captured():
    return {
        "captured_utc": "2026-12-27T00:00:00+00:00",
        "os": "Windows-10-10.0.26100-SP0",
        "architecture": "AMD64",
        "python": "3.11.9",
        "dotnet_sdk": "11.0.101",
        "dotnet_sdks": "8.0.428 [C:\\Program Files\\dotnet\\sdk]",
        "dotnet_runtimes": "Microsoft.NETCore.App 8.0.34",
        "dotnet_path": "C:\\Program Files\\dotnet\\dotnet.exe",
        "processor_count": 4,
        "cpu": "AMD64",
        "git_head": "abc123",
        "git_branch": "HEAD",
        "git_status": "",
        "core_autocrlf": "true",
        "github": {"GITHUB_SHA": "abc123", "GITHUB_RUN_ID": "12345",
                   "GITHUB_RUN_ATTEMPT": "2", "GITHUB_EVENT_NAME": "push",
                   "run_url": "https://example.test/run"},
        "runner": {"ImageOS": "win25-vs2026", "ImageVersion": "20261213.340.1",
                   "RUNNER_ARCH": "X64", "RUNNER_OS": "Windows", "RUNNER_NAME": "runner"},
        "unity_mathematics": {"version": "1.3.3", "package_path": "C:\\x"},
    }


def write_report(directory: Path) -> Path:
    cases = "".join(f'<test-case fullname="{name}" result="Passed" />'
                    for name in sorted(E2E.EXPECTED_TESTS))
    path = directory / "results.xml"
    path.write_text(
        '<test-run result="Passed" testcasecount="5" total="5" passed="5" failed="0" '
        'skipped="0" inconclusive="0" start-time="1970-01-01T00:00:00Z">'
        f'{cases}</test-run>',
        encoding="utf-8")
    return path


class ServerE2EWrapperTests(unittest.TestCase):
    def test_environment_accepts_complete_passed_process_one(self):
        wrapper._validate_environment(environment(), "Debug")

    def test_environment_rejects_wrong_process_id(self):
        with self.assertRaisesRegex(wrapper.RunnerError, "server_process_id"):
            wrapper._validate_environment(environment(server_process_id=9999), "Debug")

    def test_environment_rejects_failed_or_incomplete(self):
        cases = (
            ({"run_status": "failed"}, "run_status"),
            ({"capture_status": "in_progress"}, "capture_status"),
            ({"server_resources": {}}, "resource hashes"),
        )
        for overrides, message in cases:
            with self.subTest(overrides=overrides), \
                    self.assertRaisesRegex(wrapper.RunnerError, message):
                wrapper._validate_environment(environment(**overrides), "Debug")

    def test_environment_rejects_configuration_mismatch(self):
        with self.assertRaisesRegex(wrapper.RunnerError, "build_configuration"):
            wrapper._validate_environment(environment(), "Release")

    def test_rejects_missing_nunit_report(self):
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaisesRegex(wrapper.RunnerError, "missing or malformed"):
                wrapper._validate_report(Path(directory) / "results.xml", time.time_ns())

    def test_rejects_stale_nunit_report_and_accepts_a_fresh_one(self):
        with tempfile.TemporaryDirectory() as directory:
            report = write_report(Path(directory))
            os.utime(report, ns=(0, 0))
            with self.assertRaisesRegex(wrapper.RunnerError, "stale"):
                wrapper._validate_report(report, 1)
            os.utime(report)
            with self.assertRaisesRegex(wrapper.RunnerError, "stale test run"):
                wrapper._validate_report(report, 10**9)
            wrapper._validate_report(report, 0)

    def test_nonzero_e2e_exit_is_reported_as_failed_summary(self):
        with tempfile.TemporaryDirectory() as directory:
            run_directory = Path(directory) / "run"
            with mock.patch.object(wrapper.SPRINT4, "prepare_unity_mathematics",
                                   return_value={"version": "1.3.3"}), \
                    mock.patch.object(wrapper.SPRINT4, "capture_environment",
                                      return_value=captured()), \
                    mock.patch.object(wrapper.SPRINT4, "run_command",
                                      return_value={"exit_code": 3, "duration_ms": 1.0,
                                                    "log": "e2e-console.log", "command": ["dotnet"]}), \
                    mock.patch.object(wrapper, "SELF_TEST_DIRECTORY",
                                      Path(directory) / "self-tests"):
                self.assertEqual(wrapper.run_server_e2e("Debug", run_directory), 1)
            summary = json.loads((run_directory / "summary.json").read_text(encoding="utf-8"))
            self.assertEqual(summary["status"], "failed")
            self.assertEqual(summary["e2e"]["exit_code"], 3)
            self.assertIn("exited 3", summary["failure"])
            self.assertTrue((run_directory / "summary.md").is_file())

    def test_summary_required_fields_and_output_guard(self):
        with tempfile.TemporaryDirectory() as directory:
            directory = Path(directory)
            run_directory = directory / "run"
            self_tests = directory / "self-tests"
            self_tests.mkdir()
            (self_tests / "sprint4-runner.log").write_text("Ran 25 tests\n\nOK\n", encoding="utf-8")
            result = {
                "counts": {"total": 5, "passed": 5, "real": 3, "in_process": 2},
                "test_names": sorted(E2E.EXPECTED_TESTS),
                "real_process_test_names": [], "in_process_readiness_test_names": [],
                "server_lifecycle_pid": 4242,
                "server_resources": {"configuration_sha256": {"tbserverprocess.json": "abc"}},
                "e2e_environment": {"build_configuration": "Debug"},
            }
            with mock.patch.object(wrapper.SPRINT4, "prepare_unity_mathematics",
                                   return_value={"version": "1.3.3"}), \
                    mock.patch.object(wrapper.SPRINT4, "capture_environment",
                                      return_value=captured()), \
                    mock.patch.object(wrapper.SPRINT4, "run_command",
                                      return_value={"exit_code": 0, "duration_ms": 1.0,
                                                    "log": "e2e-console.log",
                                                    "command": ["python", "run.py"]}), \
                    mock.patch.object(wrapper, "validate_e2e_output", return_value=result), \
                    mock.patch.object(wrapper, "SELF_TEST_DIRECTORY", self_tests):
                self.assertEqual(wrapper.run_server_e2e("Debug", run_directory), 0)
            summary = json.loads((run_directory / "summary.json").read_text(encoding="utf-8"))
            self.assertEqual((summary["issue"], summary["status"], summary["configuration"]),
                             (98, "passed", "Debug"))
            self.assertEqual(summary["commit"], "abc123")
            self.assertEqual(summary["github"]["run_url"], "https://example.test/run")
            self.assertEqual(summary["artifact"]["name"], "sprint4-windows-e2e-12345-2")
            self.assertEqual(summary["self_test_logs"], ["self-tests/sprint4-runner.log"])
            self.assertEqual(summary["e2e"]["exit_code"], 0)
            self.assertEqual(summary["result"]["counts"], result["counts"])
            markdown = (run_directory / "summary.md").read_text(encoding="utf-8")
            self.assertIn("sprint4-windows-e2e-12345-2", markdown)
            with self.assertRaisesRegex(wrapper.RunnerError, "--output must be inside"):
                wrapper._resolve_output_directory(directory / "outside")
            accepted = wrapper.DEFAULT_RESULTS_ROOT / "self-test-output"
            self.assertEqual(wrapper._resolve_output_directory(accepted), accepted.resolve())


if __name__ == "__main__":
    unittest.main()
