#!/usr/bin/env python3
"""Collect Windows or Ubuntu Server platform evidence for Sprint 4 (#48/#181)."""

from __future__ import annotations

import argparse
import contextlib
import datetime
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import platform
import secrets
import shutil
import signal
import socket
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.request
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[3]
DEFAULT_RESULTS_ROOT = ROOT / "LocalArtifacts" / "server-platform-sprint4"
PLATFORMS = ("windows", "ubuntu")
SOURCE_ISSUE = 48
UBUNTU_ACCEPTANCE_ISSUE = 181
SPRINT3_RUNNER = ROOT / "SpintTest" / "root-scheduling" / "Sprint-3" / "run.py"
SERVER_PROGRAM = ROOT / "Bin" / "App.dll"
SERVER_SOLUTION = ROOT / "Server" / "Server.sln"
SERVER_E2E_RUNNER = ROOT / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "run.py"
BENCHMARK_PROJECT = ROOT / "BlissBenchMark" / "BlissBenchmark.csproj"
BENCHMARK_ARTIFACTS = ROOT / "BlissBenchMark" / "artifacts"
CONFIG_DIRECTORY = ROOT / "ServerRes" / "Configs"
GENERATED_CONFIG_DIRECTORY = ROOT / "Server" / "Model" / "Server" / "Generated" / "Configs"
TOOLS_CONFIGS = ROOT / "Tools" / "Configs"

MAIN_PROCESS_ID = 1
DEDICATED_PROCESS_ID = 9999
READY_TEXT = "Server Init Success"
READY_TIMEOUT_SECONDS = 60
E2E_TIMEOUT_SECONDS = 900
FATAL_TIMEOUT_SECONDS = 30
STOP_DEADLINE_MILLISECONDS = 5000
BENCHMARK_TIMEOUT_SECONDS = 1800
BENCHMARK_RUN_ID_PREFIX = "issue48-root-modes"
BENCHMARK_FILTER = "*RootSchedulingModeBenchmark*"
BENCHMARK_WORKLOAD = (
    "Complete one MainThread or DedicatedThread frame over 1/10/100 top-level Roots, "
    "each with one child Root and two active GameplayWorlds"
)
BENCHMARK_PREPARATION = (
    "Build all Roots through RootManager.Create with the initialization gate, "
    "then measure one World frame plus completion wait; setup and cleanup are outside the benchmark"
)
TEST_FILTER = (
    "FullyQualifiedName~RootSchedulingTests|FullyQualifiedName~RootLifecycleTests|"
    "FullyQualifiedName~RootOwnerMailboxTests|FullyQualifiedName~RootPulseTimeTests|"
    "FullyQualifiedName~DualSchedulingBusinessTests|FullyQualifiedName~IdGeneratorOwnershipTests"
)
SERVER_E2E_REAL_TEST_PREFIX = "Bliss.ServerE2ETest.ServerE2ETests."
SERVER_E2E_READINESS_TEST_PREFIX = "Bliss.ServerE2ETest.ServerE2EReadinessTests."

# Sum of the per-stage timeouts. The workflow-level timeout must stay above this.
STAGE_TIMEOUT_SECONDS = {
    "environment": 120,
    "config_regeneration": 600,
    "build": 900,
    "analyzer_tests": 600,
    "unit_tests": 900,
    "gameplay_integration_tests": 1200,
    "server_e2e": E2E_TIMEOUT_SECONDS,
    "stop": 120,
    "fatal": 120,
    "benchmark": BENCHMARK_TIMEOUT_SECONDS,
}


class RunnerError(RuntimeError):
    """A stage did not produce valid evidence."""


def _validate_platform_host(platform: str, host_os_name: str | None = None,
                            host_sys_platform: str | None = None) -> None:
    """Refuse to collect one platform's evidence on a different host OS."""
    host_os_name = os.name if host_os_name is None else host_os_name
    host_sys_platform = sys.platform if host_sys_platform is None else host_sys_platform
    if platform == "windows":
        if host_os_name != "nt":
            raise RunnerError("Sprint 4 windows evidence requires Windows; refusing to run on this host.")
        return
    if platform == "ubuntu":
        if not host_sys_platform.startswith("linux"):
            raise RunnerError("Sprint 4 ubuntu evidence requires Linux; refusing to run on this host.")
        return
    raise RunnerError(f"Unsupported Sprint 4 platform: {platform!r}")


def utc_now() -> str:
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def write_json(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2, sort_keys=True) + "\n",
                    encoding="utf-8")


def _read_json(path: Path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        raise RunnerError(f"Unable to read JSON {path}: {error}") from error


def _load_module(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    if spec is None or spec.loader is None:
        raise RunnerError(f"Unable to load module {path}")
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


SPRINT3 = _load_module("issue48_reused_sprint3_runner", SPRINT3_RUNNER)
SERVER_E2E = _load_module("issue48_server_e2e_runner", SERVER_E2E_RUNNER)


def _git_bytes(arguments: list[str]) -> bytes:
    result = subprocess.run(["git", *arguments], cwd=ROOT, capture_output=True, check=False)
    if result.returncode != 0:
        raise RunnerError(
            f"git {' '.join(arguments)} failed: {result.stderr.decode(errors='replace').strip()}")
    return result.stdout


def _safe_output(command: list[str], cwd: Path = ROOT) -> str:
    try:
        return subprocess.run(command, cwd=cwd, capture_output=True, text=True, timeout=30,
                              check=True).stdout.strip()
    except (OSError, subprocess.SubprocessError) as error:
        return f"unavailable: {error}"


def _windows_creation_flags() -> int:
    if os.name != "nt":
        return 0
    return getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)


def _kill_owned_tree(process: subprocess.Popen) -> None:
    """Kill only the process tree belonging to this Popen."""
    if process.poll() is not None:
        return
    if os.name == "nt":
        try:
            subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"],
                           capture_output=True, text=True, timeout=15)
        except (OSError, subprocess.SubprocessError):
            pass
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    try:
        process.wait(timeout=5)
    except subprocess.TimeoutExpired:
        try:
            process.kill()
        except OSError:
            pass
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            pass


