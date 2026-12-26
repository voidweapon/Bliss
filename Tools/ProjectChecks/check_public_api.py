#!/usr/bin/env python3
"""Guard public API removals and signature changes in a diff.

Protected scope: Unity/Assets/Scripts/Core/** (not hot-updatable). Elsewhere the
finding is a warning. A removal is ignored when the same declaration appears in
the added lines (a move) or matches a non-expired allowlist entry.
"""

import argparse
import json
import re
import subprocess
import sys
from datetime import date
from pathlib import Path

HUNK_RE = re.compile(r"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@")
PUBLIC_RE = re.compile(r"^\s*public\b")
OVERRIDE_RE = re.compile(r"\boverride\b")
GENERATED_HINTS = ("obj/", "bin/", ".g.cs", ".designer.cs", "generated/configs/")
PROTECTED_PREFIX = "Unity/Assets/Scripts/Core/"
DEFAULT_ALLOWLIST = ".github/api-breaking-allowlist.txt"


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


def name_of(line):
    for pattern in (
        r"\b(?:class|struct|interface|enum|record)\s+(\w+)",
        r"\b(\w+)\s*\(",
        r"\b(\w+)\s*(?:[;={]|$)",
    ):
        match = re.search(pattern, line)
        if match:
            return match.group(1)
    return None


def normalize(line):
    return " ".join(line.split()).rstrip(";")


def is_generated(path):
    lowered = path.lower()
    return any(hint in lowered for hint in GENERATED_HINTS) or not path.endswith(".cs")


def parse_patch(patch):
    removed = []
    added = []
    current = None
    old_line = 0
    new_line = 0
    for raw in patch.splitlines():
        if raw.startswith("diff --git "):
            current = None
            continue
        if raw.startswith("+++ "):
            target = raw[4:].strip()
            current = None if target == "/dev/null" else unquote(target[2:] if target.startswith("b/") else target)
            continue
        if raw.startswith("@@ "):
            match = HUNK_RE.match(raw)
            if match:
                old_line = int(match.group(1))
                new_line = int(match.group(2))
            continue
        if current is None:
            continue
        if raw.startswith("-") and not raw.startswith("---"):
            text = raw[1:]
            stripped = text.strip()
            if stripped.startswith("public") and not OVERRIDE_RE.search(stripped) and not is_generated(current):
                removed.append({"path": current, "line": old_line, "text": normalize(text), "name": name_of(stripped)})
            old_line += 1
        elif raw.startswith("+") and not raw.startswith("+++"):
            text = raw[1:]
            stripped = text.strip()
            if stripped.startswith("public") and not OVERRIDE_RE.search(stripped) and not is_generated(current):
                added.append({"path": current, "line": new_line, "text": normalize(text), "name": name_of(stripped)})
            new_line += 1
        elif raw.startswith(" "):
            old_line += 1
            new_line += 1
    return removed, added


def load_allowlist(path):
    entries = []
    source = Path(path)
    if not source.is_file():
        return entries
    for line in source.read_text(encoding="utf-8", errors="replace").splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        parts = [part.strip() for part in line.split("|")]
        if len(parts) < 3:
            continue
        entries.append({"signature": parts[0], "issue": parts[1], "expiry": parts[2]})
    return entries


def allowed(removed_text, entries):
    for entry in entries:
        signature = normalize(entry["signature"])
        if not signature:
            continue
        if signature in removed_text or removed_text in signature:
            try:
                expired = date.fromisoformat(entry["expiry"]) < date.today()
            except ValueError:
                expired = True
            if not expired:
                return True, None
            return False, f"allowlist entry expired ({entry['expiry']}) for {entry['signature']}"
    return False, None


def check(removed, added, entries):
    added_texts = {item["text"] for item in added}
    findings = []
    for item in removed:
        if item["text"] in added_texts:
            continue
        allowed_now, expired_reason = allowed(item["text"], entries)
        if allowed_now:
            continue
        path = item["path"]
        protected = path.startswith(PROTECTED_PREFIX)
        level = "error" if protected else "warn"
        changed = next(
            (other for other in added if other["path"] == path and other["name"] == item["name"] and other["text"] != item["text"]),
            None,
        )
        if expired_reason:
            message = expired_reason
        elif changed is not None:
            message = f"changed public signature: {item['text']} -> {changed['text']}"
        else:
            message = f"removed public API: {item['text']}"
        findings.append({"level": level, "path": path, "line": item["line"], "message": message})
    return findings


def render(findings, as_json):
    if as_json:
        print(json.dumps(findings, ensure_ascii=False, indent=2))
    else:
        for finding in findings:
            print(f"{finding['level'].upper()} {finding['path']}:{finding['line']}: {finding['message']}")
    if not as_json:
        errors = sum(1 for finding in findings if finding["level"] == "error")
        print(f"check_public_api: {errors} breaking change(s), {len(findings) - errors} warning(s)")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--staged", action="store_true", help="check the staged diff (default)")
    parser.add_argument("--base", help="check <base>...HEAD")
    parser.add_argument("--diff", help="check a patch file instead of git")
    parser.add_argument("--allowlist", default=DEFAULT_ALLOWLIST, help="allowlist file")
    parser.add_argument("--warn-only", action="store_true", help="exit 0 even for breaking changes")
    parser.add_argument("--strict", action="store_true", help="promote warnings to errors")
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()
    if arguments.diff and (arguments.staged or arguments.base):
        parser.error("--diff cannot be combined with --staged/--base")

    patch = load_patch(arguments)
    removed, added = parse_patch(patch)
    entries = load_allowlist(arguments.allowlist)
    findings = check(removed, added, entries)
    if arguments.strict:
        for finding in findings:
            finding["level"] = "error"
    render(findings, arguments.json)
    has_error = any(finding["level"] == "error" for finding in findings)
    return 0 if arguments.warn_only or not has_error else 1


if __name__ == "__main__":
    raise SystemExit(main())
