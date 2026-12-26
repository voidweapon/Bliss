import argparse
import hashlib
from dataclasses import dataclass
from datetime import datetime, timezone
import importlib.util
import json
import os
from pathlib import Path
import platform
import queue
import select
import signal
import subprocess
import sys
import threading
import time
import uuid
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[3]
UNITY_PROJECT = ROOT / "Unity"
RESULTS = UNITY_PROJECT / "TestResults" / "ProtocolPlayMode"
REAL_RESULTS_ROOT = UNITY_PROJECT / "TestResults" / "RealServerLogin"
REQUIRED_REAL_TESTS = {
    "RealServerLoginTests.RealLoginSucceeds",
    "RealServerLoginTests.ExistingWorldIsPreserved",
}


@dataclass
class RunningServer:
    process: subprocess.Popen
    output: queue.Queue
    reader_thread: threading.Thread


@dataclass(frozen=True)
class RealRunArtifacts:
    result_directory: Path
    results_xml: Path
    editor_log: Path
    server_build_log: Path
    server_log: Path
    runner_log: Path
    environment_record: Path


RESOURCE_COMPATIBILITY_TOKEN = "confirm-unverified-resource-compatibility"
RESOURCE_COMPATIBILITY_TIMEOUT_SECONDS = 60
SERVER_READY_TEXT = "Server Init Success"
SERVER_READINESS_TIMEOUT_SECONDS = 90
UNITY_MATHEMATICS_IMPORT_TIMEOUT_SECONDS = 600
UNITY_MATHEMATICS_PACKAGE_NAME = "com.unity.mathematics"
REQUIRED_RESOURCE_PATHS = (
    "Unity/Assets/Res/UI/UILogin.prefab",
    "Unity/Assets/Res/UI/UIMapSelect.prefab",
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
    "Unity/Assets/Res/Configs/tbbulletconfig.json",
    "Unity/Assets/Res/Configs/tblevelconfig.json",
    "Unity/Assets/Res/Configs/tbmoverconfig.json",
    "Unity/Assets/Res/Configs/tbunitconfig.json",
    "ServerRes/Configs/tbserverprocess.json",
    "ServerRes/Configs/tbserverscene.json",
    "ServerRes/Configs/tbservermachine.json",
    "ServerRes/Configs/tbserverzone.json",
    "ServerRes/Configs/tbunitconfig.json",
    "ServerRes/Configs/tblevelconfig.json",
    "ServerRes/Configs/tbbulletconfig.json",
    "ServerRes/Configs/tbmoverconfig.json",
    "ServerRes/ScenePhysicals/DemoScene.dat",
    "ServerRes/SceneSettings/DemoScene.bytes",
    "Unity/Assets/Scenes/Init.unity",
    "Unity/Assets/Resources/BootSetting.asset",
)


def create_real_run_artifacts(results_root=None):
    results_root = REAL_RESULTS_ROOT if results_root is None else Path(results_root)
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    nonce = uuid.uuid4().hex[:8]
    result_directory = results_root / f"{timestamp}-{nonce}"
    result_directory.mkdir(parents=True, exist_ok=False)
    return RealRunArtifacts(
        result_directory=result_directory,
        results_xml=result_directory / "results.xml",
        editor_log=result_directory / "editor.log",
        server_build_log=result_directory / "server-build.log",
        server_log=result_directory / "server.log",
        runner_log=result_directory / "runner.log",
        environment_record=result_directory / "environment.json",
    )


def append_runner_log(path, stage, message):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    timestamp = datetime.now(timezone.utc).isoformat()
    with path.open("a", encoding="utf-8") as log:
        log.write(f"{timestamp} [{stage}] {message}\n")


