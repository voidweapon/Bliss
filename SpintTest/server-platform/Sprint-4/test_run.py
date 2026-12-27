#!/usr/bin/env python3
"""Focused self-tests for the Sprint 4 Windows Server evidence runner."""

from __future__ import annotations

import argparse
import importlib.util
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock

RUN_PATH = Path(__file__).with_name("run.py")
SPEC = importlib.util.spec_from_file_location("issue48_sprint4_runner_test_target", RUN_PATH)
if SPEC is None or SPEC.loader is None:
    raise RuntimeError(f"Unable to load {RUN_PATH}")
runner = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = runner
SPEC.loader.exec_module(runner)


TRX_TEMPLATE = """<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>{results}</Results>
</TestRun>
"""
TRX_PASS = '<UnitTestResult testId="{id}" testName="{name}" outcome="{outcome}" />'


class TrxReportTests(unittest.TestCase):
    def write_trx(self, directory: Path, results: list[tuple[str, str]],
                  ids: list[int] | None = None) -> Path:
        if ids is None:
            ids = list(range(len(results)))
        body = "".join(
            TRX_PASS.format(id=identity, name=name, outcome=outcome)
            for identity, (name, outcome) in zip(ids, results)
        )
        path = directory / "results.trx"
        path.write_text(TRX_TEMPLATE.format(results=body), encoding="utf-8")
        return path

    def test_all_passed_results_are_accepted(self):
        with tempfile.TemporaryDirectory() as directory:
            path = self.write_trx(Path(directory), [("A.One", "Passed"), ("A.Two", "Passed")])
            report = runner.parse_trx_report(path)
        self.assertEqual((report["total"], report["passed"]), (2, 2))
        self.assertEqual(report["test_names"], ["A.One", "A.Two"])

    def test_any_non_passing_result_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            path = self.write_trx(Path(directory), [("A.One", "Passed"), ("A.Two", "Failed")])
            with self.assertRaises(runner.RunnerError):
                runner.parse_trx_report(path)

    def test_missing_empty_and_missing_identity_reports_are_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            with self.assertRaises(runner.RunnerError):
                runner.parse_trx_report(root / "missing.trx")
            empty = root / "empty.trx"
            empty.write_text(TRX_TEMPLATE.format(results=""), encoding="utf-8")
            with self.assertRaises(runner.RunnerError):
                runner.parse_trx_report(empty)
            nameless = self.write_trx(root, [("", "Passed")])
            with self.assertRaises(runner.RunnerError):
                runner.parse_trx_report(nameless)

    def test_duplicate_display_names_are_allowed_when_ids_are_distinct(self):
        # Real analyzer TRX output has two "Test" results in different classes.
        with tempfile.TemporaryDirectory() as directory:
            path = self.write_trx(Path(directory), [("Test", "Passed"), ("Test", "Passed")])
            report = runner.parse_trx_report(path)
            self.assertEqual(report["total"], 2)

    def test_duplicate_test_ids_are_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            path = self.write_trx(Path(directory), [("A.One", "Passed"), ("A.Two", "Passed")],
                                  ids=[7, 7])
            with self.assertRaises(runner.RunnerError):
                runner.parse_trx_report(path)


class ConfigBaselineTests(unittest.TestCase):
    def test_json_allows_crlf_and_one_trailing_newline_only(self):
        before = b'{\r\n  "a": 1\r\n}'
        after = before + b"\r\n"
        runner._classify_config_change("ServerRes/Configs/tbserverscene.json", before, after)
        runner._classify_config_change("ServerRes/Configs/tbserverscene.json", before, before)

    def test_json_content_change_and_other_path_are_rejected(self):
        path = "ServerRes/Configs/tbserverscene.json"
        with self.assertRaises(runner.RunnerError):
            runner._classify_config_change(path, b'{"a": 1}\n', b'{"a": 2}\n')
        with self.assertRaises(runner.RunnerError):
            runner._classify_config_change("ServerRes/Configs/other.txt", b"a", b"a\n")

    def test_generated_csharp_allows_only_line_ending_difference(self):
        path = "Server/Model/Server/Generated/Configs/Tables.cs"
        runner._classify_config_change(path, b"class X {}\n", b"class X {}\r\n")
        with self.assertRaises(runner.RunnerError):
            runner._classify_config_change(path, b"class X {}\n", b"class Y {}\n")