def run_command(command: list[str], log_path: Path, *, timeout: int, cwd: Path = ROOT,
                env: dict | None = None) -> dict:
    """Run one owned command, write its console to log_path and return exit info."""
    log_path.parent.mkdir(parents=True, exist_ok=True)
    started = time.monotonic()
    print("$ " + subprocess.list2cmdline([str(part) for part in command]), flush=True)
    with log_path.open("w", encoding="utf-8", errors="replace") as log:
        log.write("$ " + subprocess.list2cmdline([str(part) for part in command]) + "\n")
        log.flush()
        process = subprocess.Popen(
            [str(part) for part in command], cwd=str(cwd), env=env, stdout=log,
            stderr=subprocess.STDOUT, creationflags=_windows_creation_flags(),
            start_new_session=(os.name == "posix"),
        )
        try:
            exit_code = process.wait(timeout=timeout)
        except subprocess.TimeoutExpired as error:
            _kill_owned_tree(process)
            raise RunnerError(f"Timed out after {timeout}s: {log_path}") from error
        except BaseException:
            _kill_owned_tree(process)
            raise
    return {"exit_code": exit_code, "duration_ms": round((time.monotonic() - started) * 1000, 3),
            "log": str(log_path), "command": [str(part) for part in command]}


def _dotnet_environment() -> dict:
    environment = os.environ.copy()
    environment.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    environment.setdefault("DOTNET_NOLOGO", "1")
    return environment


def _append_local_exclude(entry: str) -> str:
    """Add an ignored local path to .git/info/exclude; return its absolute file path."""
    raw = subprocess.check_output(["git", "rev-parse", "--git-path", "info/exclude"],
                                  cwd=ROOT, text=True).strip()
    path = Path(raw)
    if not path.is_absolute():
        path = (ROOT / path).resolve()
    path.parent.mkdir(parents=True, exist_ok=True)
    text = path.read_text(encoding="utf-8", errors="replace") if path.exists() else ""
    if entry.strip() not in {line.strip() for line in text.splitlines()}:
        with path.open("a", encoding="utf-8") as handle:
            if text and not text.endswith("\n"):
                handle.write("\n")
            handle.write(entry.rstrip("\n") + "\n")
    return str(path)


def prepare_unity_mathematics() -> dict:
    """Fetch the lock-matched Unity.Mathematics package into the ignored Library path."""
    lock = _read_json(ROOT / "Unity" / "Packages" / "packages-lock.json")
    version = lock.get("dependencies", {}).get("com.unity.mathematics", {}).get("version")
    if not isinstance(version, str) or not all(part.isdigit() for part in version.split(".")):
        raise RunnerError(f"Unsupported Unity.Mathematics version: {version!r}")
    cache = ROOT / "Unity" / "Library" / "PackageCache"
    target = cache / f"com.unity.mathematics@{version}"
    package_json = target / "package.json"
    asmdef = target / "Unity.Mathematics" / "Unity.Mathematics.asmdef"
    downloaded = False
    if not (package_json.is_file() and asmdef.is_file()):
        cache.mkdir(parents=True, exist_ok=True)
        archive = cache / f"com.unity.mathematics-{version}.tgz"
        url = ("https://packages.unity.com/com.unity.mathematics/#/com.unity.mathematics-"
               f"{version}.tgz").replace("/#/", "/-/")
        urllib.request.urlretrieve(url, archive)
        with tempfile.TemporaryDirectory() as temporary:
            with tarfile.open(archive) as bundle:
                bundle.extractall(temporary)
            candidates = [item for item in Path(temporary).iterdir() if item.is_dir()]
            source = next((item for item in candidates
                           if (item / "Unity.Mathematics" / "Unity.Mathematics.asmdef").is_file()), None)
            if source is None:
                raise RunnerError(f"Unity.Mathematics {version} archive has no runtime assembly.")
            if target.exists():
                shutil.rmtree(target)
            target.mkdir(parents=True)
            for child in source.iterdir():
                if child.is_dir():
                    shutil.copytree(child, target / child.name)
                else:
                    shutil.copy2(child, target / child.name)
        downloaded = True
    metadata = _read_json(package_json)
    if metadata.get("version") != version:
        raise RunnerError(
            f"Unity.Mathematics package version mismatch: lock={version}, package={metadata.get('version')}")
    exclude = _append_local_exclude("Unity/Library/")
    _append_local_exclude("obj/")
    return {"version": version, "package_path": str(target), "downloaded": downloaded,
            "local_exclude": exclude}


def _github_context() -> dict:
    context = {name: os.environ.get(name) for name in (
        "GITHUB_SHA", "GITHUB_REF", "GITHUB_RUN_ID", "GITHUB_RUN_ATTEMPT", "GITHUB_JOB",
        "GITHUB_WORKFLOW", "GITHUB_EVENT_NAME", "GITHUB_REPOSITORY", "GITHUB_SERVER_URL")}
    server = context.get("GITHUB_SERVER_URL")
    repository = context.get("GITHUB_REPOSITORY")
    run_id = context.get("GITHUB_RUN_ID")
    if server and repository and run_id:
        context["run_url"] = f"{server}/{repository}/actions/runs/{run_id}"
    return context


def _linux_processor_description(text: str):
    """First Linux /proc/cpuinfo model name or Hardware value, matching the C# capture."""
    for line in text.splitlines():
        if line.lower().startswith(("model name", "hardware")):
            return line.split(":", 1)[-1].strip()
    return None


def _processor_description() -> str:
    if sys.platform.startswith("linux"):
        try:
            text = Path("/proc/cpuinfo").read_text(encoding="utf-8", errors="replace")
        except OSError:
            text = ""
        description = _linux_processor_description(text)
        if description:
            return description
    return os.environ.get("PROCESSOR_IDENTIFIER") or platform.processor() or platform.machine()


