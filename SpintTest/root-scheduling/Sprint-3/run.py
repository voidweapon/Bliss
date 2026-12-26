#!/usr/bin/env python3
"""Build the current Server and collect macOS Dedicated Root acceptance evidence."""

from __future__ import annotations

import argparse
import contextlib
from dataclasses import dataclass
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import platform
import secrets
import shlex
import shutil
import signal
import socket
import subprocess
import sys
import time
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[3]
SERVER_SOLUTION = ROOT / "Server" / "Server.sln"
SERVER_DIRECTORY = ROOT / "Bin"
SERVER_PROGRAM = SERVER_DIRECTORY / "App.dll"
SERVER_E2E_RUNNER = ROOT / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "run.py"
BENCHMARK_PROJECT = ROOT / "BlissBenchMark" / "BlissBenchmark.csproj"
BENCHMARK_ARTIFACTS = ROOT / "BlissBenchMark" / "artifacts"
UNITY_PROJECT = ROOT / "Unity"
EDITMODE_RUNNER = ROOT / "Unity" / "Tests" / "run_editmode_tests.py"
EDITMODE_RESULTS = UNITY_PROJECT / "TestResults" / "EditMode" / "results.xml"
EDITMODE_LOG = UNITY_PROJECT / "TestResults" / "EditMode" / "editor.log"
DEFAULT_RESULTS_ROOT = ROOT / "LocalArtifacts" / "root-scheduling-sprint3"
CONFIG_DIRECTORY = ROOT / "ServerRes" / "Configs"

MAIN_PROCESS_ID = 1
DEDICATED_PROCESS_ID = 9999
READY_TEXT = "Server Init Success"
READY_TIMEOUT_SECONDS = 60
PROTOCOL_TIMEOUT_SECONDS = 75
FATAL_TIMEOUT_SECONDS = 30
STOP_BOUND_MILLISECONDS = 5000
UNITY_COMPILE_TIMEOUT_SECONDS = 600
EDITMODE_TIMEOUT_SECONDS = 300
BENCHMARK_TIMEOUT_SECONDS = 1800
COMMAND_TERMINATION_GRACE_SECONDS = 15
BENCHMARK_RUN_ID_PREFIX = "issue169-root-modes"
BENCHMARK_FILTER = "*RootSchedulingModeBenchmark*"
BENCHMARK_WORKLOAD = (
    "Complete one MainThread or DedicatedThread frame over 1/10/100 top-level Roots, "
    "each with one child Root and two active GameplayWorlds"
)
BENCHMARK_PREPARATION = (
    "Build all Roots through RootManager.Create with the initialization gate, "
    "then measure one World frame plus completion wait; setup and cleanup are outside the benchmark"
)
BENCHMARK_METHOD = "RootSchedulingModeBenchmark.CompleteFrame"
BENCHMARK_ROOT_COUNTS = (1, 10, 100)
BENCHMARK_MODES = ("MainThread", "DedicatedThread")
CONFIG_FILES = (
    "tbserverprocess.json", "tbservermachine.json", "tbserverscene.json",
    "tblevelconfig.json", "tbserverzone.json",
)


class RunnerError(RuntimeError):
    """A stage could not produce valid acceptance evidence."""


@dataclass(frozen=True)
class DedicatedConfiguration:
    """Verified Process 9999 test-only scheduling configuration."""

    root_ids: tuple[int, ...]
    root_names: dict[int, str]
    realm_root_id: int
    realm_name: str
    zone: int
    valid_map_id: int
    realm_address: str
    realm_port: int
    configuration_sha256: dict[str, str]


@dataclass(frozen=True)
class ResolvedEditor:
    """The project-version Unity Editor executable and its app bundle."""

    executable: Path
    bundle: Path


