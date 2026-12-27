#!/usr/bin/env python3
"""Windows or Ubuntu evidence wrapper for the #32 real-process Server E2E (Process 1)."""

from __future__ import annotations

import argparse
import datetime
import importlib.util
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
RUNNER_PATH = HERE / "run.py"
E2E_RUNNER = ROOT / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "run.py"
DEFAULT_PLATFORM = "windows"
ARTIFACT_PREFIXES = {"windows": "sprint4-windows-e2e", "ubuntu": "sprint4-ubuntu-e2e"}
SOURCE_ISSUE = 98
UBUNTU_ACCEPTANCE_ISSUE = 99
PROCESS_ID = 1
ZONE_ID = 1
VALID_MAP_ID = 5
LSOF_VERSION_TIMEOUT_SECONDS = 15


def _load_module(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"Unable to load module {path}")
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


SPRINT4 = _load_module("issue98_sprint4_helpers", RUNNER_PATH)
E2E = SPRINT4.SERVER_E2E
RunnerError = SPRINT4.RunnerError
DEFAULT_RESULTS_ROOT = SPRINT4.DEFAULT_RESULTS_ROOT
SELF_TEST_DIRECTORY = DEFAULT_RESULTS_ROOT / "self-tests"
ERRORS = (OSError, SPRINT4.RunnerError, E2E.RunnerError)


def _call_e2e_validator(function, *args, **kwargs):
    """Run one #32 validator, normalizing its RunnerError to this wrapper's type."""
    try:
        return function(*args, **kwargs)
    except E2E.RunnerError as error:
        raise RunnerError(str(error)) from error


def _new_output_directory() -> Path:
    DEFAULT_RESULTS_ROOT.mkdir(parents=True, exist_ok=True)
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    return DEFAULT_RESULTS_ROOT / f"{stamp}-server-e2e-{secrets.token_hex(4)}"


def _resolve_output_directory(path):
    if path is None:
        return _new_output_directory()
    return SPRINT4._validate_output_override(path)


def _native_dependencies() -> dict:
    """Record the lsof tool used by the #32 POSIX UDP endpoint preflight; never fail the run."""
    path = shutil.which("lsof")
    version = None
    if path:
        try:
            result = subprocess.run([path, "-v"], capture_output=True, text=True,
                                    check=False, timeout=LSOF_VERSION_TIMEOUT_SECONDS)
            text = f"{result.stdout or ''}\n{result.stderr or ''}"
            for line in text.splitlines():
                if "revision" in line.lower():
                    version = line.split(":", 1)[-1].strip()
                    break
        except (OSError, subprocess.SubprocessError):
            pass
    return {"lsof": {"path": path, "version": version}}


def _validate_environment(environment, configuration: str, platform: str = "windows") -> None:
    if not isinstance(environment, dict):
        raise RunnerError("Server E2E environment evidence must be a JSON object.")
    expected_os = "Linux" if platform == "ubuntu" else "Windows"
    os_description = environment.get("os")
    if not isinstance(os_description, str) or not os_description.startswith(expected_os):
        raise RunnerError(
            f"Server E2E environment os={os_description!r} does not identify {platform}.")
    expected = {
        "server_process_id": PROCESS_ID,
        "run_status": "passed",
        "build_configuration": configuration,
        "capture_status": "complete",
    }
    for key, value in expected.items():
        if environment.get(key) != value:
            raise RunnerError(
                f"Server E2E environment {key}={environment.get(key)!r}; expected {value!r}.")
    hashes = (environment.get("server_resources") or {}).get("configuration_sha256")
    if not isinstance(hashes, dict) or not hashes:
        raise RunnerError("Server E2E environment has no server resource hashes.")


def _validate_report(report_path, test_started_ns: int):
    _call_e2e_validator(E2E.validate_nunit_report, report_path, E2E.EXPECTED_TESTS,
         test_started_ns=test_started_ns)
    expected = set(E2E.EXPECTED_TESTS)
    real = sorted(name for name in expected if name.startswith(SPRINT4.SERVER_E2E_REAL_TEST_PREFIX))
    readiness = sorted(name for name in expected
                       if name.startswith(SPRINT4.SERVER_E2E_READINESS_TEST_PREFIX))
    if len(real) != 3 or len(readiness) != 2:
        raise RunnerError(f"Unexpected Server E2E test split: real={real!r}, readiness={readiness!r}")
    return expected, real, readiness


