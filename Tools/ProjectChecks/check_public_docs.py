#!/usr/bin/env python3
"""Check XML documentation for public declarations added in a diff.

Diff-based heuristic: it looks at added lines only, so it matches the
"new or modified public API" rule without analyzing the whole project.
Overrides, explicit interface implementations, and generated files are exempt.
"""

import argparse
import json
import re
import subprocess
import sys
from pathlib import Path

HUNK_RE = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@")
PUBLIC_RE = re.compile(r"^\s*public\b")
DECL_RE = re.compile(
    r"\b(?:class|struct|interface|enum|record)\s+\w+"
    r"|\b\w+\s*\([^;{}]*\)\s*(?:\{|=>|;|$)"
    r"|\b\w+\s*\{\s*get\b"
    r"|\bevent\s+\w+"
    r"|\b\w+\s*[;=]"
)
EXEMPT_RE = re.compile(r"\boverride\b")
EXPLICIT_IMPL_RE = re.compile(r"\b\w+\.\w+\s*\(")
GENERATED_HINTS = ("obj/", "bin/", ".g.cs", ".designer.cs", "generated/configs/")


def unquote(path):
    path = path.strip()
    if len(path) >= 2 and path.startswith('"') and path.endswith('"'):
        return path[1:-1].replace('\\"', '"').replace("\\\\", "\\")
    return path


def load_patch(arguments):
    if arguments.diff:
        return Path(arguments.diff).read_text(encoding="utf-8", errors="replace")
    git_args = ["diff", "--no-color", "--no-ext-diff"]
    git_args.append(f"{arguments.base}...HEAD" if arguments.base else "--cached")
    result = subprocess.run(["git", *git_args], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        raise SystemExit(result.stderr.strip() or "git diff failed")
    return result.stdout


def added_lines(patch):
    files = {}
    current = None
    new_line = 0
    for raw in patch.splitlines():
        if raw.startswith("diff --git "):
            current = None
            continue
        if raw.startswith("+++ "):
            target = raw[4:].strip()
            if target == "/dev/null":
                current = None
                continue
            current = unquote(target[2:] if target.startswith("b/") else target)
            files.setdefault(current, [])
            continue
        if raw.startswith("@@ "):
            match = HUNK_RE.match(raw)
            if match:
                new_line = int(match.group(1))
            continue
        if current is None:
            continue
        if raw.startswith("+") and not raw.startswith("+++"):
            files[current].append((new_line, raw[1:]))
            new_line += 1
        elif raw.startswith(" "):
            new_line += 1
    return files


def is_candidate(path, text):
    if not path.endswith(".cs"):
        return False
    lowered = path.lower()
    if any(hint in lowered for hint in GENERATED_HINTS):
        return False
    if not PUBLIC_RE.match(text) or not DECL_RE.search(text):
        return False
    if EXEMPT_RE.search(text):
        return False
    if EXPLICIT_IMPL_RE.search(text):
        return False
    return True


def has_xml_doc(lines, index):
    position = index - 1
    while position >= 0:
        stripped = lines[position].strip()
        if stripped.startswith("["):
            position -= 1
            continue
        return stripped.startswith("///")
    return False


def check(files):
    findings = []
    for path, entries in files.items():
        candidates = [(line, text) for line, text in entries if is_candidate(path, text)]
        if not candidates:
            continue
        try:
            lines = Path(path).read_text(encoding="utf-8", errors="replace").splitlines()
        except OSError:
            findings.append({"level": "error", "path": path, "line": None,
                             "message": "cannot read file for XML check"})
            continue
        for line, text in candidates:
            if line - 1 >= len(lines) or not has_xml_doc(lines, line - 1):
                findings.append({"level": "error", "path": path, "line": line,
                                 "message": f"missing XML doc: {text.strip()[:100]}"})
    return findings


def render(findings, as_json):
    if as_json:
        print(json.dumps(findings, ensure_ascii=False, indent=2))
    else:
        for finding in findings:
            location = finding["path"] if finding["line"] is None else f"{finding['path']}:{finding['line']}"
            print(f"{finding['level'].upper()} {location}: {finding['message']}")
    if not as_json:
        print(f"check_public_docs: {len(findings)} missing XML doc(s)")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--staged", action="store_true", help="check the staged diff (default)")
    parser.add_argument("--base", help="check <base>...HEAD")
    parser.add_argument("--diff", help="check a patch file instead of git")
    parser.add_argument("--warn-only", action="store_true", help="exit 0 even when docs are missing")
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()
    if arguments.diff and (arguments.staged or arguments.base):
        parser.error("--diff cannot be combined with --staged/--base")

    patch = load_patch(arguments)
    findings = check(added_lines(patch))
    render(findings, arguments.json)
    return 0 if arguments.warn_only or not findings else 1


if __name__ == "__main__":
    raise SystemExit(main())