def capture_environment(prepared: dict) -> dict:
    head = _safe_output(["git", "rev-parse", "HEAD"])
    provided = os.environ.get("GITHUB_SHA")
    if provided and provided != head:
        raise RunnerError(f"GITHUB_SHA {provided!r} does not match git HEAD {head!r}.")
    return {
        "captured_utc": utc_now(),
        "os": platform.platform(),
        "architecture": platform.machine(),
        "processor_count": os.cpu_count(),
        "cpu": _processor_description(),
        "python": sys.version.split()[0],
        "dotnet_sdk": _safe_output(["dotnet", "--version"]),
        "dotnet_sdks": _safe_output(["dotnet", "--list-sdks"]),
        "dotnet_runtimes": _safe_output(["dotnet", "--list-runtimes"]),
        "dotnet_path": shutil.which("dotnet"),
        "git_head": head,
        "git_branch": _safe_output(["git", "rev-parse", "--abbrev-ref", "HEAD"]),
        "git_status": _safe_output(["git", "status", "--porcelain=v1", "--untracked-files=all"]),
        "core_autocrlf": _safe_output(["git", "config", "--get", "core.autocrlf"]),
        "github": _github_context(),
        "runner": {name: os.environ.get(name) for name in (
            "ImageOS", "ImageVersion", "RUNNER_ARCH", "RUNNER_OS", "RUNNER_NAME")},
        "unity_mathematics": prepared,
    }


def _snapshot_config_files() -> dict[str, bytes]:
    files = {}
    for directory in (CONFIG_DIRECTORY, GENERATED_CONFIG_DIRECTORY):
        for path in sorted(directory.rglob("*")):
            if path.is_file() and path.suffix.lower() in (".json", ".cs"):
                files[str(path.relative_to(ROOT)).replace(os.sep, "/")] = path.read_bytes()
    return files


def _normalise_newlines(text: str) -> str:
    return text.replace("\r\n", "\n").replace("\r", "\n")


def _classify_config_change(relative: str, before: bytes, after: bytes) -> None:
    """Allow only the reviewed line-ending/trailing-newline baseline; raise otherwise."""
    a = _normalise_newlines(before.decode("utf-8"))
    b = _normalise_newlines(after.decode("utf-8"))
    if relative.startswith("ServerRes/Configs/") and relative.endswith(".json"):
        if not (b == a or b == a + "\n"):
            raise RunnerError(f"Generated JSON differs beyond the approved newline baseline: {relative}")
        try:
            if json.loads(a) != json.loads(b):
                raise RunnerError(f"Generated JSON is not semantically identical: {relative}")
        except json.JSONDecodeError as error:
            raise RunnerError(f"Generated JSON is invalid {relative}: {error}") from error
        return
    if relative.startswith("Server/Model/Server/Generated/Configs/") and relative.endswith(".cs"):
        if b != a:
            raise RunnerError(f"Generated C# differs beyond line-ending normalization: {relative}")
        return
    raise RunnerError(f"Unexpected file changed during configuration regeneration: {relative}")


def run_config_regeneration(run_directory: Path) -> dict:
    """Regenerate the Server configuration, validate the known baseline and restore it."""
    before = _snapshot_config_files()
    before_status = _git_bytes(["status", "--porcelain=v1", "--untracked-files=all"]).decode()
    if before_status.strip():
        raise RunnerError(f"Worktree must be clean before config regeneration: {before_status!r}")

    generated_root = TOOLS_CONFIGS / "Generate"
    command = [
        "dotnet", str(TOOLS_CONFIGS / "Luban" / "Luban.dll"), "--conf", "luban.conf",
        "-x", "outputCodeDir=./Generate/Codes/s/csharp",
        "-x", "outputDataDir=./Generate/Datas/s/json",
        "-t", "server", "-d", "json", "-c", "cs-dotnet-json",
    ]
    logs = run_directory / "config"
    generator = run_command(command, logs / "luban.log", timeout=STAGE_TIMEOUT_SECONDS["config_regeneration"],
                            cwd=TOOLS_CONFIGS)
    if generator["exit_code"]:
        raise RunnerError(f"Luban generation exited {generator['exit_code']}: {generator['log']}")
    normalizer = run_command(
        [sys.executable, str(ROOT / "Tools" / "ProjectChecks" / "normalize_generated.py"),
         str(generated_root / "Codes" / "s" / "csharp"),
         str(generated_root / "Datas" / "s" / "json")],
        logs / "normalize.log", timeout=300)
    if normalizer["exit_code"]:
        raise RunnerError(f"normalize_generated exited {normalizer['exit_code']}: {normalizer['log']}")
    json_source = generated_root / "Datas" / "s" / "json"
    cs_source = generated_root / "Codes" / "s" / "csharp"
    if not json_source.is_dir() or not cs_source.is_dir():
        raise RunnerError("Luban did not produce the expected server output directories.")
    shutil.copytree(json_source, CONFIG_DIRECTORY, dirs_exist_ok=True)
    shutil.copytree(cs_source, GENERATED_CONFIG_DIRECTORY, dirs_exist_ok=True)

    after = _snapshot_config_files()
    changed = sorted(name for name in after if before.get(name) != after[name])
    added = sorted(set(after) - set(before))
    removed = sorted(set(before) - set(after))
    if added or removed:
        raise RunnerError(f"Regeneration added/removed files: added={added}, removed={removed}")
    for name in changed:
        _classify_config_change(name, before[name], after[name])
        destination = logs / "generated-after" / name
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(after[name])

    restore_paths = changed
    if restore_paths:
        subprocess.run(["git", "restore", "--", *restore_paths], cwd=ROOT, check=True)
    clean_after = _git_bytes(["status", "--porcelain=v1", "--untracked-files=all"]).decode()
    if clean_after.strip():
        raise RunnerError(f"Worktree is not clean after config restore: {clean_after!r}")
    restored_bytes_equal = all((ROOT / name).read_bytes() == before[name] for name in changed)
    if not restored_bytes_equal:
        raise RunnerError("Restored configuration bytes differ from the pre-generation baseline.")

    configuration = SPRINT3.validate_configuration()
    configuration_fields = {
        "root_ids": list(configuration.root_ids), "root_names": configuration.root_names,
        "realm_root_id": configuration.realm_root_id, "realm_name": configuration.realm_name,
        "zone": configuration.zone, "valid_map_id": configuration.valid_map_id,
        "realm_address": configuration.realm_address, "realm_port": configuration.realm_port,
        "configuration_sha256": configuration.configuration_sha256,
    }
    return {
        "command": generator["command"], "normalizer_command": normalizer["command"],
        "generator_exit_code": generator["exit_code"], "normalizer_exit_code": normalizer["exit_code"],
        "changed_files": changed, "baseline": "reviewed newline-only change; all changes restored",
        "restored_files": restore_paths, "worktree_clean_after": True,
        "generated_csharp_changed": [name for name in changed if name.endswith(".cs")],
        "configuration": configuration_fields,
    }


