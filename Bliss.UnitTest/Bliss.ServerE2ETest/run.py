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
READY_TEXT = "Server Init Success"
TEST_TIMEOUT_SECONDS = 300
PROCESS_CLEANUP_TIMEOUT_SECONDS = 10
PROCESS_FORCE_KILL_WAIT_SECONDS = 1
EXPECTED_TESTS = {
    "Bliss.ServerE2ETest.ServerE2ETests.ValidMapEntersAndReceivesOwnUnit",
    "Bliss.ServerE2ETest.ServerE2ETests.InvalidMapIsRejected",
    "Bliss.ServerE2ETest.ServerE2EReadinessTests.EarlyServerExitDoesNotSatisfyReadiness",
    "Bliss.ServerE2ETest.ServerE2EReadinessTests.ReadinessWaitReturnsFalseWhenDeadlineExpires",
}


class RunnerError(RuntimeError):
    pass


@dataclass(frozen=True)
class Endpoint:
    """A configured UDP endpoint actually bound by Process 1."""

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


def check_udp_endpoints(endpoints):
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


def validate_run_evidence(output_directory):
    output_directory = Path(output_directory)
    required_files = ("results.xml", "runner.log", "server.log", "environment.json")
    for name in required_files:
        path = output_directory / name
        if not path.is_file() or path.stat().st_size == 0:
            raise RunnerError(f"Required run evidence is missing or empty: {path}")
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


def _create_environment(output_directory, configuration, mathematics_path, mathematics_version):
    names = ("tbserverprocess.json", "tbservermachine.json", "tbserverscene.json", "tblevelconfig.json")
    config_hashes = {
        name: hashlib.sha256((CONFIG_DIRECTORY / name).read_bytes()).hexdigest()
        for name in names
    }
    sdk = subprocess.run(
        ["dotnet", "--version"], cwd=ROOT, capture_output=True, text=True, check=True
    ).stdout.strip()
    manifest = {
        "os": platform.platform(),
        "architecture": platform.machine(),
        "dotnet_sdk": sdk,
        "unity_mathematics": {
            "version": mathematics_version,
            "path_source": str(mathematics_path.relative_to(ROOT)),
        },
        "build_configuration": configuration,
        "server_resources": {
            "configuration_sha256": config_hashes,
        },
    }
    (output_directory / "environment.json").write_text(
        json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )


def _new_output_directory():
    RESULTS_ROOT.mkdir(parents=True, exist_ok=True)
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output_directory = RESULTS_ROOT / f"{timestamp}-{secrets.token_hex(4)}"
    output_directory.mkdir()
    return output_directory


def _stop_process_tree(process):
    try:
        if os.name == "posix":
            # The owned group may still contain the Server after its leader exits.
            os.killpg(process.pid, signal.SIGTERM)
        elif process.poll() is None:
            process.terminate()
        process.wait(timeout=PROCESS_CLEANUP_TIMEOUT_SECONDS - PROCESS_FORCE_KILL_WAIT_SECONDS)
    except ProcessLookupError:
        pass
    except subprocess.TimeoutExpired:
        if os.name != "posix":
            process.kill()
    finally:
        if os.name == "posix":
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


def run_e2e(configuration):
    output_directory = _new_output_directory()
    runner_log = output_directory / "runner.log"
    print(f"Server E2E evidence: {output_directory}", flush=True)
    mathematics_path, mathematics_version = _unity_mathematics_package()
    endpoints = discover_process_endpoints(CONFIG_DIRECTORY, 1)
    check_udp_endpoints(endpoints)
    _create_environment(output_directory, configuration, mathematics_path, mathematics_version)
    environment = os.environ.copy()
    environment["BLISS_SERVER_E2E_OUTPUT_DIRECTORY"] = str(output_directory)
    environment["BLISS_SERVER_E2E_REPOSITORY_ROOT"] = str(ROOT)
    realm_endpoint = next(
        (endpoint for endpoint in endpoints if endpoint.source == "Realm.OuterIpOuterPort"),
        None,
    )
    if realm_endpoint is None:
        raise RunnerError("Process 1 has no configured Realm UDP endpoint.")
    environment["BLISS_SERVER_E2E_REALM_IP"] = realm_endpoint.address
    environment["BLISS_SERVER_E2E_REALM_PORT"] = str(realm_endpoint.port)
    mathematics_property = f"UnityMathematicsPackagePath={mathematics_path}"
    build_command = [
        "dotnet", "build", SERVER_SOLUTION, "--configuration", configuration,
        f"-p:{mathematics_property}",
    ]
    build_result = _run_command(build_command, output_directory, "build", environment)
    if build_result:
        return build_result

    report_path = output_directory / "results.xml"
    if report_path.exists() or report_path.is_symlink():
        raise RunnerError(f"NUnit XML report path already exists before dotnet test: {report_path}")
    test_command = [
        "dotnet", "test", TEST_PROJECT, "--configuration", configuration,
        "--logger", f"nunit;LogFilePath={report_path}",
    ]
    test_started_ns = time.time_ns()
    test_result = _run_command(
        test_command,
        output_directory,
        "dotnet_test",
        environment,
        timeout=TEST_TIMEOUT_SECONDS,
    )
    if test_result:
        return test_result
    with runner_log.open("a", encoding="utf-8") as log:
        try:
            validate_nunit_report(report_path, EXPECTED_TESTS, test_started_ns=test_started_ns)
        except RunnerError as error:
            log.write(f"nunit_validation_error={error}\nnunit_validation_exit_code=1\n")
            print(str(error), file=sys.stderr)
            return 1
        log.write("nunit_validation_exit_code=0\n")
    try:
        validate_run_evidence(output_directory)
    except RunnerError as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


def main(arguments=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Debug")
    options = parser.parse_args(arguments)

    def handle_sigterm(_signum, _frame):
        raise KeyboardInterrupt

    previous_sigterm = signal.signal(signal.SIGTERM, handle_sigterm)
    try:
        return run_e2e(options.configuration)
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
