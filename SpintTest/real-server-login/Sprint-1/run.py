#!/usr/bin/env python3
"""Build and run the Sprint-1 real Server login tracer-bullet."""

import argparse
from pathlib import Path
import queue
import subprocess
import sys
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
    threading.Thread(
        target=read_server_output,
        args=(server, log_file, lines),
        daemon=True,
    ).start()
    while time.monotonic() < deadline:
        if server.poll() is not None:
            return False
        remaining = deadline - time.monotonic()
        try:
            line = lines.get(timeout=min(0.1, remaining))
        except queue.Empty:
            continue
        if line is None:
            return False
        if READY_TEXT in line:
            return True
    return False


def read_server_output(server, log_file, lines):
    if server.stdout is None:
        lines.put(None)
        return
    try:
        while True:
            line = server.stdout.readline()
            if not line:
                lines.put(None)
                return
            if log_file is not None:
                log_file.write(line)
                log_file.flush()
            lines.put(line)
    finally:
        if log_file is not None:
            log_file.close()


def validate_unity_report(report, test_filter):
    root = ET.parse(report).getroot()
    if root.tag != "test-run" or root.get("result") != "Passed":
        raise RuntimeError(f"Unity report did not pass: {report}")
    cases = root.findall(".//test-case")
    if len(cases) != 1:
        raise RuntimeError(f"Unity report must contain exactly one test case: {report}")
    exact = [case for case in cases if case.get("fullname") == test_filter]
    if len(exact) != 1 or exact[0].get("result") != "Passed":
        raise RuntimeError(f"Unity report missing passed test {test_filter}: {report}")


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
    while process.poll() is None:
        if server is not None and server.poll() is not None:
            process.terminate()
            process.wait(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)
            return 1
        if time.monotonic() >= deadline:
            process.terminate()
            process.wait(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)
            return 14
        time.sleep(0.05)
    if process.returncode != 0:
        return process.returncode
    if not report.is_file():
        return 1
    try:
        validate_unity_report(report, test_filter)
    except (ET.ParseError, RuntimeError, OSError) as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


def cleanup_server(server):
    if server.poll() is None:
        server.terminate()
        server.wait(timeout=SERVER_CLEANUP_TIMEOUT_SECONDS)


def preflight():
    required_resources = (
        ROOT / "Unity" / "Assets" / "Res" / "UI" / "UILogin.prefab",
        ROOT / "Unity" / "Assets" / "Res" / "UI" / "UIMapSelect.prefab",
        ROOT / "ServerRes" / "Configs" / "tbserverprocess.json",
        ROOT / "ServerRes" / "Configs" / "tbserverscene.json",
    )
    missing = [str(path) for path in required_resources if not path.exists()]
    if missing:
        raise RuntimeError("Missing real-login resources: " + ", ".join(missing))


def run_sprint1(editor, output_directory):
    preflight()
    build = subprocess.run(
        ["dotnet", "build", str(SERVER_SOLUTION), "--configuration", "Debug"],
        cwd=ROOT,
    )
    if build.returncode != 0:
        return build.returncode

    server = start_server(output_directory)
    try:
        if not wait_for_server_ready(server):
            print("Server readiness failed; Unity was not started.", file=sys.stderr)
            return 1
        test_filters = (
            "RealServerInjectionTests.NoInjectionKeepsProductionHandlers",
            "RealServerInjectionTests.InjectionRegistersProbeAndPreservesProductionHandlers",
            "RealServerInjectionTests.InjectionIsConsumedOnceAndCleared",
            "RealServerInjectionTests.ObservationRejectsMissingDuplicateOrWrongScene",
            "RealServerLoginTests.RealServerLoginSucceeds",
        )
        for test_filter in test_filters:
            if server.poll() is not None:
                print("The real Server exited before the Unity test completed.", file=sys.stderr)
                return 1
            if run_unity_test(editor, output_directory, test_filter, server) != 0:
                return 1
        return 0
    finally:
        cleanup_server(server)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", default=DEFAULT_EDITOR, help="Unity Editor executable")
    parser.add_argument("--output", type=Path, help="Output directory (default: repository outside logs)")
    args = parser.parse_args()

    editor = Path(args.editor).expanduser().resolve(strict=True)
    output = args.output.resolve() if args.output else ROOT / "Logs" / "Sprint1RealLogin" / time.strftime("%Y%m%d-%H%M%S")
    return run_sprint1(editor, output)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        print(f"Sprint-1 real login failed: {error}", file=sys.stderr)
        raise SystemExit(1)
