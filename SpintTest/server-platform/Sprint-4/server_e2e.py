#!/usr/bin/env python3
"""Windows evidence wrapper for the #32 real-process Server E2E (Process 1)."""

from __future__ import annotations

import argparse
import datetime
import importlib.util
import os
from pathlib import Path
import secrets
import sys
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
RUNNER_PATH = HERE / "run.py"
E2E_RUNNER = ROOT / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "run.py"
ARTIFACT_PREFIX = "sprint4-windows-e2e"
PROCESS_ID = 1
ZONE_ID = 1
VALID_MAP_ID = 5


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


def _validate_environment(environment, configuration: str) -> None:
    if not isinstance(environment, dict):
        raise RunnerError("Server E2E environment evidence must be a JSON object.")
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


def validate_e2e_output(output_directory, configuration: str, test_started_ns: int) -> dict:
    """Validate the #32 default Process 1 outputs with this run's fresh evidence."""
    output_directory = Path(output_directory)
    environment = SPRINT4._read_json(output_directory / "environment.json")
    _validate_environment(environment, configuration)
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


def _artifact_name(github: dict):
    run_id = github.get("GITHUB_RUN_ID")
    attempt = github.get("GITHUB_RUN_ATTEMPT")
    if run_id and attempt:
        return f"{ARTIFACT_PREFIX}-{run_id}-{attempt}"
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
    lines = [
        "# Sprint 4 Windows Server E2E evidence (#98)",
        "",
        f"- issue: {evidence.get('issue')}",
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
        f"- E2E runner command: {' '.join(map(str, e2e.get('command', [])))}",
        f"- E2E runner exit code: {e2e.get('exit_code')}",
        "",
        "## Environment",
        "",
        f"- OS: {environment.get('os')}",
        f"- architecture: {environment.get('architecture')}",
        f"- .NET SDK: {environment.get('dotnet_sdk')}",
        f"- runner: {runner}",
        "",
        "## Self-test logs (paths relative to the artifact root)",
        "",
    ]
    lines.extend(f"- {item}" for item in evidence.get("self_test_logs", []))
    lines.extend([
        "",
        "## Limits",
        "",
        "- Windows Server only; Unity client validation is outside #27.",
        "- `workflow_dispatch` is retained but was not executed here: this workflow is not on the "
        "default branch, so the trigger was verified statically and the evidence run was a "
        "feature-branch push.",
        "- Two POSIX-only ServerE2E runner self-tests skip on Windows; the Windows "
        "cleanup-branch tests execute on Windows.",
        "- The wrapper passes no zone/valid-map overrides; 1 / 1 / 5 are the #32 runner defaults. "
        "Process id 1 is asserted from environment.json; zone and valid-map values are not "
        "independently asserted beyond the five NUnit case names.",
        "- Lifecycle evidence proves one Server start and readiness, not process exit. No real "
        "Windows cancel/timeout is injected; the Windows taskkill branches are covered by the "
        "three unit assertions executed on Windows.",
    ])
    if evidence.get("failure"):
        lines.extend(["", "## Failure", "", str(evidence["failure"])])
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def run_server_e2e(configuration: str, output_directory) -> int:
    run_directory = Path(output_directory)
    run_directory.mkdir(parents=True, exist_ok=False)
    stage_directory = run_directory / "server-e2e"
    evidence = {
        "schema": 1,
        "issue": 98,
        "kind": "windows-server-e2e",
        "status": "running",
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
        github = environment.get("github", {})
        evidence.update({
            "commit": environment.get("git_head"),
            "github": github,
            "artifact": {"name": _artifact_name(github)},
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
        evidence["result"] = validate_e2e_output(stage_directory, configuration, started_ns)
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
    parser.add_argument("--output", type=Path)
    args = parser.parse_args(argv)
    if os.name != "nt":
        print("Windows Server E2E evidence requires Windows; refusing to run on this host.",
              file=sys.stderr)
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
        return run_server_e2e(args.configuration, output)
    except OSError as error:
        print(f"Server E2E evidence failed before summary: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