def _load_server_e2e():
    return SERVER_E2E


def _check_endpoints() -> None:
    e2e = _load_server_e2e()
    e2e.check_udp_endpoints(e2e.discover_process_endpoints(CONFIG_DIRECTORY, DEDICATED_PROCESS_ID))


def parse_trx_report(path: Path) -> dict:
    """Validate one VSTest TRX report: every recorded test must have passed."""
    path = Path(path)
    if not path.is_file():
        raise RunnerError(f"TRX report is missing: {path}")
    try:
        root = ET.parse(path).getroot()
    except (ET.ParseError, OSError) as error:
        raise RunnerError(f"TRX report is malformed: {path}: {error}") from error
    results = [item for item in root.iter() if item.tag.split("}")[-1] == "UnitTestResult"]
    if not results:
        raise RunnerError(f"TRX report contains no test results: {path}")
    names = [item.get("testName") for item in results]
    identities = [item.get("testId") for item in results]
    if any(not name for name in names) or any(not identity for identity in identities):
        raise RunnerError(f"TRX report has a result without a test name or test id: {path}")
    if len(set(identities)) != len(identities):
        raise RunnerError(f"TRX report has duplicate test ids: {path}")
    outcomes = [item.get("outcome") for item in results]
    if any(outcome != "Passed" for outcome in outcomes):
        raise RunnerError(f"TRX report contains a non-passing result: {path}")
    counters = next((item for item in root.iter() if item.tag.split("}")[-1] == "Counters"), None)
    if counters is not None:
        total = int(counters.get("total", "0") or "0")
        passed = int(counters.get("passed", "0") or "0")
        if total != len(results) or passed != len(results):
            raise RunnerError(f"TRX counters disagree with the result rows: {path}")
    return {"path": str(path), "total": len(results), "passed": len(results), "test_names": names}


def _run_dotnet_tests(name: str, project: str, arguments: list[str], run_directory: Path,
                      timeout: int, mathematics_path: str | None,
                      configuration: str = "Debug") -> dict:
    stage_directory = run_directory / name
    stage_directory.mkdir(parents=True, exist_ok=True)
    command = ["dotnet", "test", str(ROOT / project), "--configuration", configuration]
    if mathematics_path:
        command.append(f"-p:UnityMathematicsPackagePath={mathematics_path}")
    command += arguments
    command += ["--logger", "trx;LogFileName=results.trx",
                "--results-directory", str(stage_directory)]
    result = run_command(command, stage_directory / "console.log", timeout=timeout,
                         env=_dotnet_environment())
    if result["exit_code"]:
        raise RunnerError(f"{name} exited {result['exit_code']}: {result['log']}")
    report = parse_trx_report(stage_directory / "results.trx")
    return {"exit_code": 0, "duration_ms": result["duration_ms"], "log": result["log"],
            "command": result["command"],
            "trx": str(stage_directory / "results.trx"), "counts": {
                "total": report["total"], "passed": report["passed"]}}


def _validate_dedicated_text(text: str, configuration) -> int:
    return SPRINT3.validate_dedicated_server_log(text, configuration.root_ids)


def _wait_for_ready(process: subprocess.Popen, log_path: Path) -> str:
    deadline = time.monotonic() + READY_TIMEOUT_SECONDS
    while time.monotonic() < deadline:
        try:
            text = log_path.read_text(encoding="utf-8", errors="replace")
        except OSError as error:
            raise RunnerError(f"Unable to read Server log {log_path}: {error}") from error
        if READY_TEXT in text:
            if process.poll() is not None:
                raise RunnerError("The Server exited while emitting its readiness line.")
            return text
        if process.poll() is not None:
            raise RunnerError(
                f"Server exited before readiness with code {process.returncode}; see {log_path}.")
        time.sleep(0.05)
    raise RunnerError(f"Server readiness timed out after {READY_TIMEOUT_SECONDS}s; see {log_path}.")


def _start_server(log_path: Path) -> subprocess.Popen:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    handle = log_path.open("w", encoding="utf-8")
    try:
        return subprocess.Popen(
            ["dotnet", str(SERVER_PROGRAM), "--Process", str(DEDICATED_PROCESS_ID)],
            cwd=str(ROOT / "Bin"), stdout=handle, stderr=subprocess.STDOUT,
            creationflags=_windows_creation_flags(), start_new_session=(os.name == "posix"),
        )
    finally:
        handle.close()


def run_e2e_stage(run_directory: Path, configuration: str = "Debug") -> dict:
    stage_directory = run_directory / "server-e2e"
    dedicated = SPRINT3.validate_configuration()
    started_ns = time.time_ns()
    command = [sys.executable, str(SERVER_E2E_RUNNER), "--configuration", configuration,
               "--process-id", str(DEDICATED_PROCESS_ID), "--zone", str(dedicated.zone),
               "--valid-map-id", str(dedicated.valid_map_id),
               "--output-directory", str(stage_directory)]
    # Do not create stage_directory here: the E2E runner creates it and rejects an existing path.
    log = run_directory / "server-e2e-console.log"
    result = run_command(command, log, timeout=E2E_TIMEOUT_SECONDS)
    if result["exit_code"]:
        raise RunnerError(f"Server E2E exited {result['exit_code']}; see {stage_directory}")
    report = SPRINT3.parse_nunit_report(stage_directory / "results.xml")
    names = report["test_names"]
    expected = set(SERVER_E2E.EXPECTED_TESTS)
    if set(names) != expected:
        raise RunnerError(
            f"Server E2E test names differ from EXPECTED_TESTS: got={sorted(names)!r}, "
            f"expected={sorted(expected)!r}")
    real = [name for name in sorted(expected) if name.startswith(SERVER_E2E_REAL_TEST_PREFIX)]
    readiness = [name for name in sorted(expected)
                 if name.startswith(SERVER_E2E_READINESS_TEST_PREFIX)]
    if len(real) != 3 or len(readiness) != 2:
        raise RunnerError(f"Unexpected Server E2E test split: real={real!r}, readiness={readiness!r}")
    log_text = (stage_directory / "server.log").read_text(encoding="utf-8", errors="replace")
    ready_index = _validate_dedicated_text(log_text, dedicated)
    return {"exit_code": 0, "duration_ms": result["duration_ms"], "log": str(log),
            "command": result["command"],
            "nunit": report["path"], "counts": {"total": report["total"], "passed": report["passed"]},
            "real_process_test_names": real, "in_process_readiness_test_names": readiness,
            "ready_log_line": ready_index, "output_directory": str(stage_directory)}