def validate_e2e_output(output_directory, configuration: str, test_started_ns: int,
                        platform: str = "windows") -> dict:
    """Validate the #32 default Process 1 outputs with this run's fresh evidence."""
    output_directory = Path(output_directory)
    environment = SPRINT4._read_json(output_directory / "environment.json")
    _validate_environment(environment, configuration, platform)
    expected, real, readiness = _validate_report(output_directory / "results.xml", test_started_ns)
    _call_e2e_validator(E2E.validate_run_evidence, output_directory)
    lifecycle_pid = _call_e2e_validator(E2E.validate_server_lifecycle_events,
                         output_directory / "server-lifecycle.jsonl")
    server_log = (output_directory / "server.log").read_text(encoding="utf-8", errors="replace")
    if SPRINT4.READY_TEXT not in server_log:
        raise RunnerError("Server log does not contain the readiness line.")
    if f"Process:{PROCESS_ID}" not in server_log:
        raise RunnerError(f"Server log is not for Process {PROCESS_ID}.")
    return {
        "test_names": sorted(expected),
        "real_process_test_names": real,
        "in_process_readiness_test_names": readiness,
        "counts": {"total": len(expected), "passed": len(expected), "real": len(real),
                   "in_process": len(readiness)},
        "server_lifecycle_pid": lifecycle_pid,
        "server_resources": environment.get("server_resources"),
        "e2e_environment": {key: environment.get(key) for key in (
            "os", "architecture", "dotnet_sdk", "build_configuration", "unity_mathematics")},
    }


def _artifact_name(github: dict, platform: str = "windows"):
    run_id = github.get("GITHUB_RUN_ID")
    attempt = github.get("GITHUB_RUN_ATTEMPT")
    if run_id and attempt:
        return f"{ARTIFACT_PREFIXES[platform]}-{run_id}-{attempt}"
    return None


def _evidence_paths(run_directory: Path) -> list[str]:
    return sorted(path.relative_to(run_directory).as_posix() for path in run_directory.rglob("*")
                  if path.is_file())


def _self_test_logs() -> list[str]:
    if not SELF_TEST_DIRECTORY.is_dir():
        return []
    parent = SELF_TEST_DIRECTORY.parent
    return sorted(path.relative_to(parent).as_posix() for path in SELF_TEST_DIRECTORY.glob("*.log"))