def write_not_run_report(report_path, stage, message):
    report_path = Path(report_path)
    report_path.parent.mkdir(parents=True, exist_ok=True)
    total = len(REQUIRED_REAL_TESTS)
    report = ET.Element(
        "test-run",
        result="Failed",
        total=str(total),
        passed="0",
        failed="0",
        skipped=str(total),
        inconclusive="0",
        asserts="0",
    )
    suite = ET.SubElement(
        report,
        "test-suite",
        type="TestFixture",
        name="RealServerLoginTests",
        fullname="RealServerLoginTests",
        result="Failed",
        total=str(total),
        passed="0",
        failed="0",
        skipped=str(total),
        inconclusive="0",
        asserts="0",
    )
    reason_message = f"NotRun: {stage}: {message}"
    for index, full_name in enumerate(sorted(REQUIRED_REAL_TESTS), start=1):
        test_name = full_name.rsplit(".", 1)[-1]
        test_case = ET.SubElement(
            suite,
            "test-case",
            id=str(index),
            name=test_name,
            fullname=full_name,
            methodname=test_name,
            classname="RealServerLoginTests",
            runstate="Runnable",
            result="Skipped",
            label="NotRun",
        )
        reason = ET.SubElement(test_case, "reason")
        ET.SubElement(reason, "message").text = reason_message
    failure = ET.SubElement(report, "failure")
    ET.SubElement(failure, "message").text = reason_message
    ET.indent(report, space="  ")
    ET.ElementTree(report).write(report_path, encoding="utf-8", xml_declaration=True)