def _stop_log_assertions(text: str) -> None:
    forbidden = (
        "Root shutdown timeout left a live owner",
        "did not exit before shutdown join timeout",
        "Late fatal report after successful Root shutdown",
    )
    for needle in forbidden:
        if needle in text:
            raise RunnerError(f"Shutdown log contains timeout/failure text: {needle!r}")


def _send_stop_signal(process, platform: str = "windows"):
    """Send the platform's graceful stop signal to the owned Server; return (name, count)."""
    if platform == "windows":
        signals_sent = 0
        for attempt in range(2):
            if process.poll() is not None:
                break
            try:
                os.kill(process.pid, signal.CTRL_BREAK_EVENT)
                signals_sent += 1
            except ProcessLookupError:
                break
            if attempt == 0:
                time.sleep(0.05)
        return "CTRL_BREAK_EVENT", signals_sent
    if process.poll() is not None:
        raise RunnerError("The owned Server exited before SIGTERM could be sent.")
    try:
        os.killpg(process.pid, signal.SIGTERM)
    except ProcessLookupError as error:
        raise RunnerError("The owned Server exited before SIGTERM could be sent.") from error
    return "SIGTERM", 1


def run_stop_stage(run_directory: Path, platform: str = "windows") -> dict:
    stage_directory = run_directory / "lifecycle-stop"
    log_path = stage_directory / "server.log"
    _check_endpoints()
    started = time.monotonic()
    process = _start_server(log_path)
    try:
        ready_text = _wait_for_ready(process, log_path)
        ready_line = _validate_dedicated_text(ready_text, SPRINT3.validate_configuration())
        ready_elapsed_ms = (time.monotonic() - started) * 1000
        signal_started = time.monotonic()
        signal_name, signals_sent = _send_stop_signal(process, platform)
        try:
            exit_code = process.wait(timeout=STOP_DEADLINE_MILLISECONDS / 1000)
        except subprocess.TimeoutExpired as error:
            raise RunnerError(
                f"Server did not exit within {STOP_DEADLINE_MILLISECONDS}ms after {signal_name}.") from error
        stop_elapsed_ms = (time.monotonic() - signal_started) * 1000
        if exit_code != 0:
            raise RunnerError(f"Server exited with code {exit_code} after {signal_name}.")
        if stop_elapsed_ms > STOP_DEADLINE_MILLISECONDS:
            raise RunnerError(
                f"Server stopped after {stop_elapsed_ms:.1f}ms (bound {STOP_DEADLINE_MILLISECONDS}ms).")
        text = log_path.read_text(encoding="utf-8", errors="replace")
        _stop_log_assertions(text)
        return {"exit_code": exit_code, "ready_elapsed_ms": round(ready_elapsed_ms, 3),
                "signal": signal_name, "signal_to_exit_ms": round(stop_elapsed_ms, 3),
                "internal_deadline_ms": STOP_DEADLINE_MILLISECONDS,
                "signals_sent": signals_sent, "ready_log_line": ready_line,
                "log": str(log_path), "command": ["dotnet", str(SERVER_PROGRAM),
                                                  "--Process", str(DEDICATED_PROCESS_ID)]}
    finally:
        if process.poll() is None:
            _kill_owned_tree(process)


def validate_fatal_log_windows(text: str, configuration) -> dict:
    """#48 Windows fatal log: the error text differs from the POSIX SocketException (48)."""
    needles = [
        "End root[Main] with ID 0",
        f"Start root[{configuration.realm_name}] with ID {configuration.realm_root_id}",
        f"Added root with ID {configuration.realm_root_id} to the dedicated thread scheduler.",
        "[FatalCleanup]: Cleanup completed.",
    ]
    cursor = 0
    for needle in needles:
        index = text.find(needle, cursor)
        if index < 0:
            raise RunnerError(f"Windows fatal log is missing ordered text {needle!r}.")
        cursor = index + len(needle)
    if "SocketException (10048)" not in text:
        raise RunnerError("Windows fatal log is missing SocketException (10048).")
    if "SocketException (48)" in text:
        raise RunnerError("Windows fatal log contains a POSIX-style SocketException (48).")
    if READY_TEXT in text:
        raise RunnerError("The fatal Dedicated Root initialization unexpectedly reported readiness.")
    return {"fatal_stage": "Dedicated Root initialization (owned Realm UDP port)",
            "root_id": configuration.realm_root_id,
            "cleanup_exception_observed": "NetworkComponentSystem.Destroy" in text
            and "NullReferenceException" in text}


def validate_fatal_log_linux(text: str, configuration) -> dict:
    """#181 Ubuntu fatal log: Linux EADDRINUSE is SocketException (98)."""
    needles = [
        "End root[Main] with ID 0",
        f"Start root[{configuration.realm_name}] with ID {configuration.realm_root_id}",
        f"Added root with ID {configuration.realm_root_id} to the dedicated thread scheduler.",
        "SocketException (98): Address already in use",
        "[FatalCleanup]: Cleanup completed.",
    ]
    cursor = 0
    for needle in needles:
        index = text.find(needle, cursor)
        if index < 0:
            raise RunnerError(f"Ubuntu fatal log is missing ordered text {needle!r}.")
        cursor = index + len(needle)
    if "SocketException (10048)" in text or "SocketException (48)" in text:
        raise RunnerError("Ubuntu fatal log contains a non-Linux SocketException error code.")
    if READY_TEXT in text:
        raise RunnerError("The fatal Dedicated Root initialization unexpectedly reported readiness.")
    return {"fatal_stage": "Dedicated Root initialization (owned Realm UDP port)",
            "root_id": configuration.realm_root_id,
            "cleanup_exception_observed": "NetworkComponentSystem.Destroy" in text
            and "NullReferenceException" in text}


