import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

import run


class ServerE2ERunnerTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.directory = Path(self.temporary_directory.name)

    def tearDown(self):
        self.temporary_directory.cleanup()

    def write_config(self, name, value):
        path = self.directory / name
        path.write_text(json.dumps(value), encoding="utf-8")
        return path

    def write_report(self, cases, counts=None):
        attrs = dict(result="Passed", testcasecount=str(len(cases)), total=str(len(cases)),
                     passed=str(len(cases)), failed="0", skipped="0", inconclusive="0")
        attrs["start-time"] = "1970-01-01T00:00:00Z"
        attrs.update(counts or {})
        fields = " ".join(f"{key}={json.dumps(value)}" for key, value in attrs.items())
        nodes = "".join(
            f"<test-case fullname={json.dumps(name)} result={json.dumps(result)} />"
            for name, result in cases
        )
        path = self.directory / "results.xml"
        path.write_text(f"<test-run {fields}><test-suite>{nodes}</test-suite></test-run>", encoding="utf-8")
        return path

    def write_lifecycle_events(self, events):
        path = self.directory / "server-lifecycle.jsonl"
        path.write_text(
            "".join(json.dumps(event) + "\n" for event in events), encoding="utf-8"
        )
        return path

    def write_protocol_events(self):
        names = (
            "protocol_trace_started",
            "enter_map_request_started",
            "enter_map_response_completed",
            "change_map_received",
            "create_my_unit_received",
        )
        path = self.directory / "client-protocol-events.jsonl"
        events = [
            {
                "sequence": sequence,
                "event": name,
                "timestamp_utc": f"2026-01-01T00:00:00.{sequence:06d}+00:00",
                "elapsed_ms": float(sequence),
            }
            for sequence, name in enumerate(names, start=1)
        ]
        path.write_text(
            "".join(json.dumps(event) + "\n" for event in events), encoding="utf-8"
        )
        return path

    def test_accepts_started_server_that_reports_readiness(self):
        events = [
            {"event": "server_started", "pid": 42},
            {"event": "readiness_succeeded", "pid": 42},
        ]
        self.assertEqual(run.validate_server_lifecycle_events(
            self.write_lifecycle_events(events)
        ), 42)

    def test_reports_server_exit_before_readiness(self):
        events = [
            {"event": "server_started", "pid": 42},
            {"event": "server_exited_before_readiness", "pid": 42, "exit_code": 2},
        ]
        with self.assertRaisesRegex(run.RunnerError, "exited before readiness.*exit code 2"):
            run.validate_server_lifecycle_events(self.write_lifecycle_events(events))

    def test_reports_readiness_timeout(self):
        events = [
            {"event": "server_started", "pid": 42},
            {"event": "readiness_timeout", "pid": 42},
        ]
        with self.assertRaisesRegex(run.RunnerError, "readiness timed out"):
            run.validate_server_lifecycle_events(self.write_lifecycle_events(events))

    def test_rejects_lifecycle_events_out_of_order(self):
        events = [{"event": "readiness_succeeded", "pid": 42}]
        with self.assertRaisesRegex(run.RunnerError, "before server_started"):
            run.validate_server_lifecycle_events(self.write_lifecycle_events(events))

    def test_validates_timestamped_client_protocol_events(self):
        events_path = self.write_protocol_events()
        run.validate_client_protocol_events(events_path)

        events = [
            json.loads(line)
            for line in events_path.read_text(encoding="utf-8").splitlines()
        ]
        events[1]["sequence"] = 1
        events_path.write_text(
            "".join(json.dumps(event) + "\n" for event in events), encoding="utf-8"
        )
        with self.assertRaisesRegex(run.RunnerError, "Invalid client protocol event"):
            run.validate_client_protocol_events(events_path)

    def test_discovers_only_process_one_udp_binds(self):
        self.write_config("tbserverprocess.json", [
            {"id": 1, "MachineId": 1, "Port": 9001},
            {"id": 9999, "MachineId": 1, "Port": 9002},
        ])
        self.write_config("tbservermachine.json", [
            {"id": 1, "InnerIp": "127.0.0.1", "OuterIp": "127.0.0.1"},
        ])
        self.write_config("tbserverscene.json", [
            {"Process": 1, "SceneType": "Realm", "OuterPort": 30300},
            {"Process": 1, "SceneType": "Location", "OuterPort": 30301},
            {"Process": 1, "SceneType": "Gate", "OuterPort": 30302},
            {"Process": 1, "SceneType": "Gate", "OuterPort": 30303},
            {"Process": 1, "SceneType": "Map", "OuterPort": 0},
            {"Process": 9999, "SceneType": "Realm", "OuterPort": 40300},
        ])
        endpoints = run.discover_process_endpoints(self.directory, 1)
        self.assertEqual([(item.address, item.port) for item in endpoints],
                         [("127.0.0.1", port) for port in (9001, 30300, 30302, 30303)])

    def test_rejects_missing_process_and_occupied_endpoint(self):
        for name in ("tbserverprocess.json", "tbservermachine.json", "tbserverscene.json"):
            self.write_config(name, [])
        with self.assertRaisesRegex(run.RunnerError, "Process 1"):
            run.discover_process_endpoints(self.directory, 1)
        endpoint = run.Endpoint("127.0.0.1", 30300, "Realm.OuterIpOuterPort")
        result = mock.Mock(returncode=0, stdout="p42\ncowner\nn127.0.0.1:30300\n")
        with mock.patch.object(run.os, "name", "posix"), \
                mock.patch.object(run.shutil, "which", return_value="/usr/sbin/lsof"), \
                mock.patch.object(run.subprocess, "run", return_value=result):
            with self.assertRaisesRegex(run.RunnerError, "PID 42"):
                run.check_udp_endpoints([endpoint])

    def test_windows_netstat_udp_preflight_detects_occupied_endpoint(self):
        endpoint = run.Endpoint("127.0.0.1", 30300, "Realm.OuterIpOuterPort")
        output = (
            "Active Connections\n\n"
            "  Proto  Local Address          Foreign Address        State           PID\n"
            "  UDP    0.0.0.0:30300          *:*                                    4242\n"
            "  UDP    [::]:30301             *:*                                    4343\n"
        )
        listeners = run._windows_udp_listeners(output)
        self.assertEqual(listeners[0], ("0.0.0.0", 30300, 4242))
        result = mock.Mock(returncode=0, stdout=output)
        with mock.patch.object(run.subprocess, "run", return_value=result):
            with self.assertRaisesRegex(run.RunnerError, "PID 4242"):
                run._check_windows_udp_endpoints([endpoint])

    def test_validates_nunit_names_results_and_counts(self):
        expected = {"Valid", "Invalid"}
        cases = [("Valid", "Passed"), ("Invalid", "Passed")]
        run.validate_nunit_report(self.write_report(cases), expected, test_started_ns=0)
        for invalid_cases, counts, diagnostic in (
            (cases[:1], None, "count or names"),
            (cases + [cases[0]], None, "count or names"),
            ([("Valid", "Failed"), cases[1]], None, "non-passing"),
            (cases, {"failed": "1"}, "inconsistent"),
        ):
            with self.subTest(cases=invalid_cases, counts=counts):
                report = self.write_report(invalid_cases, counts)
                with self.assertRaisesRegex(run.RunnerError, diagnostic):
                    run.validate_nunit_report(report, expected, test_started_ns=0)
        report = self.directory / "results.xml"
        report.write_text("<test-run", encoding="utf-8")
        with self.assertRaises(run.RunnerError):
            run.validate_nunit_report(report, expected, test_started_ns=0)
        with self.assertRaises(run.RunnerError):
            run.validate_nunit_report(self.directory / "missing.xml", expected, test_started_ns=0)

    def test_validates_this_runs_logs_readiness_and_exit_codes(self):
        (self.directory / "runner.log").write_text(
            "build_exit_code=0\ndotnet_test_exit_code=0\nnunit_validation_exit_code=0\n",
            encoding="utf-8",
        )
        (self.directory / "server.log").write_text("Server Init Success\n", encoding="utf-8")
        (self.directory / "environment.json").write_text('{"architecture":"arm64"}\n', encoding="utf-8")
        self.write_lifecycle_events([
            {"event": "server_started", "pid": 42},
            {"event": "readiness_succeeded", "pid": 42},
        ])
        self.write_protocol_events()
        cases = [("Valid", "Passed"), ("Invalid", "Passed")]
        self.write_report(cases)
        run.validate_run_evidence(self.directory)
        (self.directory / "server.log").write_text("starting\n", encoding="utf-8")
        with self.assertRaisesRegex(run.RunnerError, "readiness"):
            run.validate_run_evidence(self.directory)
        (self.directory / "server.log").write_text("Server Init Success\n", encoding="utf-8")
        (self.directory / "runner.log").write_text("dotnet_test_exit_code=7\n", encoding="utf-8")
        with self.assertRaisesRegex(run.RunnerError, "exit code"):
            run.validate_run_evidence(self.directory)

    def test_propagates_build_and_test_failures(self):
        endpoint = run.Endpoint("127.0.0.1", 30300, "Realm.OuterIpOuterPort")
        patches = (
            mock.patch.object(run, "RESULTS_ROOT", self.directory / "results"),
            mock.patch.object(run, "_unity_mathematics_package", return_value=(self.directory, "1.3.3")),
            mock.patch.object(run, "discover_process_endpoints", return_value=[endpoint]),
            mock.patch.object(run, "check_udp_endpoints"),
            mock.patch.object(run, "_create_environment"),
        )
        with patches[0], patches[1], patches[2], patches[3], patches[4]:
            for codes in ([6], [0, 7]):
                with self.subTest(codes=codes), \
                        mock.patch.object(run, "_run_command", side_effect=codes) as command:
                    self.assertEqual(run.run_e2e("Debug"), codes[-1])
                    self.assertEqual([call.args[2] for call in command.call_args_list],
                                     ["build", "dotnet_test"][:len(codes)])

    def test_forwards_dedicated_process_zone_and_map_to_server_tests(self):
        endpoint = run.Endpoint("127.0.0.1", 40300, "Realm.OuterIpOuterPort")
        results_root = self.directory / "results"
        output_directory = results_root / "dedicated"
        with mock.patch.object(run, "RESULTS_ROOT", results_root), \
                mock.patch.object(run, "_unity_mathematics_package",
                               return_value=(self.directory, "1.3.3")), \
                mock.patch.object(run, "discover_process_endpoints",
                                  return_value=[endpoint]) as discover, \
                mock.patch.object(run, "check_udp_endpoints"), \
                mock.patch.object(run, "_create_environment") as create_environment, \
                mock.patch.object(run, "_run_command", return_value=0) as command, \
                mock.patch.object(run, "validate_server_lifecycle_events"), \
                mock.patch.object(run, "validate_nunit_report"), \
                mock.patch.object(run, "validate_run_evidence"):
            self.assertEqual(run.run_e2e(
                "Debug", process_id=9999, zone=9999, valid_map_id=10,
                output_directory=output_directory), 0)
        discover.assert_called_once_with(run.CONFIG_DIRECTORY, 9999)
        self.assertEqual(create_environment.call_args.args[4], 9999)
        test_environment = command.call_args_list[1].args[3]
        self.assertEqual(test_environment["BLISS_SERVER_E2E_PROCESS_ID"], "9999")
        self.assertEqual(test_environment["BLISS_SERVER_E2E_ZONE"], "9999")
        self.assertEqual(test_environment["BLISS_SERVER_E2E_VALID_MAP_ID"], "10")
        self.assertEqual(test_environment["BLISS_SERVER_E2E_REALM_PORT"], "40300")
        self.assertTrue(any(name.endswith(".RealmLoginTimerClosesRealmSessionAfterReady")
                            for name in run.EXPECTED_TESTS))
        self.assertEqual(len(run.EXPECTED_TESTS), 5)

    def test_output_directory_override_cannot_escape_allowed_roots(self):
        with self.assertRaisesRegex(run.RunnerError, "must be inside"):
            run.run_e2e("Debug", output_directory=self.directory / "outside")

    def test_preflight_failure_keeps_run_evidence_and_diagnostic(self):
        results_root = self.directory / "results"
        with mock.patch.object(run, "RESULTS_ROOT", results_root), \
                mock.patch.object(
                    run, "_unity_mathematics_package",
                    side_effect=run.RunnerError("Unity.Mathematics package unavailable"),
                ):
            self.assertEqual(run.run_e2e("Debug"), 1)

        output_directory = next(results_root.iterdir())
        self.assertIn("Unity.Mathematics package unavailable",
                      (output_directory / "runner.log").read_text())
        for name in (
            "runner.log", "server.log", "environment.json", "server-lifecycle.jsonl",
            "client-protocol-events.jsonl",
        ):
            self.assertTrue((output_directory / name).is_file(), name)
        self.assertIn('"run_status": "failed"',
                      (output_directory / "environment.json").read_text())

    def test_final_evidence_failure_is_logged_with_nonzero_result(self):
        results_root = self.directory / "results"
        patches = (
            mock.patch.object(run, "RESULTS_ROOT", results_root),
            mock.patch.object(run, "_unity_mathematics_package",
                              return_value=(self.directory, "1.3.3")),
            mock.patch.object(run, "discover_process_endpoints",
                              return_value=[run.Endpoint(
                                  "127.0.0.1", 30300, "Realm.OuterIpOuterPort"
                              )]),
            mock.patch.object(run, "check_udp_endpoints"),
            mock.patch.object(run, "_create_environment"),
            mock.patch.object(run, "_run_command", side_effect=[0, 0]),
            mock.patch.object(run, "validate_server_lifecycle_events", return_value=42),
            mock.patch.object(run, "validate_nunit_report"),
            mock.patch.object(run, "validate_run_evidence",
                              side_effect=run.RunnerError("environment proof missing")),
        )
        with patches[0], patches[1], patches[2], patches[3], patches[4], \
                patches[5], patches[6], patches[7], patches[8]:
            self.assertEqual(run.run_e2e("Debug"), 1)

        output_directory = next(results_root.iterdir())
        runner_log = (output_directory / "runner.log").read_text()
        self.assertIn("evidence_validation_error=environment proof missing", runner_log)
        self.assertIn("evidence_validation_exit_code=1", runner_log)

    def test_rejects_stale_report_and_link_to_previous_run(self):
        report = self.write_report([("Valid", "Passed")])
        os.utime(report, ns=(0, 0))
        with self.assertRaisesRegex(run.RunnerError, "stale"):
            run.validate_nunit_report(report, {"Valid"}, test_started_ns=1)
        # A copied old report with a fresh file timestamp is still old evidence.
        os.utime(report)
        with self.assertRaisesRegex(run.RunnerError, "stale test run"):
            run.validate_nunit_report(report, {"Valid"}, test_started_ns=10**9)
        link = self.directory / "previous-run.xml"
        link.symlink_to(report)
        with self.assertRaisesRegex(run.RunnerError, "symbolic link"):
            run.validate_nunit_report(link, {"Valid"}, test_started_ns=0)

    @unittest.skipIf(os.name == "nt", "POSIX process-group signal semantics")
    def test_cancellation_and_timeout_stop_owned_children(self):
        for error, exit_code, diagnostic in (
            (KeyboardInterrupt(), 130, "interrupted"),
            (subprocess.TimeoutExpired(["dotnet", "test"], 300), 1, "timed out"),
        ):
            process = mock.Mock(pid=42, **{"wait.side_effect": [error, 0, 0]})
            with self.subTest(error=error), mock.patch.object(run.os, "name", "posix"), \
                    mock.patch.object(run.subprocess, "Popen", return_value=process), \
                    mock.patch.object(run.os, "killpg") as killpg, \
                    mock.patch.object(run, "run_e2e", side_effect=lambda *args, **kwargs: run._run_command(
                        ["dotnet", "test"], self.directory, "dotnet_test", {}, timeout=300
                    )), mock.patch.object(run.sys, "stderr"):
                self.assertEqual(run.main([]), exit_code)
                self.assertEqual(killpg.call_args_list,
                                 [mock.call(42, run.signal.SIGTERM), mock.call(42, run.signal.SIGKILL)])
                self.assertIn(diagnostic, (self.directory / "runner.log").read_text())

    @unittest.skipIf(os.name == "nt", "POSIX process-group signal semantics")
    def test_cleanup_kills_descendants_after_leader_exits_early(self):
        process = mock.Mock(pid=42, poll=mock.Mock(return_value=1))
        with mock.patch.object(run.os, "name", "posix"), mock.patch.object(run.os, "killpg") as killpg:
            run._stop_process_tree(process)
        self.assertEqual(killpg.call_args_list,
                         [mock.call(42, run.signal.SIGTERM), mock.call(42, run.signal.SIGKILL)])

    def test_windows_cancellation_and_timeout_stop_owned_children(self):
        for error, exit_code, diagnostic in (
            (KeyboardInterrupt(), 130, "interrupted"),
            (subprocess.TimeoutExpired(["dotnet", "test"], 300), 1, "timed out"),
        ):
            process = mock.Mock(pid=42, **{"wait.side_effect": [error, 0]})
            with self.subTest(error=error), mock.patch.object(run.os, "name", "nt"), \
                    mock.patch.object(run.subprocess, "Popen", return_value=process), \
                    mock.patch.object(run.subprocess, "run") as taskkill, \
                    mock.patch.object(run, "run_e2e", side_effect=lambda *args, **kwargs: run._run_command(
                        ["dotnet", "test"], self.directory, "dotnet_test", {}, timeout=300
                    )), mock.patch.object(run.sys, "stderr"):
                self.assertEqual(run.main([]), exit_code)
                self.assertEqual(taskkill.call_args_list, [mock.call(
                    ["taskkill", "/PID", "42", "/T", "/F"],
                    capture_output=True, text=True, check=False, timeout=15)])
                self.assertIn(diagnostic, (self.directory / "runner.log").read_text())

    def test_windows_cleanup_targets_only_owned_pid_tree_after_leader_exits(self):
        process = mock.Mock(pid=42, poll=mock.Mock(return_value=1))
        with mock.patch.object(run.os, "name", "nt"), \
                mock.patch.object(run.subprocess, "run") as taskkill:
            run._stop_process_tree(process)
        self.assertEqual(taskkill.call_args_list, [mock.call(
            ["taskkill", "/PID", "42", "/T", "/F"],
            capture_output=True, text=True, check=False, timeout=15)])
        process.wait.assert_called_once_with(timeout=run.PROCESS_CLEANUP_TIMEOUT_SECONDS)

    def test_windows_cleanup_falls_back_to_kill_when_wait_times_out(self):
        process = mock.Mock(pid=42, **{"wait.side_effect": [
            subprocess.TimeoutExpired(["taskkill"], 10), 0]})
        with mock.patch.object(run.os, "name", "nt"), \
                mock.patch.object(run.subprocess, "run") as taskkill:
            run._stop_process_tree(process)
        taskkill.assert_called_once()
        process.kill.assert_called_once_with()
        self.assertEqual(process.wait.call_args_list, [
            mock.call(timeout=run.PROCESS_CLEANUP_TIMEOUT_SECONDS),
            mock.call(timeout=run.PROCESS_FORCE_KILL_WAIT_SECONDS)])


if __name__ == "__main__":
    unittest.main()
