#!/usr/bin/env python3
"""Capture and verify immutable worktree review snapshots."""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import tempfile


MANIFEST_VERSION = 1
PATCH_FILE_NAME = "patch.diff"
MANIFEST_FILE_NAME = "manifest.json"
SUMMARY_FILE_NAME = "summary.md"
ARTIFACTS_DIRECTORY = Path("LocalArtifacts") / "code-review"
ACCESS_MODIFIER_RE = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*(?:public|protected|internal|private)\b")
DECLARATION_RE = re.compile(r"\b(?:class|struct|interface|enum|record)\s+\w+|\b\w+\s*\([^;{}]*\)\s*(?:\{|=>|$)|\b\w+\s*\{\s*get\b")


class SnapshotError(Exception):
    """A review snapshot cannot be created or verified safely."""


def run_git(repository, arguments, allowed_return_codes=(0,)):
    result = subprocess.run(
        ["git", *arguments],
        cwd=repository,
        capture_output=True,
        check=False,
    )
    if result.returncode not in allowed_return_codes:
        detail = result.stderr.decode("utf-8", errors="replace").strip()
        raise SnapshotError(detail or f"git {' '.join(arguments)} failed with {result.returncode}")
    return result


def find_repository(start_directory):
    result = run_git(start_directory, ["rev-parse", "--show-toplevel"])
    return Path(os.fsdecode(result.stdout.strip())).resolve()


def next_default_snapshot_directory(repository):
    parent = repository / ARTIFACTS_DIRECTORY
    numbers = []
    if parent.is_dir():
        for child in parent.iterdir():
            match = re.fullmatch(r"snapshot-r(\d+)", child.name)
            if match:
                numbers.append(int(match.group(1)))
    return parent / f"snapshot-r{max(numbers, default=0) + 1}"


def resolve_commit(repository, revision):
    result = run_git(repository, ["rev-parse", "--verify", f"{revision}^{{commit}}"])
    return result.stdout.decode("ascii").strip()


def normalize_paths(paths, label):
    normalized = []
    for path in paths:
        candidate = PurePosixPath(path)
        if (
            not path
            or candidate.is_absolute()
            or "\\" in path
            or any(part in ("", ".", "..") for part in path.split("/"))
        ):
            raise SnapshotError(f"{label} path must be a normalized repository-relative file path: {path!r}")
        normalized.append(candidate.as_posix())
    if len(set(normalized)) != len(normalized):
        raise SnapshotError(f"{label} paths must not contain duplicates.")
    return sorted(normalized)


def validate_scope(repository, base_commit, tracked_paths, untracked_paths):
    if not tracked_paths and not untracked_paths:
        raise SnapshotError("Select at least one tracked or untracked file.")

    overlap = set(tracked_paths).intersection(untracked_paths)

    for path in tracked_paths:
        base_object = run_git(
            repository,
            ["cat-file", "-t", f"{base_commit}:{path}"],
            allowed_return_codes=(0, 1, 128),
        )
        index_entries = run_git(
            repository,
            ["--literal-pathspecs", "ls-files", "--stage", "-z", "--", path],
        ).stdout
        index_paths = {
            entry.split(b"\t", 1)[1]
            for entry in index_entries.split(b"\0")
            if b"\t" in entry
        }
        file_path = repository.joinpath(*PurePosixPath(path).parts)
        if file_path.is_dir() and not file_path.is_symlink():
            raise SnapshotError(
                f"Selected tracked path currently names a directory, not a file: {path}"
            )
        encoded_path = os.fsencode(path)
        if any(index_path.startswith(encoded_path + b"/") for index_path in index_paths):
            raise SnapshotError(
                f"Selected tracked path has indexed descendants and is not an exact file: {path}"
            )
        tracked_at_base = base_object.returncode == 0 and base_object.stdout.strip() == b"blob"
        tracked_in_index = os.fsencode(path) in index_paths
        if base_object.returncode == 0 and base_object.stdout.strip() == b"tree":
            raise SnapshotError(f"Selected tracked path must name a file, not a directory: {path}")
        if not tracked_at_base and not tracked_in_index:
            raise SnapshotError(
                f"Selected tracked path is not tracked at the base or in the index: {path}"
            )

    for path in overlap:
        base_object = run_git(
            repository,
            ["cat-file", "-t", f"{base_commit}:{path}"],
            allowed_return_codes=(0, 1, 128),
        )
        if base_object.returncode != 0 or base_object.stdout.strip() != b"blob":
            raise SnapshotError(
                f"A path may be selected as both tracked and untracked only for a tracked file replacement: {path}"
            )

    for path in untracked_paths:
        file_path = repository.joinpath(*PurePosixPath(path).parts)
        if not file_path.is_file() and not file_path.is_symlink():
            raise SnapshotError(f"Selected untracked path is not a file: {path}")
        status = run_git(
            repository,
            [
                "--literal-pathspecs",
                "status",
                "--porcelain=v1",
                "-z",
                "--untracked-files=all",
                "--",
                path,
            ],
        ).stdout
        exact_untracked_entry = b"?? " + os.fsencode(path)
        if exact_untracked_entry not in status.split(b"\0"):
            raise SnapshotError(
                f"Selected untracked path is not reported as untracked (it may be ignored): {path}"
            )