def read_json(path: Path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise RunnerError(f"Unable to read JSON {path}: {error}") from error


def write_json(path: Path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def configuration_sha256(config_directory: Path) -> dict[str, str]:
    return {
        name: hashlib.sha256((config_directory / name).read_bytes()).hexdigest()
        for name in CONFIG_FILES
    }


def _load_server_e2e_module():
    spec = importlib.util.spec_from_file_location("issue169_server_e2e_runner", SERVER_E2E_RUNNER)
    if spec is None or spec.loader is None:
        raise RunnerError(f"Unable to load Server E2E runner {SERVER_E2E_RUNNER}")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def validate_configuration(config_directory: Path = CONFIG_DIRECTORY) -> DedicatedConfiguration:
    """Requires the existing Process 9999 test rows and untouched Process 1 MainThread rows."""
    scenes = read_json(Path(config_directory) / "tbserverscene.json")
    if not isinstance(scenes, list):
        raise RunnerError("tbserverscene.json must contain a list.")
    main_scenes = [scene for scene in scenes if scene.get("Process") == MAIN_PROCESS_ID]
    dedicated_scenes = [scene for scene in scenes if scene.get("Process") == DEDICATED_PROCESS_ID]
    if not dedicated_scenes or len(dedicated_scenes) != 5:
        raise RunnerError("Process 9999 must contain exactly five test scenes.")
    if not main_scenes or any(int(scene.get("RootSchedulingMode", -1)) != 0 for scene in main_scenes):
        raise RunnerError("Process 1 default scenes must remain MainThread (RootSchedulingMode=0).")
    if any(int(scene.get("RootSchedulingMode", -1)) != 1 for scene in dedicated_scenes):
        raise RunnerError("Every Process 9999 scene must be DedicatedThread (RootSchedulingMode=1).")
    if any(scene.get("IsTest") is not True for scene in dedicated_scenes):
        raise RunnerError("Every Process 9999 scene must be marked IsTest.")
    if any(scene.get("IsTest") is True for scene in main_scenes):
        raise RunnerError("Process 1 production scenes must not be marked IsTest.")

    zones = {int(scene["Zone"]) for scene in dedicated_scenes}
    if len(zones) != 1:
        raise RunnerError("Process 9999 scenes must share one Zone.")
    zone = next(iter(zones))
    zones_table = read_json(Path(config_directory) / "tbserverzone.json")
    if not any(int(item.get("id", -1)) == zone for item in zones_table):
        raise RunnerError(f"Process 9999 Zone {zone} is missing from tbserverzone.json.")
    levels = read_json(Path(config_directory) / "tblevelconfig.json")
    matching_levels = [item for item in levels if int(item.get("id", -1)) == zone]
    if len(matching_levels) != 1:
        raise RunnerError(f"Expected one level for Zone {zone}.")
    valid_map_id = int(matching_levels[0].get("sceneId", 0))
    if valid_map_id <= 0:
        raise RunnerError(f"Zone {zone} has no valid map id.")

    realms = [scene for scene in dedicated_scenes if scene.get("SceneType") == "Realm"]
    if len(realms) != 1:
        raise RunnerError("Process 9999 must contain exactly one Realm scene.")
    realm = realms[0]
    root_ids = tuple(sorted(int(scene["id"]) for scene in dedicated_scenes))
    root_names = {int(scene["id"]): str(scene["Name"]) for scene in dedicated_scenes}

    e2e = _load_server_e2e_module()
    endpoints = e2e.discover_process_endpoints(Path(config_directory), DEDICATED_PROCESS_ID)
    realm_endpoint = next((item for item in endpoints if item.source == "Realm.OuterIpOuterPort"), None)
    if realm_endpoint is None:
        raise RunnerError("Process 9999 has no Realm outer endpoint.")

    return DedicatedConfiguration(
        root_ids=root_ids,
        root_names=root_names,
        realm_root_id=int(realm["id"]),
        realm_name=str(realm["Name"]),
        zone=zone,
        valid_map_id=valid_map_id,
        realm_address=realm_endpoint.address,
        realm_port=realm_endpoint.port,
        configuration_sha256=configuration_sha256(Path(config_directory)),
    )


def _git_bytes(arguments: list[str]) -> bytes:
    result = subprocess.run(["git", *arguments], cwd=ROOT, capture_output=True, check=False)
    if result.returncode != 0:
        raise RunnerError(f"git {' '.join(arguments)} failed: {result.stderr.decode(errors='replace').strip()}")
    return result.stdout


def compute_worktree_snapshot() -> dict:
    """Mirrors BlissBenchMark.WorktreeSnapshot so a manifest can be tied to this worktree."""
    commit_sha = _git_bytes(["rev-parse", "HEAD"]).decode().strip()
    status = _git_bytes(["status", "--porcelain=v1", "--untracked-files=all", "-z"])
    untracked = [name for name in _git_bytes(
        ["ls-files", "--others", "--exclude-standard", "-z"]).decode().split("\0") if name]
    digest = hashlib.sha256()
    digest.update(_git_bytes(["diff", "HEAD", "--binary"]))
    for relative_path in sorted(untracked):
        path_bytes = relative_path.replace(os.sep, "/").encode("utf-8")
        digest.update(len(path_bytes).to_bytes(4, "little"))
        digest.update(path_bytes)
        full_path = ROOT / relative_path
        if full_path.is_symlink():
            digest.update(os.readlink(full_path).encode("utf-8"))
        else:
            digest.update(full_path.read_bytes())
    return {
        "commit_sha": commit_sha,
        "worktree_clean": not status,
        "worktree_diff_hash": digest.hexdigest(),
    }


def _cpu_description() -> str:
    try:
        return subprocess.run(["sysctl", "-n", "machdep.cpu.brand_string"], capture_output=True,
                              text=True, timeout=30, check=True).stdout.strip()
    except (OSError, subprocess.SubprocessError):
        return platform.processor() or platform.machine()


def benchmark_expected_context() -> dict:
    snapshot = compute_worktree_snapshot()
    return {
        **snapshot,
        "dotnet_sdk": subprocess.run(["dotnet", "--version"], cwd=ROOT, capture_output=True,
                                     text=True, timeout=30, check=True).stdout.strip(),
        "architecture": platform.machine().lower(),
        "processor_count": os.cpu_count(),
        "cpu": _cpu_description(),
    }


def parse_nunit_report(path: Path) -> dict:
    """Returns passed NUnit counts from a fresh report or raises for anything else."""
    path = Path(path)
    if not path.is_file():
        raise RunnerError(f"NUnit report is missing: {path}")
    try:
        root = ET.parse(path).getroot()
    except (ET.ParseError, OSError) as error:
        raise RunnerError(f"NUnit report is malformed: {path}: {error}") from error
    if root.tag != "test-run" or root.get("result") != "Passed":
        raise RunnerError(f"NUnit report did not pass: {path}")
    cases = root.findall(".//test-case")
    attrs = {key: int(root.get(key, "0") or "0")
             for key in ("testcasecount", "total", "passed", "failed", "skipped", "inconclusive")}
    if (not cases or attrs["total"] != len(cases) or attrs["passed"] != len(cases)
            or any(attrs[key] != 0 for key in ("failed", "skipped", "inconclusive"))
            or attrs["testcasecount"] != len(cases)
            or any(case.get("result") != "Passed" for case in cases)):
        raise RunnerError(f"NUnit report has incomplete or inconsistent results: {path}")
    names = [case.get("fullname") for case in cases]
    if any(not name for name in names) or len(set(names)) != len(names):
        raise RunnerError(f"NUnit report has missing or duplicate test names: {path}")
    return {
        "path": str(path),
        "total": attrs["total"],
        "passed": attrs["passed"],
        "failed": attrs["failed"],
        "skipped": attrs["skipped"],
        "test_names": names,
    }


def validate_dedicated_server_log(text: str, root_ids: tuple[int, ...]) -> int:
    """Checks that every Dedicated root is registered before the readiness line."""
    lines = text.splitlines()
    ready_index = next((index for index, line in enumerate(lines) if READY_TEXT in line), None)
    if ready_index is None:
        raise RunnerError("The start-up log does not contain the readiness line.")
    for root_id in root_ids:
        needle = f"Added root with ID {root_id} to the dedicated thread scheduler."
        indexes = [index for index, line in enumerate(lines) if needle in line]
        if len(indexes) != 1:
            raise RunnerError(f"Expected one Dedicated registration for root {root_id}; found {len(indexes)}.")
        if indexes[0] >= ready_index:
            raise RunnerError(f"Dedicated root {root_id} was registered after readiness.")
    return ready_index


def requires_ordered(text: str, needles: list[str], description: str) -> None:
    """Requires every literal in order without claiming that no other lines exist."""
    cursor = 0
    for needle in needles:
        index = text.find(needle, cursor)
        if index < 0:
            raise RunnerError(f"{description}: missing ordered log text {needle!r}.")
        cursor = index + len(needle)


def validate_fatal_log(text: str, configuration: DedicatedConfiguration) -> dict:
    """Checks the owned-port Dedicated Root 6 initialization fatal path."""
    needles = [
        "End root[Main] with ID 0",
        f"Start root[{configuration.realm_name}] with ID {configuration.realm_root_id}",
        f"Added root with ID {configuration.realm_root_id} to the dedicated thread scheduler.",
        "SocketException (48): Address already in use",
        "[FatalCleanup]: Cleanup completed.",
    ]
    requires_ordered(text, needles, "Dedicated Root initialization fatal")
    if READY_TEXT in text:
        raise RunnerError("The fatal Dedicated Root initialization unexpectedly reported readiness.")
    return {
        "fatal_stage": "Dedicated Root initialization (owned Realm UDP port)",
        "root_id": configuration.realm_root_id,
        "cleanup_exception_observed": "NetworkComponentSystem.Destroy" in text
            and "NullReferenceException" in text,
    }


def validate_benchmark_manifest(manifest: dict, run_id: str, expected_context: dict | None = None) -> dict:
    """Requires both modes for every count in one valid, fully comparable formal manifest."""
    if not isinstance(manifest, dict):
        raise RunnerError("The benchmark manifest must be a JSON object.")
    if manifest.get("runId") != run_id:
        raise RunnerError("The benchmark manifest runId does not match the requested run.")
    configuration = manifest.get("configuration")
    if not isinstance(configuration, dict):
        raise RunnerError("The benchmark manifest configuration must be an object.")
    if configuration.get("profile") != "Formal":
        raise RunnerError("The benchmark manifest is not a Formal run.")
    try:
        launch_count = int(configuration.get("launchCount", 0))
        warmup_count = int(configuration.get("warmupCount", 0))
        iteration_count = int(configuration.get("iterationCount", 0))
    except (TypeError, ValueError) as error:
        raise RunnerError("The benchmark manifest has invalid formal counters.") from error
    if launch_count != 3 or warmup_count != 5 or iteration_count != 10:
        raise RunnerError("The benchmark manifest does not have the fixed formal configuration.")
    environment = manifest.get("environment")
    if not isinstance(environment, dict) or not environment:
        raise RunnerError("The benchmark manifest is missing its environment object.")
    if manifest.get("workload") != BENCHMARK_WORKLOAD \
            or manifest.get("preparation") != BENCHMARK_PREPARATION:
        raise RunnerError("The benchmark manifest has an unexpected workload or preparation.")
    benchmarks = manifest.get("benchmarks")
    if not isinstance(benchmarks, list):
        raise RunnerError("The benchmark manifest benchmarks must be a list.")
    entries = {}
    for benchmark in benchmarks:
        if not isinstance(benchmark, dict):
            raise RunnerError("A benchmark manifest entry must be an object.")
        if benchmark.get("name") != BENCHMARK_METHOD:
            continue
        parameters = benchmark.get("parameters")
        if not isinstance(parameters, dict):
            raise RunnerError("A benchmark manifest entry has malformed parameters.")
        try:
            root_count = int(str(parameters["RootCount"]).split(":")[-1])
            mode = str(parameters["SchedulingMode"]).split(":")[-1]
            mean = float(benchmark["meanNanoseconds"])
        except (KeyError, TypeError, ValueError) as error:
            raise RunnerError(f"Malformed benchmark result: {error}") from error
        if mode not in BENCHMARK_MODES or root_count not in BENCHMARK_ROOT_COUNTS:
            raise RunnerError(f"Unexpected benchmark parameters: {parameters}.")
        key = (root_count, mode)
        if key in entries:
            raise RunnerError(f"Duplicate benchmark case {key}.")
        if not (0 < mean < float("inf")):
            raise RunnerError(f"Invalid benchmark mean for {key}.")
        entries[key] = mean
    expected = {(count, mode) for count in BENCHMARK_ROOT_COUNTS for mode in BENCHMARK_MODES}
    if set(entries) != expected:
        missing = sorted(expected - set(entries))
        raise RunnerError(f"Benchmark manifest is missing cases: {missing}.")
    if expected_context is not None:
        if manifest.get("commitSha") != expected_context["commit_sha"]:
            raise RunnerError("The benchmark manifest commit does not match the worktree HEAD.")
        if bool(manifest.get("worktreeClean")) != bool(expected_context["worktree_clean"]):
            raise RunnerError("The benchmark manifest worktreeClean flag does not match the worktree.")
        if manifest.get("worktreeDiffHash") != expected_context["worktree_diff_hash"]:
            raise RunnerError("The benchmark manifest worktree fingerprint does not match the worktree.")
        try:
            processor_count = int(environment.get("processorCount", 0))
        except (TypeError, ValueError) as error:
            raise RunnerError("The benchmark manifest environment has an invalid processorCount.") from error
        if (environment.get("dotNetSdk") != expected_context["dotnet_sdk"]
                or str(environment.get("architecture", "")).lower() != expected_context["architecture"]
                or processor_count != expected_context["processor_count"]
                or (expected_context.get("cpu") and environment.get("cpu") != expected_context["cpu"])):
            raise RunnerError("The benchmark manifest environment does not match this host.")
    return {
        "run_id": run_id,
        "manifest": str(BENCHMARK_ARTIFACTS / run_id / "manifest.json"),
        "mean_nanoseconds": [
            {"root_count": count, "scheduling_mode": mode, "mean_nanoseconds": entries[(count, mode)]}
            for count, mode in sorted(entries)
        ],
        "benchmark_context": {
            "workload": manifest.get("workload"),
            "preparation": manifest.get("preparation"),
            "configuration": configuration,
            "environment": environment,
            "commit_sha": manifest.get("commitSha"),
            "worktree_clean": manifest.get("worktreeClean"),
            "worktree_diff_hash": manifest.get("worktreeDiffHash"),
        },
        "note": "Descriptive means only; no performance conclusion, threshold, or automatic config change.",
    }

def resolve_editor(argument: str) -> ResolvedEditor:
    """Resolves a Unity executable or .app bundle and enforces the project Editor version."""
    path = Path(argument).expanduser().resolve(strict=True)
    if path.is_dir():
        if path.suffix != ".app":
            raise RunnerError(f"Editor directory is not a Unity .app bundle: {path}")
        bundle = path
        executable = path / "Contents" / "MacOS" / "Unity"
    else:
        executable = path
        bundle = next((parent for parent in path.parents if parent.suffix == ".app"), None)
        if bundle is None:
            raise RunnerError(f"Unable to find the Unity .app bundle for {path}")
    if not executable.is_file():
        raise RunnerError(f"Unity Editor executable is missing: {executable}")
    expected = next((line.split(":", 1)[1].strip()
                     for line in (UNITY_PROJECT / "ProjectSettings" / "ProjectVersion.txt")
                     .read_text(encoding="utf-8").splitlines()
                     if line.startswith("m_EditorVersion:")), None)
    if not expected:
        raise RunnerError("Unity/ProjectSettings/ProjectVersion.txt has no m_EditorVersion.")
    version = subprocess.run([str(executable), "-version"], capture_output=True, text=True,
                             timeout=30, check=True).stdout.strip()
    if version != expected:
        raise RunnerError(f"Editor version mismatch: expected {expected}, got {version!r}.")
    return ResolvedEditor(executable=executable, bundle=bundle)


def _stop_process_group(process: subprocess.Popen) -> None:
    try:
        if os.name == "posix":
            os.killpg(process.pid, signal.SIGKILL)
        elif process.poll() is None:
            process.kill()
    except ProcessLookupError:
        pass
    try:
        process.wait(timeout=5)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait(timeout=5)


def _terminate_command(process: subprocess.Popen) -> None:
    """SIGTERM the wrapper and allow its own handler to stop nested process trees before SIGKILL."""
    if process.poll() is not None:
        return
    try:
        if os.name == "posix":
            os.killpg(process.pid, signal.SIGTERM)
        else:
            process.terminate()
    except ProcessLookupError:
        pass
    try:
        process.wait(timeout=COMMAND_TERMINATION_GRACE_SECONDS)
    except subprocess.TimeoutExpired:
        _stop_process_group(process)


def run_command(command: list[str], log_path: Path, *, timeout: int, cwd: Path = ROOT,
                env: dict | None = None) -> int:
    """Runs one command with its own process group and writes its complete console to a log."""
    log_path.parent.mkdir(parents=True, exist_ok=True)
    with log_path.open("w", encoding="utf-8") as log:
        log.write(f"$ {shlex.join(str(part) for part in command)}\n")
        log.flush()
        process = subprocess.Popen(
            [str(part) for part in command], cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT,
            start_new_session=(os.name == "posix"),
        )
        try:
            return process.wait(timeout=timeout)
        except subprocess.TimeoutExpired as error:
            _terminate_command(process)
            raise RunnerError(f"Timed out after {timeout}s: {log_path}") from error
        except BaseException:
            _terminate_command(process)
            raise


def _read_ready_log(path: Path) -> str:
    try:
        return path.read_text(encoding="utf-8", errors="replace")
    except OSError as error:
        raise RunnerError(f"Unable to read Server log {path}: {error}") from error


def _wait_for_ready(process: subprocess.Popen, log_path: Path, timeout: int) -> str:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        text = _read_ready_log(log_path)
        if READY_TEXT in text:
            if process.poll() is not None:
                raise RunnerError("The Server exited while emitting its readiness line.")
            return text
        if process.poll() is not None:
            raise RunnerError(f"Server exited before readiness with code {process.returncode}; see {log_path}.")
        time.sleep(0.05)
    raise RunnerError(f"Server readiness timed out after {timeout}s; see {log_path}.")


def _start_server(log_path: Path) -> subprocess.Popen:
    log_file = log_path.open("w", encoding="utf-8")
    try:
        return subprocess.Popen(
            ["dotnet", str(SERVER_PROGRAM), "--Process", str(DEDICATED_PROCESS_ID)],
            cwd=SERVER_DIRECTORY, stdout=log_file, stderr=subprocess.STDOUT,
            start_new_session=(os.name == "posix"),
        )
    except BaseException:
        log_file.close()
        raise
    finally:
        # The child owns duplicated stdout; this handle is no longer needed in the parent.
        log_file.close()


def run_stop_stage(run_directory: Path, configuration: DedicatedConfiguration) -> dict:
    """Starts an owned dedicated-only Server and measures SIGTERM to process exit."""
    e2e = _load_server_e2e_module()
    e2e.check_udp_endpoints(e2e.discover_process_endpoints(CONFIG_DIRECTORY, DEDICATED_PROCESS_ID))
    log_path = run_directory / "lifecycle-stop" / "server.log"
    log_path.parent.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()
    process = _start_server(log_path)
    command = ["dotnet", str(SERVER_PROGRAM), "--Process", str(DEDICATED_PROCESS_ID)]
    try:
        text = _wait_for_ready(process, log_path, READY_TIMEOUT_SECONDS)
        ready_elapsed_ms = (time.monotonic() - started) * 1000
        ready_line_index = validate_dedicated_server_log(text, configuration.root_ids)
        signal_started = time.monotonic()
        try:
            os.killpg(process.pid, signal.SIGTERM)
        except ProcessLookupError as error:
            raise RunnerError("The owned Server exited before SIGTERM could be sent.") from error
        try:
            exit_code = process.wait(timeout=STOP_BOUND_MILLISECONDS / 1000)
        except subprocess.TimeoutExpired as error:
            raise RunnerError(
                f"Server did not exit within {STOP_BOUND_MILLISECONDS}ms after SIGTERM.") from error
        stop_elapsed_ms = (time.monotonic() - signal_started) * 1000
        if exit_code != 0:
            raise RunnerError(f"Server exited with code {exit_code} after SIGTERM.")
        if stop_elapsed_ms > STOP_BOUND_MILLISECONDS:
            raise RunnerError(
                f"Server stopped after {stop_elapsed_ms:.1f}ms (bound {STOP_BOUND_MILLISECONDS}ms).")
        return {
            "pid": process.pid,
            "ready_elapsed_ms": ready_elapsed_ms,
            "sigterm_to_exit_ms": stop_elapsed_ms,
            "exit_code": exit_code,
            "bound_milliseconds": STOP_BOUND_MILLISECONDS,
            "measurement_scope": "SIGTERM to process exit wall clock; includes scheduling before internal stop/join.",
            "dedicated_root_count": len(configuration.root_ids),
            "ready_log_line": ready_line_index,
            "command": command,
        }
    finally:
        if process.poll() is None:
            _stop_process_group(process)


def run_fatal_stage(run_directory: Path, configuration: DedicatedConfiguration) -> dict:
    """Runs the real Dedicated Root initialization fatal caused by an owned Realm UDP socket."""
    log_path = run_directory / "fatal" / "server.log"
    log_path.parent.mkdir(parents=True, exist_ok=True)
    blocker = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    process: subprocess.Popen | None = None
    command = ["dotnet", str(SERVER_PROGRAM), "--Process", str(DEDICATED_PROCESS_ID)]
    try:
        try:
            blocker.bind((configuration.realm_address, configuration.realm_port))
        except OSError as error:
            raise RunnerError(
                f"Unable to bind the owned fatal-test endpoint "
                f"{configuration.realm_address}:{configuration.realm_port}: {error}") from error
        log_file = log_path.open("w", encoding="utf-8")
        try:
            process = subprocess.Popen(
                command, cwd=SERVER_DIRECTORY, stdout=log_file, stderr=subprocess.STDOUT,
                start_new_session=(os.name == "posix"),
            )
        finally:
            log_file.close()
        try:
            exit_code = process.wait(timeout=FATAL_TIMEOUT_SECONDS)
        except subprocess.TimeoutExpired as error:
            raise RunnerError(
                "The Dedicated Root initialization fatal did not exit within its timeout.") from error
    finally:
        blocker.close()
        if process is not None and process.poll() is None:
            _stop_process_group(process)
    text = _read_ready_log(log_path)
    if exit_code == 0:
        raise RunnerError("The Dedicated Root initialization fatal exited successfully (code 0).")
    result = validate_fatal_log(text, configuration)
    result["exit_code"] = exit_code
    result["log"] = str(log_path)
    result["command"] = command
    return result

def run_e2e_stage(run_directory: Path, configuration: DedicatedConfiguration,
                  build_configuration: str = "Debug") -> dict:
    e2e_directory = run_directory / "server-e2e"
    command = [
        sys.executable, str(SERVER_E2E_RUNNER), "--configuration", build_configuration,
        "--process-id", str(DEDICATED_PROCESS_ID), "--zone", str(configuration.zone),
        "--valid-map-id", str(configuration.valid_map_id), "--output-directory", str(e2e_directory),
    ]
    started_ns = time.time_ns()
    console = run_directory / "server-e2e-console.log"
    exit_code = run_command(command, console, timeout=600)
    if exit_code != 0:
        raise RunnerError(f"Server E2E exited {exit_code}; see {e2e_directory} and {console}.")
    e2e = _load_server_e2e_module()
    report = e2e_directory / "results.xml"
    e2e.validate_nunit_report(report, e2e.EXPECTED_TESTS, test_started_ns=started_ns)
    try:
        e2e_environment = json.loads((e2e_directory / "environment.json").read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise RunnerError(f"Server E2E environment evidence is invalid: {error}") from error
    if not isinstance(e2e_environment, dict) \
            or e2e_environment.get("server_process_id") != DEDICATED_PROCESS_ID \
            or e2e_environment.get("run_status") != "passed":
        raise RunnerError("Server E2E evidence does not describe the passed Process 9999 run.")
    validate_dedicated_server_log((e2e_directory / "server.log").read_text(
        encoding="utf-8", errors="replace"), configuration.root_ids)
    summary = parse_nunit_report(report)
    build_log = run_directory / "build.log"
    shutil.copyfile(e2e_directory / "runner.log", build_log)
    return {**summary, "output_directory": str(e2e_directory), "runner_console": str(console),
            "command": command, "build_log": str(build_log), "build_exit_code": 0}


def run_unity_compile_stage(run_directory: Path, editor: ResolvedEditor) -> dict:
    log_path = run_directory / "unity" / "compile.log"
    json_path = run_directory / "unity" / "compile.json"
    log_path.parent.mkdir(parents=True, exist_ok=True)
    unity = shutil.which("unity")
    if unity is None:
        raise RunnerError("The Unity CLI `unity` is not on PATH.")
    command = [
        unity, "run", str(UNITY_PROJECT), "--editor-path", str(editor.bundle),
        "--timeout", str(UNITY_COMPILE_TIMEOUT_SECONDS), "--log-file", str(log_path),
        "--no-tail", "--format", "json", "--", "-nographics",
    ]
    exit_code = run_command(command, json_path, timeout=UNITY_COMPILE_TIMEOUT_SECONDS + 60)
    if exit_code != 0:
        raise RunnerError(f"Unity compile exited {exit_code}; see {log_path}.")
    try:
        raw = json_path.read_text(encoding="utf-8")
        start = raw.find("{")
        if start < 0:
            raise ValueError("no JSON object found")
        payload = json.loads(raw[start:])
    except (OSError, ValueError, json.JSONDecodeError) as error:
        raise RunnerError(f"Unity compile JSON is invalid: {json_path}: {error}") from error
    if not isinstance(payload, dict) or payload.get("success") is not True:
        raise RunnerError(f"Unity compile did not report success: {json_path}.")
    if not log_path.is_file():
        raise RunnerError(f"Unity compile log is missing: {log_path}")
    errors = log_path.read_text(encoding="utf-8", errors="replace").count("error CS")
    if errors:
        raise RunnerError(f"Unity compile log contains {errors} error CS line(s): {log_path}.")
    return {
        "exit_code": exit_code, "success": True, "error_cs": 0,
        "log": str(log_path), "json": str(json_path), "editor": str(editor.executable),
        "command": command,
    }


def run_editmode_stage(run_directory: Path, editor: ResolvedEditor) -> dict:
    started_ns = time.time_ns()
    results_directory = run_directory / "unity" / "editmode"
    console = run_directory / "unity" / "editmode-console.log"
    command = [sys.executable, str(EDITMODE_RUNNER), "--editor", str(editor.executable),
               "--timeout", str(EDITMODE_TIMEOUT_SECONDS),
               "--results-dir", str(results_directory)]
    exit_code = run_command(command, console, timeout=EDITMODE_TIMEOUT_SECONDS + 60)
    if exit_code != 0:
        raise RunnerError(f"Unity EditMode runner exited {exit_code}; see {console}.")
    results = results_directory / "results.xml"
    log = results_directory / "editor.log"
    try:
        if results.stat().st_mtime_ns < started_ns:
            raise RunnerError("Unity EditMode report predates this stage; refusing stale evidence.")
        if log.stat().st_mtime_ns < started_ns:
            raise RunnerError("Unity EditMode log predates this stage; refusing stale evidence.")
    except OSError as error:
        raise RunnerError(f"Unity EditMode report or log is missing: {error}") from error
    summary = parse_nunit_report(results)
    return {**summary, "console": str(console), "results": str(results),
            "editor_log": str(log), "command": command}



def run_benchmark_stage(run_directory: Path, na_reason: str | None = None) -> dict:
    math_packages = sorted((UNITY_PROJECT / "Library" / "PackageCache").glob("com.unity.mathematics@*"))
    if len(math_packages) != 1:
        raise RunnerError("Expected exactly one Unity.Mathematics package in this worktree.")
    run_id = (f"{BENCHMARK_RUN_ID_PREFIX}-"
              f"{datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')}-{secrets.token_hex(2)}")
    console = run_directory / "benchmark" / "console.log"
    expected_context = benchmark_expected_context()
    command = [
        "dotnet", "run", "--configuration", "Release", "--project", str(BENCHMARK_PROJECT),
        f"-p:UnityMathematicsPackagePath={math_packages[0]}", "--",
        "run", "--id", run_id, "--workload", BENCHMARK_WORKLOAD,
        "--preparation", BENCHMARK_PREPARATION, "--", "--filter", BENCHMARK_FILTER,
    ]
    exit_code = run_command(command, console, timeout=BENCHMARK_TIMEOUT_SECONDS)
    if exit_code != 0:
        if na_reason is not None and na_reason.strip():
            return {
                "status": "N/A",
                "reason": na_reason.strip(),
                "console": str(console),
                "command": command,
                "exit_code": exit_code,
                "note": "No performance result was obtained; missing/malformed manifests are invalid reports, not N/A.",
            }
        raise RunnerError(f"Formal benchmark exited {exit_code}; see {console}.")
    manifest_path = BENCHMARK_ARTIFACTS / run_id / "manifest.json"
    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise RunnerError(f"Benchmark manifest is missing or invalid: {manifest_path}: {error}") from error
    summary = validate_benchmark_manifest(manifest, run_id, expected_context)
    after_snapshot = compute_worktree_snapshot()
    if any(after_snapshot[key] != expected_context[key]
           for key in ("commit_sha", "worktree_clean", "worktree_diff_hash")):
        raise RunnerError("The worktree changed while the benchmark was running.")
    summary["console"] = str(console)
    summary["artifacts_directory"] = str(manifest_path.parent)
    summary["command"] = command
    summary["expected_context"] = expected_context
    return summary

def _capture_environment(editor_argument: str) -> dict:
    def output(command: list[str]) -> str:
        try:
            return subprocess.run(command, cwd=ROOT, capture_output=True, text=True,
                                  timeout=30, check=True).stdout.strip()
        except (OSError, subprocess.SubprocessError) as error:
            return f"unavailable: {error}"
    project_version = next((line.split(":", 1)[1].strip()
                            for line in (UNITY_PROJECT / "ProjectSettings" / "ProjectVersion.txt")
                            .read_text(encoding="utf-8").splitlines()
                            if line.startswith("m_EditorVersion:")), "unknown")
    return {
        "captured_utc": datetime.now(timezone.utc).isoformat(),
        "os": platform.platform(),
        "architecture": platform.machine(),
        "cpu": _cpu_description(),
        "processor_count": os.cpu_count(),
        "python": sys.version.split()[0],
        "dotnet_sdk": output(["dotnet", "--version"]),
        "unity_project_version": project_version,
        "git_head": output(["git", "rev-parse", "HEAD"]),
        "base_git_head": output(["git", "rev-parse", "HEAD"]),
        "git_branch": output(["git", "branch", "--show-current"]),
        "git_status": output(["git", "status", "--porcelain=v1"]),
        "editor_argument": str(editor_argument),
    }


def _relative_path(value: str) -> str:
    try:
        return str(Path(value).resolve().relative_to(ROOT.resolve()))
    except (ValueError, OSError):
        return str(value)


def write_run_summary(output_directory: Path, evidence: dict, environment: dict) -> None:
    """Writes a compact summary beside the raw evidence, including failed runs."""
    stages = evidence.get("stages", {})
    paths = {"environment.json", "evidence.json", "runner.log"}
    for stage in stages.values():
        if not isinstance(stage, dict):
            continue
        for key in ("path", "output_directory", "runner_console", "console", "log", "json",
                    "results", "editor_log", "artifacts_directory", "manifest", "build_log"):
            if isinstance(stage.get(key), str):
                paths.add(_relative_path(stage[key]))
    limitations = [
        "fatal evidence covers Dedicated Root initialization only; post-Ready worker fatal is not covered",
        "benchmark means are descriptive; no performance conclusion, threshold, or automatic scheduling switch",
    ]
    fatal = stages.get("fatal")
    if isinstance(fatal, dict) and fatal.get("cleanup_exception_observed"):
        limitations.append("fatal path also logged a known NetworkComponentSystem.Destroy NullReferenceException during cleanup")
    benchmark = stages.get("benchmark")
    na_reason = benchmark.get("reason") if isinstance(benchmark, dict) and benchmark.get("status") == "N/A" else None
    summary = {
        "run_id": output_directory.name,
        "status": evidence.get("status"),
        "started_utc": evidence.get("started_utc"),
        "finished_utc": evidence.get("finished_utc"),
        "command": evidence.get("command"),
        "worktree": evidence.get("worktree"),
        "base_commit": environment.get("base_git_head"),
        "environment": environment,
        "configuration_sha256": evidence.get("configuration", {}).get("configuration_sha256", {}),
        "stages": stages,
        "evidence_paths": sorted(paths),
        "failure_stage": evidence.get("failed_stage"),
        "failure": evidence.get("failure"),
        "benchmark_na_reason": na_reason,
        "limitations": limitations,
    }
    write_json(output_directory / "summary.json", summary)
    lines = [
        "# #169 Dedicated Root acceptance run", "",
        f"- run_id: `{summary['run_id']}`",
        f"- status: **{summary['status']}**",
        f"- started / finished: {summary['started_utc']} → {summary['finished_utc']}",
        f"- worktree: `{summary['worktree']}`",
        f"- git: `{environment.get('git_branch')}` @ `{environment.get('git_head')}`; base `{environment.get('base_git_head')}`",
        f"- OS / arch / CPU: {environment.get('os')} / {environment.get('architecture')} / {environment.get('cpu')}",
        f"- CPU count: {environment.get('processor_count')}; .NET SDK: {environment.get('dotnet_sdk')}; Unity project: {environment.get('unity_project_version')}",
        f"- top-level command: {summary['command']}",
    ]
    if evidence.get("failure"):
        lines.append(f"- FAILED stage `{evidence.get('failed_stage')}`: {evidence['failure']}")
    lines += ["", "## Stage results", ""]
    for name, stage in stages.items():
        if not isinstance(stage, dict):
            lines.append(f"- {name}: {stage}")
        elif name == "server-e2e":
            lines.append(f"- server-e2e: {stage.get('passed')}/{stage.get('total')} passed; {stage.get('output_directory')}")
        elif name == "stop":
            lines.append(
                f"- stop: exit {stage.get('exit_code')} in "
                f"{float(stage.get('sigterm_to_exit_ms') or 0):.3f}ms; "
                f"bound {stage.get('bound_milliseconds')}ms")
        elif name == "fatal":
            lines.append(f"- fatal: Dedicated Root {stage.get('root_id')} init, exit {stage.get('exit_code')}, cleanup_exception_observed={stage.get('cleanup_exception_observed')}")
        elif name == "unity-compile":
            lines.append(f"- unity-compile: success={stage.get('success')}, error_cs={stage.get('error_cs')}")
        elif name == "editmode":
            lines.append(f"- editmode: {stage.get('passed')}/{stage.get('total')} passed; {stage.get('results')}")
        elif name == "benchmark":
            if stage.get("status") == "N/A":
                lines.append(f"- benchmark: N/A — {stage.get('reason')}")
            else:
                lines.append(f"- benchmark: {stage.get('run_id')} — {len(stage.get('mean_nanoseconds', []))} cases")
        else:
            lines.append(f"- {name}: {stage}")
    lines += ["", "## Limits", ""] + [f"- {item}" for item in limitations]
    lines += ["", "Raw stages, commands and paths are in `summary.json` / `evidence.json`.", ""]
    (output_directory / "summary.md").write_text("\n".join(lines), encoding="utf-8")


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


def assert_configuration_unchanged(reference: DedicatedConfiguration) -> None:
    current = validate_configuration()
    if current.configuration_sha256 != reference.configuration_sha256:
        raise RunnerError("ServerRes configuration changed while this run was executing.")


def run_all(editor_argument: str, output_directory: Path, build_configuration: str = "Debug",
            benchmark_na_reason: str | None = None) -> int:
    output_directory.mkdir(parents=True, exist_ok=True)
    environment = _capture_environment(editor_argument)
    write_json(output_directory / "environment.json", environment)
    evidence = {
        "schema": 1,
        "status": "running",
        "started_utc": datetime.now(timezone.utc).isoformat(),
        "command": [sys.executable, *sys.argv],
        "build_configuration": build_configuration,
        "worktree": str(ROOT),
        "stages": {},
    }
    evidence_path = output_directory / "evidence.json"

    def record(stage, value):
        evidence["stages"][stage] = value
        write_json(evidence_path, evidence)

    current_stage = "configuration"
    try:
        editor = resolve_editor(editor_argument)
        configuration = validate_configuration()
        evidence["configuration"] = {
            "root_ids": list(configuration.root_ids),
            "root_names": configuration.root_names,
            "realm_root_id": configuration.realm_root_id,
            "realm_name": configuration.realm_name,
            "zone": configuration.zone,
            "valid_map_id": configuration.valid_map_id,
            "configuration_sha256": configuration.configuration_sha256,
            "environment": environment,
        }
        write_json(evidence_path, evidence)
        current_stage = "server-e2e"
        record(current_stage, run_e2e_stage(output_directory, configuration, build_configuration))
        assert_configuration_unchanged(configuration)
        current_stage = "stop"
        record(current_stage, run_stop_stage(output_directory, configuration))
        assert_configuration_unchanged(configuration)
        current_stage = "fatal"
        record(current_stage, run_fatal_stage(output_directory, configuration))
        assert_configuration_unchanged(configuration)
        current_stage = "unity-compile"
        record(current_stage, run_unity_compile_stage(output_directory, editor))
        current_stage = "editmode"
        record(current_stage, run_editmode_stage(output_directory, editor))
        current_stage = "benchmark"
        record(current_stage, run_benchmark_stage(output_directory, benchmark_na_reason))
        current_stage = "config-audit"
        assert_configuration_unchanged(configuration)
        evidence["status"] = "passed"
        evidence["finished_utc"] = datetime.now(timezone.utc).isoformat()
        write_json(evidence_path, evidence)
        return 0
    except (Exception, KeyboardInterrupt) as error:
        evidence["status"] = "failed"
        evidence["failed_stage"] = current_stage
        evidence["failure"] = str(error)
        evidence["finished_utc"] = datetime.now(timezone.utc).isoformat()
        write_json(evidence_path, evidence)
        print(f"Sprint-3 evidence run failed: {error}", file=sys.stderr)
        return 1
    finally:
        write_run_summary(output_directory, evidence, environment)


def _new_output_directory() -> Path:
    DEFAULT_RESULTS_ROOT.mkdir(parents=True, exist_ok=True)
    while True:
        candidate = DEFAULT_RESULTS_ROOT / (
            f"{datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')}-{secrets.token_hex(4)}")
        if not candidate.exists():
            return candidate


def validate_output_override(path: Path) -> Path:
    resolved = path.resolve()
    if not resolved.is_relative_to(DEFAULT_RESULTS_ROOT.resolve()):
        raise RunnerError(
            f"--output must be inside {DEFAULT_RESULTS_ROOT}; got {resolved}")
    return resolved


def main(arguments=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", required=True,
                        help="Unity 6000.3.6f1 executable or .app bundle")
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Debug")
    parser.add_argument("--output", type=Path,
                        help="New evidence directory under LocalArtifacts/root-scheduling-sprint3/")
    parser.add_argument("--benchmark-na-reason",
                        help="Record benchmark N/A after a completed, unavailable benchmark attempt")
    options = parser.parse_args(arguments)
    try:
        output = validate_output_override(options.output) if options.output is not None \
            else _new_output_directory()
    except RunnerError as error:
        print(str(error), file=sys.stderr)
        return 1
    if output.exists():
        print(f"Output directory already exists: {output}", file=sys.stderr)
        return 1
    output.mkdir(parents=True, exist_ok=False)
    log_path = output / "runner.log"
    try:
        with log_path.open("a", encoding="utf-8") as log:
            with contextlib.redirect_stdout(Tee(sys.stdout, log)), \
                    contextlib.redirect_stderr(Tee(sys.stderr, log)):
                print(f"Sprint-3 Dedicated Root evidence: {output}", flush=True)
                code = run_all(options.editor, output, options.configuration,
                               options.benchmark_na_reason)
                print(f"Sprint-3 runner exit code: {code}", flush=True)
                return code
    except (OSError, RunnerError) as error:
        print(f"Sprint-3 runner failed before evidence initialization: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
