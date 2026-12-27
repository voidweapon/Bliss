#!/usr/bin/env bash
# Check that an issue's original Acceptance criteria checkboxes are all ticked.
#
# This is a completion-time bookkeeping guard, not acceptance evidence itself.
# Run it before closing a completed issue, after syncing the checkboxes from the
# Completion gate result (see docs/agents/issue-tracker.md#completion-gate).
#
# Usage:
#   bash scripts/check-acceptance-checkboxes.sh 51
#   bash scripts/check-acceptance-checkboxes.sh 51 --repo owner/name
#   bash scripts/check-acceptance-checkboxes.sh --body-file issue.md
#
# Exit codes:
#   0  every checkbox item under ## Acceptance criteria / ## 验收标准 is [x]
#   1  at least one item is unchecked
#   2  usage, gh or checklist parsing error

set -euo pipefail

python3 - "$@" <<'PY'
import argparse
import re
import subprocess
import sys
from pathlib import Path

HEADING = re.compile(r"^##[ \t]+(?:Acceptance criteria|验收标准|Acceptance（Epic 级）|Acceptance \(Epic 级\))[ \t]*$")
NEXT_HEADING = re.compile(r"^#{1,6}[ \t]+\S")
ITEM = re.compile(r"^[ \t]*[-*][ \t]+\[([ xX])\][ \t]+(.+?)\s*$")


def read_issue_body(issue, repo):
    command = ["gh", "issue", "view", str(issue), "--json", "body"]
    if repo:
        command += ["--repo", repo]
    result = subprocess.run(command, capture_output=True, text=True)
    if result.returncode != 0:
        sys.stderr.write(result.stderr or result.stdout or "gh issue view failed\n")
        raise SystemExit(2)
    import json

    return json.loads(result.stdout).get("body", "")


def acceptance_items(body):
    lines = body.splitlines()
    heading_at = next((i for i, line in enumerate(lines) if HEADING.match(line)), None)
    if heading_at is None:
        return None, []

    block = []
    for line in lines[heading_at + 1:]:
        if NEXT_HEADING.match(line):
            break
        block.append(line)

    items = []
    for offset, line in enumerate(block, start=heading_at + 2):
        match = ITEM.match(line)
        if match:
            items.append((offset, match.group(1).lower() == "x", match.group(2)))
    return heading_at + 1, items


def main():
    parser = argparse.ArgumentParser(
        description="Verify that an issue's Acceptance criteria checkboxes are all checked."
    )
    parser.add_argument("issue", nargs="?", type=int, help="GitHub issue number")
    parser.add_argument("--repo", help="owner/name; default follows gh")
    parser.add_argument("--body-file", help="read an issue body from a local file instead of gh")
    args = parser.parse_args()

    if (args.issue is None) == (args.body_file is None):
        parser.error("provide exactly one of an issue number or --body-file")

    if args.body_file:
        body = Path(args.body_file).read_text(encoding="utf-8")
        target = args.body_file
    else:
        body = read_issue_body(args.issue, args.repo)
        target = f"Issue #{args.issue}"

    heading_at, items = acceptance_items(body)
    if heading_at is None:
        print(f"{target}: no '## Acceptance criteria' / '## 验收标准' section found")
        return 2
    if not items:
        print(f"{target}: no checkbox items found under Acceptance criteria (heading line {heading_at})")
        return 2

    unchecked = [(line, text) for line, checked, text in items if not checked]
    checked_count = len(items) - len(unchecked)
    print(f"{target}: {checked_count}/{len(items)} acceptance criteria checked")
    for line, text in unchecked:
        print(f"  line {line}: [ ] {text}")
    if unchecked:
        print("Sync the issue body checkboxes from the Completion gate result before closing.")
        print("See docs/agents/issue-tracker.md#completion-gate.")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
PY
