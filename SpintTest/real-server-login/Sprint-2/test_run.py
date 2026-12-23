import hashlib
import io
import json
from pathlib import Path
import queue
import re
import select
import tempfile
import time
import unittest
from unittest import mock
import xml.etree.ElementTree as ET

import run


def create_resource_fixture(root, omitted_resources):
    for relative_path in run.REQUIRED_RESOURCE_PATHS:
        if relative_path in omitted_resources:
            continue
        path = root / relative_path
        path.parent.mkdir(parents=True, exist_ok=True)
        if relative_path == "Unity/Assets/Resources/BootSetting.asset":
            path.write_text("TestABInEditor: 1\nPlayMode: 0\n", encoding="utf-8")
        else:
            path.write_bytes(b"resource")


def write_unity_mathematics_lock(root, version):
    lock_path = root / "Unity/Packages/packages-lock.json"
    lock_path.parent.mkdir(parents=True, exist_ok=True)
    lock_path.write_text(
        json.dumps({"dependencies": {"com.unity.mathematics": {"version": version}}}),
        encoding="utf-8",
    )


class ResourceFingerprintTests(unittest.TestCase):
    def test_records_sha256_for_each_relative_resource_path(self):
        relative_paths = (
            "Unity/Assets/Scenes/Init.unity",
            "ServerRes/Configs/tbserverprocess.json",
        )
        contents = {
            relative_paths[0]: b"production-init-scene",
            relative_paths[1]: b"server-process-config",
        }

        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            for relative_path, content in contents.items():
                path = root / relative_path
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(content)

            fingerprints = run.collect_resource_fingerprints(root, relative_paths)

        self.assertEqual(
            fingerprints,
            {
                relative_path: hashlib.sha256(content).hexdigest()
                for relative_path, content in contents.items()
            },
        )

    def test_requires_an_explicit_confirmation_for_unverified_compatibility(self):
        with self.assertRaisesRegex(RuntimeError, "--confirm-resource-compatibility"):
            run.confirm_resource_compatibility(False, is_tty=False)

    def test_accepts_the_exact_interactive_confirmation_and_records_its_source(self):
        stream = io.StringIO("confirm-unverified-resource-compatibility\n")
        with mock.patch.object(select, "select", return_value=([stream], [], [])) as wait:
            source = run.confirm_resource_compatibility(
                False, is_tty=True, input_stream=stream, output_stream=io.StringIO()
            )

        self.assertEqual(source, "interactive-stdin")
        wait.assert_called_once_with([stream], [], [], 60)

    def test_non_interactive_flag_records_confirmation_source(self):
        source = run.confirm_resource_compatibility(True, is_tty=False)

        self.assertEqual(source, "cli-flag")

    def test_rejects_wrong_token_and_expired_confirmation_prompt(self):
        stream = io.StringIO("yes\n")
        with mock.patch.object(select, "select", return_value=([stream], [], [])):
            with self.assertRaisesRegex(RuntimeError, "confirmation token"):
                run.confirm_resource_compatibility(
                    False, is_tty=True, input_stream=stream, output_stream=io.StringIO()
                )

        with mock.patch.object(select, "select", return_value=([], [], [])):
            with self.assertRaisesRegex(RuntimeError, "timed out"):
                run.confirm_resource_compatibility(
                    False, is_tty=True, input_stream=stream, output_stream=io.StringIO()
                )

    def test_environment_record_marks_resource_compatibility_unverified(self):
        fingerprints = {"Unity/Assets/Scenes/Init.unity": "abc123"}
        with tempfile.TemporaryDirectory() as temporary_directory:
            path = Path(temporary_directory) / "environment.json"
            run.write_environment_record(
                path, fingerprints, "cli-flag", "6000.3.6f1", "abcdeff"
            )
            record = json.loads(path.read_text(encoding="utf-8"))

        self.assertEqual(record["compatibility"], "unverified")
        self.assertEqual(record["confirmation_source"], "cli-flag")
        self.assertEqual(record["resource_hash_algorithm"], "sha256")
        self.assertEqual(record["resources"], fingerprints)
        self.assertEqual(record["unity_editor"], "6000.3.6f1")
        self.assertEqual(record["server_revision"], "abcdeff")
        self.assertEqual(record["server_build_artifacts"], {})

    def test_preflight_names_missing_production_and_server_resources(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            with self.assertRaisesRegex(RuntimeError, "Init.unity"):
                run.preflight_resources(temporary_directory)

    def test_preflight_requires_production_hot_update_and_aot_dlls(self):
        assembly_resources = (
            "Unity/Assets/Res/Code/Bliss.Model.dll.bytes",
            "Unity/Assets/Res/Code/Bliss.Logic.dll.bytes",
            "Unity/Assets/Res/Code/Bliss.ViewModel.dll.bytes",
            "Unity/Assets/Res/Code/Bliss.ViewLogic.dll.bytes",
            "Unity/Assets/Res/AotCode/System.dll.bytes",
            "Unity/Assets/Res/AotCode/System.Core.dll.bytes",
            "Unity/Assets/Res/AotCode/mscorlib.dll.bytes",
            "Unity/Assets/Res/AotCode/System.Runtime.CompilerServices.Unsafe.dll.bytes",
            "Unity/Assets/Res/AotCode/MemoryPack.dll.bytes",
            "Unity/Assets/Res/AotCode/Bliss.Unity.dll.bytes",
            "Unity/Assets/Res/AotCode/Bliss.Base.dll.bytes",
            "Unity/Assets/Res/AotCode/Bliss.Core.dll.bytes",
            "Unity/Assets/Res/AotCode/Bliss.ThirdParty.dll.bytes",
        )
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            create_resource_fixture(root, assembly_resources)

            with self.assertRaises(RuntimeError) as error:
                run.preflight_resources(root)

        for relative_path in assembly_resources:
            self.assertIn(relative_path, str(error.exception))

    def test_preflight_requires_all_client_and_server_configuration_tables(self):
        configuration_resources = (
            "Unity/Assets/Res/Configs/tbbulletconfig.json",
            "Unity/Assets/Res/Configs/tblevelconfig.json",
            "Unity/Assets/Res/Configs/tbmoverconfig.json",
            "Unity/Assets/Res/Configs/tbunitconfig.json",
            "ServerRes/Configs/tbserverzone.json",
            "ServerRes/Configs/tbunitconfig.json",
            "ServerRes/Configs/tblevelconfig.json",
            "ServerRes/Configs/tbbulletconfig.json",
            "ServerRes/Configs/tbmoverconfig.json",
        )
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            create_resource_fixture(root, configuration_resources)

            with self.assertRaises(RuntimeError) as error:
                run.preflight_resources(root)

        for relative_path in configuration_resources:
            self.assertIn(relative_path, str(error.exception))

    def test_rejects_non_macos_or_non_apple_silicon_host(self):
        with mock.patch.object(run.platform, "system", return_value="Linux"), \
                mock.patch.object(run.platform, "machine", return_value="aarch64"):
            with self.assertRaisesRegex(RuntimeError, "macOS Apple Silicon"):
                run.check_host_platform()

    def test_refuses_to_run_against_an_already_open_unity_project(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            project = root / "Unity"
            settings = project / "ProjectSettings"
            settings.mkdir(parents=True)
            (settings / "ProjectVersion.txt").write_text(
                "m_EditorVersion: 6000.3.6f1\n", encoding="utf-8"
            )
            editor = root / "UnityEditor"
            editor.touch()
            responses = [
                mock.Mock(returncode=0, stdout="6000.3.6f1\n", stderr=""),
                mock.Mock(
                    returncode=0,
                    stdout=json.dumps({
                        "success": True,
                        "data": {"partial": False, "instances": [{"projectPath": str(project)}]},
                    }),
                    stderr="",
                ),
            ]
            with mock.patch.object(run.subprocess, "run", side_effect=responses):
                with self.assertRaisesRegex(RuntimeError, "already open"):
                    run.check_unity_environment(editor, root)

class ServerReadinessTests(unittest.TestCase):
    def test_hashes_server_entry_assembly_and_runtime_manifests(self):
        files = {
            "App.dll": b"app",
            "App.deps.json": b"dependencies",
            "App.runtimeconfig.json": b"runtime",
            "Bliss.Server.dll": b"server",
            "not-runtime.txt": b"ignored",
        }
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            bin_directory = root / "Bin"
            bin_directory.mkdir()
            for name, content in files.items():
                (bin_directory / name).write_bytes(content)

            fingerprints = run.collect_server_build_fingerprints(root)

        self.assertEqual(
            fingerprints,
            {
                f"Bin/{name}": hashlib.sha256(files[name]).hexdigest()
                for name in files
                if name != "not-runtime.txt"
            },
        )

    def test_requires_readiness_output_from_a_live_server_process(self):
        process = mock.Mock(pid=1234)
        process.poll.return_value = None
        output = queue.Queue()
        output.put("Server Init Success\n")

        self.assertTrue(run.wait_for_server_ready(process, output, timeout_seconds=1))

    def test_fails_when_server_exits_before_readiness(self):
        process = mock.Mock(pid=1234)
        process.poll.return_value = 17

        with self.assertRaisesRegex(RuntimeError, "exited before readiness"):
            run.wait_for_server_ready(process, queue.Queue(), timeout_seconds=1)

    def test_fails_when_readiness_deadline_expires(self):
        process = mock.Mock(pid=1234)
        process.poll.return_value = None

        with self.assertRaisesRegex(RuntimeError, "readiness timed out"):
            run.wait_for_server_ready(process, queue.Queue(), timeout_seconds=0)

    def test_starts_process_one_in_the_server_bin_directory(self):
        process = mock.Mock(pid=1234, stdout=io.StringIO(""))
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            (root / "Bin").mkdir()
            log_path = root / "server.log"
            with mock.patch.object(run.subprocess, "Popen", return_value=process) as popen, \
                    mock.patch.object(run.threading, "Thread") as thread:
                running_server = run.start_server(root, log_path)

        self.assertIs(running_server.process, process)
        popen.assert_called_once_with(
            ["dotnet", "App.dll", "--Process", "1"],
            cwd=root / "Bin",
            stdout=run.subprocess.PIPE,
            stderr=run.subprocess.STDOUT,
            text=True,
            start_new_session=True,
        )
        thread.assert_called_once()

    def test_terminates_only_the_owned_server_process_group(self):
        process = mock.Mock(pid=1234)
        process.wait.return_value = 0
        with mock.patch.object(run.os, "name", "posix"), \
                mock.patch.object(run.os, "killpg") as kill_process_group:
            run.stop_server(process)

        kill_process_group.assert_called_once_with(1234, run.signal.SIGTERM)
        process.wait.assert_called_once()

    def test_build_uses_the_imported_unity_mathematics_package(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            package = root / "Unity/Library/PackageCache/com.unity.mathematics@1.2.3"
            package.mkdir(parents=True)
            write_unity_mathematics_lock(root, "1.2.3")
            (root / "Server").mkdir()
            (root / "Server/Server.sln").touch()
            log_path = root / "results/server-build.log"
            server_runner = mock.Mock()
            server_runner._unity_mathematics_package.return_value = (package, "1.2.3")
            with mock.patch.object(
                    run.subprocess, "run", return_value=mock.Mock(returncode=0)) as build:
                version = run.build_server(
                    root, log_path, timeout_seconds=5, server_runner=server_runner,
                    editor=Path("/UnityEditor")
                )

        self.assertEqual(version, "1.2.3")
        command = build.call_args.args[0]
        self.assertEqual(command[0], "dotnet")
        self.assertIn(f"-p:UnityMathematicsPackagePath={package}", command)
        self.assertEqual(build.call_args.kwargs["cwd"], root)

    def test_build_imports_unity_mathematics_when_cache_is_missing(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            package = root / "Unity/Library/PackageCache/com.unity.mathematics@1.2.3"
            write_unity_mathematics_lock(root, "1.2.3")
            (root / "Server").mkdir()
            (root / "Server/Server.sln").touch()
            server_runner = mock.Mock()
            server_runner._unity_mathematics_package.return_value = (package, "1.2.3")

            def import_package(command, **kwargs):
                if command[0] == "unity":
                    package.mkdir(parents=True)
                return mock.Mock(returncode=0)

            with mock.patch.object(
                    run.subprocess, "run", side_effect=import_package) as run_command:
                version = run.build_server(
                    root, root / "results/server-build.log", timeout_seconds=5,
                    server_runner=server_runner, editor=Path("/UnityEditor")
                )
                self.assertTrue((root / "LocalArtifacts/unity").is_dir())

        self.assertEqual(version, "1.2.3")
        self.assertEqual(run_command.call_count, 2)
        import_command = run_command.call_args_list[0].args[0]
        self.assertEqual(
            import_command,
            [
                "unity",
                "run",
                str(root / "Unity"),
                "--editor-path",
                "/UnityEditor",
                "--timeout",
                "600",
                "--log-file",
                str(root / "LocalArtifacts/unity/import-unity-mathematics.log"),
                "--no-tail",
                "--format",
                "json",
                "--",
                "-nographics",
            ],
        )
        self.assertEqual(run_command.call_args_list[0].kwargs["cwd"], root)
        server_runner._unity_mathematics_package.assert_called_once()

    def test_build_stops_when_unity_mathematics_import_fails(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            (root / "Server").mkdir()
            (root / "Server/Server.sln").touch()
            write_unity_mathematics_lock(root, "1.2.3")
            server_runner = mock.Mock()
            with mock.patch.object(
                    run.subprocess, "run", return_value=mock.Mock(returncode=1)) as run_command:
                with self.assertRaisesRegex(RuntimeError, "Unity Mathematics package import"):
                    run.build_server(
                        root, root / "results/server-build.log", timeout_seconds=5,
                        server_runner=server_runner, editor=Path("/UnityEditor")
                    )

        self.assertEqual(run_command.call_count, 1)
        server_runner._unity_mathematics_package.assert_not_called()

    def test_build_rejects_a_cached_unity_mathematics_version_mismatch(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            package = root / "Unity/Library/PackageCache/com.unity.mathematics@1.2.3"
            package.mkdir(parents=True)
            write_unity_mathematics_lock(root, "1.2.4")
            (root / "Server").mkdir()
            (root / "Server/Server.sln").touch()
            server_runner = mock.Mock()
            server_runner._unity_mathematics_package.return_value = (package, "1.2.3")
            with mock.patch.object(run.subprocess, "run") as build:
                with self.assertRaisesRegex(RuntimeError, "does not match the project lock"):
                    run.build_server(
                        root, root / "results/server-build.log", timeout_seconds=5,
                        server_runner=server_runner, editor=Path("/UnityEditor")
                    )

        build.assert_not_called()


class PlayModeSuiteTests(unittest.TestCase):
    def test_real_server_group_creates_directory_before_acquiring_real_shared_lock(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            protocol_results = root / "ProtocolPlayMode"
            real_results = root / "RealServerLogin"
            protocol_runner = run.load_protocol_runner(run.ROOT)
            protocol_runner.RESULTS = protocol_results
            server_runner = mock.Mock()
            server_runner.discover_process_endpoints.return_value = ()

            self.assertFalse(protocol_results.exists())

            with mock.patch.object(run, "REAL_RESULTS_ROOT", real_results), \
                    mock.patch.object(run, "check_host_platform"), \
                    mock.patch.object(run, "check_unity_environment",
                                      return_value="6000.3.6f1"), \
                    mock.patch.object(run, "load_protocol_runner",
                                      return_value=protocol_runner), \
                    mock.patch.object(run, "preflight_resources", return_value={}), \
                    mock.patch.object(run, "load_server_e2e_runner",
                                      return_value=server_runner), \
                    mock.patch.object(run, "confirm_resource_compatibility",
                                      return_value="cli-flag"), \
                    mock.patch.object(run, "run_real_server_group") as run_server:
                run.main([
                    "--editor", "/UnityEditor",
                    "--group", "real-server",
                    "--confirm-resource-compatibility",
                ])

            self.assertTrue(protocol_results.is_dir())
            self.assertTrue((protocol_results / "run.lock").is_file())
            server_runner.discover_process_endpoints.assert_called_once()
            server_runner.check_udp_endpoints.assert_called_once_with(())
            run_server.assert_called_once()

    def test_runs_protocol_group_independently_under_the_shared_lock(self):
        events = []

        class ProtocolRunner:
            RESULTS = Path(tempfile.gettempdir())

            @staticmethod
            def exclusive_run():
                return mock.MagicMock()

            @staticmethod
            def main(arguments, lock_already_held=False):
                events.append((arguments, lock_already_held))

        run.run_protocol_group(ProtocolRunner, ["--editor", "/Unity"])

        self.assertEqual(events, [(["--editor", "/Unity"], True)])

    def test_runs_protocol_then_real_server_group_under_one_shared_lock(self):
        events = []

        class ProtocolRunner:
            RESULTS = Path(tempfile.gettempdir())

            @staticmethod
            def exclusive_run():
                class Lock:
                    def __enter__(self):
                        events.append("lock-enter")

                    def __exit__(self, exception_type, exception, traceback):
                        events.append("lock-exit")

                return Lock()

            @staticmethod
            def main(arguments, lock_already_held=False):
                events.append(("protocol", arguments, lock_already_held))

        run.run_test_groups(
            ProtocolRunner,
            ["--editor", "/Unity"],
            lambda: events.append("endpoint-preflight"),
            lambda: events.append("real-server"),
        )

        self.assertEqual(
            events,
            [
                "lock-enter",
                ("protocol", ["--editor", "/Unity"], True),
                "endpoint-preflight",
                "real-server",
                "lock-exit",
            ],
        )

    def test_runs_real_server_endpoint_preflight_under_the_shared_lock(self):
        events = []

        with tempfile.TemporaryDirectory() as temporary_directory:
            results = Path(temporary_directory) / "ProtocolPlayMode"

            class ProtocolRunner:
                RESULTS = results

                @staticmethod
                def exclusive_run():
                    class Lock:
                        def __enter__(self):
                            events.append("lock-enter")

                        def __exit__(self, exception_type, exception, traceback):
                            events.append("lock-exit")

                    return Lock()

            run.run_locked_real_server_group(
                ProtocolRunner,
                lambda: events.append("endpoint-preflight"),
                lambda: events.append("real-server"),
            )

            self.assertTrue(results.is_dir())

        self.assertEqual(
            events, ["lock-enter", "endpoint-preflight", "real-server", "lock-exit"]
        )

    def test_rejects_stale_or_incomplete_real_server_nunit_report(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            report = Path(temporary_directory) / "results.xml"
            root = ET.Element(
                "test-run", result="Passed", total="2", passed="2", failed="0",
                skipped="0", inconclusive="0"
            )
            for name in sorted(run.REQUIRED_REAL_TESTS):
                ET.SubElement(root, "test-case", fullname=name, result="Passed")
            ET.ElementTree(root).write(report)
            report_mtime = report.stat().st_mtime_ns

            run.validate_unity_report(report, run.REQUIRED_REAL_TESTS, report_mtime - 1)
            with self.assertRaisesRegex(RuntimeError, "stale"):
                run.validate_unity_report(report, run.REQUIRED_REAL_TESTS, report_mtime + 1)


class RealServerArtifactTests(unittest.TestCase):
    def test_creates_unique_timestamped_run_directories_and_artifact_paths(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            results_root = Path(temporary_directory)
            first = run.create_real_run_artifacts(results_root)
            second = run.create_real_run_artifacts(results_root)

        self.assertNotEqual(first.result_directory, second.result_directory)
        self.assertRegex(first.result_directory.name, r"^\d{8}T\d{6}Z-[0-9a-f]{8}$")
        self.assertEqual(first.results_xml.name, "results.xml")
        self.assertEqual(first.editor_log.name, "editor.log")
        self.assertEqual(first.server_build_log.name, "server-build.log")
        self.assertEqual(first.server_log.name, "server.log")
        self.assertEqual(first.runner_log.name, "runner.log")
        self.assertEqual(first.environment_record.name, "environment.json")

    def test_preflight_failure_writes_not_run_report_and_runner_evidence(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            results_root = Path(temporary_directory) / "RealServerLogin"
            with mock.patch.object(run, "REAL_RESULTS_ROOT", results_root), \
                    mock.patch.object(run, "check_host_platform"), \
                    mock.patch.object(
                        run, "check_unity_environment", return_value="6000.3.6f1"
                    ), \
                    mock.patch.object(run, "load_protocol_runner", return_value=object()), \
                    mock.patch.object(
                        run, "preflight_resources",
                        side_effect=RuntimeError("Missing Bliss.Model.dll.bytes"),
                    ):
                with self.assertRaisesRegex(RuntimeError, "Bliss.Model.dll.bytes"):
                    run.execute(Path("/Unity"), 5, False, "real-server")

            run_directories = list(results_root.iterdir())
            self.assertEqual(len(run_directories), 1)
            report = ET.parse(run_directories[0] / "results.xml").getroot()
            test_cases = report.findall(".//test-case")
            self.assertEqual(
                {test_case.get("fullname") for test_case in test_cases},
                run.REQUIRED_REAL_TESTS,
            )
            for test_case in test_cases:
                self.assertEqual(test_case.get("result"), "Skipped")
                self.assertEqual(test_case.get("label"), "NotRun")
                self.assertIn("resource preflight", test_case.findtext("reason/message"))

            runner_log = (run_directories[0] / "runner.log").read_text(encoding="utf-8")
            environment = json.loads(
                (run_directories[0] / "environment.json").read_text(encoding="utf-8")
            )
            stage_logs = (
                "editor.log",
                "server-build.log",
                "server.log",
            )
            stage_log_contents = {
                name: (run_directories[0] / name).read_text(encoding="utf-8")
                for name in stage_logs
            }

        self.assertIn("Missing Bliss.Model.dll.bytes", runner_log)
        self.assertEqual(environment["failed_stage"], "resource preflight")
        for log_content in stage_log_contents.values():
            self.assertIn("NotRun: resource preflight", log_content)

    def test_invalid_editor_path_writes_not_run_report_and_stage_evidence(self):
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            settings = root / "Unity/ProjectSettings"
            settings.mkdir(parents=True)
            (settings / "ProjectVersion.txt").write_text(
                "m_EditorVersion: 6000.3.6f1\n", encoding="utf-8"
            )
            results_root = root / "RealServerLogin"
            missing_editor = root / "MissingUnityEditor"
            with mock.patch.object(run, "ROOT", root), \
                    mock.patch.object(run, "REAL_RESULTS_ROOT", results_root), \
                    mock.patch.object(run, "check_host_platform"):
                result = run.main([
                    "--editor", str(missing_editor), "--group", "real-server",
                ])

            self.assertEqual(result, 1)
            run_directory = next(results_root.iterdir())
            report = ET.parse(run_directory / "results.xml").getroot()
            self.assertEqual(
                {case.get("label") for case in report.findall(".//test-case")},
                {"NotRun"},
            )
            environment = json.loads(
                (run_directory / "environment.json").read_text(encoding="utf-8")
            )

        self.assertEqual(environment["failed_stage"], "Unity editor preflight")


if __name__ == "__main__":
    unittest.main()