def write_failure_environment_record(path, stage, message, resource_fingerprints=None,
                                     confirmation_source=None, unity_version=None):
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    record = json.loads(path.read_text(encoding="utf-8")) if path.is_file() else {}
    record.update({
        "compatibility": "unverified",
        "confirmation_source": confirmation_source or "not-confirmed",
        "resource_hash_algorithm": "sha256",
        "resources": resource_fingerprints or {},
        "unity_editor": unity_version or "unavailable",
        "failed_stage": stage,
        "error": str(message),
    })
    path.write_text(json.dumps(record, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def collect_resource_fingerprints(root, relative_paths):
    root = Path(root)
    fingerprints = {}
    for relative_path in relative_paths:
        resource_path = root / relative_path
        if not resource_path.is_file():
            raise FileNotFoundError(f"Required resource is missing: {relative_path}")
        fingerprints[relative_path] = hashlib.sha256(resource_path.read_bytes()).hexdigest()
    return fingerprints


def collect_server_build_fingerprints(root):
    bin_directory = Path(root) / "Bin"
    required_runtime_files = (
        "App.dll",
        "App.deps.json",
        "App.runtimeconfig.json",
    )
    missing = [name for name in required_runtime_files if not (bin_directory / name).is_file()]
    if missing:
        raise FileNotFoundError("Required Server build outputs are missing: " + ", ".join(missing))

    runtime_files = sorted(
        path for path in bin_directory.iterdir()
        if path.is_file() and (path.suffix == ".dll" or path.name in required_runtime_files[1:])
    )
    return {
        path.relative_to(Path(root)).as_posix(): hashlib.sha256(path.read_bytes()).hexdigest()
        for path in runtime_files
    }


def check_host_platform():
    if platform.system() != "Darwin" or platform.machine() not in ("arm64", "aarch64"):
        raise RuntimeError("Issue #34 real-server PlayMode tests require macOS Apple Silicon.")


def check_unity_environment(editor, root):
    root = Path(root)
    project = root / "Unity"
    expected_version = None
    for line in (project / "ProjectSettings" / "ProjectVersion.txt").read_text(
            encoding="utf-8").splitlines():
        if line.startswith("m_EditorVersion:"):
            expected_version = line.split(":", 1)[1].strip()
            break
    if not expected_version:
        raise RuntimeError("Unity ProjectVersion.txt does not contain m_EditorVersion.")

    editor = Path(editor).expanduser().resolve(strict=True)
    version = subprocess.run(
        [str(editor), "-version"], capture_output=True, text=True, timeout=30, check=True
    )
    if version.stdout.strip() != expected_version:
        raise RuntimeError(
            f"Unity Editor version mismatch: expected {expected_version}, "
            f"got {version.stdout.strip()!r}."
        )

    running = subprocess.run(
        ["unity", "editors", "running", "--format", "json"],
        capture_output=True,
        text=True,
        timeout=30,
        check=True,
    )
    response = json.loads(running.stdout)
    details = response.get("data") if isinstance(response, dict) else None
    if (not isinstance(details, dict) or response.get("success") is not True
            or details.get("partial") is not False or not isinstance(details.get("instances"), list)
            or any(not isinstance(item, dict) or not isinstance(item.get("projectPath"), str)
                   or not item["projectPath"].strip() for item in details["instances"])):
        raise RuntimeError("Unable to confirm running Unity Editors.")
    if any(Path(item["projectPath"]).resolve() == project.resolve() for item in details["instances"]):
        raise RuntimeError(f"Unity project is already open: {project}")

    license_status = subprocess.run(
        ["unity", "license", "status", "--format", "json"],
        capture_output=True,
        text=True,
        timeout=30,
        check=True,
    )
    license_response = json.loads(license_status.stdout)
    license_data = license_response.get("data") if isinstance(license_response, dict) else None
    if (not isinstance(license_data, dict) or license_response.get("success") is not True
            or not license_data.get("active")):
        raise RuntimeError("Unity license is not active.")
    return expected_version


def check_resource_mode(settings_path):
    values = {}
    for line in Path(settings_path).read_text(encoding="utf-8").splitlines():
        key, separator, value = line.strip().partition(":")
        key = key.strip()
        if separator and key in ("PlayMode", "TestABInEditor"):
            if key in values:
                raise RuntimeError(f"Duplicate {key} in BootSetting: {settings_path}")
            values[key] = value.strip()
    if (values.get("TestABInEditor") not in ("0", "1")
            or not values.get("PlayMode", "").isdigit()
            or (values["TestABInEditor"] != "0" and values["PlayMode"] != "0")):
        raise RuntimeError(f"BootSetting requires EditorSimulateMode resources: {settings_path}")


def preflight_resources(root):
    root = Path(root)
    missing = [path for path in REQUIRED_RESOURCE_PATHS if not (root / path).is_file()]
    if missing:
        raise RuntimeError("Missing real-login resources: " + ", ".join(missing))
    check_resource_mode(root / "Unity/Assets/Resources/BootSetting.asset")
    return collect_resource_fingerprints(root, REQUIRED_RESOURCE_PATHS)


def wait_for_server_ready(process, output_queue, timeout_seconds=SERVER_READINESS_TIMEOUT_SECONDS):
    deadline = time.monotonic() + timeout_seconds
    while True:
        return_code = process.poll()
        if return_code is not None:
            raise RuntimeError(
                f"Server PID {process.pid} exited before readiness with exit code {return_code}."
            )
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise RuntimeError(f"Server PID {process.pid} readiness timed out.")
        try:
            line = output_queue.get(timeout=min(remaining, 0.25))
        except queue.Empty:
            continue
        if isinstance(line, OSError):
            raise RuntimeError(f"Unable to capture Server output: {line}") from line
        if line and SERVER_READY_TEXT in line:
            return_code = process.poll()
            if return_code is not None:
                raise RuntimeError(
                    f"Server PID {process.pid} exited before readiness with exit code {return_code}."
                )
            return True


def _copy_server_output(stream, log_path, output_queue):
    try:
        with Path(log_path).open("w", encoding="utf-8") as log:
            for line in stream:
                log.write(line)
                log.flush()
                if SERVER_READY_TEXT in line:
                    output_queue.put(line)
    except OSError as error:
        output_queue.put(error)
    finally:
        output_queue.put(None)


def start_server(root, log_path):
    root = Path(root)
    log_path = Path(log_path)
    log_path.parent.mkdir(parents=True, exist_ok=True)
    process = subprocess.Popen(
        ["dotnet", "App.dll", "--Process", "1"],
        cwd=root / "Bin",
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        start_new_session=(os.name == "posix"),
    )
    output = queue.Queue()
    reader_thread = threading.Thread(
        target=_copy_server_output, args=(process.stdout, log_path, output), daemon=True
    )
    try:
        reader_thread.start()
    except BaseException:
        stop_server(process)
        raise
    return RunningServer(process, output, reader_thread)


def stop_server(process):
    if os.name == "posix":
        try:
            os.killpg(process.pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
    elif process.poll() is None:
        process.terminate()
    try:
        process.wait(timeout=10)
    except subprocess.TimeoutExpired:
        if os.name == "posix":
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        else:
            process.kill()
        process.wait(timeout=1)


def check_server_log_capture(output_queue):
    while True:
        try:
            event = output_queue.get_nowait()
        except queue.Empty:
            return
        if isinstance(event, OSError):
            raise RuntimeError(f"Unable to capture Server output: {event}") from event


def run_test_groups(protocol_runner, protocol_arguments, real_server_preflight, real_server_run,
                    output_paths=()):
    protocol_runner.RESULTS.mkdir(parents=True, exist_ok=True)
    with protocol_runner.exclusive_run():
        prepare_fresh_outputs(output_paths)
        protocol_runner.main(protocol_arguments, lock_already_held=True)
        real_server_preflight()
        real_server_run()


def run_locked_real_server_group(protocol_runner, real_server_preflight, real_server_run):
    protocol_runner.RESULTS.mkdir(parents=True, exist_ok=True)
    with protocol_runner.exclusive_run():
        real_server_preflight()
        real_server_run()


def run_protocol_group(protocol_runner, protocol_arguments):
    protocol_runner.RESULTS.mkdir(parents=True, exist_ok=True)
    with protocol_runner.exclusive_run():
        protocol_runner.main(protocol_arguments, lock_already_held=True)


def prepare_fresh_outputs(paths):
    for path in map(Path, paths):
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.exists() or path.is_symlink():
            path.unlink()


def validate_unity_report(report_path, expected_test_names, test_started_ns):
    report_path = Path(report_path)
    if report_path.is_symlink():
        raise RuntimeError(f"NUnit XML report must not be a symbolic link: {report_path}")
    try:
        if report_path.stat().st_mtime_ns < test_started_ns:
            raise RuntimeError(f"NUnit XML report is stale: {report_path}")
        root = ET.parse(report_path).getroot()
    except (ET.ParseError, OSError) as error:
        raise RuntimeError(f"NUnit XML report is missing or malformed: {report_path}: {error}") from error
    cases = root.findall(".//test-case")
    try:
        counts = {name: int(root.get(name, "0")) for name in
                  ("total", "passed", "failed", "skipped", "inconclusive")}
    except ValueError as error:
        raise RuntimeError(f"NUnit XML report has invalid test counts: {report_path}") from error
    names = [case.get("fullname") for case in cases]
    if (root.tag != "test-run" or root.get("result") != "Passed"
            or counts["total"] != len(cases) or counts["passed"] != len(cases)
            or any(counts[name] != 0 for name in ("failed", "skipped", "inconclusive"))
            or set(names) != set(expected_test_names) or len(names) != len(set(names))
            or any(case.get("result") != "Passed" for case in cases)):
        raise RuntimeError(f"NUnit XML report is incomplete or contains a non-passing test: {report_path}")


def confirm_resource_compatibility(confirm_flag, is_tty=None, input_stream=None, output_stream=None):
    if confirm_flag:
        return "cli-flag"
    if is_tty is None:
        is_tty = sys.stdin.isatty()
    if not is_tty:
        raise RuntimeError(
            "Resource compatibility is unverified; rerun with --confirm-resource-compatibility."
        )

    input_stream = input_stream or sys.stdin
    output_stream = output_stream or sys.stdout
    output_stream.write(
        "Resource compatibility is unverified. Type "
        f"{RESOURCE_COMPATIBILITY_TOKEN} to continue: "
    )
    output_stream.flush()
    readable, _, _ = select.select(
        [input_stream], [], [], RESOURCE_COMPATIBILITY_TIMEOUT_SECONDS
    )
    if not readable:
        raise RuntimeError("Resource compatibility confirmation timed out.")
    if input_stream.readline().strip() != RESOURCE_COMPATIBILITY_TOKEN:
        raise RuntimeError("Invalid resource compatibility confirmation token.")
    return "interactive-stdin"


def write_environment_record(path, resource_fingerprints, confirmation_source, unity_editor,
                             server_revision, server_build_artifacts=None):
    record = {
        "compatibility": "unverified",
        "confirmation_source": confirmation_source,
        "resource_hash_algorithm": "sha256",
        "resources": resource_fingerprints,
        "server_revision": server_revision,
        "server_build_artifacts": server_build_artifacts or {},
        "host": {
            "system": platform.system(),
            "architecture": platform.machine(),
            "python": platform.python_version(),
        },
        "unity_editor": unity_editor,
    }
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(record, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def record_server_build_fingerprints(path, fingerprints, mathematics_version):
    path = Path(path)
    record = json.loads(path.read_text(encoding="utf-8"))
    record["server_build_artifacts"] = fingerprints
    record["unity_mathematics_package_version"] = mathematics_version
    path.write_text(json.dumps(record, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def resolve_unity_mathematics_package(root, editor, server_runner):
    root = Path(root)
    package_cache = root / "Unity" / "Library" / "PackageCache"
    cached_packages = list(package_cache.glob(f"{UNITY_MATHEMATICS_PACKAGE_NAME}@*"))
    if not cached_packages:
        import_log_path = root / "LocalArtifacts" / "unity" / "import-unity-mathematics.log"
        import_log_path.parent.mkdir(parents=True, exist_ok=True)
        command = [
            "unity", "run", str(root / "Unity"),
            "--editor-path", str(editor),
            "--timeout", str(UNITY_MATHEMATICS_IMPORT_TIMEOUT_SECONDS),
            "--log-file", str(import_log_path),
            "--no-tail", "--format", "json", "--", "-nographics",
        ]
        result = subprocess.run(
            command, cwd=root, capture_output=True, text=True, check=False
        )
        if result.returncode:
            details = result.stderr.strip() or result.stdout.strip()
            detail_suffix = f" {details}" if details else ""
            raise RuntimeError(
                "Unity Mathematics package import exited with code "
                f"{result.returncode}; see {import_log_path}.{detail_suffix}"
            )

    package_path, package_version = server_runner._unity_mathematics_package()
    lock_path = root / "Unity" / "Packages" / "packages-lock.json"
    try:
        lock = json.loads(lock_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise RuntimeError(
            f"Unable to read the Unity Mathematics package lock: {lock_path}: {error}"
        ) from error
    dependencies = lock.get("dependencies")
    package_lock = (
        dependencies.get(UNITY_MATHEMATICS_PACKAGE_NAME)
        if isinstance(dependencies, dict) else None
    )
    locked_version = package_lock.get("version") if isinstance(package_lock, dict) else None
    if not isinstance(locked_version, str) or not locked_version:
        raise RuntimeError(
            f"The Unity Mathematics version is missing from the package lock: {lock_path}"
        )
    if package_version != locked_version:
        raise RuntimeError(
            "The cached Unity Mathematics version "
            f"{package_version!r} does not match the project lock {locked_version!r}."
        )
    return package_path, package_version


def build_server(root, log_path, timeout_seconds, server_runner, editor):
    root = Path(root)
    package_path, package_version = resolve_unity_mathematics_package(
        root, editor, server_runner
    )

    log_path = Path(log_path)
    log_path.parent.mkdir(parents=True, exist_ok=True)
    command = [
        "dotnet", "build", str(root / "Server" / "Server.sln"),
        "--configuration", "Debug", "--nologo",
        f"-p:UnityMathematicsPackagePath={package_path}",
    ]
    with log_path.open("w", encoding="utf-8") as log:
        result = subprocess.run(
            command,
            cwd=root,
            stdout=log,
            stderr=subprocess.STDOUT,
            timeout=timeout_seconds,
            check=False,
        )
    if result.returncode:
        raise RuntimeError(f"Server build exited with code {result.returncode}; see {log_path}")
    return package_version


def load_protocol_runner(root):
    script = Path(root) / "Unity" / "Tests" / "run_protocol_playmode_tests.py"
    spec = importlib.util.spec_from_file_location("bliss_protocol_playmode_runner", script)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"Unable to load protocol PlayMode runner: {script}")
    protocol_runner = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(protocol_runner)
    return protocol_runner


def load_server_e2e_runner(root):
    script = Path(root) / "Bliss.UnitTest" / "Bliss.ServerE2ETest" / "run.py"
    name = "bliss_server_e2e_runner"
    spec = importlib.util.spec_from_file_location(name, script)
    if spec is None or spec.loader is None:
        raise RuntimeError(f"Unable to load Server E2E runner: {script}")
    server_runner = importlib.util.module_from_spec(spec)
    sys.modules[name] = server_runner
    try:
        spec.loader.exec_module(server_runner)
    except BaseException:
        sys.modules.pop(name, None)
        raise
    return server_runner


def run_real_server_group(root, editor, timeout_seconds, unity_version, resource_fingerprints,
                          confirmation_source, server_runner, artifacts):
    root = Path(root)
    revision = subprocess.run(
        ["git", "rev-parse", "HEAD"], cwd=root, capture_output=True, text=True, check=True
    ).stdout.strip()
    write_environment_record(
        artifacts.environment_record, resource_fingerprints, confirmation_source, unity_version,
        revision
    )
    append_runner_log(artifacts.runner_log, "server-build", "Building Server Process 1.")
    mathematics_version = build_server(
        root, artifacts.server_build_log, timeout_seconds, server_runner, editor
    )
    build_fingerprints = collect_server_build_fingerprints(root)
    record_server_build_fingerprints(
        artifacts.environment_record, build_fingerprints, mathematics_version
    )
    append_runner_log(
        artifacts.runner_log, "server-build",
        f"Server build completed with Unity Mathematics {mathematics_version}.",
    )
    server = start_server(root, artifacts.server_log)
    try:
        append_runner_log(artifacts.runner_log, "server-start", "Waiting for Server readiness.")
        wait_for_server_ready(server.process, server.output)
        command = [
            str(editor), "-batchmode", "-projectPath", str(UNITY_PROJECT),
            "-runTests", "-testPlatform", "PlayMode", "-testFilter", "RealServerLoginTests",
            "-testResults", str(artifacts.results_xml), "-logFile", str(artifacts.editor_log),
            "--burst-disable-compilation",
        ]
        test_started_ns = time.time_ns()
        append_runner_log(artifacts.runner_log, "unity-playmode", "Starting real-server PlayMode tests.")
        result = subprocess.run(
            command,
            cwd=root,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.STDOUT,
            timeout=timeout_seconds,
            check=False,
        )
        if result.returncode:
            raise RuntimeError(
                f"Unity real-server PlayMode tests exited with code {result.returncode}; "
                f"see {artifacts.editor_log}"
            )
        if server.process.poll() is not None:
            raise RuntimeError("The Server process exited during Unity real-server PlayMode tests.")
        validate_unity_report(artifacts.results_xml, REQUIRED_REAL_TESTS, test_started_ns)
        if not artifacts.editor_log.is_file():
            raise RuntimeError(f"Unity did not create its Editor log: {artifacts.editor_log}")
        append_runner_log(artifacts.runner_log, "unity-playmode", "Real-server PlayMode tests passed.")
    finally:
        try:
            stop_server(server.process)
        finally:
            server.reader_thread.join(timeout=10)
            if server.reader_thread.is_alive():
                raise RuntimeError(f"Server log reader did not stop; see {artifacts.server_log}")
            check_server_log_capture(server.output)


def record_run_failure(artifacts, stage, error, resource_fingerprints, confirmation_source,
                       unity_version):
    if not artifacts.results_xml.is_file():
        write_not_run_report(artifacts.results_xml, stage, error)
    write_failure_environment_record(
        artifacts.environment_record,
        stage,
        error,
        resource_fingerprints,
        confirmation_source,
        unity_version,
    )
    for path in (artifacts.editor_log, artifacts.server_build_log, artifacts.server_log):
        if not path.is_file():
            path.write_text(f"NotRun: {stage}: {error}\n", encoding="utf-8")
    append_runner_log(artifacts.runner_log, stage, f"Failed: {error}")


def execute(editor, timeout_seconds, confirm_flag, group="all"):
    if group not in ("all", "protocol", "real-server"):
        raise ValueError(f"Unknown PlayMode test group: {group}")

    artifacts = create_real_run_artifacts() if group != "protocol" else None
    resource_fingerprints = None
    confirmation_source = None
    unity_version = None
    stage = "host platform preflight"
    if artifacts is not None:
        append_runner_log(artifacts.runner_log, stage, "Checking macOS Apple Silicon host.")

    try:
        check_host_platform()
        stage = "Unity editor preflight"
        unity_version = check_unity_environment(editor, ROOT)
        protocol_runner = load_protocol_runner(ROOT)
        protocol_arguments = ["--editor", str(editor), "--timeout", str(timeout_seconds)]
        if group == "protocol":
            run_protocol_group(protocol_runner, protocol_arguments)
            print(f"Protocol PlayMode tests passed. Report and log: {protocol_runner.RESULTS}")
            return

        stage = "resource preflight"
        append_runner_log(artifacts.runner_log, stage, "Checking required resource hashes.")
        resource_fingerprints = preflight_resources(ROOT)
        server_runner = load_server_e2e_runner(ROOT)
        stage = "resource compatibility confirmation"
        confirmation_source = confirm_resource_compatibility(confirm_flag)
        def preflight_server_endpoints():
            nonlocal stage
            stage = "server endpoint preflight"
            append_runner_log(artifacts.runner_log, stage, "Checking Process 1 endpoints.")
            endpoints = server_runner.discover_process_endpoints(
                ROOT / "ServerRes" / "Configs", 1
            )
            server_runner.check_udp_endpoints(endpoints)

        def real_server_run():
            nonlocal stage
            stage = "real-server group execution"
            run_real_server_group(
                ROOT,
                editor,
                timeout_seconds,
                unity_version,
                resource_fingerprints,
                confirmation_source,
                server_runner,
                artifacts,
            )

        stage = "PlayMode group execution"
        append_runner_log(artifacts.runner_log, stage, f"Starting {group} test group.")
        if group == "all":
            run_test_groups(
                protocol_runner, protocol_arguments, preflight_server_endpoints, real_server_run
            )
        else:
            run_locked_real_server_group(
                protocol_runner, preflight_server_endpoints, real_server_run
            )
        stage = "PlayMode group execution"
        append_runner_log(artifacts.runner_log, stage, "Test group completed successfully.")
        print(
            f"{'Protocol and real-server' if group == 'all' else 'Real-server'} PlayMode tests "
            f"passed. Results and logs: {artifacts.result_directory}"
        )
    except (KeyboardInterrupt, OSError, ValueError, RuntimeError, ET.ParseError,
            subprocess.SubprocessError) as error:
        if artifacts is not None:
            record_run_failure(
                artifacts, stage, error, resource_fingerprints, confirmation_source, unity_version
            )
            if not isinstance(error, KeyboardInterrupt):
                raise RuntimeError(
                    f"{error}; run evidence: {artifacts.result_directory}"
                ) from error
        raise


def main(arguments=None):
    parser = argparse.ArgumentParser(description="Run protocol and real-Server PlayMode tests.")
    parser.add_argument("--editor", required=True, help="Path to the Unity Editor executable")
    parser.add_argument("--timeout", type=int, default=600, help="Test/build timeout in seconds")
    parser.add_argument(
        "--group",
        choices=("all", "protocol", "real-server"),
        default="all",
        help="Select one PlayMode group or run protocol followed by real Server",
    )
    parser.add_argument(
        "--confirm-resource-compatibility",
        action="store_true",
        help="Confirm that resource compatibility is unverified and continue",
    )
    options = parser.parse_args(arguments)
    if options.timeout <= 0:
        parser.error("--timeout must be positive")
    try:
        execute(Path(options.editor).expanduser(),
                options.timeout, options.confirm_resource_compatibility, options.group)
    except KeyboardInterrupt:
        print("Real-server PlayMode run interrupted; the owned Server process was stopped.", file=sys.stderr)
        return 130
    except (OSError, ValueError, RuntimeError, ET.ParseError, subprocess.SubprocessError) as error:
        print(f"Real-server PlayMode tests failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