def run_fatal_stage(run_directory: Path, platform: str = "windows") -> dict:
    stage_directory = run_directory / "fatal"
    log_path = stage_directory / "server.log"
    configuration = SPRINT3.validate_configuration()
    blocker = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    second = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    process = None
    try:
        try:
            blocker.bind((configuration.realm_address, configuration.realm_port))
        except OSError as error:
            raise RunnerError(f"Unable to bind owned fatal endpoint: {error}") from error
        try:
            second.bind((configuration.realm_address, configuration.realm_port))
        except OSError:
            pass
        else:
            raise RunnerError(
                f"{platform.capitalize()} UDP exclusive-bind precondition failed: second bind succeeded.")
        second.close()
        log_path.parent.mkdir(parents=True, exist_ok=True)
        handle = log_path.open("w", encoding="utf-8")
        try:
            process = subprocess.Popen(
                ["dotnet", str(SERVER_PROGRAM), "--Process", str(DEDICATED_PROCESS_ID)],
                cwd=str(ROOT / "Bin"), stdout=handle, stderr=subprocess.STDOUT,
                creationflags=_windows_creation_flags(), start_new_session=(os.name == "posix"))
        finally:
            handle.close()
        try:
            exit_code = process.wait(timeout=FATAL_TIMEOUT_SECONDS)
        except subprocess.TimeoutExpired as error:
            raise RunnerError(
                "The Dedicated Root initialization fatal did not exit within its timeout.") from error
        if exit_code == 0:
            raise RunnerError("The Dedicated Root initialization fatal exited with code 0.")
        text = log_path.read_text(encoding="utf-8", errors="replace")
        result = (validate_fatal_log_windows(text, configuration) if platform == "windows"
                  else validate_fatal_log_linux(text, configuration))
        return {"exit_code": exit_code, "root_id": result["root_id"],
                "cleanup_exception_observed": result["cleanup_exception_observed"],
                "log": str(log_path), "command": ["dotnet", str(SERVER_PROGRAM),
                                                  "--Process", str(DEDICATED_PROCESS_ID)]}
    finally:
        if process is not None and process.poll() is None:
            _kill_owned_tree(process)
        second.close()
        blocker.close()


def _dirty_worktree_is_build_output(status: str) -> bool:
    """True only for untracked MSBuild obj/ files; tracked edits are never allowed."""
    lines = [line for line in status.splitlines() if line.strip()]
    if not lines:
        return True
    for line in lines:
        if not line.startswith("?? "):
            return False
        path = line[3:].replace("\\", "/")
        if "/obj/" not in path and not path.startswith("obj/"):
            return False
    return True


def _architecture_for_manifest() -> str:
    value = platform.machine().lower()
    return {"amd64": "x64", "x86_64": "x64"}.get(value, value)


def _benchmark_expected_context() -> dict:
    snapshot = SPRINT3.compute_worktree_snapshot()
    return {
        **snapshot,
        "dotnet_sdk": _safe_output(["dotnet", "--version"]),
        "architecture": _architecture_for_manifest(),
        "processor_count": os.cpu_count(),
        "cpu": _processor_description(),
        "worktree_status": _safe_output(
            ["git", "status", "--porcelain=v1", "--untracked-files=all"]),
    }


def run_benchmark_stage(run_directory: Path, mathematics_path: str) -> dict:
    stage_directory = run_directory / "benchmark"
    stage_directory.mkdir(parents=True, exist_ok=True)
    build = run_command(
        ["dotnet", "build", str(BENCHMARK_PROJECT), "--configuration", "Release",
         f"-p:UnityMathematicsPackagePath={mathematics_path}"],
        stage_directory / "build.log", timeout=STAGE_TIMEOUT_SECONDS["build"])
    if build["exit_code"]:
        raise RunnerError(f"Release benchmark build exited {build['exit_code']}.")
    run_id = (f"{BENCHMARK_RUN_ID_PREFIX}-{datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')}"
              f"-{secrets.token_hex(2)}")
    result = run_command(
        ["dotnet", "run", "--configuration", "Release", "--project", str(BENCHMARK_PROJECT),
         f"-p:UnityMathematicsPackagePath={mathematics_path}", "--", "run", "--id", run_id,
         "--workload", BENCHMARK_WORKLOAD, "--preparation", BENCHMARK_PREPARATION, "--",
         "--filter", BENCHMARK_FILTER],
        stage_directory / "console.log", timeout=BENCHMARK_TIMEOUT_SECONDS)
    if result["exit_code"]:
        raise RunnerError(f"Benchmark exited {result['exit_code']}: {stage_directory / 'console.log'}")
    manifest_path = BENCHMARK_ARTIFACTS / run_id / "manifest.json"
    manifest = _read_json(manifest_path)
    structural = SPRINT3.validate_benchmark_manifest(manifest, run_id, None)
    expected = _benchmark_expected_context()
    if manifest.get("commitSha") != expected["commit_sha"]:
        raise RunnerError("Benchmark manifest commit does not match worktree HEAD.")
    if bool(manifest.get("worktreeClean")) != bool(expected["worktree_clean"]):
        raise RunnerError("Benchmark manifest worktreeClean does not match the worktree.")
    if manifest.get("worktreeDiffHash") != expected["worktree_diff_hash"]:
        raise RunnerError("Benchmark manifest worktreeDiffHash does not match the worktree.")
    copied = stage_directory / run_id
    shutil.copytree(BENCHMARK_ARTIFACTS / run_id, copied)
    host_mismatches = {}
    environment = manifest.get("environment") if isinstance(manifest, dict) else None
    if not isinstance(environment, dict):
        raise RunnerError("Benchmark manifest is missing its environment object.")
    if environment.get("dotNetSdk") != expected["dotnet_sdk"]:
        host_mismatches["dotNetSdk"] = [environment.get("dotNetSdk"), expected["dotnet_sdk"]]
    if str(environment.get("architecture", "")).lower() != expected["architecture"]:
        host_mismatches["architecture"] = [environment.get("architecture"), expected["architecture"]]
    if int(environment.get("processorCount", 0)) != expected["processor_count"]:
        host_mismatches["processorCount"] = [environment.get("processorCount"), expected["processor_count"]]
    if environment.get("cpu") != expected["cpu"]:
        host_mismatches["cpu"] = [environment.get("cpu"), expected["cpu"]]
    worktree_evidence = {"worktree_clean": expected["worktree_clean"],
                         "worktree_diff_hash": expected["worktree_diff_hash"],
                         "worktree_status": expected["worktree_status"],
                         "dirty_build_output_only": (
                             not expected["worktree_clean"]
                             and _dirty_worktree_is_build_output(expected["worktree_status"]))}
    if not expected["worktree_clean"] and not worktree_evidence["dirty_build_output_only"]:
        raise RunnerError(
            "Worktree is dirty with non-build-output paths before benchmark: "
            + expected["worktree_status"][:2000])
    if host_mismatches:
        return {"status": "N/A", "run_id": run_id, "command": result["command"],
                "build_command": build["command"], "host_mismatches": host_mismatches,
                "reason": "Host context does not match the benchmark manifest: " + json.dumps(host_mismatches),
                "manifest": str(copied / "manifest.json"), "console": str(stage_directory / "console.log"),
                **worktree_evidence}
    return {"status": "measured", "run_id": run_id, "command": result["command"],
            "build_command": build["command"], "manifest": str(copied / "manifest.json"),
            "console": str(stage_directory / "console.log"), "structural": structural,
            "mean_nanoseconds": structural["mean_nanoseconds"], **worktree_evidence}


