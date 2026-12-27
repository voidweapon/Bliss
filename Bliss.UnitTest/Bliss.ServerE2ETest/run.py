#!/usr/bin/env python3
"""Build the current Server and run its explicit real-process E2E group."""

import argparse
from dataclasses import dataclass
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import secrets
import shutil
import signal
import subprocess
import sys
import time
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
SERVER_SOLUTION = ROOT / "Server" / "Server.sln"
TEST_PROJECT = ROOT / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "Bliss.ServerE2ETest.csproj"
CONFIG_DIRECTORY = ROOT / "ServerRes" / "Configs"
RESULTS_ROOT = ROOT / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "TestResults"
LOCAL_ARTIFACTS_ROOT = ROOT / "LocalArtifacts"
READY_TEXT = "Server Init Success"
TEST_TIMEOUT_SECONDS = 300
PROCESS_CLEANUP_TIMEOUT_SECONDS = 10
PROCESS_FORCE_KILL_WAIT_SECONDS = 1
EXPECTED_TESTS = {
    "Bliss.ServerE2ETest.ServerE2ETests.ValidMapEntersAndReceivesOwnUnit",
    "Bliss.ServerE2ETest.ServerE2ETests.RealmLoginTimerClosesRealmSessionAfterReady",
    "Bliss.ServerE2ETest.ServerE2ETests.InvalidMapIsRejected",
    "Bliss.ServerE2ETest.ServerE2EReadinessTests.EarlyServerExitDoesNotSatisfyReadiness",
    "Bliss.ServerE2ETest.ServerE2EReadinessTests.ReadinessWaitReturnsFalseWhenDeadlineExpires",
}


class RunnerError(RuntimeError):
    pass


@dataclass(frozen=True)
class Endpoint:
    """A configured UDP endpoint actually bound by the selected Process."""

    address: str
    port: int
    source: str


def _read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise RunnerError(f"Unable to read configuration {path}: {error}") from error


def discover_process_endpoints(config_directory, process_id):
    config_directory = Path(config_directory)
    processes = _read_json(config_directory / "tbserverprocess.json")
    machines = _read_json(config_directory / "tbservermachine.json")
    scenes = _read_json(config_directory / "tbserverscene.json")
    process = next((item for item in processes if item.get("id") == process_id), None)
    if process is None:
        raise RunnerError(f"Server Process {process_id} configuration is missing.")
    machine = next((item for item in machines if item.get("id") == process.get("MachineId")), None)
    if machine is None:
        raise RunnerError(f"Machine {process.get('MachineId')} for Process {process_id} is missing.")

    endpoints = []
    process_port = process.get("Port")
    if not isinstance(process_port, int) or process_port <= 0:
        raise RunnerError(f"Server Process {process_id} has an invalid Main Root Port.")
    inner_ip = machine.get("InnerIp")
    if not isinstance(inner_ip, str) or not inner_ip:
        raise RunnerError(f"Machine {machine.get('id')} has no InnerIp.")
    endpoints.append(Endpoint(inner_ip, process_port, "Main.InnerIpInnerPort"))

    process_scenes = [scene for scene in scenes if scene.get("Process") == process_id]
    if not process_scenes:
        raise RunnerError(f"Server Process {process_id} has no configured scenes.")
    outer_ip = machine.get("OuterIp")
    for scene in process_scenes:
        scene_type = scene.get("SceneType")
        outer_port = scene.get("OuterPort")
        if not isinstance(outer_port, int) or outer_port < 0:
            raise RunnerError(f"Scene {scene.get('id')} has an invalid OuterPort.")
        if scene_type in ("Realm", "Gate") and outer_port:
            if not isinstance(outer_ip, str) or not outer_ip:
                raise RunnerError(f"Machine {machine.get('id')} has no OuterIp.")
            endpoints.append(Endpoint(outer_ip, outer_port, f"{scene_type}.OuterIpOuterPort"))
        elif scene_type not in ("Location", "Map") and outer_port:
            raise RunnerError(
                f"Scene type {scene_type!r} has a nonzero OuterPort but no known UDP bind rule."
            )
    return endpoints


def _is_local_endpoint(name, endpoint):
    local_name = name.split("->", 1)[0]
    if ":" not in local_name:
        return False
    host, port = local_name.rsplit(":", 1)
    return port.isdigit() and int(port) == endpoint.port and host.strip("[]") in (
        "*", "0.0.0.0", "::", endpoint.address
    )