def build_patch(repository, base_commit, tracked_paths, untracked_paths):
    patch = b""
    if tracked_paths:
        patch = run_git(
            repository,
            [
                "--literal-pathspecs",
                "diff",
                "--binary",
                "--full-index",
                "--no-ext-diff",
                base_commit,
                "--",
                *tracked_paths,
            ],
        ).stdout

    for path in untracked_paths:
        result = run_git(
            repository,
            [
                "--literal-pathspecs",
                "diff",
                "--no-index",
                "--binary",
                "--full-index",
                "--no-ext-diff",
                "--",
                "/dev/null",
                path,
            ],
            allowed_return_codes=(0, 1),
        )
        if patch and not patch.endswith(b"\n"):
            patch += b"\n"
        patch += result.stdout
    return patch


def selected_status(repository, tracked_paths, untracked_paths):
    paths = sorted(set(tracked_paths + untracked_paths))
    if not paths:
        return b""
    return run_git(
        repository,
        [
            "--literal-pathspecs",
            "status",
            "--porcelain=v1",
            "--untracked-files=all",
            "--",
            *paths,
        ],
    ).stdout


def selected_index_entries(repository, tracked_paths):
    if not tracked_paths:
        return b""
    return run_git(
        repository,
        ["--literal-pathspecs", "ls-files", "--stage", "-z", "--", *tracked_paths],
    ).stdout


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def parse_status_letters(status_text):
    """Map selected paths to a one-letter summary status."""
    result = {}
    for line in status_text.splitlines():
        if len(line) < 4:
            continue
        code = line[:2]
        path = line[3:].strip()
        if " -> " in path:
            path = path.split(" -> ", 1)[1]
        path = path.strip('"')
        if code == "??":
            letter = "A"
        elif "D" in code:
            letter = "D"
        elif "R" in code:
            letter = "R"
        elif "A" in code:
            letter = "A"
        else:
            letter = "M"
        result[path] = letter
    return result


