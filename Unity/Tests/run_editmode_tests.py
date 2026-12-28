#!/usr/bin/env python3
"""Run the Unity client EditMode tests with a specified Unity Editor."""

import argparse
import contextlib
import os
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET


PROJECT = Path(__file__).resolve().parent.parent
RESULTS = PROJECT / "TestResults" / "EditMode"
LOCAL_ARTIFACTS = PROJECT.parent / "LocalArtifacts"
DEFAULT_TIMEOUT_SECONDS = 300
EDITOR_VERSION_TIMEOUT_SECONDS = 30
LOCK_BYTE = b"0"
LOCK_BYTE_LENGTH = 1
REQUIRED_TESTS = {
    "ReferenceCollectorDataComparerTests.OrdinalComparisonOrdersKeysByUnsignedCodeUnit",
    "ReferenceCollectorDataComparerTests.OrdinalComparisonTreatsEqualKeysAsEqual",
    "ReferenceCollectorDataComparerTests.OrdinalComparisonIsCaseSensitive",
    "ReferenceCollectorDataComparerTests.OrdinalComparisonSupportsEmptyKeys",
    "MemoryPack_Tests.MemoryPack_Vector_NetQuantize_Test",
    "MemoryPack_Tests.MemoryPack_Vector_NetQuantize_Float_Test",
}
REQUIRED_FIXTURES = {
    "MemoryPack_Tests",
    "PhysicalSceneClientTests",
    "ReferenceCollectorDataComparerTests",
}


def validate_results_directory(path):
    resolved = Path(path).expanduser().resolve()
    if not (resolved.is_relative_to(RESULTS.resolve())
            or resolved.is_relative_to(LOCAL_ARTIFACTS.resolve())):
        raise ValueError(f"EditMode results directory must be inside {RESULTS} or {LOCAL_ARTIFACTS}: {resolved}")
    return resolved


@contextlib.contextmanager
def exclusive_run():
    lock_path = RESULTS / "run.lock"
    with lock_path.open("a+b") as lock:
        lock.seek(0, os.SEEK_END)
        if lock.tell() == 0:
            lock.write(LOCK_BYTE)
            lock.flush()
        lock.seek(0)
        if os.name == "nt":
            import msvcrt

            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, LOCK_BYTE_LENGTH)
        else:
            import fcntl

            fcntl.flock(lock.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        try:
            yield
        finally:
            if os.name == "nt":
                lock.seek(0)
                msvcrt.locking(lock.fileno(), msvcrt.LK_UNLCK, LOCK_BYTE_LENGTH)
            else:
                fcntl.flock(lock.fileno(), fcntl.LOCK_UN)


def project_version():
    for line in (PROJECT / "ProjectSettings" / "ProjectVersion.txt").read_text(encoding="utf-8").splitlines():
        if line.startswith("m_EditorVersion:"):
            return line.split(":", 1)[1].strip()
    raise ValueError("ProjectVersion.txt does not contain m_EditorVersion")


def validate_report(path):
    if not path.is_file():
        raise ValueError("NUnit report is missing")
    root = ET.parse(path).getroot()
    if root.tag != "test-run" or root.get("result") != "Passed":
        raise ValueError("NUnit report does not contain a passed test run")
    cases = root.findall(".//test-case")
    if (not cases
            or int(root.get("total", "0")) != len(cases)
            or int(root.get("passed", "0")) != len(cases)
            or any(int(root.get(key, "0")) != 0 for key in ("failed", "skipped", "inconclusive"))):
        raise ValueError("NUnit report has an incomplete or inconsistent test count")
    by_name = {case.get("fullname"): case for case in cases}
    if len(by_name) != len(cases):
        raise ValueError("NUnit report contains duplicate test names")
    missing_tests = REQUIRED_TESTS.difference(by_name)
    if missing_tests:
        raise ValueError("NUnit report is missing required EditMode tests: " + ", ".join(sorted(missing_tests)))
    fixture_names = {suite.get("name") for suite in root.findall(".//test-suite")}
    missing_fixtures = REQUIRED_FIXTURES.difference(fixture_names)
    if missing_fixtures:
        raise ValueError("NUnit report is missing required EditMode fixtures: " + ", ".join(sorted(missing_fixtures)))
    if any(case.get("result") != "Passed" for case in cases):
        raise ValueError("NUnit report contains a failed or skipped test")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", required=True, help="Path to the Unity Editor executable")
    parser.add_argument(
        "--timeout",
        type=int,
        default=DEFAULT_TIMEOUT_SECONDS,
        help=f"Test timeout in seconds (default: {DEFAULT_TIMEOUT_SECONDS})",
    )
    parser.add_argument(
        "--results-dir",
        type=Path,
        help="Per-run result directory (default: Unity/TestResults/EditMode)",
    )
    if "-h" in sys.argv[1:] or "--help" in sys.argv[1:]:
        parser.parse_args()
    probe = argparse.ArgumentParser(add_help=False)
    probe.add_argument("--results-dir", type=Path)
    preliminary, _ = probe.parse_known_args(sys.argv[1:])
    results = validate_results_directory(preliminary.results_dir) if preliminary.results_dir else RESULTS
    RESULTS.mkdir(parents=True, exist_ok=True)
    results.mkdir(parents=True, exist_ok=True)
    with exclusive_run():
        report = results / "results.xml"
        log = results / "editor.log"
        report.unlink(missing_ok=True)
        log.unlink(missing_ok=True)
        args = parser.parse_args()
        if args.timeout <= 0:
            parser.error("--timeout must be positive")
        editor = Path(args.editor).expanduser().resolve(strict=True)
        expected = project_version()
        version = subprocess.run(
            [str(editor), "-version"],
            capture_output=True,
            text=True,
            timeout=EDITOR_VERSION_TIMEOUT_SECONDS,
            check=True,
        )
        if version.stdout.strip() != expected:
            raise RuntimeError(f"Editor version mismatch: expected {expected}, got {version.stdout.strip()!r}")
        command = [
            str(editor), "-batchmode", "-projectPath", str(PROJECT),
            "-runTests", "-testPlatform", "EditMode",
            "-testResults", str(report), "-logFile", str(log), "--burst-disable-compilation",
        ]
        result = subprocess.run(command, timeout=args.timeout)
        if result.returncode != 0:
            raise RuntimeError(f"Unity exited with code {result.returncode}; see {log}")
        validate_report(report)
        if not log.is_file():
            raise RuntimeError(f"Unity did not create its Editor log: {log}")
        print(f"Unity EditMode tests passed. Report: {report}; log: {log}")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, RuntimeError, ET.ParseError, subprocess.SubprocessError) as error:
        print(f"Unity EditMode tests failed: {error}", file=sys.stderr)
        sys.exit(1)