def _windows_udp_listeners(output):
    """Parse Windows netstat -ano rows: [(local_address, port, pid)]."""
    listeners = []
    for line in output.splitlines():
        parts = line.split()
        if len(parts) < 4 or parts[0].upper() != "UDP":
            continue
        try:
            host, port_text = parts[1].rsplit(":", 1)
            port = int(port_text)
            pid = int(parts[-1])
        except ValueError:
            continue
        listeners.append((host.strip("[]").lower(), port, pid))
    return listeners


def _check_windows_udp_endpoints(endpoints):
    result = subprocess.run(["netstat", "-ano"], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        raise RunnerError(
            f"Unable to inspect UDP endpoints with netstat: {result.stderr.strip() or result.returncode}")
    for local_address, port, pid in _windows_udp_listeners(result.stdout):
        for endpoint in endpoints:
            host_ok = local_address in ("*", "0.0.0.0", "::", endpoint.address.lower())
            if port == endpoint.port and host_ok:
                raise RunnerError(
                    f"UDP endpoint {endpoint.address}:{endpoint.port} ({endpoint.source}) "
                    f"is occupied by PID {pid} ({local_address}:{port}).")


def check_udp_endpoints(endpoints):
    if os.name == "nt":
        _check_windows_udp_endpoints(endpoints)
        return
    lsof = shutil.which("lsof")
    if lsof is None:
        raise RunnerError("lsof is required to preflight configured UDP endpoints.")
    for endpoint in endpoints:
        result = subprocess.run(
            [lsof, "-nP", "-Fpcn", f"-iUDP:{endpoint.port}"],
            capture_output=True,
            text=True,
            check=False,
        )
        if result.returncode not in (0, 1):
            raise RunnerError(
                f"Unable to inspect UDP {endpoint.address}:{endpoint.port}: "
                f"{result.stderr.strip() or result.returncode}"
            )
        process_id = process_name = None
        for line in result.stdout.splitlines():
            if line.startswith("p"):
                process_id = line[1:]
            elif line.startswith("c"):
                process_name = line[1:]
            elif line.startswith("n") and _is_local_endpoint(line[1:], endpoint):
                raise RunnerError(
                    f"UDP endpoint {endpoint.address}:{endpoint.port} ({endpoint.source}) "
                    f"is occupied by {process_name or 'unknown process'} "
                    f"PID {process_id or 'unknown'} ({line[1:]})."
                )


def validate_nunit_report(report_path, expected_test_names, *, test_started_ns):
    report_path = Path(report_path)
    if report_path.is_symlink():
        raise RunnerError(f"NUnit XML report must not be a symbolic link: {report_path}")
    try:
        if report_path.stat().st_mtime_ns < test_started_ns:
            raise RunnerError(f"NUnit XML report is stale (predates dotnet test): {report_path}")
        root = ET.parse(report_path).getroot()
    except (ET.ParseError, OSError) as error:
        raise RunnerError(f"NUnit XML report is missing or malformed: {report_path}: {error}") from error
    if root.tag != "test-run" or root.get("result") != "Passed":
        raise RunnerError(f"NUnit XML report did not pass: {report_path}")
    try:
        reported_start = datetime.fromisoformat(root.attrib["start-time"].replace("Z", "+00:00"))
        if reported_start.tzinfo is None:
            raise ValueError("missing time zone")
    except (KeyError, ValueError) as error:
        raise RunnerError(f"NUnit XML report has an invalid start-time: {report_path}") from error
    # NUnit reports whole seconds; the file timestamp is checked at full precision.
    if reported_start < datetime.fromtimestamp(test_started_ns // 10**9, timezone.utc):
        raise RunnerError(f"NUnit XML report records a stale test run: {report_path}")

    cases = root.findall(".//test-case")
    names = [case.get("fullname") for case in cases]
    expected = set(expected_test_names)
    if len(cases) != len(expected) or set(names) != expected or len(names) != len(set(names)):
        raise RunnerError(
            f"NUnit XML test count or names do not match expectations: "
            f"expected {sorted(expected)}, found {names}."
        )
    if any(case.get("result") != "Passed" for case in cases):
        raise RunnerError(f"NUnit XML contains a non-passing test case: {report_path}")
    expected_counts = {
        "testcasecount": str(len(expected)),
        "total": str(len(expected)),
        "passed": str(len(expected)),
        "failed": "0",
        "skipped": "0",
        "inconclusive": "0",
    }
    if any(root.get(name) != value for name, value in expected_counts.items()):
        raise RunnerError(f"NUnit XML report has inconsistent test counts: {report_path}")


def validate_server_lifecycle_events(events_path):
    events_path = Path(events_path)
    try:
        lines = events_path.read_text(encoding="utf-8").splitlines()
    except (OSError, UnicodeError) as error:
        raise RunnerError(f"Unable to read Server lifecycle events {events_path}: {error}") from error
    if not lines:
        raise RunnerError(f"Server lifecycle events are empty: {events_path}")

    server_pid = None
    ready = False
    for line_number, line in enumerate(lines, start=1):
        try:
            event = json.loads(line)
        except json.JSONDecodeError as error:
            raise RunnerError(
                f"Malformed Server lifecycle event at {events_path}:{line_number}: {error}"
            ) from error
        if not isinstance(event, dict):
            raise RunnerError(f"Invalid Server lifecycle event at {events_path}:{line_number}.")

        event_name = event.get("event")
        event_pid = event.get("pid")
        if event_name == "server_started":
            if server_pid is not None or not isinstance(event_pid, int) or event_pid <= 0:
                raise RunnerError(f"Invalid or duplicate server_started event at {events_path}:{line_number}.")
            server_pid = event_pid
            continue
        if server_pid is None:
            raise RunnerError(f"Lifecycle event {event_name!r} occurred before server_started.")
        if event_pid != server_pid:
            raise RunnerError(f"Lifecycle event {event_name!r} has a different Server PID.")
        if event_name == "server_exited_before_readiness":
            raise RunnerError(
                f"Server PID {server_pid} exited before readiness with exit code "
                f"{event.get('exit_code')}."
            )
        if event_name == "readiness_timeout":
            raise RunnerError(f"Server PID {server_pid} readiness timed out.")
        if event_name == "readiness_succeeded" and not ready:
            ready = True
            continue
        raise RunnerError(f"Unexpected Server lifecycle event {event_name!r}.")

    if not ready:
        raise RunnerError(f"Server PID {server_pid} never reported readiness.")
    return server_pid


def validate_client_protocol_events(events_path):
    events_path = Path(events_path)
    try:
        lines = events_path.read_text(encoding="utf-8").splitlines()
    except (OSError, UnicodeError) as error:
        raise RunnerError(f"Unable to read client protocol events {events_path}: {error}") from error
    if not lines:
        raise RunnerError(f"Client protocol events are empty: {events_path}")

    required_events = {
        "protocol_trace_started",
        "enter_map_request_started",
        "change_map_received",
        "create_my_unit_received",
        "enter_map_response_completed",
    }
    found_events = set()
    previous_sequence = 0
    for line_number, line in enumerate(lines, start=1):
        try:
            event = json.loads(line)
            timestamp = datetime.fromisoformat(
                event["timestamp_utc"].replace("Z", "+00:00")
            )
        except (json.JSONDecodeError, KeyError, TypeError, ValueError, AttributeError) as error:
            raise RunnerError(
                f"Malformed client protocol event at {events_path}:{line_number}: {error}"
            ) from error
        if not isinstance(event, dict):
            raise RunnerError(f"Invalid client protocol event at {events_path}:{line_number}.")
        sequence = event.get("sequence")
        event_name = event.get("event")
        elapsed_ms = event.get("elapsed_ms")
        if (
            not isinstance(sequence, int)
            or sequence <= previous_sequence
            or not isinstance(event_name, str)
            or not event_name
            or timestamp.tzinfo is None
            or not isinstance(elapsed_ms, (int, float))
            or elapsed_ms < 0
        ):
            raise RunnerError(f"Invalid client protocol event at {events_path}:{line_number}.")
        previous_sequence = sequence
        found_events.add(event_name)

    missing_events = required_events - found_events
    if missing_events:
        raise RunnerError(
            f"Client protocol trace is missing events: {sorted(missing_events)}."
        )


def validate_run_evidence(output_directory):
    output_directory = Path(output_directory)
    required_files = (
        "results.xml", "runner.log", "server.log", "environment.json",
        "server-lifecycle.jsonl", "client-protocol-events.jsonl",
    )
    for name in required_files:
        path = output_directory / name
        if not path.is_file() or path.stat().st_size == 0:
            raise RunnerError(f"Required run evidence is missing or empty: {path}")
    validate_client_protocol_events(output_directory / "client-protocol-events.jsonl")
    runner_log = (output_directory / "runner.log").read_text(encoding="utf-8")
    for stage in ("build", "dotnet_test", "nunit_validation"):
        if f"{stage}_exit_code=0" not in runner_log:
            raise RunnerError(f"Runner log has no successful {stage} exit code.")
    server_log = (output_directory / "server.log").read_text(encoding="utf-8")
    if READY_TEXT not in server_log:
        raise RunnerError("This run's Server log does not contain the readiness line.")
    try:
        environment = json.loads(
            (output_directory / "environment.json").read_text(encoding="utf-8")
        )
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise RunnerError(f"Environment evidence is invalid: {error}") from error
    if not isinstance(environment, dict) or not environment:
        raise RunnerError("Environment evidence must be a nonempty JSON object.")


def _unity_mathematics_package():
    packages = sorted((ROOT / "Unity" / "Library" / "PackageCache").glob(
        "com.unity.mathematics@*"
    ))
    if len(packages) != 1:
        raise RunnerError(
            "Expected exactly one Unity.Mathematics package in Unity/Library/PackageCache; "
            f"found {len(packages)}."
        )
    package_json = _read_json(packages[0] / "package.json")
    return packages[0], package_json.get("version")


def _create_environment(output_directory, configuration, mathematics_path, mathematics_version,
                        process_id=1):
    names = ("tbserverprocess.json", "tbservermachine.json", "tbserverscene.json", "tblevelconfig.json")
    config_hashes = {
        name: hashlib.sha256((CONFIG_DIRECTORY / name).read_bytes()).hexdigest()
        for name in names
    }
    sdk = subprocess.run(
        ["dotnet", "--version"], cwd=ROOT, capture_output=True, text=True, check=True
    ).stdout.strip()
    manifest = {
        "capture_status": "complete",
        "os": platform.platform(),
        "architecture": platform.machine(),
        "dotnet_sdk": sdk,
        "unity_mathematics": {
            "version": mathematics_version,
            "path_source": str(mathematics_path.relative_to(ROOT)),
        },
        "build_configuration": configuration,
        "server_process_id": process_id,
        "server_resources": {
            "configuration_sha256": config_hashes,
        },
    }
    (output_directory / "environment.json").write_text(
        json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )


def _initialize_run_evidence(output_directory, configuration):
    (output_directory / "runner.log").write_text(
        f"run_started_utc={datetime.now(timezone.utc).isoformat()}\n", encoding="utf-8"
    )
    (output_directory / "server.log").write_text(
        "Server process has not started.\n", encoding="utf-8"
    )
    (output_directory / "server-lifecycle.jsonl").write_text("", encoding="utf-8")
    (output_directory / "client-protocol-events.jsonl").write_text("", encoding="utf-8")
    environment = {
        "capture_status": "in_progress",
        "run_status": "in_progress",
        "os": platform.platform(),
        "architecture": platform.machine(),
        "dotnet_sdk": None,
        "unity_mathematics": {"version": None, "path_source": None},
        "build_configuration": configuration,
        "server_resources": {"configuration_sha256": {}},
    }
    (output_directory / "environment.json").write_text(
        json.dumps(environment, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )


def _record_run_failure(output_directory, stage, error, *, exit_code=1):
    message = str(error).replace("\n", " ")
    with (output_directory / "runner.log").open("a", encoding="utf-8") as log:
        log.write(f"{stage}_error={message}\n")
        if exit_code is not None:
            log.write(f"{stage}_exit_code={exit_code}\n")
    report_path = output_directory / "results.xml"
    if not report_path.exists():
        report_path.write_text('<test-run result="NotRun" />\n', encoding="utf-8")
    environment_path = output_directory / "environment.json"
    environment = json.loads(environment_path.read_text(encoding="utf-8"))
    environment["run_status"] = "failed"
    if environment.get("capture_status") == "in_progress":
        environment["capture_status"] = "failed"
    environment["failure_stage"] = stage
    environment["failure"] = message
    environment_path.write_text(
        json.dumps(environment, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )


def _new_output_directory():
    RESULTS_ROOT.mkdir(parents=True, exist_ok=True)
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output_directory = RESULTS_ROOT / f"{timestamp}-{secrets.token_hex(4)}"
    output_directory.mkdir()
    return output_directory


def _stop_process_tree(process):
    if os.name == "nt":
        # On Windows process.terminate() only stops the direct dotnet test host;
        # taskkill /T covers the child Server this run owns. This is cleanup only.
        try:
            subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"],
                           capture_output=True, text=True, check=False, timeout=15)
        except (OSError, subprocess.SubprocessError):
            pass
        try:
            process.wait(timeout=PROCESS_CLEANUP_TIMEOUT_SECONDS)
        except subprocess.TimeoutExpired:
            try:
                process.kill()
            except OSError:
                pass
            process.wait(timeout=PROCESS_FORCE_KILL_WAIT_SECONDS)
        return
    try:
        # The owned group may still contain the Server after its leader exits.
        os.killpg(process.pid, signal.SIGTERM)
        process.wait(timeout=PROCESS_CLEANUP_TIMEOUT_SECONDS - PROCESS_FORCE_KILL_WAIT_SECONDS)
    except ProcessLookupError:
        pass
    except subprocess.TimeoutExpired:
        pass
    finally:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
        process.wait(timeout=PROCESS_FORCE_KILL_WAIT_SECONDS)


def _run_command(command, output_directory, stage, environment, timeout=None):
    runner_log = output_directory / "runner.log"
    with runner_log.open("a", encoding="utf-8") as log:
        log.write(f"$ {' '.join(map(str, command))}\n")
        log.flush()
        process = subprocess.Popen(
            list(map(str, command)),
            cwd=ROOT,
            env=environment,
            stdout=log,
            stderr=subprocess.STDOUT,
            start_new_session=(os.name == "posix"),
        )
        try:
            return_code = process.wait(timeout=timeout)
        except (subprocess.TimeoutExpired, KeyboardInterrupt) as error:
            outcome = "timed out" if isinstance(error, subprocess.TimeoutExpired) else "interrupted"
            log.write(f"{stage} {outcome}\n")
            _stop_process_tree(process)
            raise
        log.write(f"{stage}_exit_code={return_code}\n")
        if return_code:
            _stop_process_tree(process)
    return return_code


def run_e2e(configuration, process_id=1, zone=1, valid_map_id=5, output_directory=None):
    if output_directory is None:
        output_directory = _new_output_directory()
    else:
        output_directory = Path(output_directory).resolve()
        if not (output_directory.is_relative_to(RESULTS_ROOT.resolve())
                or output_directory.is_relative_to(LOCAL_ARTIFACTS_ROOT.resolve())):
            raise RunnerError(
                f"Output directory must be inside {RESULTS_ROOT} or {LOCAL_ARTIFACTS_ROOT}: "
                f"{output_directory}")
        if output_directory.exists():
            raise RunnerError(f"Output directory already exists: {output_directory}")
        output_directory.mkdir(parents=True)
    _initialize_run_evidence(output_directory, configuration)
    runner_log = output_directory / "runner.log"
    print(f"Server E2E evidence: {output_directory}", flush=True)
    stage = "preflight"
    try:
        mathematics_path, mathematics_version = _unity_mathematics_package()
        endpoints = discover_process_endpoints(CONFIG_DIRECTORY, process_id)
        check_udp_endpoints(endpoints)
        _create_environment(output_directory, configuration, mathematics_path, mathematics_version,
                            process_id)
        environment = os.environ.copy()
        environment["BLISS_SERVER_E2E_OUTPUT_DIRECTORY"] = str(output_directory)
        environment["BLISS_SERVER_E2E_REPOSITORY_ROOT"] = str(ROOT)
        environment["BLISS_SERVER_E2E_PROCESS_ID"] = str(process_id)
        environment["BLISS_SERVER_E2E_ZONE"] = str(zone)
        environment["BLISS_SERVER_E2E_VALID_MAP_ID"] = str(valid_map_id)
        realm_endpoint = next(
            (endpoint for endpoint in endpoints if endpoint.source == "Realm.OuterIpOuterPort"),
            None,
        )
        if realm_endpoint is None:
            raise RunnerError(f"Process {process_id} has no configured Realm UDP endpoint.")
        environment["BLISS_SERVER_E2E_REALM_IP"] = realm_endpoint.address
        environment["BLISS_SERVER_E2E_REALM_PORT"] = str(realm_endpoint.port)
        mathematics_property = f"UnityMathematicsPackagePath={mathematics_path}"
        build_command = [
            "dotnet", "build", SERVER_SOLUTION, "--configuration", configuration,
            f"-p:{mathematics_property}",
        ]
        stage = "build"
        build_result = _run_command(build_command, output_directory, "build", environment)
        if build_result:
            _record_run_failure(
                output_directory, "build", f"dotnet build exited {build_result}", exit_code=None
            )
            return build_result

        report_path = output_directory / "results.xml"
        if report_path.exists() or report_path.is_symlink():
            raise RunnerError(f"NUnit XML report path already exists before dotnet test: {report_path}")
        test_command = [
            "dotnet", "test", TEST_PROJECT, "--configuration", configuration,
            "--logger", f"nunit;LogFilePath={report_path}",
        ]
        test_started_ns = time.time_ns()
        stage = "dotnet_test"
        test_result = _run_command(
            test_command,
            output_directory,
            "dotnet_test",
            environment,
            timeout=TEST_TIMEOUT_SECONDS,
        )
        lifecycle_error = None
        with runner_log.open("a", encoding="utf-8") as log:
            try:
                validate_server_lifecycle_events(output_directory / "server-lifecycle.jsonl")
                log.write("server_lifecycle_validation_exit_code=0\n")
            except RunnerError as error:
                lifecycle_error = error
                log.write(f"server_lifecycle_validation_error={error}\n")
                log.write("server_lifecycle_validation_exit_code=1\n")
        if lifecycle_error is not None:
            print(str(lifecycle_error), file=sys.stderr)
        if test_result:
            _record_run_failure(
                output_directory, "dotnet_test",
                f"dotnet test exited {test_result}", exit_code=None,
            )
            return test_result
        if lifecycle_error is not None:
            _record_run_failure(output_directory, "server_lifecycle_validation", lifecycle_error)
            return 1
        with runner_log.open("a", encoding="utf-8") as log:
            try:
                validate_nunit_report(report_path, EXPECTED_TESTS, test_started_ns=test_started_ns)
            except RunnerError as error:
                log.write(f"nunit_validation_error={error}\nnunit_validation_exit_code=1\n")
                print(str(error), file=sys.stderr)
                _record_run_failure(output_directory, "nunit_validation", error, exit_code=None)
                return 1
            log.write("nunit_validation_exit_code=0\n")
        stage = "evidence_validation"
        try:
            validate_run_evidence(output_directory)
        except RunnerError as error:
            _record_run_failure(output_directory, stage, error)
            print(str(error), file=sys.stderr)
            return 1
    except RunnerError as error:
        _record_run_failure(output_directory, stage, error)
        print(str(error), file=sys.stderr)
        return 1
    except (OSError, subprocess.SubprocessError) as error:
        _record_run_failure(output_directory, stage, error)
        print(f"Server E2E failed: {error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt as error:
        _record_run_failure(output_directory, "interrupted", error)
        raise
    with runner_log.open("a", encoding="utf-8") as log:
        log.write("evidence_validation_exit_code=0\n")
    environment_path = output_directory / "environment.json"
    environment = json.loads(environment_path.read_text(encoding="utf-8"))
    environment["run_status"] = "passed"
    environment_path.write_text(
        json.dumps(environment, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    return 0


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Debug")
    parser.add_argument("--process-id", type=int, default=1)
    parser.add_argument("--zone", type=int, default=1)
    parser.add_argument("--valid-map-id", type=int, default=5)
    parser.add_argument("--output-directory", type=Path)
    options = parser.parse_args(arguments)

    def handle_sigterm(_signum, _frame):
        raise KeyboardInterrupt

    previous_sigterm = signal.signal(signal.SIGTERM, handle_sigterm)
    try:
        return run_e2e(options.configuration, options.process_id, options.zone,
                       options.valid_map_id, options.output_directory)
    except KeyboardInterrupt:
        print("Server E2E interrupted; child process group was stopped.", file=sys.stderr)
        return 130
    except (OSError, subprocess.SubprocessError, RunnerError) as error:
        print(f"Server E2E failed: {error}", file=sys.stderr)
        return 1
    finally:
        signal.signal(signal.SIGTERM, previous_sigterm)


if __name__ == "__main__":
    raise SystemExit(main())
