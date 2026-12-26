#!/usr/bin/env python3
"""Build and run the Sprint-1 real Server login tracer-bullet."""

import argparse
import contextlib
import json
from pathlib import Path
import queue
import socket
import subprocess
import sys
import tempfile
import threading
import time
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[3]
SERVER_SOLUTION = ROOT / "Server" / "Server.sln"
SERVER_DIRECTORY = ROOT / "Bin"
SERVER_PROGRAM = SERVER_DIRECTORY / "App.dll"
UNITY_PROJECT = ROOT / "Unity"
DEFAULT_EDITOR = "/Applications/Unity/Unity-6000.3.6f1/Unity.app/Contents/MacOS/Unity"
READY_TEXT = "Server Init Success"
READY_TIMEOUT_SECONDS = 60
UNITY_TEST_TIMEOUT_SECONDS = 300
SERVER_CLEANUP_TIMEOUT_SECONDS = 10
PREFLIGHT_TIMEOUT_SECONDS = 30


def start_server(output_directory):
    log_path = output_directory / "server.log"
    log_path.parent.mkdir(parents=True, exist_ok=True)
    server = subprocess.Popen(
        ["dotnet", str(SERVER_PROGRAM), "--Process", "1"],
        cwd=SERVER_DIRECTORY,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    )
    server.output_directory = output_directory
    return server


def wait_for_server_ready(server):
    deadline = time.monotonic() + READY_TIMEOUT_SECONDS
    log_path = getattr(server, "output_directory", None)
    log_file = (log_path / "server.log").open("a", encoding="utf-8") if log_path else None
    lines = queue.Queue()
    thread = threading.Thread(
        target=read_server_output,
        args=(server, log_file, lines),
        daemon=True,
    )
    server.output_thread = thread
    thread.start()
    while time.monotonic() < deadline:
        if server.poll() is not None:
            return False
        remaining = deadline - time.monotonic()
        try:
            line = lines.get(timeout=max(0, min(0.1, remaining)))
        except queue.Empty:
            continue
        if line is None:
            return False
        if READY_TEXT in line:
            return server.poll() is None
    return False


def read_server_output(server, log_file, lines):
    try:
        try:
            if server.stdout is None:
                raise RuntimeError("Server output pipe is unavailable")
            while True:
                line = server.stdout.readline()
                if not line:
                    lines.put(None)
                    return
                if log_file is not None:
                    log_file.write(line)
                    log_file.flush()
                if READY_TEXT in line:
                    lines.put(line)
        finally:
            if log_file is not None:
                log_file.close()
    except (OSError, UnicodeError, RuntimeError) as error:
        server.output_error = error
        lines.put(None)


def validate_unity_report(report, test_filter):
    root = ET.parse(report).getroot()
    if root.tag != "test-run" or root.get("result") != "Passed":
        raise RuntimeError(f"Unity report did not pass: {report}")
    expected_counts = {"testcasecount": "1", "total": "1", "passed": "1",
                       "failed": "0", "skipped": "0", "inconclusive": "0"}
    if any(root.get(name) != value for name, value in expected_counts.items()):
        raise RuntimeError(f"Unity report has inconsistent test counts: {report}")
    cases = root.findall(".//test-case")
    if len(cases) != 1:
        raise RuntimeError(f"Unity report must contain exactly one test case: {report}")
    exact = [case for case in cases if case.get("fullname") == test_filter]
    if len(exact) != 1 or exact[0].get("result") != "Passed":
        raise RuntimeError(f"Unity report missing passed test {test_filter}: {report}")


def server_exited(server, stage, output_directory):
    output_error = server.__dict__.get("output_error")
    if output_error is not None:
        print(f"Server output failed during {stage}: {output_error}; logs: {output_directory}", file=sys.stderr)
        return True
    if server.poll() is None:
        return False
    print(f"Server unexpected exit during {stage}: PID {server.pid}, "
          f"exit code {server.returncode}; logs: {output_directory}", file=sys.stderr)
    return True


def run_unity_test(editor, output_directory, test_filter, server=None):
    report = output_directory / f"{test_filter}.xml"
    log = output_directory / f"{test_filter}.editor.log"
    report.unlink(missing_ok=True)
    log.unlink(missing_ok=True)
    command = [
        str(editor),
        "-batchmode",
        "-projectPath",
        str(UNITY_PROJECT),
        "-runTests",
        "-testPlatform",
        "PlayMode",
        "-testFilter",
        test_filter,
        "-testResults",
        str(report),
        "-logFile",
        str(log),
        "--burst-disable-compilation",
    ]
    process = subprocess.Popen(command)
    deadline = time.monotonic() + UNITY_TEST_TIMEOUT_SECONDS
    try:
        while process.poll() is None:
            if server is not None and server_exited(server, test_filter, output_directory):
                return 1
            if time.monotonic() >= deadline:
                print(f"Unity timed out during {test_filter}; see {log}.", file=sys.stderr)
                return 14
            time.sleep(0.05)
    finally:
        cleanup_process(process)
    if server is not None and server_exited(server, test_filter, output_directory):
        return 1
    if process.returncode != 0:
        print(f"Unity exited with code {process.returncode} during {test_filter}; see {log}.", file=sys.stderr)
        return process.returncode
    if not report.is_file():
        print(f"Unity report missing for {test_filter}: {report}; Editor log: {log}.", file=sys.stderr)
        return 1
    if not log.is_file():
        print(f"Unity Editor log missing for {test_filter}: {log}.", file=sys.stderr)
        return 1
    try:
        validate_unity_report(report, test_filter)
    except (ET.ParseError, RuntimeError, OSError) as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


