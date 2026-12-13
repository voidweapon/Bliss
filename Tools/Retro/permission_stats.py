#!/usr/bin/env python3
"""Summarize Copilot CLI permission events into prompted vs auto-approved surfaces.

Copilot's default `manual` permission mode auto-approves read-only requests, so a
raw count of `permission.requested` events overstates human prompts. This tool
separates auto-approved reads from prompted writes/shells and reports duplicate
prompts for the same turn and target. It only reads `events.jsonl` files.
"""

import argparse
import json
import sys
from collections import Counter
from pathlib import Path

AUTO_APPROVED_KINDS = {"read"}


def discover(paths):
    files = []
    for raw in paths:
        path = Path(raw).expanduser()
        if path.is_file():
            files.append(path)
            continue
        direct = path / "events.jsonl"
        if direct.is_file():
            files.append(direct)
            continue
        files.extend(sorted(path.glob("*/events.jsonl")))
    return files


def target_of(request):
    kind = request.get("kind")
    if kind == "shell":
        return (request.get("fullCommandText") or "").strip()
    if kind in ("read", "write"):
        return (request.get("path") or "").strip()
    return (request.get("path") or request.get("intention") or "").strip()


def analyze(events_path):
    requests = {}
    turn_by_call = {}
    results = Counter()
    for line in events_path.open(encoding="utf-8", errors="replace"):
        line = line.strip()
        if not line:
            continue
        try:
            event = json.loads(line)
        except json.JSONDecodeError:
            continue
        data = event.get("data") or {}
        event_type = event.get("type")
        if event_type == "tool.execution_start":
            call_id = data.get("toolCallId")
            turn = data.get("turnId")
            if call_id and turn is not None:
                turn_by_call[call_id] = turn
        elif event_type == "permission.requested":
            request = data.get("permissionRequest") or {}
            request_id = data.get("requestId")
            if not request_id:
                continue
            kind = request.get("kind") or "other"
            requests[request_id] = {
                "kind": kind,
                "call": request.get("toolCallId"),
                "target": target_of(request),
            }
        elif event_type == "permission.completed":
            request_id = data.get("requestId")
            outcome = (data.get("result") or {}).get("kind") or "unknown"
            results[request_id] = outcome

    kinds = Counter()
    prompted = 0
    auto = 0
    denied = 0
    seen = Counter()
    duplicates = 0
    duplicate_by_kind = Counter()
    for request_id, request in requests.items():
        kind = request["kind"]
        kinds[kind] += 1
        outcome = results.get(request_id, "unknown")
        if outcome == "denied":
            denied += 1
        if kind in AUTO_APPROVED_KINDS:
            auto += 1
            continue
        prompted += 1
        turn = turn_by_call.get(request["call"]) if request["call"] else None
        key = (turn, kind, request["target"])
        seen[key] += 1
        if seen[key] > 1:
            duplicates += 1
            duplicate_by_kind[kind] += 1

    session = events_path.parent.name
    return {
        "session": session,
        "events": len(requests),
        "auto_approved": auto,
        "prompted": prompted,
        "denied": denied,
        "kinds": dict(kinds),
        "duplicates": duplicates,
        "duplicate_kinds": dict(duplicate_by_kind),
    }


def render(rows):
    columns = ["session", "events", "read(auto)", "prompted", "write", "shell", "other", "dups", "denied"]
    widths = [36, 7, 10, 8, 6, 6, 6, 6, 6]
    header = "  ".join(name.ljust(width) for name, width in zip(columns, widths))
    lines = [header, "-" * len(header)]
    for row in rows:
        kinds = row["kinds"]
        other = sum(value for key, value in kinds.items() if key not in {"read", "write", "shell"})
        values = [
            row["session"],
            row["events"],
            row["auto_approved"],
            row["prompted"],
            kinds.get("write", 0),
            kinds.get("shell", 0),
            other,
            row["duplicates"],
            row["denied"],
        ]
        lines.append("  ".join(str(value).ljust(width) for value, width in zip(values, widths)))
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="+", help="events.jsonl, a session directory, or a session-state directory")
    parser.add_argument("--json", action="store_true", help="emit JSON instead of a table")
    arguments = parser.parse_args()
    files = discover(arguments.paths)
    if not files:
        print("permission_stats: no events.jsonl found", file=sys.stderr)
        return 1
    rows = [analyze(path) for path in files]
    if arguments.json:
        print(json.dumps(rows, ensure_ascii=False, indent=2))
        return 0
    print(render(rows))
    print()
    print("prompted = write + shell + other; read is auto-approved by Copilot's manual mode.")
    print("dups = repeated (turn, kind, target) prompts after the first.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