def _relative(value: str) -> str:
    try:
        return str(Path(value).resolve().relative_to(ROOT.resolve())).replace(os.sep, "/")
    except (ValueError, OSError):
        return str(value)


def _platform_limitations(platform: str) -> list[str]:
    if platform == "ubuntu":
        return [
            "Ubuntu Server platform only; Unity client validation is outside #27.",
            "Fatal evidence covers Dedicated Root initialization only, not post-Ready worker fatal.",
            "Benchmark means are descriptive; no performance threshold or automatic configuration change.",
            "CI evidence must come from the GitHub-hosted Ubuntu Server x64 runner, "
            "not a local or desktop Ubuntu host.",
        ]
    return [
        "Windows Server platform only; Unity client validation is outside #27.",
        "Fatal evidence covers Dedicated Root initialization only, not post-Ready worker fatal.",
        "Benchmark means are descriptive; no performance threshold or automatic configuration change.",
        "The runner is GitHub-hosted Windows Server x64, not desktop Windows.",
    ]


def write_summary(run_directory: Path, evidence: dict, environment: dict) -> None:
    stages = evidence.get("stages", {})
    status = evidence.get("status", "failed")
    platform = evidence.get("platform", "windows")
    summary = {
        "schema": 1, "issue": SOURCE_ISSUE, "source_issue": SOURCE_ISSUE,
        "acceptance_issue": UBUNTU_ACCEPTANCE_ISSUE if platform == "ubuntu" else SOURCE_ISSUE,
        "platform": platform, "status": status, "command": evidence.get("command"),
        "configuration": evidence.get("configuration"),
        "run_id": run_directory.name, "started_utc": evidence.get("started_utc"),
        "finished_utc": evidence.get("finished_utc"), "commit": environment.get("git_head"),
        "github": environment.get("github", {}), "runner": environment.get("runner", {}),
        "environment": environment, "stages": stages,
        "failure_stage": evidence.get("failed_stage"), "failure": evidence.get("failure"),
        "limitations": _platform_limitations(platform),
    }
    files = []
    if run_directory.exists():
        files = sorted(_relative(str(path)) for path in run_directory.rglob("*") if path.is_file())
    summary["evidence_paths"] = files
    write_json(run_directory / "summary.json", summary)

    title = (f"# #{UBUNTU_ACCEPTANCE_ISSUE} Ubuntu Server platform evidence "
             f"(source contract #{SOURCE_ISSUE})"
             if platform == "ubuntu" else f"# #{SOURCE_ISSUE} Windows Server platform evidence")
    lines = [title, "",
             f"- status: **{status}**",
             f"- commit: `{summary['commit']}`",
             f"- github run: {summary['github'].get('GITHUB_RUN_ID')} / {summary['github'].get('GITHUB_REF')}",
             f"- run URL: {summary['github'].get('run_url')}",
             f"- configuration: {evidence.get('configuration')}",
             f"- runner image: {summary['runner'].get('ImageOS')} / {summary['runner'].get('ImageVersion')} / {summary['runner'].get('RUNNER_ARCH')}",
             f"- OS: {environment.get('os')} / {environment.get('architecture')}",
             f"- .NET SDK: {environment.get('dotnet_sdk')}",
             f"- .NET runtimes: {environment.get('dotnet_runtimes')}", ""]
    if evidence.get("failure"):
        lines += [f"- FAILED stage `{evidence.get('failed_stage')}`: {evidence['failure']}", ""]
    lines += ["## Stage results", ""]
    for name, stage in stages.items():
        lines.append(f"- {name}: status={stage.get('status')} "
                     f"duration_ms={stage.get('duration_ms')}")
        if name == "server_e2e":
            lines.append(f"  - real-process tests: {len(stage.get('real_process_test_names', []))}; "
                         f"in-process readiness tests: {len(stage.get('in_process_readiness_test_names', []))}")
        if name == "benchmark" and stage.get("status") == "N/A":
            lines.append(f"  - N/A: {stage.get('reason')}")
        if name == "benchmark" and stage.get("dirty_build_output_only"):
            lines.append("  - worktree: untracked MSBuild obj/ build outputs only (same manifest fingerprint)")
    lines += ["", "## Limits", ""] + [f"- {item}" for item in summary["limitations"]] + [""]
    (run_directory / "summary.md").write_text("\n".join(lines), encoding="utf-8")


