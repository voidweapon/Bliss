#!/usr/bin/env python3
"""Check test and benchmark hygiene on added lines.

Rules:
  R1  Do not construct Root directly in tests/benchmarks; use the fixture helper.
  R2  Do not use Thread.Sleep or bare SpinWait.SpinUntil inside [Test]/[TestCase]/[UnityTest] bodies.
  R3  Do not construct or dispose Roots, Worlds or drivers inside [Benchmark] bodies.
  R4  Do not use literal timeouts (TimeSpan.FromSeconds(3) / FromMilliseconds(3)).

The checker is a diff heuristic: only added lines are reported. Enclosing
attributes are resolved from the file contents (index for --staged, working
tree otherwise). Never writes to the repository.
"""

import argparse
import json
import re
import subprocess
import sys
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[2]
ALLOWLIST = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "test_hygiene_allowlist.txt"
SCOPE_PREFIXES = (
    "Bliss.UnitTest/",
    "BlissBenchMark/",
    "Unity/Assets/Scripts/Tests/",
    "Unity/Assets/Scripts/PlayModeTests/",
    "Unity/Tests/",
)
UNITY_SCRIPTS_PREFIX = "Unity/Assets/Scripts/"

HUNK_RE = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@")
METHOD_RE = re.compile(
    r"^ {4,8}(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?"
    r"[\w<>\[\],.?\s]+\s+\w+\s*\("
)
TEST_ATTRIBUTES = ("[Test]", "[TestCase", "[UnityTest")
BENCHMARK_ATTRIBUTE = "[Benchmark]"
BENCHMARK_TOKENS = (
    "new Root(",
    "createRoot(",
    "new UdpNetDriver",
    "InitServer(",
    "AddSingleton<",
)
ROOT_TOKENS = ('new Root(', 'GetMethod("AssignScheduling"')
ROOT_REFLECTION_PREFIX = "typeof(Root)"
FIXTURE_PATH_SUFFIXES = (
    "/IntegrationRootTestHelper.cs",
    "/RootTestHelper.cs",
    "/BenchmarkRootAccess.cs",
    "/MoverIntegrationTestBase.cs",
    "/MoverIntegrationTestBase.Types.cs",
)


def is_scoped(path):
    if path.startswith(SCOPE_PREFIXES):
        return True
    return path.startswith(UNITY_SCRIPTS_PREFIX) and "/Tests/" in path


def unquote(path):
    path = path.strip()
    if len(path) >= 2 and path.startswith('"') and path.endswith('"'):
        return path[1:-1].replace("\\t", "\t").replace('\\"', '"').replace("\\\\", "\\")
    return path


