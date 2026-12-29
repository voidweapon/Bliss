#!/usr/bin/env python3
"""Record review events, enforce review stop gates, and render a task-level review summary."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


LOG_FILE = "review-log.json"
SUMMARY_FILE = "review-summary.md"
LOG_VERSION = 1
AXIS_CODES = {"Standards": "S", "Spec": "P"}
RULINGS = {"valid", "duplicate", "not-an-issue", "deferred"}
STATES = {"open", "fixed", "accepted", "deferred"}
KINDS = {"substantive", "suggestion"}
ORIGINS = {"reviewer", "implementer-probe"}
ARTIFACTS_DIRECTORY = Path("LocalArtifacts") / "code-review"


class ReviewLogError(Exception):
    """A review event cannot be safely recorded."""


def now():
    return datetime.now(timezone.utc)


def iso_time(value=None):
    return (value or now()).isoformat(timespec="milliseconds")


def parse_time(value):
    parsed = datetime.fromisoformat(value)
    if parsed.tzinfo is None:
        raise ReviewLogError(f"Timestamp has no timezone: {value}")
    return parsed


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def default_directory():
    repository = Path.cwd().resolve()
    try:
        result = subprocess.run(
            ["git", "rev-parse", "--show-toplevel"],
            cwd=repository,
            capture_output=True,
            check=False,
        )
    except OSError:
        return repository / ARTIFACTS_DIRECTORY
    if result.returncode == 0:
        repository = Path(os.fsdecode(result.stdout.strip())).resolve()
    return repository / ARTIFACTS_DIRECTORY


def session_paths(directory):
    root = Path(directory).expanduser().resolve()
    return root, root / LOG_FILE, root / SUMMARY_FILE


def load_session(directory):
    root, log_path, _ = session_paths(directory)
    try:
        session = json.loads(log_path.read_text(encoding="utf-8"))
    except FileNotFoundError as error:
        raise ReviewLogError(f"No review log found in {root}; run init first.") from error
    except (OSError, json.JSONDecodeError) as error:
        raise ReviewLogError(f"Could not read review log: {error}") from error
    if not isinstance(session, dict) or session.get("version") != LOG_VERSION:
        raise ReviewLogError("Unsupported or invalid review log.")
    if not isinstance(session.get("rounds"), list) or not isinstance(session.get("findings"), dict):
        raise ReviewLogError("Review log is missing rounds or findings.")
    return root, session


def review_yield_rows(session):
    completed = [review for review in session["rounds"] if review["status"] == "completed"]
    first_round_by_finding = {}
    for review in session["rounds"]:
        for occurrence in review["occurrences"]:
            first_round_by_finding.setdefault(occurrence["finding_id"], review["id"])
    yield_rows = []
    for review in completed:
        new_count = duplicate_count_round = probe_count = known_count = 0
        new_finding_ids = []
        for occurrence in review["occurrences"]:
            origin = occurrence.get("origin", "reviewer")
            if origin == "implementer-probe":
                probe_count += 1
            elif occurrence["ruling"] == "duplicate":
                duplicate_count_round += 1
            elif (
                first_round_by_finding.get(occurrence["finding_id"]) == review["id"]
                and occurrence["ruling"] == "valid"
                and occurrence["kind"] == "substantive"
            ):
                new_count += 1
                new_finding_ids.append(occurrence["finding_id"])
            else:
                known_count += 1
        yield_rows.append(
            {
                "review": review,
                "new": new_count,
                "duplicate": duplicate_count_round,
                "probe": probe_count,
                "known": known_count,
                "new_finding_ids": new_finding_ids,
            }
        )
    return yield_rows


def stop_gate_triggers(session):
    """Return stop-gate violations that have not been acknowledged by a user decision."""
    rows = review_yield_rows(session)
    acknowledged_through = 0
    for acknowledgement in session.get("stop_gate_acknowledgements", []):
        acknowledged_through = max(
            acknowledged_through,
            int(acknowledgement.get("through_round_number", 0)),
        )
    eligible = [
        row
        for row in rows
        if int(row["review"]["id"][1:]) > acknowledged_through
    ]
    triggers = []

    full_rows = [row for row in rows if row["review"]["mode"] == "full"]
    for ordinal, row in enumerate(full_rows, start=1):
        if ordinal >= 3 and row["new"] > 0 and row in eligible:
            triggers.append(
                {
                    "code": "design-convergence-third-full",
                    "rounds": [row["review"]["id"]],
                    "new": row["new"],
                    "message": (
                        "a completed full review at or after the third full review "
                        "confirmed new valid substantive findings"
                    ),
                }
            )

    for previous, current in zip(eligible, eligible[1:]):
        if previous["new"] == 0 or current["new"] == 0:
            continue
        previous_categories = {
            session["findings"].get(finding_id, {}).get("category", "").strip().casefold()
            for finding_id in previous["new_finding_ids"]
        }
        current_categories = {
            session["findings"].get(finding_id, {}).get("category", "").strip().casefold()
            for finding_id in current["new_finding_ids"]
        }
        common = sorted(category for category in previous_categories & current_categories if category)
        if common:
            triggers.append(
                {
                    "code": "design-convergence-same-category",
                    "rounds": [previous["review"]["id"], current["review"]["id"]],
                    "category": common[0],
                    "message": (
                        "two consecutive completed reviews both confirmed new valid "
                        "substantive findings in the same category"
                    ),
                }
            )

    for previous, current in zip(eligible, eligible[1:]):
        if previous["new"] == 0 and current["new"] == 0:
            triggers.append(
                {
                    "code": "marginal-yield",
                    "rounds": [previous["review"]["id"], current["review"]["id"]],
                    "message": (
                        "two consecutive completed reviews confirmed no new valid "
                        "substantive findings"
                    ),
                }
            )
    return triggers


def render_stop_gate(session):
    triggers = stop_gate_triggers(session)
    if not triggers:
        return ["- Status: clear"]
    lines = ["- Status: **BLOCKED** — do not start another review round."]
    for trigger in triggers:
        category = f", category `{trigger['category']}`" if trigger.get("category") else ""
        lines.append(
            f"- `{trigger['code']}` ({', '.join(trigger['rounds'])}{category}): "
            f"{trigger['message']}."
        )
    lines.append(
        "- Complete the design convergence checkpoint and obtain an explicit user "
        "decision before continuing."
    )
    return lines


def render_summary(session):
    lines = [
        "# Code review record",
        "",
        "Generated from `review-log.json`; edit the structured log through `review_log.py`.",
        f"- Session started: `{session['created_at']}`",
        "",
        "## Statistics",
        "",
    ]

    completed = [review for review in session["rounds"] if review["status"] == "completed"]
    mode_counts = {
        mode: sum(1 for review in completed if review["mode"] == mode)
        for mode in ("full", "incremental")
    }
    occurrences = [
        occurrence
        for review in session["rounds"]
        for occurrence in review["occurrences"]
    ]
    duplicate_count = sum(1 for item in occurrences if item["ruling"] == "duplicate")
    ratio = (
        f"{duplicate_count}/{len(occurrences)} ({duplicate_count / len(occurrences):.2%})"
        if occurrences
        else "N/A (0/0)"
    )
    timed = [review for review in completed if review.get("net_seconds") is not None]
    total_seconds = sum(review["net_seconds"] for review in timed)
    substantive = [
        finding
        for finding in session["findings"].values()
        if finding["kind"] == "substantive" and finding["ruling"] == "valid"
    ]
    state_counts = {
        state: sum(1 for finding in substantive if finding["state"] == state)
        for state in ("fixed", "accepted", "deferred", "open")
    }
    yield_rows = review_yield_rows(session)
    trailing_zero = (
        len(yield_rows) >= 2
        and yield_rows[-1]["new"] == 0
        and yield_rows[-2]["new"] == 0
    )
    open_ids = sorted(
        finding_id
        for finding_id, finding in session["findings"].items()
        if finding["kind"] == "substantive"
        and finding["ruling"] == "valid"
        and finding["state"] == "open"
    )

    lines.extend(
        [
            f"- Completed reviews: {len(completed)} (full {mode_counts['full']}, incremental {mode_counts['incremental']})",
            f"- Raw finding occurrences: {len(occurrences)}",
            f"- Duplicate occurrences: {ratio}",
            f"- Measured review time: {total_seconds:.3f} seconds across {len(timed)} timed completed round(s)",
            f"- Unique valid substantive findings: {len(substantive)} "
            f"(fixed {state_counts['fixed']}, accepted {state_counts['accepted']}, "
            f"deferred {state_counts['deferred']}, open {state_counts['open']})",
            "",
            "Interrupted rounds and legacy records without event timestamps are excluded from measured time; no durations are inferred.",
            "",
            "## Stop gate",
            "",
            *render_stop_gate(session),
            "",
            "## 边际收益",
            "",
            "| Round | Mode | 新增实质 | 重复 | 探针 | 已知 | 建议 |",
            "|---|---|---:|---:|---:|---:|---|",
            "\n".join(
                f"| {row['review']['id']} | {row['review']['mode']} | {row['new']} | "
                f"{row['duplicate']} | {row['probe']} | {row['known']} | "
                f"{'建议停止' if trailing_zero and row is yield_rows[-1] else '继续'} |"
                for row in yield_rows
            ),
            "",
            (
                "连续两轮无新增实质：建议停止派发新审查轮，先处理 open 清单。"
                + (f" Open: {', '.join(open_ids)}。" if open_ids else "")
                if trailing_zero
                else "连续两轮无新增实质：未触发。"
            ),
            "",
            "## Review rounds",
            "",
            "| Round | Mode | Status | Started | Completed | Excluded pause (s) | Net time (s) | Snapshot |",
            "|---|---|---|---|---|---:|---:|---|",
        ]
    )
    for review in session["rounds"]:
        completed_at = review.get("completed_at") or "N/A"
        excluded = (
            f"{review['excluded_pause_seconds']:.3f}"
            if review.get("excluded_pause_seconds") is not None
            else "N/A"
        )
        net = f"{review['net_seconds']:.3f}" if review.get("net_seconds") is not None else "N/A"
        snapshot_hash = review.get("snapshot", {}).get("patch_sha256", "N/A")
        lines.append(
            f"| {review['id']} | {review['mode']} | {review['status']} | "
            f"{review['started_at']} | {completed_at} | {excluded} | {net} | "
            f"`{snapshot_hash[:12]}` |"
        )
        snapshot = review.get("snapshot", {})
        if snapshot:
            scope = ", ".join(f"`{path}`" for path in snapshot.get("scope", []))
            lines.append(
                f"\nSnapshot for {review['id']}: `{snapshot.get('path', 'N/A')}`, "
                f"base `{snapshot.get('base_commit', 'N/A')}`, "
                f"HEAD `{snapshot.get('captured_head', 'N/A')}`, scope {scope or 'N/A'}."
            )
        if review.get("prior_reviewed_snapshot"):
            lines.append(f"\nPrior reviewed snapshot for {review['id']}: `{review['prior_reviewed_snapshot']}`.")
        if review.get("scope"):
            lines.append(f"\nReview scope for {review['id']}: {escape_cell(review['scope'])}.")
        if review.get("interruption_reason"):
            lines.append(f"\nInterruption for {review['id']}: {review['interruption_reason']}")

        if review["pauses"]:
            lines.extend(
                [
                    "",
                    f"Pauses in {review['id']}:",
                    "",
                    "| Started | Resumed | Reason | Seconds |",
                    "|---|---|---|---:|",
                ]
            )
            for pause in review["pauses"]:
                seconds = pause.get("seconds")
                resumed = pause.get("resumed_at") or "N/A"
                duration = f"{seconds:.3f}" if seconds is not None else "N/A"
                lines.append(
                    f"| {pause['started_at']} | {resumed} | "
                    f"{escape_cell(pause['reason'])} | {duration} |"
                )

        if review["reports"]:
            lines.extend(
                [
                    "",
                    f"Reports for {review['id']}:",
                    "",
                    "| Report | Axis | Reviewer | Received | Declared items | Raw report | SHA-256 |",
                    "|---|---|---|---|---:|---|---|",
                ]
            )
            for report in review["reports"]:
                lines.append(
                    f"| {report['id']} | {report['axis']} | {escape_cell(report['reviewer'])} | "
                    f"{report['received_at']} | {report['finding_count']} | "
                    f"`{report['path']}` | `{report['sha256']}` |"
                )
        if review["occurrences"]:
            lines.extend(
                [
                    "",
                    f"Raw finding occurrences for {review['id']}:",
                    "",
                    "| Occurrence | Finding ID | Axis | Report | Ruling | Kind | Item |",
                    "|---|---|---|---|---|---|---|",
                ]
            )
            for occurrence in review["occurrences"]:
                lines.append(
                    f"| {occurrence['id']} | {occurrence['finding_id']} | {occurrence['axis']} | "
                    f"{occurrence['report_id']} | {occurrence['ruling']} | {occurrence['kind']} | "
                    f"{escape_cell(occurrence['item'])} |"
                )
    lines.extend(
        [
            "",
            "## Stable findings",
            "",
            "| Finding ID | Kind | Ruling | State | Description | Evidence |",
            "|---|---|---|---|---|---|",
        ]
    )
    for finding_id, finding in session["findings"].items():
        lines.append(
            f"| {finding_id} | {finding['kind']} | {finding['ruling']} | {finding['state']} | "
            f"{escape_cell(finding['description'])} | {escape_cell(finding.get('evidence', ''))} |"
        )
    return "\n".join(lines) + "\n"


def escape_cell(value):
    return str(value).replace("|", "\\|").replace("\n", " ").strip()


def save_session(root, session):
    _, log_path, summary_path = session_paths(root)
    root.mkdir(parents=True, exist_ok=True)
    write_atomic(log_path, json.dumps(session, indent=2, ensure_ascii=False) + "\n")
    write_atomic(summary_path, render_summary(session))


def write_atomic(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary_path = None
    try:
        with tempfile.NamedTemporaryFile(
            mode="w",
            encoding="utf-8",
            dir=path.parent,
            prefix=f".{path.name}.",
            delete=False,
        ) as temporary:
            temporary.write(text)
            temporary_path = Path(temporary.name)
        os.replace(temporary_path, path)
    except OSError as error:
        if temporary_path is not None:
            temporary_path.unlink(missing_ok=True)
        raise ReviewLogError(f"Could not write {path}: {error}") from error


def init(arguments):
    root, log_path, summary_path = session_paths(arguments.directory)
    if log_path.exists() or summary_path.exists():
        raise ReviewLogError(f"Review log already exists in {root}.")
    root.mkdir(parents=True, exist_ok=True)
    session = {
        "version": LOG_VERSION,
        "created_at": iso_time(),
        "rounds": [],
        "findings": {},
        "next_finding": 1,
        "stop_gate_acknowledgements": [],
    }
    save_session(root, session)
    print(f"Review log initialized: {root / LOG_FILE}")


def active_round(session, round_id):
    for review in session["rounds"]:
        if review["id"] == round_id:
            if review["status"] != "active":
                raise ReviewLogError(f"Round {round_id} is not active.")
            return review
    raise ReviewLogError(f"Unknown round: {round_id}")


def ensure_not_paused(review):
    if review["pauses"] and review["pauses"][-1].get("resumed_at") is None:
        raise ReviewLogError(f"Round {review['id']} is paused.")


def start_round(arguments):
    root, session = load_session(arguments.directory)
    if any(review["status"] == "active" for review in session["rounds"]):
        raise ReviewLogError("Finish or interrupt the active round before starting another.")
    triggers = stop_gate_triggers(session)
    user_decision = (arguments.stop_gate_user_decision or "").strip()
    if triggers:
        if not user_decision:
            details = "; ".join(
                f"{trigger['code']}: {', '.join(trigger['rounds'])}"
                + (f" [category {trigger['category']}]" if trigger.get("category") else "")
                for trigger in triggers
            )
            raise ReviewLogError(
                f"Review stop gate is active ({details}). Complete the design convergence "
                "checkpoint and obtain an explicit user decision before starting another "
                "round. If the user has explicitly decided to continue, rerun start-round "
                "with --stop-gate-user-decision '<their decision or approval reference>'."
            )
        session.setdefault("stop_gate_acknowledgements", []).append(
            {
                "recorded_at": iso_time(),
                "through_round": session["rounds"][-1]["id"] if session["rounds"] else None,
                "through_round_number": len(session["rounds"]),
                "user_decision": user_decision,
                "triggers": triggers,
            }
        )
    elif user_decision:
        raise ReviewLogError(
            "No review stop gate is active; omit --stop-gate-user-decision."
        )
    round_number = len(session["rounds"]) + 1
    snapshot = {}
    if arguments.snapshot:
        snapshot_path = Path(arguments.snapshot).expanduser().resolve()
        try:
            manifest = json.loads((snapshot_path / "manifest.json").read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError) as error:
            raise ReviewLogError(f"Could not read snapshot manifest: {error}") from error
        snapshot = {
            "path": os.path.relpath(snapshot_path, root),
            "patch_sha256": manifest["patch"]["sha256"],
            "base_commit": manifest["base_commit"],
            "captured_head": manifest["captured_head"],
            "scope": manifest["tracked_paths"] + manifest["untracked_paths"],
        }
    review = {
        "id": f"R{round_number}",
        "mode": arguments.mode,
        "status": "active",
        "started_at": iso_time(),
        "completed_at": None,
        "interrupted_at": None,
        "interruption_reason": None,
        "excluded_pause_seconds": None,
        "net_seconds": None,
        "snapshot": snapshot,
        "prior_reviewed_snapshot": arguments.prior_snapshot,
        "scope": arguments.scope,
        "required_axes": list(AXIS_CODES),
        "pauses": [],
        "reports": [],
        "occurrences": [],
    }
    session["rounds"].append(review)
    save_session(root, session)
    print(f"Started {review['id']} ({review['mode']}) at {review['started_at']}")


def pause_round(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    received_axes = {report["axis"] for report in review["reports"]}
    if set(review["required_axes"]).issubset(received_axes):
        raise ReviewLogError("All required axis reports have already been received.")
    if review["pauses"] and review["pauses"][-1].get("resumed_at") is None:
        raise ReviewLogError(f"Round {review['id']} is already paused.")
    review["pauses"].append(
        {"started_at": iso_time(), "resumed_at": None, "reason": arguments.reason, "seconds": None}
    )
    save_session(root, session)
    print(f"Paused {review['id']}")


def resume_round(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    if not review["pauses"] or review["pauses"][-1].get("resumed_at") is not None:
        raise ReviewLogError(f"Round {review['id']} is not paused.")
    pause = review["pauses"][-1]
    resumed_at = iso_time()
    pause_seconds = (parse_time(resumed_at) - parse_time(pause["started_at"])).total_seconds()
    if pause_seconds < 0:
        raise ReviewLogError("System clock moved backwards during the pause; preserve duration as N/A.")
    pause["resumed_at"] = resumed_at
    pause["seconds"] = round(pause_seconds, 3)
    save_session(root, session)
    print(f"Resumed {review['id']}; pause {pause['seconds']:.3f} seconds")


def add_report(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    ensure_not_paused(review)
    if arguments.finding_count < 0:
        raise ReviewLogError("Declared finding count cannot be negative.")
    source = Path(arguments.file).expanduser().resolve()
    if not source.is_file():
        raise ReviewLogError(f"Raw report is not a file: {source}")
    data = source.read_bytes()
    axis_code = AXIS_CODES[arguments.axis]
    report_number = 1 + sum(1 for report in review["reports"] if report["axis"] == arguments.axis)
    report_id = f"{review['id']}-{axis_code}R{report_number}"
    suffix = source.suffix if source.suffix and len(source.suffix) <= 12 else ".txt"
    relative_path = Path("raw-reports") / f"{report_id}{suffix}"
    destination = root / relative_path
    if destination.exists():
        raise ReviewLogError(f"Raw report destination already exists: {destination}")
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, destination)
    report = {
        "id": report_id,
        "axis": arguments.axis,
        "reviewer": arguments.reviewer,
        "received_at": iso_time(),
        "finding_count": arguments.finding_count,
        "path": relative_path.as_posix(),
        "sha256": sha256(data),
    }
    review["reports"].append(report)
    save_session(root, session)
    print(f"Recorded {report_id}: {relative_path.as_posix()} ({report['sha256']})")


def set_report_count(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    ensure_not_paused(review)
    report = next((item for item in review["reports"] if item["id"] == arguments.report), None)
    if report is None:
        raise ReviewLogError(f"Unknown report {arguments.report} in {review['id']}.")
    if arguments.finding_count < 0:
        raise ReviewLogError("Declared finding count cannot be negative.")
    recorded = sum(1 for item in review["occurrences"] if item["report_id"] == report["id"])
    if arguments.finding_count < recorded:
        raise ReviewLogError(
            f"Cannot declare {arguments.finding_count} findings; {recorded} occurrences are already recorded."
        )
    report["finding_count"] = arguments.finding_count
    save_session(root, session)
    print(f"Updated {report['id']} declared finding count to {arguments.finding_count}")


def add_occurrence(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    ensure_not_paused(review)
    report = next((item for item in review["reports"] if item["id"] == arguments.report), None)
    if report is None:
        raise ReviewLogError(f"Unknown report {arguments.report} in {review['id']}.")
    if sum(1 for item in review["occurrences"] if item["report_id"] == report["id"]) >= report["finding_count"]:
        raise ReviewLogError(f"All declared findings for {report['id']} have been recorded.")

    origin = getattr(arguments, "origin", "reviewer")
    existing_id = arguments.finding_id
    if existing_id and existing_id not in session["findings"]:
        raise ReviewLogError(f"Unknown stable finding ID: {existing_id}")
    if arguments.ruling == "duplicate" and not existing_id:
        raise ReviewLogError("A duplicate occurrence must reference an existing --finding-id.")
    if existing_id and arguments.ruling != "duplicate":
        raise ReviewLogError("A recurring finding must be linked with the duplicate ruling.")
    if not existing_id:
        existing_id = f"F-{session['next_finding']:03d}"
        session["next_finding"] += 1
        session["findings"][existing_id] = {
            "kind": arguments.kind,
            "ruling": arguments.ruling,
            "state": (
                "open"
                if arguments.ruling == "valid"
                else "deferred"
                if arguments.ruling == "deferred"
                else "accepted"
            ),
            "description": arguments.item,
            "evidence": arguments.evidence or "",
            "origin": origin,
            "category": getattr(arguments, "category", "").strip(),
        }
    occurrence_number = 1 + sum(
        1 for item in review["occurrences"] if item["axis"] == report["axis"]
    )
    occurrence = {
        "id": f"{review['id']}-{AXIS_CODES[report['axis']]}-{occurrence_number:03d}",
        "reported_at": report["received_at"],
        "axis": report["axis"],
        "report_id": report["id"],
        "item": arguments.item,
        "finding_id": existing_id,
        "ruling": arguments.ruling,
        "kind": arguments.kind if not arguments.finding_id else session["findings"][existing_id]["kind"],
        "origin": origin,
    }
    review["occurrences"].append(occurrence)
    save_session(root, session)
    print(f"Recorded {occurrence['id']} -> {existing_id}")


def record_discovery(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    ensure_not_paused(review)
    finding_id = f"F-{session['next_finding']:03d}"
    session["next_finding"] += 1
    origin = getattr(arguments, "origin", "reviewer")
    session["findings"][finding_id] = {
        "kind": arguments.kind,
        "ruling": "valid",
        "state": "open",
        "description": arguments.description,
        "evidence": arguments.evidence,
        "origin": origin,
        "discovered_at": iso_time(),
        "discovered_during": review["id"],
    }
    save_session(root, session)
    print(f"Recorded implementation discovery {finding_id}")


def set_finding_state(arguments):
    root, session = load_session(arguments.directory)
    finding = session["findings"].get(arguments.finding_id)
    if finding is None:
        raise ReviewLogError(f"Unknown stable finding ID: {arguments.finding_id}")
    finding["state"] = arguments.state
    if arguments.evidence:
        finding["evidence"] = arguments.evidence
    save_session(root, session)
    print(f"Updated {arguments.finding_id}: {arguments.state}")


def finish_round(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    if review["pauses"] and review["pauses"][-1].get("resumed_at") is None:
        raise ReviewLogError(f"Round {review['id']} is paused; resume or interrupt it before completion.")
    report_axes = {report["axis"] for report in review["reports"]}
    missing_axes = set(review["required_axes"]) - report_axes
    if missing_axes:
        raise ReviewLogError(f"Missing required axis reports: {', '.join(sorted(missing_axes))}")
    for report in review["reports"]:
        actual = sum(1 for item in review["occurrences"] if item["report_id"] == report["id"])
        if actual != report["finding_count"]:
            raise ReviewLogError(
                f"{report['id']} declared {report['finding_count']} findings but {actual} occurrences were recorded."
            )
    if not review["reports"]:
        raise ReviewLogError("Cannot complete a round without any timestamped axis report.")
    review["completed_at"] = max(
        (report["received_at"] for report in review["reports"]),
        key=parse_time,
    )
    review["status"] = "completed"
    elapsed = (parse_time(review["completed_at"]) - parse_time(review["started_at"])).total_seconds()
    excluded = sum(pause["seconds"] for pause in review["pauses"])
    if elapsed < excluded:
        raise ReviewLogError(
            "Recorded pause time exceeds the review window; interrupt the round and preserve duration as N/A."
        )
    review["excluded_pause_seconds"] = round(excluded, 3)
    review["net_seconds"] = round(elapsed - excluded, 3)
    save_session(root, session)
    print(f"Completed {review['id']}: {review['net_seconds']:.3f} net seconds")


def interrupt_round(arguments):
    root, session = load_session(arguments.directory)
    review = active_round(session, arguments.round)
    review["status"] = "interrupted"
    review["interrupted_at"] = iso_time()
    review["interruption_reason"] = arguments.reason
    review["completed_at"] = None
    review["excluded_pause_seconds"] = None
    review["net_seconds"] = None
    save_session(root, session)
    print(f"Interrupted {review['id']}; duration remains N/A")


def render_command(arguments):
    root, session = load_session(arguments.directory)
    _, _, summary_path = session_paths(root)
    write_atomic(summary_path, render_summary(session))
    print(f"Rendered summary: {summary_path}")


def verify_command(arguments):
    root, session = load_session(arguments.directory)
    errors = []
    round_ids = set()
    occurrence_ids = set()
    for review in session["rounds"]:
        if review["id"] in round_ids:
            errors.append(f"Duplicate round ID: {review['id']}")
        round_ids.add(review["id"])
        report_by_id = {report["id"]: report for report in review["reports"]}
        for report in review["reports"]:
            relative_path = Path(report["path"])
            if relative_path.is_absolute() or ".." in relative_path.parts:
                errors.append(f"Invalid raw report path: {report['path']}")
                continue
            report_path = (root / relative_path).resolve()
            if root != report_path and root not in report_path.parents:
                errors.append(f"Raw report escapes review directory: {report['path']}")
                continue
            if not report_path.is_file():
                errors.append(f"Missing raw report: {report['path']}")
                continue
            if sha256(report_path.read_bytes()) != report["sha256"]:
                errors.append(f"Raw report changed: {report['path']}")
            try:
                parse_time(report["received_at"])
            except (KeyError, ReviewLogError, ValueError) as error:
                errors.append(f"Invalid report receive time for {report.get('id', 'unknown')}: {error}")
        for occurrence in review["occurrences"]:
            occurrence_id = occurrence["id"]
            if occurrence_id in occurrence_ids:
                errors.append(f"Duplicate occurrence ID: {occurrence_id}")
            occurrence_ids.add(occurrence_id)
            report = report_by_id.get(occurrence["report_id"])
            if report is None:
                errors.append(f"Occurrence references missing report: {occurrence_id}")
                continue
            if occurrence["axis"] != report["axis"]:
                errors.append(f"Occurrence axis disagrees with report: {occurrence_id}")
            if occurrence["finding_id"] not in session["findings"]:
                errors.append(f"Occurrence references missing stable finding: {occurrence_id}")
            if occurrence["ruling"] not in RULINGS:
                errors.append(f"Invalid ruling on occurrence: {occurrence_id}")
        if review["status"] == "completed":
            if review.get("net_seconds") is None or review.get("completed_at") is None:
                errors.append(f"Completed round has no measured duration: {review['id']}")
            if len(review["occurrences"]) != sum(
                report["finding_count"] for report in review["reports"]
            ):
                errors.append(f"Finding occurrence count mismatch: {review['id']}")
            if not set(review["required_axes"]).issubset(
                {report["axis"] for report in review["reports"]}
            ):
                errors.append(f"Completed round is missing a required axis report: {review['id']}")
            if review["reports"] and review.get("completed_at"):
                expected_end = max(
                    (report["received_at"] for report in review["reports"]),
                    key=parse_time,
                )
                if review["completed_at"] != expected_end:
                    errors.append(f"Completed time does not match final report receipt: {review['id']}")
            if review.get("started_at") and review.get("completed_at"):
                pause_total = 0.0
                for pause in review["pauses"]:
                    if not pause.get("resumed_at") or pause.get("seconds") is None:
                        errors.append(f"Completed round has an open pause: {review['id']}")
                        continue
                    actual_pause = (
                        parse_time(pause["resumed_at"]) - parse_time(pause["started_at"])
                    ).total_seconds()
                    if abs(actual_pause - pause["seconds"]) > 0.01:
                        errors.append(f"Pause duration mismatch in {review['id']}")
                    pause_total += pause["seconds"]
                expected_net = round(
                    (
                        parse_time(review["completed_at"])
                        - parse_time(review["started_at"])
                    ).total_seconds()
                    - pause_total,
                    3,
                )
                if abs(expected_net - review["net_seconds"]) > 0.001:
                    errors.append(f"Net review time mismatch in {review['id']}")
    for acknowledgement in session.get("stop_gate_acknowledgements", []):
        if not str(acknowledgement.get("user_decision", "")).strip():
            errors.append("Stop-gate acknowledgement has no user decision.")
        through = acknowledgement.get("through_round_number")
        if not isinstance(through, int) or through < 0 or through > len(session["rounds"]):
            errors.append("Stop-gate acknowledgement has invalid through_round_number.")
        expected_round = (
            session["rounds"][through - 1]["id"] if isinstance(through, int) and through > 0 else None
        )
        if acknowledgement.get("through_round") != expected_round:
            errors.append("Stop-gate acknowledgement through_round does not match the round number.")
    _, _, summary_path = session_paths(root)
    if not summary_path.is_file() or summary_path.read_text(encoding="utf-8") != render_summary(session):
        errors.append("Generated summary is missing or stale; run render.")
    if errors:
        raise ReviewLogError("; ".join(errors))
    print(f"Review log verified: {len(session['rounds'])} round(s), {len(session['findings'])} stable finding(s)")


def stop_gate_status_command(arguments):
    _, session = load_session(arguments.directory)
    triggers = stop_gate_triggers(session)
    print(
        json.dumps(
            {
                "active": bool(triggers),
                "acknowledged": bool(session.get("stop_gate_acknowledgements")),
                "triggers": triggers,
            },
            ensure_ascii=False,
        )
    )


def make_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)

    def add_directory_argument(command_parser):
        command_parser.add_argument(
            "--directory",
            default=default_directory(),
            help="review artifacts directory (default: %(default)s)",
        )

    init_parser = commands.add_parser("init", help="create one task-level review log")
    add_directory_argument(init_parser)
    init_parser.set_defaults(handler=init)

    start_parser = commands.add_parser(
        "start-round",
        help="start timing a review round (refuses while a review stop gate is active)",
    )
    add_directory_argument(start_parser)
    start_parser.add_argument("--mode", choices=("full", "incremental"), required=True)
    start_parser.add_argument("--snapshot", required=True)
    start_parser.add_argument("--prior-snapshot")
    start_parser.add_argument("--scope", default="")
    start_parser.add_argument(
        "--stop-gate-user-decision",
        help="explicit user decision/reference required to continue after an active stop gate",
    )
    start_parser.set_defaults(handler=start_round)

    for name, handler in (("pause", pause_round), ("resume", resume_round)):
        command = commands.add_parser(name, help=f"{name} review timing")
        add_directory_argument(command)
        command.add_argument("--round", required=True)
        if name == "pause":
            command.add_argument("--reason", required=True)
        command.set_defaults(handler=handler)

    report_parser = commands.add_parser("add-report", help="archive a verbatim axis report")
    add_directory_argument(report_parser)
    report_parser.add_argument("--round", required=True)
    report_parser.add_argument("--axis", choices=tuple(AXIS_CODES), required=True)
    report_parser.add_argument("--reviewer", required=True)
    report_parser.add_argument("--file", required=True)
    report_parser.add_argument("--finding-count", type=int, required=True)
    report_parser.set_defaults(handler=add_report)

    report_count_parser = commands.add_parser(
        "set-report-count",
        help="correct a declared finding count before completing a round",
    )
    add_directory_argument(report_count_parser)
    report_count_parser.add_argument("--round", required=True)
    report_count_parser.add_argument("--report", required=True)
    report_count_parser.add_argument("--finding-count", type=int, required=True)
    report_count_parser.set_defaults(handler=set_report_count)

    occurrence_parser = commands.add_parser("add-finding", help="register one raw report occurrence")
    add_directory_argument(occurrence_parser)
    occurrence_parser.add_argument("--round", required=True)
    occurrence_parser.add_argument("--report", required=True)
    occurrence_parser.add_argument("--item", required=True)
    occurrence_parser.add_argument("--finding-id")
    occurrence_parser.add_argument("--ruling", choices=tuple(sorted(RULINGS)), default="valid")
    occurrence_parser.add_argument("--kind", choices=tuple(sorted(KINDS)), default="substantive")
    occurrence_parser.add_argument("--evidence")
    occurrence_parser.add_argument("--origin", choices=tuple(sorted(ORIGINS)), default="reviewer")
    occurrence_parser.add_argument(
        "--category",
        default="",
        help="optional behavior/root-cause category for a new substantive finding",
    )
    occurrence_parser.set_defaults(handler=add_occurrence)

    discovery_parser = commands.add_parser("discovery", help="record an implementation discovery")
    add_directory_argument(discovery_parser)
    discovery_parser.add_argument("--round", required=True)
    discovery_parser.add_argument("--description", required=True)
    discovery_parser.add_argument("--evidence", required=True)
    discovery_parser.add_argument("--kind", choices=tuple(sorted(KINDS)), default="substantive")
    discovery_parser.add_argument("--origin", choices=tuple(sorted(ORIGINS)), default="reviewer")
    discovery_parser.set_defaults(handler=record_discovery)

    state_parser = commands.add_parser("set-state", help="update one stable finding's current state")
    add_directory_argument(state_parser)
    state_parser.add_argument("--finding-id", required=True)
    state_parser.add_argument("--state", choices=tuple(sorted(STATES)), required=True)
    state_parser.add_argument("--evidence")
    state_parser.set_defaults(handler=set_finding_state)

    for name, handler in (("complete-round", finish_round), ("interrupt-round", interrupt_round)):
        command = commands.add_parser(name, help=f"{name} without estimating missing times")
        add_directory_argument(command)
        command.add_argument("--round", required=True)
        if name == "interrupt-round":
            command.add_argument("--reason", required=True)
        command.set_defaults(handler=handler)

    for name, handler in (("render", render_command), ("verify", verify_command)):
        command = commands.add_parser(name, help=f"{name} the task-level review record")
        add_directory_argument(command)
        command.set_defaults(handler=handler)
    stop_gate_parser = commands.add_parser(
        "stop-gate-status",
        help="print the read-only current review stop-gate state as JSON",
    )
    add_directory_argument(stop_gate_parser)
    stop_gate_parser.set_defaults(handler=stop_gate_status_command)
    return parser


def main(argv=None):
    parser = make_parser()
    arguments = parser.parse_args(argv)
    try:
        arguments.handler(arguments)
    except (ReviewLogError, OSError, KeyError, TypeError, ValueError) as error:
        print(f"review log: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