def cleanup_process(server):
    if server.poll() is None:
        server.terminate()
        try:
            server.wait(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)
        except subprocess.TimeoutExpired:
            print(f"Process {server.pid} did not terminate; killing owned process.", file=sys.stderr)
            server.kill()
            server.wait(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)
    else:
        server.wait(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)


def check_udp_ports(address, ports):
    for port in ports:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
            try:
                probe.bind((address, port))
            except OSError as error:
                raise RuntimeError(f"UDP {address}:{port} is unavailable: {error}") from error


def check_editor(editor):
    version_file = UNITY_PROJECT / "ProjectSettings" / "ProjectVersion.txt"
    expected = next((line.split(":", 1)[1].strip()
                     for line in version_file.read_text(encoding="utf-8").splitlines()
                     if line.startswith("m_EditorVersion:")), None)
    if not expected:
        raise RuntimeError(f"Missing Editor version in {version_file}")
    version = subprocess.run([str(editor), "-version"], capture_output=True, text=True,
                             timeout=PREFLIGHT_TIMEOUT_SECONDS, check=True)
    if version.stdout.strip() != expected:
        raise RuntimeError(f"Editor version mismatch: expected {expected}, got {version.stdout.strip()!r}")
    running = subprocess.run(["unity", "editors", "running", "--format", "json"],
                             capture_output=True, text=True, timeout=PREFLIGHT_TIMEOUT_SECONDS, check=True)
    data = json.loads(running.stdout)
    details = data.get("data") if isinstance(data, dict) else None
    if (not isinstance(details, dict) or data.get("success") is not True
            or details.get("partial") is not False or not isinstance(details.get("instances"), list)
            or any(not isinstance(item, dict) or not isinstance(item.get("projectPath"), str)
                   or not item["projectPath"].strip()
                   for item in details["instances"])):
        raise RuntimeError("Unable to confirm running Unity Editors")
    if any(Path(item["projectPath"]).resolve() == UNITY_PROJECT for item in details["instances"]):
        raise RuntimeError(f"Unity project is already open: {UNITY_PROJECT}")


def check_license():
    result = subprocess.run(["unity", "license", "status", "--format", "json"],
                            capture_output=True, text=True, timeout=PREFLIGHT_TIMEOUT_SECONDS, check=True)
    status = json.loads(result.stdout)
    if not status.get("success") or not status.get("data", {}).get("active"):
        raise RuntimeError("Unity license is not active")


def check_resource_mode(settings_path):
    values = {}
    for line in settings_path.read_text(encoding="utf-8").splitlines():
        key, separator, value = line.strip().partition(":")
        key = key.strip()
        if separator and key in ("PlayMode", "TestABInEditor"):
            if key in values:
                raise RuntimeError(f"Duplicate {key} in BootSetting: {settings_path}")
            values[key] = value.strip()
    if (values.get("TestABInEditor") not in ("0", "1") or not values.get("PlayMode", "").isdigit()
            or (values["TestABInEditor"] != "0" and values["PlayMode"] != "0")):
        raise RuntimeError(f"BootSetting requires EditorSimulateMode resources: {settings_path}")


def preflight(editor):
    required_resources = (
        ROOT / "Unity" / "Assets" / "Res" / "UI" / "UILogin.prefab",
        ROOT / "Unity" / "Assets" / "Res" / "UI" / "UIMapSelect.prefab",
        ROOT / "ServerRes" / "Configs" / "tbserverprocess.json",
        ROOT / "ServerRes" / "Configs" / "tbserverscene.json",
        ROOT / "ServerRes" / "Configs" / "tbservermachine.json",
        ROOT / "ServerRes" / "ScenePhysicals" / "DemoScene.dat",
        ROOT / "ServerRes" / "SceneSettings" / "DemoScene.bytes",
        ROOT / "Unity" / "Assets" / "Scenes" / "Init.unity",
        ROOT / "Unity" / "Assets" / "Resources" / "BootSetting.asset",
    )
    missing = [str(path) for path in required_resources if not path.is_file()]
    if missing:
        raise RuntimeError("Missing real-login resources: " + ", ".join(missing))
    check_resource_mode(ROOT / "Unity" / "Assets" / "Resources" / "BootSetting.asset")
    print("Resource paths exist; resource version compatibility will be checked by the production run.")
    config_directory = ROOT / "ServerRes" / "Configs"
    processes = json.loads((config_directory / "tbserverprocess.json").read_text(encoding="utf-8"))
    machines = json.loads((config_directory / "tbservermachine.json").read_text(encoding="utf-8"))
    scenes = json.loads((config_directory / "tbserverscene.json").read_text(encoding="utf-8"))
    process = next((item for item in processes if item["id"] == 1), None)
    if process is None:
        raise RuntimeError("Server Process 1 configuration is missing")
    machine = next((item for item in machines if item["id"] == process["MachineId"]), None)
    if machine is None:
        raise RuntimeError("Server Process 1 machine configuration is missing")
    process_scenes = [item for item in scenes if item["Process"] == 1]
    if not process_scenes or any(item["RootSchedulingMode"] != 0 for item in process_scenes):
        raise RuntimeError("Server Process 1 requires production MainThread scenes")
    check_udp_ports(machine["InnerIp"], [process["Port"]])
    check_udp_ports(machine["OuterIp"], [item["OuterPort"] for item in process_scenes if item["OuterPort"]])
    check_license()
    check_editor(editor)


