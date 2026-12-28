import copy
from contextlib import ExitStack
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock


SCRIPT = Path(__file__).resolve().parent / "run.py"
SPEC = importlib.util.spec_from_file_location("issue169_sprint3_run", SCRIPT)
runner = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = runner
SPEC.loader.exec_module(runner)


class Sprint3RunnerTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.output = Path(self.directory.name)
        self.configuration = runner.validate_configuration()

    def write_report(self, name, result="Passed", total=1, passed=1, failed=0, skipped=0):
        path = self.output / name
        cases = "".join(
            f'<test-case fullname="case-{index}" result="Passed" />' for index in range(passed)
        )
        path.write_text(
            f'<test-run result="{result}" testcasecount="{total}" total="{total}" '
            f'passed="{passed}" failed="{failed}" skipped="{skipped}" inconclusive="0">'
            f'<test-suite>{cases}</test-suite></test-run>',
            encoding="utf-8",
        )
        return path

    def test_current_test_configuration_is_dedicated_only_and_production_defaults_remain_main(self):
        self.assertEqual(self.configuration.root_ids, (6, 7, 8, 9, 10))
        self.assertEqual(self.configuration.realm_root_id, 6)
        self.assertEqual(self.configuration.realm_name, "Realm_Test")
        self.assertEqual((self.configuration.zone, self.configuration.valid_map_id), (9999, 10))
        self.assertEqual((self.configuration.realm_address, self.configuration.realm_port), ("127.0.0.1", 40300))
        self.assertEqual(self.configuration.root_names[7], "Location_Test")

    def test_configuration_rejects_changed_dedicated_or_production_scheduling(self):
        config_directory = self.output / "config"
        shutil.copytree(runner.CONFIG_DIRECTORY, config_directory)
        scene_path = config_directory / "tbserverscene.json"
        scenes = json.loads(scene_path.read_text(encoding="utf-8"))
        original = copy.deepcopy(scenes)

        scenes[5]["RootSchedulingMode"] = 0
        scene_path.write_text(json.dumps(scenes), encoding="utf-8")
        with self.assertRaisesRegex(runner.RunnerError, "Process 9999.*DedicatedThread"):
            runner.validate_configuration(config_directory)

        scenes = copy.deepcopy(original)
        scenes[0]["RootSchedulingMode"] = 1
        scene_path.write_text(json.dumps(scenes), encoding="utf-8")
        with self.assertRaisesRegex(runner.RunnerError, "Process 1.*MainThread"):
            runner.validate_configuration(config_directory)

    def test_dedicated_log_requires_each_registration_before_readiness(self):
        config = self.configuration
        lines = [f"Added root with ID {root_id} to the dedicated thread scheduler." for root_id in config.root_ids]
        lines.append("Server Init Success")
        self.assertEqual(runner.validate_dedicated_server_log("\n".join(lines), config.root_ids),
                         len(lines) - 1)
        lines[-1], lines[-2] = lines[-2], lines[-1]
        with self.assertRaisesRegex(runner.RunnerError, "registered after readiness"):
            runner.validate_dedicated_server_log("\n".join(lines), config.root_ids)
        with self.assertRaisesRegex(runner.RunnerError, "Expected one Dedicated registration"):
            runner.validate_dedicated_server_log(
                "\n".join(lines[:-1]) + "\nServer Init Success", config.root_ids[:4] + (99,))

    def test_fatal_log_requires_dedicated_init_order_and_cleanup_marker(self):
        config = self.configuration
        text = "\n".join([
            "End root[Main] with ID 0",
            "Start root[Realm_Test] with ID 6",
            "Added root with ID 6 to the dedicated thread scheduler.",
            "System.Net.Sockets.SocketException (48): Address already in use",
            "NetworkComponentSystem.Destroy: System.NullReferenceException",
            "[FatalCleanup]: Cleanup completed.",
        ])
        result = runner.validate_fatal_log(text, config)
        self.assertTrue(result["cleanup_exception_observed"])
        self.assertEqual(result["root_id"], 6)
        with self.assertRaisesRegex(runner.RunnerError, "missing ordered"):
            runner.validate_fatal_log(text.replace("Added root", "Missing root", 1), config)
        with self.assertRaisesRegex(runner.RunnerError, "unexpectedly reported readiness"):
            runner.validate_fatal_log(text + "\nServer Init Success", config)

    def test_nunit_report_rejects_failed_skipped_missing_and_malformed(self):
        good = self.write_report("good.xml")
        summary = runner.parse_nunit_report(good)
        self.assertEqual((summary["total"], summary["passed"]), (1, 1))
        paths = {
            "failed": self.write_report("failed.xml", result="Failed"),
            "wrong_counts": self.write_report("counts.xml", total=2, passed=1, failed=1),
            "missing": self.output / "missing.xml",
        }
        for description, path in paths.items():
            with self.subTest(description=description):
                with self.assertRaises(runner.RunnerError):
                    runner.parse_nunit_report(path)
        malformed = self.output / "malformed.xml"
        malformed.write_text("<test-run", encoding="utf-8")
        with self.assertRaises(runner.RunnerError):
            runner.parse_nunit_report(malformed)

    def test_benchmark_manifest_requires_both_modes_for_every_count_in_one_formal_context(self):
        manifest = {
            "runId": "test-run",
            "workload": runner.BENCHMARK_WORKLOAD,
            "preparation": runner.BENCHMARK_PREPARATION,
            "configuration": {"profile": "Formal", "launchCount": 3, "warmupCount": 5, "iterationCount": 10},
            "environment": {"architecture": "arm64"},
            "benchmarks": [
                {
                    "name": runner.BENCHMARK_METHOD,
                    "parameters": {
                        "RootCount": f"System.Int32:{count}",
                        "SchedulingMode": f"Bliss.ERootSchedulingMode:{mode}",
                    },
                    "meanNanoseconds": float(count),
                }
                for count in runner.BENCHMARK_ROOT_COUNTS for mode in runner.BENCHMARK_MODES
            ],
        }
        summary = runner.validate_benchmark_manifest(manifest, "test-run")
        self.assertEqual(len(summary["mean_nanoseconds"]), 6)

        missing_mode = copy.deepcopy(manifest)
        missing_mode["benchmarks"].pop()
        with self.assertRaisesRegex(runner.RunnerError, "missing cases"):
            runner.validate_benchmark_manifest(missing_mode, "test-run")
        wrong = copy.deepcopy(manifest)
        wrong["configuration"]["profile"] = "Exploratory"
        with self.assertRaisesRegex(runner.RunnerError, "Formal run"):
            runner.validate_benchmark_manifest(wrong, "test-run")
        wrong = copy.deepcopy(manifest)
        wrong["configuration"]["launchCount"] = 1
        with self.assertRaisesRegex(runner.RunnerError, "formal configuration"):
            runner.validate_benchmark_manifest(wrong, "test-run")
        wrong = copy.deepcopy(manifest)
        wrong["workload"] = "different"
        with self.assertRaisesRegex(runner.RunnerError, "unexpected workload"):
            runner.validate_benchmark_manifest(wrong, "test-run")
        wrong = copy.deepcopy(manifest)
        wrong["benchmarks"][0]["parameters"]["SchedulingMode"] = "Bliss.ERootSchedulingMode:Other"
        with self.assertRaisesRegex(runner.RunnerError, "Unexpected benchmark parameters"):
            runner.validate_benchmark_manifest(wrong, "test-run")
        with self.assertRaisesRegex(runner.RunnerError, "runId"):
            runner.validate_benchmark_manifest(manifest, "other-run")
        for malformed in (
            [],
            {**manifest, "benchmarks": None},
            {**manifest, "configuration": []},
            {**manifest, "configuration": {**manifest["configuration"], "launchCount": "bad"}},
            {**manifest, "benchmarks": [{"name": runner.BENCHMARK_METHOD, "parameters": None,
                                         "meanNanoseconds": 1}]},
        ):
            with self.subTest(malformed=malformed):
                with self.assertRaises(runner.RunnerError):
                    runner.validate_benchmark_manifest(malformed, "test-run")

    def test_benchmark_manifest_context_mismatch_is_invalid(self):
        manifest = {
            "runId": "test-run",
            "commitSha": "a" * 40,
            "worktreeClean": False,
            "worktreeDiffHash": "b" * 64,
            "workload": runner.BENCHMARK_WORKLOAD,
            "preparation": runner.BENCHMARK_PREPARATION,
            "configuration": {"profile": "Formal", "launchCount": 3, "warmupCount": 5, "iterationCount": 10},
            "environment": {"architecture": "arm64", "processorCount": 10, "dotNetSdk": "8.0.413", "cpu": "Apple M1 Pro"},
            "benchmarks": [
                {
                    "name": runner.BENCHMARK_METHOD,
                    "parameters": {
                        "RootCount": f"System.Int32:{count}",
                        "SchedulingMode": f"Bliss.ERootSchedulingMode:{mode}",
                    },
                    "meanNanoseconds": float(count),
                }
                for count in runner.BENCHMARK_ROOT_COUNTS for mode in runner.BENCHMARK_MODES
            ],
        }
        expected = {
            "commit_sha": "a" * 40, "worktree_clean": False, "worktree_diff_hash": "b" * 64,
            "dotnet_sdk": "8.0.413", "architecture": "arm64", "processor_count": 10,
            "cpu": "Apple M1 Pro",
        }
        runner.validate_benchmark_manifest(manifest, "test-run", expected)
        for mutate, message in (
            (lambda value: value.update({"commitSha": "c" * 40}), "commit"),
            (lambda value: value.update({"worktreeClean": True}), "worktreeClean"),
            (lambda value: value.update({"worktreeDiffHash": "d" * 64}), "fingerprint"),
            (lambda value: value["environment"].update({"dotNetSdk": "9.0.0"}), "environment"),
            (lambda value: value["environment"].update({"processorCount": 4}), "environment"),
        ):
            wrong = copy.deepcopy(manifest)
            mutate(wrong)
            with self.assertRaisesRegex(runner.RunnerError, message):
                runner.validate_benchmark_manifest(wrong, "test-run", expected)

    def test_stop_stage_enforces_bound_and_cleans_timeout(self):
        log_text = "\n".join(
            [f"Added root with ID {root_id} to the dedicated thread scheduler." for root_id in self.configuration.root_ids]
            + ["Server Init Success"])
        process = mock.Mock(pid=42)
        process.poll.return_value = 0
        process.wait.return_value = 0
        with mock.patch.object(runner, "_load_server_e2e_module", return_value=mock.Mock()), \
                mock.patch.object(runner, "_start_server", return_value=process), \
                mock.patch.object(runner, "_wait_for_ready", return_value=log_text), \
                mock.patch.object(runner.os, "killpg") as killpg:
            result = runner.run_stop_stage(self.output, self.configuration)
        self.assertEqual(result["exit_code"], 0)
        killpg.assert_called_once_with(42, runner.signal.SIGTERM)

        process = mock.Mock(pid=43)
        process.poll.return_value = 0
        process.wait.return_value = 0
        with mock.patch.object(runner, "_load_server_e2e_module", return_value=mock.Mock()), \
                mock.patch.object(runner, "_start_server", return_value=process), \
                mock.patch.object(runner, "_wait_for_ready", return_value=log_text), \
                mock.patch.object(runner.os, "killpg"), \
                mock.patch.object(runner, "STOP_BOUND_MILLISECONDS", 0):
            with self.assertRaisesRegex(runner.RunnerError, "stopped after"):
                runner.run_stop_stage(self.output, self.configuration)

        process = mock.Mock(pid=44)
        process.poll.return_value = None
        process.wait.side_effect = subprocess.TimeoutExpired("dotnet", 5)
        with mock.patch.object(runner, "_load_server_e2e_module", return_value=mock.Mock()), \
                mock.patch.object(runner, "_start_server", return_value=process), \
                mock.patch.object(runner, "_wait_for_ready", return_value=log_text), \
                mock.patch.object(runner.os, "killpg"), \
                mock.patch.object(runner, "_stop_process_group") as stop_group:
            with self.assertRaisesRegex(runner.RunnerError, "did not exit"):
                runner.run_stop_stage(self.output, self.configuration)
        stop_group.assert_called_once_with(process)

    def test_fatal_stage_rejects_success_and_missing_markers_and_cleans_timeout(self):
        config = self.configuration
        valid_text = "\n".join([
            "End root[Main] with ID 0", "Start root[Realm_Test] with ID 6",
            "Added root with ID 6 to the dedicated thread scheduler.",
            "SocketException (48): Address already in use", "[FatalCleanup]: Cleanup completed.",
        ])
        blocker = mock.Mock()
        with mock.patch.object(runner.socket, "socket", return_value=blocker), \
                mock.patch.object(runner.subprocess, "Popen") as popen, \
                mock.patch.object(runner, "_read_ready_log", return_value=valid_text):
            process = popen.return_value
            process.poll.return_value = 1
            process.wait.return_value = 0
            with self.assertRaisesRegex(runner.RunnerError, "exited successfully"):
                runner.run_fatal_stage(self.output, config)

            process.wait.return_value = 1
            with mock.patch.object(runner, "_read_ready_log", return_value="not a fatal log"):
                with self.assertRaisesRegex(runner.RunnerError, "missing ordered"):
                    runner.run_fatal_stage(self.output, config)

            process.poll.return_value = None
            process.wait.side_effect = subprocess.TimeoutExpired("dotnet", 5)
            with mock.patch.object(runner, "_stop_process_group") as stop_group:
                with self.assertRaisesRegex(runner.RunnerError, "did not exit"):
                    runner.run_fatal_stage(self.output, config)
            stop_group.assert_called_once_with(process)

    def test_run_command_timeout_lets_wrapper_clean_nested_process(self):
        child_pid = self.output / "nested.pid"
        script = self.output / "nested_wrapper.py"
        script.write_text(
            "import signal, subprocess, sys, time\n"
            "child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(30)'], start_new_session=True)\n"
            f"open(r'{child_pid}', 'w').write(str(child.pid))\n"
            "def stop(_signum, _frame):\n"
            "    child.terminate()\n"
            "    child.wait()\n"
            "    sys.exit(0)\n"
            "signal.signal(signal.SIGTERM, stop)\n"
            "time.sleep(30)\n",
            encoding="utf-8",
        )
        with self.assertRaisesRegex(runner.RunnerError, "Timed out"):
            runner.run_command([sys.executable, str(script)], self.output / "nested.log", timeout=2)
        pid = int(child_pid.read_text(encoding="utf-8"))
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            pass
        else:
            os.kill(pid, 9)
            self.fail("nested timeout left the child process alive")

    def test_editmode_stage_rejects_stale_or_missing_report(self):
        results_directory = self.output / "unity" / "editmode"
        results_directory.mkdir(parents=True)
        results = results_directory / "results.xml"
        log = results_directory / "editor.log"
        results.write_text("old", encoding="utf-8")
        log.write_text("old", encoding="utf-8")
        os.utime(results, ns=(0, 0))
        os.utime(log, ns=(0, 0))
        with mock.patch.object(runner, "run_command", return_value=0):
            with self.assertRaisesRegex(runner.RunnerError, "predates"):
                runner.run_editmode_stage(self.output, runner.ResolvedEditor(Path("/x"), Path("/x.app")))
        results.unlink()
        with mock.patch.object(runner, "run_command", return_value=0):
            with self.assertRaisesRegex(runner.RunnerError, "missing"):
                runner.run_editmode_stage(self.output, runner.ResolvedEditor(Path("/x"), Path("/x.app")))

    def test_run_command_propagates_failure_and_timeout(self):
        command = [sys.executable, "-c", "raise SystemExit(7)"]
        self.assertEqual(runner.run_command(command, self.output / "fail.log", timeout=10), 7)
        with self.assertRaisesRegex(runner.RunnerError, "Timed out"):
            runner.run_command([sys.executable, "-c", "import time; time.sleep(10)"],
                               self.output / "timeout.log", timeout=1)

    def test_run_all_stops_after_failed_stage_and_records_it(self):
        failure = runner.RunnerError("injected Stage failure")
        with mock.patch.object(runner, "resolve_editor",
                               return_value=runner.ResolvedEditor(Path("/x"), Path("/x.app"))), \
                mock.patch.object(runner, "_capture_environment", return_value={}), \
                mock.patch.object(runner, "validate_configuration", return_value=self.configuration), \
                mock.patch.object(runner, "run_e2e_stage", side_effect=failure), \
                mock.patch.object(runner, "run_stop_stage") as stop:
            self.assertEqual(runner.run_all("unused", self.output), 1)
            stop.assert_not_called()
        evidence = json.loads((self.output / "evidence.json").read_text(encoding="utf-8"))
        self.assertEqual(evidence["status"], "failed")
        self.assertEqual(evidence["failed_stage"], "server-e2e")
        self.assertIn("injected", evidence["failure"])
        self.assertTrue((self.output / "summary.json").is_file())
        self.assertTrue((self.output / "summary.md").is_file())

    def test_run_all_success_records_every_stage(self):
        stage_names = ("server-e2e", "stop", "fatal", "unity-compile", "editmode", "benchmark")
        stage_functions = (
            "run_e2e_stage", "run_stop_stage", "run_fatal_stage",
            "run_unity_compile_stage", "run_editmode_stage", "run_benchmark_stage",
        )
        with ExitStack() as stack:
            stack.enter_context(mock.patch.object(
                runner, "resolve_editor", return_value=runner.ResolvedEditor(Path("/x"), Path("/x.app"))))
            stack.enter_context(mock.patch.object(runner, "_capture_environment", return_value={}))
            stack.enter_context(mock.patch.object(
                runner, "validate_configuration", return_value=self.configuration))
            for function_name in stage_functions:
                stack.enter_context(mock.patch.object(runner, function_name, return_value={"ok": True}))
            self.assertEqual(runner.run_all("unused", self.output), 0)
        evidence = json.loads((self.output / "evidence.json").read_text(encoding="utf-8"))
        self.assertEqual(evidence["status"], "passed")
        self.assertEqual(set(evidence["stages"]), set(stage_names))
        self.assertTrue((self.output / "summary.json").is_file())
        self.assertTrue((self.output / "summary.md").is_file())

    def test_main_refuses_existing_output_directory(self):
        existing = self.output / "already"
        existing.mkdir()
        with mock.patch.object(runner, "DEFAULT_RESULTS_ROOT", self.output), \
                mock.patch("sys.stderr", new=io.StringIO()) as errors:
            self.assertEqual(runner.main(["--editor", "/does/not/matter", "--output", str(existing)]), 1)
        self.assertIn("already exists", errors.getvalue())

    def test_output_override_cannot_escape_local_artifacts(self):
        with self.assertRaisesRegex(runner.RunnerError, "must be inside"):
            runner.validate_output_override(self.output / "outside")


if __name__ == "__main__":
    unittest.main()