def _new_output_directory() -> Path:
    DEFAULT_RESULTS_ROOT.mkdir(parents=True, exist_ok=True)
    while True:
        candidate = DEFAULT_RESULTS_ROOT / (
            f"{datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')}-"
            f"{secrets.token_hex(4)}")
        if not candidate.exists():
            return candidate


def _validate_output_override(path: Path) -> Path:
    resolved = path.resolve()
    if not resolved.is_relative_to(DEFAULT_RESULTS_ROOT.resolve()):
        raise RunnerError(f"--output must be inside {DEFAULT_RESULTS_ROOT}; got {resolved}")
    return resolved


def run_all(arguments: argparse.Namespace, run_directory: Path, summary_path: Path) -> int:
    evidence = {
        "schema": 1, "issue": 48, "platform": arguments.platform,
        "configuration": arguments.configuration, "status": "running",
        "started_utc": utc_now(), "command": [sys.executable, *sys.argv],
        "worktree": str(ROOT), "stages": {},
    }
    environment = {}
    summary_environment = {}
    evidence_path = run_directory / "evidence.json"
    write_json(evidence_path, evidence)

    def record(name: str, function):
        stage_started = time.monotonic()
        print(f"[stage] {name}", flush=True)
        try:
            result = function()
        except Exception as error:
            evidence["stages"][name] = {
                "status": "failed", "duration_ms": round((time.monotonic() - stage_started) * 1000, 3),
                "error": str(error),
            }
            evidence["failed_stage"] = name
            evidence["failure"] = str(error)
            evidence["status"] = "failed"
            write_json(evidence_path, evidence)
            raise
        if "status" not in result:
            result = {"status": "passed", **result}
        result["duration_ms"] = round((time.monotonic() - stage_started) * 1000, 3)
        evidence["stages"][name] = result
        write_json(evidence_path, evidence)
        return result

    try:
        prepared = prepare_unity_mathematics()
        environment = record("environment", lambda: capture_environment(prepared))
        summary_environment = {key: value for key, value in environment.items()
                               if key not in ("status", "duration_ms")}
        record("config_regeneration", lambda: run_config_regeneration(run_directory))
        mathematics_path = prepared["package_path"]

        build_configuration = arguments.configuration
        record("build", lambda: _run_build(run_directory, mathematics_path, build_configuration))
        record("analyzer_tests", lambda: _run_dotnet_tests(
            "analyzer_tests", "Bliss.ProjectRule/Bliss.ProjectRule.Test/Bliss.ProjectRule.Test.csproj",
            [], run_directory, STAGE_TIMEOUT_SECONDS["analyzer_tests"], None, build_configuration))
        record("unit_tests", lambda: _run_dotnet_tests(
            "unit_tests", "Bliss.UnitTest/Bliss.UnitTest/Bliss.UnitTest.csproj", [],
            run_directory, STAGE_TIMEOUT_SECONDS["unit_tests"], mathematics_path, build_configuration))
        record("gameplay_integration_tests", lambda: _run_dotnet_tests(
            "gameplay_integration_tests",
            "Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj",
            ["--filter", TEST_FILTER], run_directory,
            STAGE_TIMEOUT_SECONDS["gameplay_integration_tests"], mathematics_path, build_configuration))
        record("server_e2e", lambda: run_e2e_stage(run_directory, build_configuration))
        record("stop", lambda: run_stop_stage(run_directory, arguments.platform))
        record("fatal", lambda: run_fatal_stage(run_directory, arguments.platform))
        benchmark = record("benchmark", lambda: run_benchmark_stage(run_directory, mathematics_path))
        evidence["status"] = ("passed_with_benchmark_na"
                              if benchmark.get("status") == "N/A" else "passed")
    except Exception as error:
        evidence["status"] = "failed"
        evidence.setdefault("failure", str(error))
        print(f"Sprint 4 evidence run failed: {error}", file=sys.stderr, flush=True)
    finally:
        evidence["finished_utc"] = utc_now()
        write_json(evidence_path, evidence)
        write_summary(run_directory, evidence, summary_environment or environment)
        write_json(summary_path, json.loads((run_directory / "summary.json").read_text(encoding="utf-8")))
    return 0 if evidence["status"] in ("passed", "passed_with_benchmark_na") else 1


def _run_build(run_directory: Path, mathematics_path: str, configuration: str = "Debug") -> dict:
    stage_directory = run_directory / "build"
    stage_directory.mkdir(parents=True, exist_ok=True)
    result = run_command(
        ["dotnet", "build", str(SERVER_SOLUTION), "--configuration", configuration,
         f"-p:UnityMathematicsPackagePath={mathematics_path}"],
        stage_directory / "build.log", timeout=STAGE_TIMEOUT_SECONDS["build"],
        env=_dotnet_environment())
    if result["exit_code"]:
        raise RunnerError(f"Server build exited {result['exit_code']}: {result['log']}")
    return result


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


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform", choices=PLATFORMS, required=True)
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Debug")
    parser.add_argument("--output", type=Path)
    args = parser.parse_args(argv)
    try:
        _validate_platform_host(args.platform)
    except RunnerError as error:
        print(str(error), file=sys.stderr)
        return 1
    try:
        output = (_validate_output_override(args.output) if args.output is not None
                  else _new_output_directory())
    except RunnerError as error:
        print(str(error), file=sys.stderr)
        return 1
    if output.exists():
        print(f"Output directory already exists: {output}", file=sys.stderr)
        return 1
    output.mkdir(parents=True, exist_ok=False)
    summary_path = output.parent / f"{output.name}.summary.json"
    try:
        with (output / "runner.log").open("a", encoding="utf-8") as log:
            with contextlib.redirect_stdout(Tee(sys.stdout, log)), \
                    contextlib.redirect_stderr(Tee(sys.stderr, log)):
                return run_all(args, output, summary_path)
    except (OSError, RunnerError) as error:
        print(f"Sprint 4 runner failed before evidence initialization: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