def run_sprint1(editor, output_directory):
    preflight(editor)
    with (output_directory / "build.log").open("w", encoding="utf-8") as build_log:
        build = subprocess.run(
            ["dotnet", "build", str(SERVER_SOLUTION), "--configuration", "Debug"],
            cwd=ROOT, stdout=build_log, stderr=subprocess.STDOUT,
        )
    if build.returncode != 0:
        print(f"Server build failed with exit code {build.returncode}; see {output_directory / 'build.log'}.",
              file=sys.stderr)
        return build.returncode

    server = start_server(output_directory)
    print(f"Server PID {server.pid}; log: {output_directory / 'server.log'}")
    try:
        if not wait_for_server_ready(server):
            print(f"Server readiness failed (PID {server.pid}, exit {server.poll()}); "
                  f"Unity was not started; see {output_directory / 'server.log'}.", file=sys.stderr)
            return 1
        test_filters = (
            "RealServerInjectionTests.NoInjectionKeepsProductionHandlers",
            "RealServerInjectionTests.InjectionRegistersProbeAndPreservesProductionHandlers",
            "RealServerInjectionTests.ProviderIsNotCalledAfterUnsubscription",
            "RealServerInjectionTests.ObservationRejectsMissingDuplicateOrWrongScene",
            "RealServerLoginTests.RealLoginSucceeds",
        )
        for test_filter in test_filters:
            if server_exited(server, test_filter, output_directory):
                return 1
            check_editor(editor)
            if server_exited(server, test_filter, output_directory):
                return 1
            print(f"Running {test_filter}", flush=True)
            if run_unity_test(editor, output_directory, test_filter, server) != 0:
                print(f"PlayMode stage {test_filter} failed; see {output_directory}.", file=sys.stderr)
                return 1
        return 0
    finally:
        cleanup_process(server)
        thread = server.__dict__.get("output_thread")
        if thread is not None:
            thread.join(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)
            if thread.is_alive():
                original = sys.exc_info()[1]
                message = f"Server output reader did not finish: PID {server.pid}"
                if original is not None:
                    message += f"; original failure: {original}"
                raise RuntimeError(message) from original
        output_error = server.__dict__.get("output_error")
        if output_error is not None:
            raise RuntimeError(f"Server output logging failed: {output_error}") from output_error


class Tee:
    def __init__(self, stream, log):
        self.stream = stream
        self.log = log

    def write(self, text):
        self.stream.write(text)
        self.log.write(text)
        self.log.flush()

    def flush(self):
        self.stream.flush()
        self.log.flush()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", default=DEFAULT_EDITOR, help="Unity Editor executable")
    parser.add_argument("--output", type=Path, help="New output directory (default: Logs/Sprint1RealLogin)")
    args = parser.parse_args()

    editor = Path(args.editor).expanduser().resolve(strict=True)
    if args.output:
        output = args.output.resolve()
        if output.exists():
            raise RuntimeError(f"Output directory already exists: {output}")
        output.mkdir(parents=True)
    else:
        log_root = ROOT / "Logs" / "Sprint1RealLogin"
        log_root.mkdir(parents=True, exist_ok=True)
        output = Path(tempfile.mkdtemp(prefix=time.strftime("%Y%m%d-%H%M%S-"), dir=log_root))
    print(f"Real-login diagnostics: {output}", flush=True)
    with (output / "runner.log").open("w", encoding="utf-8") as log:
        with contextlib.redirect_stdout(Tee(sys.stdout, log)), contextlib.redirect_stderr(Tee(sys.stderr, log)):
            try:
                result = run_sprint1(editor, output)
                print(f"Real-login runner exit code: {result}")
                return result
            except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
                print(f"Sprint-1 real login failed: {error}", file=sys.stderr)
                return 1


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        print(f"Sprint-1 real login failed: {error}", file=sys.stderr)
        raise SystemExit(1)
