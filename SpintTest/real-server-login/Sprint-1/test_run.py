import importlib.util
import io
from pathlib import Path
import queue
import socket
import subprocess
import tempfile
import unittest
from unittest import mock


SCRIPT = Path(__file__).resolve().parent / "run.py"
SPEC = importlib.util.spec_from_file_location("sprint1_real_login", SCRIPT)
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class Sprint1RealLoginTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.output = Path(self.directory.name)

    def test_server_ready_precedes_unity(self):
        server = mock.Mock()
        server.poll.return_value = None
        server.stdout = iter(["Server Init Success\n"])
        server.pid = 1234
        build = subprocess.CompletedProcess([], 0)
        with mock.patch.object(runner, "check_udp_ports"), \
                mock.patch.object(runner, "check_license"), \
                mock.patch.object(runner, "check_editor"), \
                mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner.subprocess, "run", return_value=build), \
                mock.patch.object(runner, "wait_for_server_ready", return_value=True) as ready, \
                mock.patch.object(runner, "run_unity_test", return_value=0) as unity:
            result = runner.run_sprint1(Path("/Unity"), self.output)

        self.assertEqual(0, result)
        ready.assert_called_once_with(server)
        unity.assert_has_calls([
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.NoInjectionKeepsProductionHandlers", server),
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.InjectionRegistersProbeAndPreservesProductionHandlers", server),
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.ProviderIsNotCalledAfterUnsubscription", server),
            mock.call(Path("/Unity"), self.output, "RealServerInjectionTests.ObservationRejectsMissingDuplicateOrWrongScene", server),
            mock.call(Path("/Unity"), self.output, "RealServerLoginTests.RealLoginSucceeds", server),
        ])

    def test_server_failure_stops_before_unity(self):
        server = mock.Mock()
        server.pid = 1234
        build = subprocess.CompletedProcess([], 0)
        with mock.patch.object(runner, "check_udp_ports"), \
                mock.patch.object(runner, "check_license"), \
                mock.patch.object(runner, "check_editor"), \
                mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner.subprocess, "run", return_value=build), \
                mock.patch.object(runner, "wait_for_server_ready", return_value=False), \
                mock.patch.object(runner, "run_unity_test") as unity:
            result = runner.run_sprint1(Path("/Unity"), self.output)

        self.assertNotEqual(0, result)
        unity.assert_not_called()

    def test_only_owned_server_is_terminated(self):
        owned = mock.Mock()
        owned.pid = 4321
        owned.poll.return_value = None
        foreign = mock.Mock()
        foreign.pid = 9876

        runner.cleanup_process(owned)

        owned.terminate.assert_called_once_with()
        owned.wait.assert_called_once()
        foreign.terminate.assert_not_called()

    def test_server_exit_at_editor_exit_is_reported_as_server_failure(self):
        server = mock.Mock(pid=1234, returncode=7)
        server.poll.return_value = 7
        editor = mock.Mock(returncode=0)
        editor.poll.return_value = 0
        test_name = "RealServerLoginTests.RealLoginSucceeds"
        report = self.output / f"{test_name}.xml"
        def start_editor(*args, **kwargs):
            report.write_text(
                '<test-run result="Passed"><test-case fullname="'
                + test_name + '" result="Passed"/></test-run>',
                encoding="utf-8",
            )
            return editor

        with mock.patch.object(runner.subprocess, "Popen", side_effect=start_editor), \
                mock.patch("sys.stderr", new_callable=io.StringIO) as errors:
            result = runner.run_unity_test(Path("/Unity"), self.output, test_name, server)

        self.assertNotEqual(0, result)
        self.assertIn("Server", errors.getvalue())
        self.assertIn("1234", errors.getvalue())
        self.assertIn("7", errors.getvalue())

    def test_cleanup_reaps_unresponsive_owned_server(self):
        server = mock.Mock(pid=1234)
        server.poll.return_value = None
        server.wait.side_effect = [subprocess.TimeoutExpired("server", 10), 0]

        runner.cleanup_process(server)

        server.terminate.assert_called_once_with()
        server.kill.assert_called_once_with()
        self.assertEqual(2, server.wait.call_count)

    def test_report_rejects_inconsistent_summary(self):
        report = self.output / "report.xml"
        report.write_text(
            '<test-run result="Passed" total="2" passed="1" failed="0" skipped="1" '
            'inconclusive="0"><test-case fullname="Required" result="Passed"/></test-run>',
            encoding="utf-8",
        )
        with self.assertRaises(RuntimeError):
            runner.validate_unity_report(report, "Required")

    def test_preflight_reports_missing_scene_resources(self):
        required = (
            "Unity/Assets/Res/UI/UILogin.prefab",
            "Unity/Assets/Res/UI/UIMapSelect.prefab",
            "ServerRes/Configs/tbserverprocess.json",
            "ServerRes/Configs/tbserverscene.json",
        )
        for name in required:
            path = self.output / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.touch()
        with mock.patch.object(runner, "ROOT", self.output):
            with self.assertRaisesRegex(RuntimeError, "DemoScene"):
                runner.preflight(Path("/Unity"))

    def test_preflight_rejects_occupied_udp_port_without_disturbing_owner(self):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as owner:
            owner.bind(("127.0.0.1", 0))
            port = owner.getsockname()[1]
            with self.assertRaisesRegex(RuntimeError, str(port)):
                runner.check_udp_ports("127.0.0.1", [port])
            self.assertEqual(port, owner.getsockname()[1])

    def test_preflight_checks_configured_server_ports_before_build(self):
        with mock.patch.object(runner, "check_udp_ports", side_effect=RuntimeError("port occupied")) as check:
            with self.assertRaisesRegex(RuntimeError, "port occupied"):
                runner.preflight(Path("/Unity"))
        check.assert_called()

    def test_preflight_rejects_mismatched_editor_version(self):
        wrong_version = subprocess.CompletedProcess([], 0, stdout="2022.3.0f1\n", stderr="")
        with mock.patch.object(runner.subprocess, "run", return_value=wrong_version):
            with self.assertRaisesRegex(RuntimeError, "version"):
                runner.check_editor(Path("/Unity"))

    def test_preflight_rejects_editor_using_project(self):
        version = subprocess.CompletedProcess([], 0, stdout="6000.3.6f1\n", stderr="")
        running = subprocess.CompletedProcess(
            [], 0, stdout='{"success": true, "data": {"partial": false, '
            f'"instances": [{{"projectPath": "{runner.UNITY_PROJECT}"}}]}}}}', stderr=""
        )
        with mock.patch.object(runner.subprocess, "run", side_effect=[version, running]):
            with self.assertRaisesRegex(RuntimeError, "already open"):
                runner.check_editor(Path("/Unity"))

    def test_preflight_rejects_incomplete_editor_responses(self):
        version = subprocess.CompletedProcess([], 0, stdout="6000.3.6f1\n", stderr="")
        for response in ('{"success": true}', '{"success": true, "data": {}}',
                         '{"success": true, "data": {"partial": false, "instances": [{}]}}',
                         '{"success": true, "data": {"partial": false, "instances": [{"projectPath": ""}]}}'):
            running = subprocess.CompletedProcess([], 0, stdout=response, stderr="")
            with self.subTest(response=response), \
                    mock.patch.object(runner.subprocess, "run", side_effect=[version, running]):
                with self.assertRaisesRegex(RuntimeError, "running Unity Editors"):
                    runner.check_editor(Path("/Unity"))

    def test_resource_mode_parsing(self):
        settings = self.output / "BootSetting.asset"
        for content in ("  PlayMode: 0\n  TestABInEditor: 1\n",
                        "    PlayMode : 0  \n    TestABInEditor: 1\n",
                        "  PlayMode: 1\n  TestABInEditor: 0\n"):
            with self.subTest(content=content):
                settings.write_text(content, encoding="utf-8")
                runner.check_resource_mode(settings)
        for content in ("  PlayMode: 1\n  TestABInEditor: 1\n",
                        "  PlayMode: 0\n", "  PlayMode: 0\n  PlayMode: 1\n  TestABInEditor: 1\n"):
            with self.subTest(content=content):
                settings.write_text(content, encoding="utf-8")
                with self.assertRaisesRegex(RuntimeError, "BootSetting"):
                    runner.check_resource_mode(settings)

    def test_readiness_deadline_does_not_pass_negative_queue_timeout(self):
        server = mock.Mock(pid=1234, stdout=io.StringIO(""))
        server.poll.return_value = None
        server.output_directory = self.output
        with mock.patch.object(runner.time, "monotonic", side_effect=[0, 59, 61, 61]), \
                mock.patch.object(runner.threading, "Thread"), \
                mock.patch.object(runner.queue.Queue, "get", side_effect=queue.Empty) as get:
            self.assertFalse(runner.wait_for_server_ready(server))
        get.assert_called_once_with(timeout=0)

    def test_cleanup_reader_timeout_keeps_original_exception(self):
        server = mock.Mock(pid=1234)
        server.poll.return_value = None
        server.output_thread = mock.Mock()
        server.output_thread.is_alive.return_value = True
        with mock.patch.object(runner, "preflight"), \
                mock.patch.object(runner.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)), \
                mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner, "wait_for_server_ready", side_effect=RuntimeError("original failure")):
            with self.assertRaisesRegex(RuntimeError, "original failure") as failure:
                runner.run_sprint1(Path("/Unity"), self.output)
        self.assertIn("output reader did not finish", str(failure.exception))

    def test_preflight_rejects_inactive_unity_license(self):
        response = subprocess.CompletedProcess(
            [], 0, stdout='{"success": true, "data": {"active": false}}', stderr=""
        )
        with mock.patch.object(runner.subprocess, "run", return_value=response):
            with self.assertRaisesRegex(RuntimeError, "license"):
                runner.check_license()

    def test_existing_output_directory_is_not_overwritten(self):
        editor = self.output / "editor"
        editor.touch()
        existing = self.output / "results"
        existing.mkdir()
        log = existing / "server.log"
        log.write_text("previous run", encoding="utf-8")
        with mock.patch("sys.argv", ["run.py", "--editor", str(editor), "--output", str(existing)]), \
                mock.patch.object(runner, "run_sprint1") as run:
            with self.assertRaises(RuntimeError):
                runner.main()
        run.assert_not_called()
        self.assertEqual("previous run", log.read_text(encoding="utf-8"))

    def test_interrupted_unity_run_cleans_owned_editor(self):
        editor = mock.Mock(pid=1234)
        editor.poll.side_effect = [KeyboardInterrupt(), None]
        with mock.patch.object(runner.subprocess, "Popen", return_value=editor):
            with self.assertRaises(KeyboardInterrupt):
                runner.run_unity_test(Path("/Unity"), self.output, "Required")
        editor.terminate.assert_called_once_with()
        editor.wait.assert_called_once()

    def test_readiness_ignores_existing_server_log(self):
        server = mock.Mock(pid=1234, stdout=io.StringIO(""))
        server.poll.return_value = None
        server.output_directory = self.output
        (self.output / "server.log").write_text("Server Init Success\n", encoding="utf-8")
        self.assertFalse(runner.wait_for_server_ready(server))
        server.output_thread.join()

    def test_server_log_failure_is_reported_to_runner(self):
        server = mock.Mock(pid=1234, stdout=io.StringIO("ready\n"))
        server.poll.return_value = None
        log = mock.Mock()
        log.write.side_effect = OSError("disk full")
        lines = queue.Queue()
        runner.read_server_output(server, log, lines)
        self.assertIsNone(lines.get_nowait())
        with mock.patch("sys.stderr", new_callable=io.StringIO) as errors:
            self.assertTrue(runner.server_exited(server, "login", self.output))
        self.assertIn("disk full", errors.getvalue())

    def test_server_exit_during_unity_stops_owned_editor(self):
        server = mock.Mock(pid=1234, returncode=7)
        server.poll.return_value = 7
        editor = mock.Mock(pid=4321)
        editor.poll.return_value = None
        with mock.patch.object(runner.subprocess, "Popen", return_value=editor), \
                mock.patch("sys.stderr", new_callable=io.StringIO) as errors:
            result = runner.run_unity_test(Path("/Unity"), self.output, "Required", server)
        self.assertNotEqual(0, result)
        editor.terminate.assert_called_once_with()
        editor.wait.assert_called_once()
        self.assertIn("Server unexpected exit", errors.getvalue())
        self.assertIn("1234", errors.getvalue())
        self.assertIn("7", errors.getvalue())

    def test_server_exit_during_editor_preflight_stops_before_unity(self):
        server = mock.Mock(pid=1234, returncode=7)
        server.poll.side_effect = [None, 7, 7]
        with mock.patch.object(runner, "preflight"), \
                mock.patch.object(runner, "check_editor"), \
                mock.patch.object(runner.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)), \
                mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner, "wait_for_server_ready", return_value=True), \
                mock.patch.object(runner, "run_unity_test") as unity:
            self.assertNotEqual(0, runner.run_sprint1(Path("/Unity"), self.output))
        unity.assert_not_called()

    def test_failed_unity_stage_stops_sequence(self):
        server = mock.Mock(pid=1234)
        server.poll.return_value = None
        with mock.patch.object(runner, "preflight"), \
                mock.patch.object(runner, "check_editor"), \
                mock.patch.object(runner.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)), \
                mock.patch.object(runner, "start_server", return_value=server), \
                mock.patch.object(runner, "wait_for_server_ready", return_value=True), \
                mock.patch.object(runner, "run_unity_test", return_value=1) as unity:
            self.assertNotEqual(0, runner.run_sprint1(Path("/Unity"), self.output))
        self.assertEqual(1, unity.call_count)
        server.terminate.assert_called_once_with()

    def test_failed_build_stops_before_server_and_unity(self):
        with mock.patch.object(runner, "preflight"), \
                mock.patch.object(runner.subprocess, "run", return_value=subprocess.CompletedProcess([], 5)), \
                mock.patch.object(runner, "start_server") as server, \
                mock.patch.object(runner, "run_unity_test") as unity:
            self.assertEqual(5, runner.run_sprint1(Path("/Unity"), self.output))
        server.assert_not_called()
        unity.assert_not_called()
        self.assertTrue((self.output / "build.log").is_file())

    def test_server_launch_failure_reports_diagnostics_without_unity(self):
        editor = self.output / "editor"
        editor.touch()
        output = self.output / "run"
        with mock.patch("sys.argv", ["run.py", "--editor", str(editor), "--output", str(output)]), \
                mock.patch.object(runner, "preflight"), \
                mock.patch.object(runner.subprocess, "run", return_value=subprocess.CompletedProcess([], 0)), \
                mock.patch.object(runner, "start_server", side_effect=OSError("launch failed")), \
                mock.patch.object(runner, "run_unity_test") as unity:
            self.assertEqual(1, runner.main())
        unity.assert_not_called()
        self.assertIn("launch failed", (output / "runner.log").read_text(encoding="utf-8"))
        self.assertTrue((output / "build.log").is_file())

    def test_missing_unity_report_is_diagnosed(self):
        editor = mock.Mock(returncode=0)
        editor.poll.return_value = 0
        with mock.patch.object(runner.subprocess, "Popen", return_value=editor), \
                mock.patch("sys.stderr", new_callable=io.StringIO) as errors:
            self.assertNotEqual(0, runner.run_unity_test(Path("/Unity"), self.output, "Required"))
        self.assertIn("report", errors.getvalue().lower())

    def test_passing_report_without_editor_log_is_failure(self):
        test_name = "Required"
        editor = mock.Mock(returncode=0)
        editor.poll.return_value = 0

        def start_editor(*args, **kwargs):
            (self.output / f"{test_name}.xml").write_text(
                '<test-run result="Passed" testcasecount="1" total="1" passed="1" '
                'failed="0" skipped="0" inconclusive="0">'
                '<test-case fullname="Required" result="Passed"/></test-run>',
                encoding="utf-8",
            )
            return editor

        with mock.patch.object(runner.subprocess, "Popen", side_effect=start_editor), \
                mock.patch("sys.stderr", new_callable=io.StringIO) as errors:
            self.assertNotEqual(0, runner.run_unity_test(Path("/Unity"), self.output, test_name))
        self.assertIn("log", errors.getvalue().lower())

    def test_report_rejects_missing_skipped_duplicate_and_extra_cases(self):
        report = self.output / "report.xml"
        header = ('<test-run result="Passed" testcasecount="1" total="1" passed="1" '
                  'failed="0" skipped="0" inconclusive="0">')
        cases = {
            "missing": "",
            "skipped": '<test-case fullname="Required" result="Skipped"/>',
            "duplicate": '<test-case fullname="Required" result="Passed"/>' * 2,
            "extra": ('<test-case fullname="Required" result="Passed"/>'
                      '<test-case fullname="Other" result="Passed"/>'),
        }
        for description, body in cases.items():
            with self.subTest(description=description):
                report.write_text(header + body + "</test-run>", encoding="utf-8")
                with self.assertRaises(RuntimeError):
                    runner.validate_unity_report(report, "Required")


if __name__ == "__main__":
    unittest.main()