def _write_summary_markdown(path: Path, evidence: dict) -> None:
    environment = evidence.get("environment") or {}
    github = evidence.get("github") or {}
    runner = environment.get("runner") or {}
    e2e = evidence.get("e2e") or {}
    result = evidence.get("result") or {}
    artifact = evidence.get("artifact") or {}
    counts = result.get("counts") or {}
    platform = evidence.get("platform", "windows")
    lsof = (evidence.get("native_dependencies") or {}).get("lsof") or {}
    title = ("# Sprint 4 Ubuntu Server E2E evidence (#99)"
             if platform == "ubuntu" else "# Sprint 4 Windows Server E2E evidence (#98)")
    lines = [
        title,
        "",
        f"- issue (source schema): {evidence.get('issue')}",
        f"- source issue: {evidence.get('source_issue')}",
        f"- acceptance issue: {evidence.get('acceptance_issue')}",
        f"- platform: {platform}",
        f"- status: {evidence.get('status')}",
        f"- configuration: {evidence.get('configuration')}",
        f"- commit: {evidence.get('commit')}",
        f"- run URL: {github.get('run_url')}",
        f"- event: {github.get('GITHUB_EVENT_NAME')}",
        f"- workflow artifact: {artifact.get('name')}",
        f"- process/zone/valid map (#32 runner defaults): {PROCESS_ID} / {ZONE_ID} / {VALID_MAP_ID}",
        f"- NUnit: {counts.get('passed', 0)}/{counts.get('total', 0)} passed "
        f"({counts.get('real', 0)} real-process + {counts.get('in_process', 0)} in-process readiness)",
        f"- server lifecycle OS PID: {result.get('server_lifecycle_pid')}",
        "- server configuration sha256: "
        f"{json.dumps(((result.get('server_resources') or {}).get('configuration_sha256') or {}), sort_keys=True)}",
        f"- E2E runner command: {' '.join(map(str, e2e.get('command', [])))}",
        f"- E2E runner exit code: {e2e.get('exit_code')}",
        "",
        "## Environment",
        "",
        f"- OS: {environment.get('os')}",
        f"- architecture: {environment.get('architecture')}",
        f"- .NET SDK: {environment.get('dotnet_sdk')}",
        f"- .NET runtimes: {environment.get('dotnet_runtimes')}",
        f"- runner: {runner}",
        f"- lsof: {lsof.get('path')} ({lsof.get('version')})",
        "",
        "## Self-test logs (paths relative to the artifact root)",
        "",
    ]
    lines.extend(f"- {item}" for item in evidence.get("self_test_logs", []))
    dispatch_limit = (
        "- `workflow_dispatch` is retained but was not executed here: this workflow is not on the "
        "default branch, so the trigger was verified statically and the evidence run was a "
        "feature-branch push.")
    defaults_limit = (
        "- The wrapper passes no zone/valid-map overrides; 1 / 1 / 5 are the #32 runner defaults. "
        "Process id 1 is asserted from environment.json; zone and valid-map values are not "
        "independently asserted beyond the five NUnit case names.")
    if platform == "ubuntu":
        limits = [
            "- Ubuntu Server platform only; Unity client validation is outside #27.",
            dispatch_limit,
            "- The two POSIX-only ServerE2E runner self-tests execute on Linux (0 skip).",
            defaults_limit,
            "- Lifecycle evidence proves one Server start and readiness, not process exit. No real "
            "cancel/timeout is injected; the POSIX signal cleanup branches are covered by the "
            "ServerE2E runner self-tests.",
        ]
    else:
        limits = [
            "- Windows Server only; Unity client validation is outside #27.",
            dispatch_limit,
            "- Two POSIX-only ServerE2E runner self-tests skip on Windows; the Windows "
            "cleanup-branch tests execute on Windows.",
            defaults_limit,
            "- Lifecycle evidence proves one Server start and readiness, not process exit. No real "
            "Windows cancel/timeout is injected; the Windows taskkill branches are covered by the "
            "three unit assertions executed on Windows.",
        ]
    lines.extend(["", "## Limits", "", *limits])
    if evidence.get("failure"):
        lines.extend(["", "## Failure", "", str(evidence["failure"])])
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def run_server_e2e(configuration: str, output_directory, platform: str = DEFAULT_PLATFORM) -> int:
    if platform not in ARTIFACT_PREFIXES:
        raise RunnerError(f"Unsupported Server E2E platform: {platform!r}")
    run_directory = Path(output_directory)
    run_directory.mkdir(parents=True, exist_ok=False)
    stage_directory = run_directory / "server-e2e"
    evidence = {
        "schema": 1,
        "issue": SOURCE_ISSUE,
        "source_issue": SOURCE_ISSUE,
        "acceptance_issue": (UBUNTU_ACCEPTANCE_ISSUE if platform == "ubuntu" else SOURCE_ISSUE),
        "platform": platform,
        "kind": f"{platform}-server-e2e",
        "status": "running",
        "native_dependencies": _native_dependencies(),
        "configuration": configuration,
        "started_utc": SPRINT4.utc_now(),
        "command": [sys.executable, *sys.argv],
        "worktree": str(ROOT),
        "process_id": PROCESS_ID,
        "zone_id": ZONE_ID,
        "valid_map_id": VALID_MAP_ID,
        "e2e_output_directory": str(stage_directory),
        "self_test_logs": _self_test_logs(),
    }
    try:
        prepared = SPRINT4.prepare_unity_mathematics()
        environment = SPRINT4.capture_environment(prepared)
        runner_os = (environment.get("runner") or {}).get("RUNNER_OS")
        expected_runner_os = "Linux" if platform == "ubuntu" else "Windows"
        if runner_os and runner_os != expected_runner_os:
            raise RunnerError(
                f"Runner OS {runner_os!r} cannot produce {platform} evidence.")
        github = environment.get("github", {})
        evidence.update({
            "commit": environment.get("git_head"),
            "github": github,
            "artifact": {"name": _artifact_name(github, platform)},
            "environment": {key: environment.get(key) for key in (
                "captured_utc", "os", "architecture", "processor_count", "cpu", "python",
                "dotnet_sdk", "dotnet_sdks", "dotnet_runtimes", "dotnet_path", "git_head",
                "git_branch", "core_autocrlf", "runner", "unity_mathematics")},
        })
        command = [sys.executable, str(E2E_RUNNER), "--configuration", configuration,
                   "--output-directory", str(stage_directory)]
        started_ns = time.time_ns()
        result = SPRINT4.run_command(command, run_directory / "e2e-console.log",
                                     timeout=SPRINT4.E2E_TIMEOUT_SECONDS)
        evidence["e2e"] = result
        if result["exit_code"]:
            raise RunnerError(f"Server E2E runner exited {result['exit_code']}; see {run_directory}")
        evidence["result"] = validate_e2e_output(
            stage_directory, configuration, started_ns, platform)
        evidence["status"] = "passed"
        return 0
    except ERRORS as error:
        evidence["status"] = "failed"
        evidence["failure"] = str(error)
        print(f"Server E2E evidence failed: {error}", file=sys.stderr)
        return 1
    finally:
        evidence["completed_utc"] = SPRINT4.utc_now()
        evidence["evidence_paths"] = _evidence_paths(run_directory)
        SPRINT4.write_json(run_directory / "summary.json", evidence)
        _write_summary_markdown(run_directory / "summary.md", evidence)


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Debug")
    parser.add_argument("--platform", choices=tuple(ARTIFACT_PREFIXES), default=DEFAULT_PLATFORM)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args(argv)
    try:
        SPRINT4._validate_platform_host(args.platform)
    except RunnerError as error:
        print(str(error), file=sys.stderr)
        return 1
    try:
        output = _resolve_output_directory(args.output)
    except RunnerError as error:
        print(str(error), file=sys.stderr)
        return 1
    if output.exists():
        print(f"Output directory already exists: {output}", file=sys.stderr)
        return 1
    try:
        return run_server_e2e(args.configuration, output, args.platform)
    except OSError as error:
        print(f"Server E2E evidence failed before summary: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