class FatalAndStopLogTests(unittest.TestCase):
    configuration = SimpleNamespace(realm_name="Realm_Test", realm_root_id=6)

    @staticmethod
    def fatal_text(error: str) -> str:
        return "\n".join([
            "End root[Main] with ID 0",
            "Start root[Realm_Test] with ID 6",
            "Added root with ID 6 to the dedicated thread scheduler.",
            error,
            "[FatalCleanup]: Cleanup completed.",
        ])

    def test_windows_fatal_uses_10048_and_ordered_subsequence(self):
        result = runner.validate_fatal_log_windows(
            self.fatal_text("SocketException (10048): Only one usage of each socket address."),
            self.configuration)
        self.assertEqual(result["root_id"], 6)
        with self.assertRaises(runner.RunnerError):
            runner.validate_fatal_log_windows(
                self.fatal_text("SocketException (48): Address already in use"), self.configuration)

    def test_fatal_ready_and_missing_cleanup_are_rejected(self):
        with self.assertRaises(runner.RunnerError):
            runner.validate_fatal_log_windows(
                self.fatal_text("SocketException (10048): busy") + "\nServer Init Success",
                self.configuration)
        with self.assertRaises(runner.RunnerError):
            runner.validate_fatal_log_windows("End root[Main] with ID 0", self.configuration)

    def test_stop_log_assertions_reject_timeout_or_late_fatal(self):
        runner._stop_log_assertions("normal shutdown\n")
        with self.assertRaises(runner.RunnerError):
            runner._stop_log_assertions("Root shutdown timeout left a live owner: x")
        with self.assertRaises(runner.RunnerError):
            runner._stop_log_assertions("Late fatal report after successful Root shutdown: x")


class EnvironmentAndPathTests(unittest.TestCase):
    def test_github_context_derives_the_actions_run_url(self):
        env = {"GITHUB_SERVER_URL": "https://github.com",
               "GITHUB_REPOSITORY": "voidweapon/Bliss", "GITHUB_RUN_ID": "12345"}
        with mock.patch.dict(runner.os.environ, env, clear=True):
            self.assertEqual(runner._github_context()["run_url"],
                             "https://github.com/voidweapon/Bliss/actions/runs/12345")

    def test_amd64_maps_to_manifest_x64(self):
        with mock.patch.object(runner.platform, "machine", return_value="AMD64"):
            self.assertEqual(runner._architecture_for_manifest(), "x64")

    def test_output_override_must_stay_inside_the_local_artifacts_root(self):
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(runner.RunnerError):
                runner._validate_output_override(Path(directory) / "run")
        inside = Path(runner.__file__).resolve().parents[3] / "LocalArtifacts" / "server-platform-sprint4" / "probe"
        self.assertEqual(runner._validate_output_override(inside), inside.resolve())

    def test_only_untracked_obj_build_output_may_be_dirty(self):
        self.assertTrue(runner._dirty_worktree_is_build_output(""))
        self.assertTrue(runner._dirty_worktree_is_build_output(
            "?? Server/App/obj/Debug/app.dll\n?? BlissBenchMark/obj/project.assets.json\n"))
        self.assertFalse(runner._dirty_worktree_is_build_output(
            "?? Server/App/config.json\n"))
        self.assertFalse(runner._dirty_worktree_is_build_output(
            " M Server/App/Program.cs\n?? Server/App/obj/x\n"))

    def test_stage_timeouts_fit_the_workflow_budget(self):
        self.assertLessEqual(sum(runner.STAGE_TIMEOUT_SECONDS.values()), 180 * 60)
        self.assertGreaterEqual(sum(runner.STAGE_TIMEOUT_SECONDS.values()), 1800)


class StageStateTests(unittest.TestCase):
    def test_a_stage_failure_marks_the_run_failed_and_records_the_stage(self):
        with tempfile.TemporaryDirectory() as directory:
            run_directory = Path(directory) / "run"
            run_directory.mkdir()
            summary_path = run_directory.parent / "copy-summary.json"
            minimum_environment = {"git_head": "abc", "github": {}, "runner": {}}
            with mock.patch.object(
                    runner, "prepare_unity_mathematics",
                    return_value={"package_path": "unused", "version": "1.3.3",
                                  "downloaded": False, "local_exclude": "unused"}), \
                    mock.patch.object(runner, "capture_environment", return_value=minimum_environment), \
                    mock.patch.object(runner, "run_config_regeneration",
                                      side_effect=runner.RunnerError("synthetic boom")):
                code = runner.run_all(
                    argparse.Namespace(configuration="Debug", platform="windows"),
                    run_directory, summary_path)
            self.assertEqual(code, 1)
            summary = json.loads(run_directory.joinpath("summary.json").read_text(encoding="utf-8"))
        self.assertEqual(summary["status"], "failed")
        self.assertEqual(summary["failure_stage"], "config_regeneration")
        self.assertIn("synthetic boom", summary["failure"])


if __name__ == "__main__":
    unittest.main()