def load_patch(arguments):
    if arguments.diff:
        return Path(arguments.diff).read_text(encoding="utf-8", errors="replace")
    git_args = ["diff", "--no-color", "--no-ext-diff", "--find-renames", "-M"]
    git_args.append(f"{arguments.base}...HEAD" if arguments.base else "--cached")
    result = subprocess.run(["git", *git_args], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        raise SystemExit(result.stderr.strip() or "git diff failed")
    return result.stdout


def parse_added_lines(patch):
    entries = []
    current_path = None
    new_line = 0
    for raw in patch.splitlines():
        if raw.startswith("diff --git "):
            current_path = None
            continue
        if raw.startswith("+++ "):
            target = raw[4:].strip()
            if target == "/dev/null":
                current_path = None
            else:
                current_path = unquote(target[2:] if target.startswith("b/") else target)
            continue
        if raw.startswith("@@ "):
            match = HUNK_RE.match(raw)
            if match:
                new_line = int(match.group(1))
            continue
        if raw.startswith("+") and not raw.startswith("+++"):
            if current_path is not None:
                entries.append((current_path, new_line, raw[1:]))
            new_line += 1
        elif raw.startswith(" "):
            new_line += 1
    return entries


def read_source_lines(arguments, path):
    if arguments.diff:
        candidate = arguments.root / path
        return candidate.read_text(encoding="utf-8").splitlines() if candidate.is_file() else None
    if arguments.staged:
        result = subprocess.run(["git", "show", f":{path}"], capture_output=True, text=True, check=False)
        return result.stdout.splitlines() if result.returncode == 0 else None
    candidate = Path(path)
    return candidate.read_text(encoding="utf-8").splitlines() if candidate.is_file() else None


def attributes_for(lines, index):
    if not lines or index < 0:
        return []
    for position in range(min(index, len(lines) - 1), -1, -1):
        if not METHOD_RE.match(lines[position]):
            continue
        attributes = []
        cursor = position - 1
        while cursor >= 0:
            stripped = lines[cursor].strip()
            if not stripped:
                cursor -= 1
                continue
            if stripped.startswith("["):
                attributes.append(stripped)
                cursor -= 1
                continue
            break
        return attributes
    return []


def is_fixture_path(path):
    if "/Support/" in path:
        return True
    return any(path.endswith(suffix) for suffix in FIXTURE_PATH_SUFFIXES)


def is_constant_declaration(line):
    stripped = line.strip()
    if "const " in stripped:
        return True
    return bool(
        re.match(
            r"^(?:private|public|internal|protected)?\s*(?:static\s+)?readonly\s+"
            r"[\w<>\[\],.?]+\s+\w+\s*=",
            stripped,
        )
    )


def load_allowlist():
    entries = []
    if not ALLOWLIST.is_file():
        return entries
    for raw in ALLOWLIST.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        parts = [part.strip() for part in line.split("|")]
        if len(parts) < 2:
            continue
        entries.append({"path": parts[0], "rule": parts[1], "reason": parts[2] if len(parts) > 2 else ""})
    return entries


def allowlisted(entries, path, rule):
    return any(entry["rule"] == rule and entry["path"] in path for entry in entries)


def collect_findings(entries, arguments):
    findings = []
    allowlist = load_allowlist()
    cache = {}

    def source_for(path):
        if path not in cache:
            cache[path] = read_source_lines(arguments, path)
        return cache[path]

    for path, line_number, content in entries:
        if not is_scoped(path) or not path.endswith(".cs"):
            continue
        if allowlisted(allowlist, path, "R1") or is_fixture_path(path):
            pass
        elif any(token in content for token in ROOT_TOKENS) or (
            ROOT_REFLECTION_PREFIX in content and "GetConstructor(" in content
        ):
            findings.append(("R1", path, line_number, "construct Root through the fixture helper instead of new/reflection"))

        needs_attributes = (
            "Thread.Sleep(" in content
            or "SpinWait.SpinUntil(" in content
            or any(token in content for token in BENCHMARK_TOKENS)
        )
        attributes = attributes_for(source_for(path), line_number - 1) if needs_attributes else []
        is_test_body = any(attribute.startswith(TEST_ATTRIBUTES) for attribute in attributes)
        is_benchmark_body = any(attribute.startswith(BENCHMARK_ATTRIBUTE) for attribute in attributes)

        if is_test_body and ("Thread.Sleep(" in content or "SpinWait.SpinUntil(" in content):
            if not allowlisted(allowlist, path, "R2"):
                findings.append(("R2", path, line_number, "use a bounded wait helper instead of Thread.Sleep/SpinWait.SpinUntil"))
        if is_benchmark_body and any(token in content for token in BENCHMARK_TOKENS):
            if not allowlisted(allowlist, path, "R3"):
                findings.append(("R3", path, line_number, "move Root/World/driver setup or disposal out of [Benchmark]"))
        if re.search(r"TimeSpan\.From(?:Seconds|Milliseconds)\(\s*\d", content) and not is_constant_declaration(content):
            if not allowlisted(allowlist, path, "R4"):
                findings.append(("R4", path, line_number, "use a named timeout constant instead of a literal"))
    return findings


def render(findings, arguments):
    if arguments.json:
        print(json.dumps([
            {"level": "warn" if arguments.warn_only else "error",
             "rule": rule, "path": path, "line": line, "message": message}
            for rule, path, line, message in findings
        ], ensure_ascii=False, indent=2))
        return
    level = "WARN" if arguments.warn_only else "ERROR"
    for rule, path, line, message in findings:
        print(f"{level} {path}:{line}: [{rule}] {message}")
    print(f"check_test_hygiene: {len(findings)} finding(s)")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--staged", action="store_true", help="check the staged diff (default)")
    parser.add_argument("--base", help="check <base>...HEAD, e.g. a pull-request base")
    parser.add_argument("--diff", help="check a patch file instead of git")
    parser.add_argument("--root", default=str(REPOSITORY_ROOT), help="file root used with --diff")
    parser.add_argument("--warn-only", action="store_true", help="report warnings and exit 0")
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()
    if arguments.diff and (arguments.staged or arguments.base):
        parser.error("--diff cannot be combined with --staged/--base")
    arguments.root = Path(arguments.root)

    patch = load_patch(arguments)
    findings = collect_findings(parse_added_lines(patch), arguments)
    render(findings, arguments)
    return 0 if arguments.warn_only or not findings else 1


if __name__ == "__main__":
    raise SystemExit(main())