def summarize_patch(patch, status, base_commit):
    """Build a navigation summary from the selected patch; it never replaces it."""
    text = patch.decode("utf-8", errors="replace")
    statuses = parse_status_letters(status.decode("utf-8", errors="replace"))
    files = {}
    order = []
    current = None
    old_path = None
    new_line = 0
    for raw in text.splitlines():
        if raw.startswith("diff --git "):
            current = None
            old_path = None
            continue
        if raw.startswith("--- "):
            target = raw[4:].strip()
            old_path = target[2:] if target.startswith("a/") else None
            continue
        if raw.startswith("+++ "):
            target = raw[4:].strip()
            if target.startswith("b/"):
                path = target[2:]
            elif target == "/dev/null":
                path = old_path
            else:
                path = None
            if not path:
                current = None
                continue
            current = {"additions": 0, "deletions": 0, "hunks": 0, "declarations": []}
            files[path] = current
            order.append(path)
            continue
        if raw.startswith("@@") and current is not None:
            match = re.match(r"@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@", raw)
            if match:
                new_line = int(match.group(1))
                current["hunks"] += 1
            continue
        if current is None:
            continue
        if raw.startswith("+") and not raw.startswith("+++"):
            current["additions"] += 1
            stripped = raw[1:].strip()
            if ACCESS_MODIFIER_RE.match(stripped) and DECLARATION_RE.search(stripped):
                if len(current["declarations"]) < 12:
                    current["declarations"].append((new_line, stripped[:120]))
            new_line += 1
        elif raw.startswith("-") and not raw.startswith("---"):
            current["deletions"] += 1
        elif raw.startswith(" "):
            new_line += 1

    total_additions = sum(info["additions"] for info in files.values())
    total_deletions = sum(info["deletions"] for info in files.values())
    total_hunks = sum(info["hunks"] for info in files.values())
    lines = [
        "# 审查快照摘要",
        "",
        f"- 基点：`{base_commit}`",
        f"- 文件：{len(order)}；新增 {total_additions} 行 / 删除 {total_deletions} 行；hunk {total_hunks}",
        "",
        "| 文件 | 状态 | 新增 | 删除 | hunk |",
        "|---|---|---:|---:|---:|",
    ]
    for path in order:
        info = files[path]
        status_letter = statuses.get(path, "M")
        safe_path = path.replace("|", "\\|")
        lines.append(
            f"| {safe_path} | {status_letter} | {info['additions']} | {info['deletions']} | {info['hunks']} |"
        )
    lines += ["", "## 变更声明（启发式，仅用于定位）", ""]
    declarations = [
        (path, number, signature)
        for path in order
        for number, signature in files[path]["declarations"]
    ]
    if declarations:
        for path, number, signature in declarations:
            lines.append(f"- `{path}:{number}`：{signature}")
    else:
        lines.append("（未识别到新增或修改的公共声明）")
    lines += [
        "",
        "> 本摘要只用于定位；审查发现与结论必须以 `patch.diff` 为准。",
        "",
    ]
    return "\n".join(lines).encode("utf-8")


def capture(arguments):
    invocation_directory = Path.cwd().resolve()
    repository = find_repository(invocation_directory)
    base_commit = resolve_commit(repository, arguments.base)
    captured_head = resolve_commit(repository, "HEAD")
    tracked_paths = normalize_paths(arguments.tracked, "Tracked")
    untracked_paths = normalize_paths(arguments.untracked, "Untracked")
    validate_scope(repository, base_commit, tracked_paths, untracked_paths)

    patch = build_patch(repository, base_commit, tracked_paths, untracked_paths)
    if not patch:
        raise SnapshotError("Selected patch is empty; no review snapshot was created.")

    status = selected_status(repository, tracked_paths, untracked_paths)
    index_entries = selected_index_entries(repository, tracked_paths)
    summary = summarize_patch(patch, status, base_commit)
    manifest = {
        "version": MANIFEST_VERSION,
        "created_at_utc": datetime.now(timezone.utc).isoformat(),
        "repository": str(repository),
        "base_commit": base_commit,
        "captured_head": captured_head,
        "tracked_paths": tracked_paths,
        "untracked_paths": untracked_paths,
        "patch": {
            "file": PATCH_FILE_NAME,
            "sha256": sha256(patch),
            "bytes": len(patch),
        },
        "summary": {
            "file": SUMMARY_FILE_NAME,
            "sha256": sha256(summary),
        },
        "selected_status": {
            "sha256": sha256(status),
            "text": status.decode("utf-8", errors="replace"),
        },
        "selected_index": {
            "sha256": sha256(index_entries),
        },
    }

    if arguments.output:
        output = Path(arguments.output).expanduser().absolute()
    else:
        output = next_default_snapshot_directory(repository)
    if output.exists() or output.is_symlink():
        raise SnapshotError(f"Output already exists; refusing to overwrite: {output}")
    output.parent.mkdir(parents=True, exist_ok=True)

    try:
        with tempfile.TemporaryDirectory(prefix=".review-snapshot-", dir=output.parent) as temp_directory:
            staging = Path(temp_directory) / "snapshot"
            staging.mkdir()
            (staging / PATCH_FILE_NAME).write_bytes(patch)
            (staging / SUMMARY_FILE_NAME).write_bytes(summary)
            (staging / MANIFEST_FILE_NAME).write_text(
                json.dumps(manifest, indent=2, ensure_ascii=False) + "\n",
                encoding="utf-8",
            )
            os.replace(staging, output)
    except OSError as error:
        raise SnapshotError(f"Could not write snapshot to {output}: {error}") from error

    print(f"Snapshot created: {output}")
    print(f"Base commit: {base_commit}")
    print(f"Selected patch SHA-256: {manifest['patch']['sha256']}")
    print(f"Selected worktree status SHA-256: {manifest['selected_status']['sha256']}")
    print(f"Scope: {', '.join(tracked_paths + untracked_paths)}")


