#!/usr/bin/env python3
"""Check commit hygiene: whitespace, conflict markers, and Unity .meta pairing.

Reads a staged diff, a PR base range, or a patch file. Never writes to the
repository. Errors exit 1; warnings exit 0 unless --strict is passed.
"""

import argparse
import json
import re
import subprocess
import sys
from pathlib import Path

UNITY_ASSET_PREFIX = "Unity/Assets/"
UNITY_PACKAGES_PREFIX = "Unity/Packages/"

HUNK_RE = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@")


def unquote(path):
    path = path.strip()
    if len(path) >= 2 and path.startswith('"') and path.endswith('"'):
        return path[1:-1].replace("\\t", "\t").replace('\\"', '"').replace("\\\\", "\\")
    return path


def is_unity_generated_meta(path):
    """Return whether path is a Unity-managed .meta under Assets or Packages."""
    return bool(path) and path.startswith((UNITY_ASSET_PREFIX, UNITY_PACKAGES_PREFIX)) and path.endswith(".meta")


def load_patch(arguments):
    if arguments.diff:
        return Path(arguments.diff).read_text(encoding="utf-8", errors="replace")
    git_args = ["diff", "--no-color", "--no-ext-diff", "--find-renames", "-M"]
    git_args.append(f"{arguments.base}...HEAD" if arguments.base else "--cached")
    result = subprocess.run(["git", *git_args], capture_output=True, text=True, check=False)
    if result.returncode != 0:
        raise SystemExit(result.stderr.strip() or "git diff failed")
    return result.stdout


def parse_patch(patch):
    added = set()
    deleted = set()
    renames = []
    findings = []
    status = "modified"
    current_path = None
    rename_from = None
    old_path = None
    new_line = 0
    for raw in patch.splitlines():
        if raw.startswith("diff --git "):
            status = "modified"
            current_path = None
            old_path = None
            rename_from = None
            continue
        if raw.startswith("new file mode"):
            status = "added"
            continue
        if raw.startswith("deleted file mode"):
            status = "deleted"
            continue
        if raw.startswith("rename from "):
            rename_from = unquote(raw[len("rename from "):])
            continue
        if raw.startswith("rename to "):
            renames.append((rename_from, unquote(raw[len("rename to "):])))
            continue
        if raw.startswith("@@ "):
            match = HUNK_RE.match(raw)
            if match:
                new_line = int(match.group(1))
            continue
        if raw.startswith("--- "):
            target = raw[4:].strip()
            old_path = None if target == "/dev/null" else unquote(target[2:] if target.startswith("a/") else target)
            continue
        if raw.startswith("+++ "):
            target = raw[4:].strip()
            if target == "/dev/null":
                if status == "deleted" and old_path:
                    deleted.add(old_path)
                current_path = None
                continue
            current_path = unquote(target[2:] if target.startswith("b/") else target)
            if status == "added":
                added.add(current_path)
            elif status == "deleted":
                deleted.add(current_path)
            continue
        if raw.startswith("+") and not raw.startswith("+++"):
            content = raw[1:]
            # Unity writes a trailing space after empty values in generated .meta
            # files; that is not authored whitespace and must not fail the gate.
            if content.rstrip() != content and not is_unity_generated_meta(current_path):
                findings.append({"level": "error", "path": current_path or "?", "line": new_line,
                                 "message": "trailing whitespace"})
            stripped = content.lstrip()
            if stripped.startswith("<<<<<<< ") or stripped.startswith(">>>>>>> "):
                findings.append({"level": "error", "path": current_path or "?", "line": new_line,
                                 "message": "merge conflict marker"})
            new_line += 1
        elif raw.startswith(" "):
            new_line += 1
    return {"added": added, "deleted": deleted, "renames": renames}, findings


def pair_metadata(files, asset_present=None):
    added = files["added"]
    deleted = files["deleted"]
    renames = files["renames"]
    findings = []
    asset_renames = {old: new for old, new in renames if old and not old.endswith(".meta")}
    meta_renames = {old: new for old, new in renames if old and old.endswith(".meta")}

    for path in sorted(added):
        if not path.startswith(UNITY_ASSET_PREFIX):
            continue
        if not path.endswith(".meta") and path + ".meta" not in added:
            findings.append({"level": "warn", "path": path, "line": None, "message": "new file has no .meta"})
    for path in sorted(deleted):
        if path.endswith(".meta"):
            asset = path[: -len(".meta")]
            if asset not in deleted and (asset_present is None or asset_present(asset)):
                findings.append({"level": "error", "path": path, "line": None,
                                 "message": "meta deleted but asset remains"})
        elif path.startswith(UNITY_ASSET_PREFIX) and path + ".meta" not in deleted:
            findings.append({"level": "error", "path": path, "line": None,
                             "message": "asset deleted without deleting its .meta"})

    for old, new in renames:
        if not old or old.endswith(".meta") != new.endswith(".meta"):
            findings.append({"level": "error", "path": new or old or "?", "line": None,
                             "message": "rename crosses asset/.meta boundary"})
    for old, new in asset_renames.items():
        if not old.startswith(UNITY_ASSET_PREFIX):
            continue
        expected = (old + ".meta", new + ".meta")
        if expected not in renames and old + ".meta" not in deleted and new + ".meta" not in added:
            findings.append({"level": "warn", "path": new, "line": None,
                             "message": "asset renamed without renaming its .meta"})
    for old, new in meta_renames.items():
        if old[: -len(".meta")] not in asset_renames:
            findings.append({"level": "error", "path": new, "line": None,
                             "message": "meta renamed without renaming its asset"})
    return findings


def render(findings, as_json):
    if as_json:
        print(json.dumps(findings, ensure_ascii=False, indent=2))
    else:
        for finding in findings:
            location = finding["path"] if finding["line"] is None else f"{finding['path']}:{finding['line']}"
            print(f"{finding['level'].upper()} {location}: {finding['message']}")
    errors = sum(1 for finding in findings if finding["level"] == "error")
    warnings = sum(1 for finding in findings if finding["level"] == "warn")
    if not as_json:
        print(f"check_commit: {errors} error(s), {warnings} warning(s)")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--staged", action="store_true", help="check the staged diff (default)")
    parser.add_argument("--base", help="check <base>...HEAD, e.g. a pull-request base")
    parser.add_argument("--diff", help="check a patch file instead of git")
    parser.add_argument("--strict", action="store_true", help="treat warnings as errors")
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()
    if arguments.diff and (arguments.staged or arguments.base):
        parser.error("--diff cannot be combined with --staged/--base")

    patch = load_patch(arguments)
    files, findings = parse_patch(patch)

    def asset_present(path):
        if subprocess.run(["git", "cat-file", "-e", f"HEAD:{path}"], capture_output=True).returncode == 0:
            return True
        return arguments.staged and subprocess.run(
            ["git", "cat-file", "-e", f":{path}"], capture_output=True).returncode == 0

    findings.extend(pair_metadata(files, None if arguments.diff else asset_present))
    render(findings, arguments.json)
    has_error = any(finding["level"] == "error" for finding in findings)
    has_warning = any(finding["level"] == "warn" for finding in findings)
    return 1 if has_error or (arguments.strict and has_warning) else 0


if __name__ == "__main__":
    raise SystemExit(main())