def verify(arguments):
    snapshot = Path(arguments.snapshot).expanduser().resolve()
    manifest_path = snapshot / MANIFEST_FILE_NAME
    patch_path = snapshot / PATCH_FILE_NAME
    if not manifest_path.is_file() or not patch_path.is_file():
        raise SnapshotError(f"Snapshot must contain {MANIFEST_FILE_NAME} and {PATCH_FILE_NAME}.")

    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise SnapshotError(f"Could not read snapshot manifest: {error}") from error

    if not isinstance(manifest, dict):
        raise SnapshotError("Snapshot manifest must contain a JSON object.")
    if manifest.get("version") != MANIFEST_VERSION:
        raise SnapshotError(f"Unsupported snapshot manifest version: {manifest.get('version')!r}")

    try:
        expected_patch_hash = manifest["patch"]["sha256"]
        captured_head = manifest["captured_head"]
        base_commit = manifest["base_commit"]
        tracked_paths = normalize_paths(manifest["tracked_paths"], "Tracked")
        untracked_paths = normalize_paths(manifest["untracked_paths"], "Untracked")
        expected_status_hash = manifest["selected_status"]["sha256"]
        expected_index_hash = manifest["selected_index"]["sha256"]
    except (KeyError, TypeError) as error:
        raise SnapshotError(f"Snapshot manifest is missing required fields: {error}") from error

    try:
        stored_patch = patch_path.read_bytes()
    except OSError as error:
        raise SnapshotError(f"Could not read snapshot patch: {error}") from error
    if sha256(stored_patch) != expected_patch_hash:
        raise SnapshotError("Snapshot patch artifact has changed since capture.")
    summary_meta = manifest.get("summary")
    if isinstance(summary_meta, dict):
        summary_path = snapshot / SUMMARY_FILE_NAME
        if not summary_path.is_file():
            raise SnapshotError(f"Snapshot must contain {SUMMARY_FILE_NAME} for its summary entry.")
        if sha256(summary_path.read_bytes()) != summary_meta.get("sha256"):
            raise SnapshotError("Snapshot summary artifact has changed since capture.")
    repository = find_repository(Path.cwd().resolve())
    current_head = resolve_commit(repository, "HEAD")
    differences = []
    if current_head != captured_head:
        differences.append("HEAD commit changed")

    validate_scope(repository, base_commit, tracked_paths, untracked_paths)
    current_status = selected_status(repository, tracked_paths, untracked_paths)
    if sha256(current_status) != expected_status_hash:
        differences.append("selected worktree status changed")
    current_index_entries = selected_index_entries(repository, tracked_paths)
    if sha256(current_index_entries) != expected_index_hash:
        differences.append("selected index content changed")

    current_patch = build_patch(
        repository,
        base_commit,
        tracked_paths,
        untracked_paths,
    )
    if sha256(current_patch) != expected_patch_hash:
        differences.append("selected patch changed")

    if differences:
        raise SnapshotError("Snapshot is stale: " + "; ".join(differences) + ".")
    print(f"Snapshot unchanged: {expected_patch_hash}")


def make_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)

    capture_parser = commands.add_parser("capture", help="capture a selected review patch and worktree state")
    capture_parser.add_argument("--base", required=True, help="fixed commit/ref for the review diff")
    capture_parser.add_argument("--tracked", action="append", default=[], metavar="PATH")
    capture_parser.add_argument("--untracked", action="append", default=[], metavar="PATH")
    capture_parser.add_argument(
        "--output",
        help="new directory for patch and manifest; defaults to <repository>/LocalArtifacts/code-review/snapshot-rN",
    )
    capture_parser.set_defaults(handler=capture)

    verify_parser = commands.add_parser("verify", help="verify the worktree still matches a captured snapshot")
    verify_parser.add_argument("snapshot", help="snapshot directory created by capture")
    verify_parser.set_defaults(handler=verify)
    return parser


def main(argv=None):
    parser = make_parser()
    arguments = parser.parse_args(argv)
    try:
        arguments.handler(arguments)
    except SnapshotError as error:
        print(f"review snapshot: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
