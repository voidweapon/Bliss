#!/usr/bin/env python3
"""Read-only issue-delivery workflow cursor and Gate B admission checks."""

from __future__ import annotations

import argparse
import contextlib
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
import uuid
from datetime import datetime, timezone
from pathlib import Path

DEFINITION_DIR = Path("Tools/Workflow/definitions/issue-delivery")
BINDING_FILE_NAME = "bliss-workflow-instance.json"
BINDING_VERSION = 1
SNAPSHOT_MANIFEST_VERSION = 1
COMMIT_CONDITIONS = frozenset({
    "binding-matches", "gate-a-closed-pass", "gate-b-closed-pass", "plan-hash-current",
    "base-approved", "review-log-verified", "no-open-valid-substantive",
    "reviewed-content-identity", "commit-staged-paths-subset",
})
PUSH_CONDITIONS = frozenset({
    "binding-matches", "gate-a-closed-pass", "gate-b-closed-pass", "plan-hash-current",
    "base-approved", "review-log-verified", "no-open-valid-substantive",
    "reviewed-content-identity", "push-final-content-equal",
})
REVIEW_LOG_DIR = Path("LocalArtifacts/code-review")
REVIEW_LOG_TOOL = Path("Tools/CodeReview/review_log.py")
WORKFLOW_ID = "issue-delivery"
ISSUE_DIR_PREFIX = "issues"
BACK_EDGE_WHENS = frozenset({
    "plan-hash-not-current",
    "stop-gate-active",
    "stop-gate-acknowledged",
    "gate-b-rejected",
})
CURSOR_VIEWS = frozenset({"stop-gate-cursor", "gate-b-result"})


class GateError(Exception):
    """A workflow gate input cannot be used safely."""


def git_run(repo: Path, *args: str, env: dict | None = None, check: bool = True):
    call_env = dict(env) if env is not None else os.environ.copy()
    call_env.setdefault("GIT_OPTIONAL_LOCKS", "0")
    result = subprocess.run(
        ["git", *args], cwd=str(repo), env=call_env, capture_output=True, text=True, check=False
    )
    if check and result.returncode != 0:
        detail = (result.stderr or result.stdout or f"exit {result.returncode}").strip()
        raise GateError(f"git {' '.join(args)} 失败：{detail}")
    return result


def repository_root() -> Path:
    result = git_run(Path.cwd(), "rev-parse", "--show-toplevel")
    return Path(result.stdout.strip()).resolve()


def current_head(repo: Path) -> str:
    return git_run(repo, "rev-parse", "--verify", "HEAD^{commit}").stdout.strip()


def current_branch(repo: Path) -> str:
    result = git_run(repo, "symbolic-ref", "--quiet", "--short", "HEAD", check=False)
    if result.returncode != 0:
        raise GateError("当前 HEAD 不是分支，无法确认工作流实例")
    return result.stdout.strip()


def resolve_commit(repo: Path, revision: str) -> str:
    result = git_run(repo, "rev-parse", "--verify", f"{revision}^{{commit}}", check=False)
    if result.returncode != 0:
        raise GateError(f"不是有效的 commit：{revision}")
    return result.stdout.strip()


def git_absolute_path(repo: Path, name: str) -> Path:
    return Path(git_run(repo, "rev-parse", "--path-format=absolute", "--git-path", name).stdout.strip())


def read_json(path: Path, label: str):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as error:
        raise GateError(f"{label} 无法读取：{path}：{error}") from error


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def parse_timestamp(value, label: str):
    if not isinstance(value, str) or not value.strip():
        raise GateError(f"{label} 缺失或不是字符串；预期带时区的 ISO-8601 时间")
    try:
        parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError as error:
        raise GateError(f"{label} 不是有效时间：{value!r}；预期带时区的 ISO-8601") from error
    if parsed.tzinfo is None:
        raise GateError(f"{label} 缺少时区：{value!r}；预期带时区的 ISO-8601")
    return parsed


def _definition_candidates(repo: Path):
    directory = repo / DEFINITION_DIR
    if not directory.is_dir():
        return []
    candidates = []
    for path in directory.iterdir():
        match = re.fullmatch(r"v(\d+)\.json", path.name)
        if match:
            candidates.append((int(match.group(1)), path))
    return sorted(candidates)


def load_definition(repo: Path, version: int | None = None):
    candidates = _definition_candidates(repo)
    by_version = {number: path for number, path in candidates}
    if version is None:
        if not candidates:
            raise GateError(
                f"工作流定义缺失：{repo / DEFINITION_DIR} 下没有 v<N>.json；"
                "下一步：恢复版本化定义文件"
            )
        version, path = candidates[-1]
    else:
        if not isinstance(version, int) or isinstance(version, bool) or version <= 0:
            raise GateError(f"工作流定义版本无效：{version!r}；预期正整数")
        path = by_version.get(version)
        if path is None:
            raise GateError(
                f"工作流定义版本 v{version} 不存在：{repo / DEFINITION_DIR}；"
                "下一步：恢复该版本或显式迁移到现有版本"
            )
    try:
        raw = path.read_bytes()
    except OSError as error:
        raise GateError(f"工作流定义无法读取：{path}：{error}") from error
    try:
        definition = json.loads(raw)
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise GateError(f"工作流定义无法解析为 JSON：{error}；预期 UTF-8 JSON；下一步：修复定义文件后重试") from error
    if not isinstance(definition, dict) or definition.get("id") != WORKFLOW_ID:
        raise GateError("工作流定义的 id 不是 issue-delivery")
    if not isinstance(definition.get("version"), int) or isinstance(
        definition.get("version"), bool
    ):
        raise GateError("工作流定义缺少整数 version")
    if definition["version"] != version:
        raise GateError(
            f"工作流定义 {path.name} 的内部 version={definition['version']} 与文件名版本 v{version} 不一致"
        )
    stages = definition.get("stages")
    if not isinstance(stages, list) or not stages or not all(
        isinstance(stage, dict)
        and isinstance(stage.get("id"), str)
        and isinstance(stage.get("title"), str)
        and isinstance(stage.get("reading_entries"), list)
        for stage in stages
    ):
        raise GateError("工作流定义 stages 格式无效")
    stage_ids = [stage["id"] for stage in stages]
    if len(stage_ids) != len(set(stage_ids)):
        raise GateError("工作流定义包含重复阶段 ID")
    transition = definition.get("managed_transition")
    if not isinstance(transition, dict) or not isinstance(transition.get("id"), str):
        raise GateError("工作流定义缺少 managed_transition.id")
    if transition.get("from") not in stage_ids or transition.get("to") not in stage_ids:
        raise GateError("工作流定义 managed_transition 的 from/to 不是有效阶段 ID")
    conditions = definition.get("conditions")
    if not isinstance(conditions, dict) or set(conditions) != (COMMIT_CONDITIONS | PUSH_CONDITIONS):
        raise GateError("工作流定义的 conditions 与已实现的准入条件集合不一致")
    for name, expected in (("commit_conditions", COMMIT_CONDITIONS), ("push_conditions", PUSH_CONDITIONS)):
        values = transition.get(name)
        if not isinstance(values, list) or len(values) != len(set(values)) or set(values) != expected:
            raise GateError(f"工作流定义 managed_transition.{name} 与已实现的准入条件不一致")
    back_edges = definition.get("back_edges")
    if version >= 2 and back_edges is None:
        raise GateError(f"工作流定义 v{version} 缺少 back_edges")
    if back_edges is not None:
        if not isinstance(back_edges, list) or not back_edges:
            raise GateError("工作流定义 back_edges 必须是非空列表")
        provided_pairs = set()
        for index, edge in enumerate(back_edges):
            if not isinstance(edge, dict):
                raise GateError(f"工作流定义 back_edges[{index}] 不是对象")
            when = edge.get("when")
            if when not in BACK_EDGE_WHENS:
                raise GateError(
                    f"工作流定义 back_edges[{index}].when={when!r} 不在本实现支持的条件码中"
                )
            source = edge.get("from")
            target = edge.get("to")
            if source != "*" and source not in stage_ids:
                raise GateError(f"工作流定义 back_edges[{index}].from={source!r} 不是有效阶段 ID")
            if source == "*" and when != "plan-hash-not-current":
                raise GateError(
                    f"工作流定义 back_edges[{index}] 只有 plan-hash-not-current 允许 from='*'"
                )
            if target not in stage_ids:
                raise GateError(f"工作流定义 back_edges[{index}].to={target!r} 不是有效阶段 ID")
            applies_to = edge.get("applies_to")
            if (
                not isinstance(applies_to, list)
                or not applies_to
                or not all(isinstance(view, str) and view in CURSOR_VIEWS for view in applies_to)
            ):
                raise GateError(
                    f"工作流定义 back_edges[{index}].applies_to 必须是 {sorted(CURSOR_VIEWS)} 的非空子集"
                )
            for view in applies_to:
                provided_pairs.add((when, view))
        if version >= 2:
            required_pairs = {
                ("plan-hash-not-current", "stop-gate-cursor"),
                ("plan-hash-not-current", "gate-b-result"),
                ("stop-gate-active", "stop-gate-cursor"),
                ("stop-gate-acknowledged", "stop-gate-cursor"),
                ("gate-b-rejected", "gate-b-result"),
            }
            missing_pairs = sorted(required_pairs - provided_pairs)
            if missing_pairs:
                raise GateError(
                    "工作流定义 back_edges 缺少本实现需要的条件/视图："
                    + ", ".join(f"{when}/{view}" for when, view in missing_pairs)
                )
    return definition, sha256_bytes(raw)


def binding_path(repo: Path) -> Path:
    return Path(git_run(repo, "rev-parse", "--absolute-git-dir").stdout.strip()) / BINDING_FILE_NAME


def load_binding(repo: Path):
    path = binding_path(repo)
    if not path.exists() and not path.is_symlink():
        return None
    data = read_json(path, "实例绑定")
    if not isinstance(data, dict) or data.get("version") != BINDING_VERSION:
        raise GateError(f"实例绑定版本无效：{path}")
    required_strings = (
        "workflowId", "definitionSha256", "generation", "base", "worktree", "branch",
    )
    if any(not isinstance(data.get(field), str) or not data[field] for field in required_strings):
        raise GateError(f"实例绑定缺少必要字符串字段：{path}")
    if not isinstance(data.get("issue"), int) or isinstance(data["issue"], bool) or data["issue"] <= 0:
        raise GateError(f"实例绑定 issue 无效：{path}")
    if not isinstance(data.get("workflowVersion"), int) or isinstance(data["workflowVersion"], bool):
        raise GateError(f"实例绑定 workflowVersion 无效：{path}")
    if data["workflowVersion"] >= 2 and (
        not isinstance(data.get("boundAt"), str) or not data["boundAt"]
    ):
        raise GateError(
            f"实例绑定 v{data['workflowVersion']} 缺少必要字符串字段：boundAt；{path}"
        )
    if data.get("baseSource") not in {"head", "user-approved"}:
        raise GateError(f"实例绑定 baseSource 无效：{path}")
    if data["baseSource"] == "user-approved" and (
        not isinstance(data.get("baseRef"), str) or not data.get("baseRef")
    ):
        raise GateError(f"实例绑定缺少用户确认 base 的引用（baseRef）：{path}")
    if data.get("baseRef") is not None and not isinstance(data.get("baseRef"), str):
        raise GateError(f"实例绑定 baseRef 无效：{path}")
    return data


def write_binding(repo: Path, binding: dict) -> Path:
    path = binding_path(repo)
    temporary = path.parent / f".{BINDING_FILE_NAME}.{uuid.uuid4().hex}.tmp"
    try:
        temporary.write_text(
            json.dumps(binding, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
        )
        os.replace(temporary, path)
    except OSError as error:
        with contextlib.suppress(OSError):
            temporary.unlink()
        raise GateError(f"实例绑定写入失败：{error}") from error
    return path


def binding_consistency_errors(repo: Path, binding: dict, definition: dict, definition_sha: str, expected_issue: int | None = None) -> list[str]:
    errors = []
    if binding["workflowId"] != definition["id"]:
        errors.append(f"绑定 workflowId {binding['workflowId']}；预期 {definition['id']}；下一步：bind --replace 更新绑定")
    if binding["workflowVersion"] != definition["version"]:
        errors.append(f"绑定 workflowVersion {binding['workflowVersion']}；预期 {definition['version']}；下一步：bind --replace 更新绑定")
    if binding["definitionSha256"] != definition_sha:
        errors.append("绑定定义摘要与当前定义不一致；预期绑定摘要等于当前定义文件 SHA-256；下一步：显式 bind --replace 迁移")
    if expected_issue is not None and binding["issue"] != expected_issue:
        errors.append(f"绑定 issue #{binding['issue']}；预期 #{expected_issue}；下一步：核对目标 issue 或重新绑定")
    if binding["worktree"] != str(repo):
        errors.append(f"绑定 worktree {binding['worktree']}；预期 {repo}；下一步：bind --replace 更新绑定")
    try:
        branch = current_branch(repo)
        if branch != binding["branch"]:
            errors.append(f"绑定分支 {binding['branch']}；预期当前分支 {branch}；下一步：bind --replace 更新绑定")
    except GateError as error:
        errors.append(str(error))
    try:
        resolve_commit(repo, binding["base"])
    except GateError as error:
        errors.append(str(error))
    if definition.get("version", 1) >= 2:
        try:
            parse_timestamp(binding.get("boundAt"), "实例绑定 boundAt")
        except GateError as error:
            errors.append(str(error))
    return errors


def normalize_manifest_paths(values, label: str) -> list[str]:
    if not isinstance(values, list):
        raise GateError(f"快照 manifest {label} 不是列表")
    result = []
    for value in values:
        if not isinstance(value, str) or not value:
            raise GateError(f"快照 manifest {label} 含无效路径")
        path = Path(value)
        if path.is_absolute() or "\\" in value or ".." in path.parts or value != path.as_posix():
            raise GateError(f"快照 manifest {label} 含非规范路径：{value!r}")
        result.append(value)
    return sorted(set(result))


def read_gate_state(repo: Path, issue: int, kind: str) -> dict:
    path = repo / ".review-git" / ISSUE_DIR_PREFIX / f"#{issue}" / kind / "state.json"
    if not path.is_file():
        raise GateError(
            f"Gate {kind} 状态缺失：{path}；预期 status=closed, verdict=PASS；"
            "下一步：完成并发送该 Gate 后重跑 check"
        )
    try:
        state = read_json(path, f"Gate {kind} 状态")
    except GateError as error:
        raise GateError(f"{error}；预期 status=closed, verdict=PASS；下一步：修复 Gate 状态文件后重跑 check") from error
    if not isinstance(state, dict):
        raise GateError(f"Gate {kind} 状态不是对象：{path}；下一步：修复 Gate 状态文件后重跑 check")
    if state.get("issue") != issue:
        raise GateError(
            f"Gate {kind} state.issue={state.get('issue')!r}；预期 {issue}；"
            "下一步：核对 Gate 记录与绑定 issue"
        )
    if state.get("status") != "closed" or state.get("verdict") != "PASS":
        raise GateError(
            f"Gate {kind} status={state.get('status')!r}, verdict={state.get('verdict')!r}；"
            "预期 status=closed, verdict=PASS；下一步：完成该 Gate 后重跑 check"
        )
    if kind == "implementation":
        blocking = state.get("blockingCount")
        if not isinstance(blocking, int) or isinstance(blocking, bool) or blocking != 0:
            raise GateError(
                f"Gate B blockingCount={blocking!r}；预期 0；下一步：处理 blocking 后重跑 check"
            )
    return state


def read_gate_b_result_state(repo: Path, issue: int) -> dict:
    path = repo / ".review-git" / ISSUE_DIR_PREFIX / f"#{issue}" / "implementation" / "state.json"
    if not path.is_file():
        raise GateError(
            f"Gate B 状态缺失：{path}；预期已有一轮 Gate B 结果；"
            "下一步：完成 Gate B 后重试 result"
        )
    try:
        state = read_json(path, "Gate B 结果状态")
    except GateError as error:
        raise GateError(f"{error}；下一步：修复 Gate B state 后重试 result") from error
    if not isinstance(state, dict):
        raise GateError(f"Gate B 结果状态不是对象：{path}；下一步：修复 Gate B state 后重试 result")
    if state.get("issue") != issue:
        raise GateError(
            f"Gate B state.issue={state.get('issue')!r}；预期 {issue}；"
            "下一步：核对 Gate 记录与 issue"
        )
    return state


def gate_b_result_kind(state: dict) -> str:
    status = state.get("status")
    verdict = state.get("verdict")
    blocking = state.get("blockingCount")
    blocking_is_int = isinstance(blocking, int) and not isinstance(blocking, bool)
    if status == "closed" and verdict == "PASS" and blocking_is_int and blocking == 0:
        return "closed/PASS"
    if status == "reviewed":
        if verdict == "INCOMPLETE":
            raise GateError(
                "Gate B reviewed + INCOMPLETE 由 review-bridge 的“未审完”协议提示保留，"
                "不生成结果流程游标；下一步：按原提示先完成评审"
            )
        if blocking_is_int and blocking > 0:
            return "reviewed/blocking"
    raise GateError(
        f"Gate B status={status!r}, verdict={verdict!r}, blockingCount={blocking!r} "
        "不是本切片支持的 Gate B 结果；预期 closed/PASS 或 reviewed/blocking（INCOMPLETE 除外）"
    )


@contextlib.contextmanager
def isolated_git(repo: Path):
    real_objects = git_absolute_path(repo, "objects")
    with tempfile.TemporaryDirectory(prefix="bliss-workflow-") as directory:
        temp_root = Path(directory)
        objects = temp_root / "objects"
        objects.mkdir()
        index = temp_root / "index"
        env = os.environ.copy()
        alternates = str(real_objects)
        existing = env.get("GIT_ALTERNATE_OBJECT_DIRECTORIES")
        if existing:
            alternates += os.pathsep + existing
        env.update({
            "GIT_OBJECT_DIRECTORY": str(objects),
            "GIT_ALTERNATE_OBJECT_DIRECTORIES": alternates,
            "GIT_INDEX_FILE": str(index),
            "PYTHONDONTWRITEBYTECODE": "1",
        })
        yield env, index


def changed_paths(repo: Path, base: str, treeish: str, env: dict | None = None) -> list[str]:
    result = git_run(
        repo, "diff", "--name-only", "-z", "--no-renames", base, treeish, env=env
    )
    return sorted({item for item in result.stdout.split("\0") if item})


def build_reviewed_tree(
    repo: Path, base: str, selected_paths: list[str], untracked_paths: list[str], patch_path: Path
) -> str:
    summary = git_run(repo, "-c", "core.quotePath=false", "apply", "--summary", str(patch_path)).stdout
    deleted_paths = set()
    for line in summary.splitlines():
        parts = line.strip().split(None, 3)
        if len(parts) >= 4 and parts[0] == "delete" and parts[1] == "mode":
            deleted_paths.add(parts[3])
    with isolated_git(repo) as (env, _index):
        git_run(repo, "read-tree", base, env=env)
        for path in untracked_paths:
            if path not in deleted_paths:
                git_run(repo, "rm", "--cached", "--ignore-unmatch", "-q", "--", path, env=env)
        git_run(repo, "apply", "--cached", "--binary", str(patch_path), env=env)
        touched = changed_paths(repo, base, git_run(repo, "write-tree", env=env).stdout.strip(), env=env)
        unexpected = sorted(set(touched) - set(selected_paths))
        if unexpected:
            raise GateError("Gate B 快照 patch 包含 manifest 审阅路径之外的路径：" + ", ".join(unexpected))
        return git_run(repo, "write-tree", env=env).stdout.strip()


def snapshot_info(repo: Path, issue: int, binding: dict, gate_b_state: dict):
    snapshot = gate_b_state.get("snapshot")
    if not isinstance(snapshot, str) or not snapshot:
        raise GateError("Gate B state 缺少 snapshot")
    snapshot_path = Path(snapshot)
    if snapshot_path.is_absolute() or ".." in snapshot_path.parts:
        raise GateError(f"Gate B snapshot 路径无效：{snapshot!r}")
    implementation_dir = (repo / ".review-git" / ISSUE_DIR_PREFIX / f"#{issue}" / "implementation").resolve()
    snapshot_dir = (implementation_dir / snapshot_path).resolve()
    if snapshot_dir == implementation_dir or implementation_dir not in snapshot_dir.parents:
        raise GateError(f"Gate B snapshot 越界：{snapshot!r}")
    manifest_path = snapshot_dir / "manifest.json"
    manifest = read_json(manifest_path, "Gate B snapshot manifest")
    if not isinstance(manifest, dict) or manifest.get("version") != SNAPSHOT_MANIFEST_VERSION:
        raise GateError("Gate B snapshot manifest 版本无效")
    base_commit = manifest.get("base_commit")
    if base_commit != binding["base"] or base_commit != gate_b_state.get("base"):
        raise GateError(
            f"Gate B snapshot base_commit={base_commit!r}；预期 Gate B state.base 与绑定 base 均为 {binding['base']}；"
            "下一步：重新送 Gate B 或修复快照"
        )
    tracked = normalize_manifest_paths(manifest.get("tracked_paths"), "tracked_paths")
    untracked = normalize_manifest_paths(manifest.get("untracked_paths"), "untracked_paths")
    selected = sorted(set(tracked) | set(untracked))
    if not selected:
        raise GateError("Gate B snapshot 没有审阅路径")
    patch_meta = manifest.get("patch")
    if not isinstance(patch_meta, dict) or not isinstance(patch_meta.get("file"), str):
        raise GateError("Gate B snapshot manifest 缺少 patch 信息")
    patch_path = (snapshot_dir / patch_meta["file"]).resolve()
    if snapshot_dir not in patch_path.parents:
        raise GateError("Gate B snapshot patch 路径越界")
    try:
        patch_bytes = patch_path.read_bytes()
    except OSError as error:
        raise GateError(f"Gate B snapshot patch 无法读取：{error}") from error
    if sha256_bytes(patch_bytes) != patch_meta.get("sha256"):
        raise GateError(
            f"Gate B snapshot patch SHA-256={sha256_bytes(patch_bytes)}；预期 manifest.patch.sha256={patch_meta.get('sha256')}；"
            "下一步：修复快照或重新送 Gate B"
        )
    reviewed_tree = build_reviewed_tree(repo, base_commit, selected, untracked, patch_path)
    return {"selected_paths": selected, "reviewed_tree": reviewed_tree}


def review_log_file(repo: Path) -> Path:
    return repo / REVIEW_LOG_DIR / "review-log.json"


def review_log_ownership(repo: Path, binding: dict):
    """Return (owned|missing|unowned, explanation) for a v2 ticket epoch."""
    if binding is None:
        return "unowned", "实例绑定缺失"
    try:
        bound_at = parse_timestamp(binding.get("boundAt"), "实例绑定 boundAt")
    except GateError as error:
        return "unowned", str(error)
    path = review_log_file(repo)
    if not path.is_file():
        return "missing", f"review log 缺失：{path}"
    try:
        data = read_json(path, "review log")
    except GateError as error:
        return "unowned", str(error)
    if not isinstance(data, dict):
        return "unowned", "review log 不是对象"
    try:
        created_at = parse_timestamp(data.get("created_at"), "review-log.created_at")
    except GateError as error:
        return "unowned", str(error)
    if created_at < bound_at:
        return "unowned", (
            f"review log created_at={data.get('created_at')!r} 早于当前绑定 boundAt="
            f"{binding.get('boundAt')!r}；该日志不属于当前 ticket epoch"
        )
    return "owned", ""


def read_stop_gate_status(repo: Path):
    tool = repo / REVIEW_LOG_TOOL
    if not tool.is_file():
        raise GateError(f"review_log 工具缺失：{tool}")
    environment = os.environ.copy()
    environment["PYTHONDONTWRITEBYTECODE"] = "1"
    result = subprocess.run(
        [
            sys.executable,
            str(tool),
            "stop-gate-status",
            "--directory",
            str(repo / REVIEW_LOG_DIR),
        ],
        cwd=str(repo),
        env=environment,
        capture_output=True,
        text=True,
        check=False,
    )
    if result.returncode != 0:
        detail = (result.stderr or result.stdout or f"exit {result.returncode}").strip()
        raise GateError(f"review_log stop-gate-status 失败：{detail}")
    try:
        data = json.loads(result.stdout)
    except json.JSONDecodeError as error:
        raise GateError(f"review_log stop-gate-status 输出不是 JSON：{error}") from error
    if not isinstance(data, dict):
        raise GateError("review_log stop-gate-status 输出不是对象")
    return {"active": bool(data.get("active")), "acknowledged": bool(data.get("acknowledged"))}


def run_review_log_verify(repo: Path, errors: list[str], status: dict, binding: dict | None = None):
    if binding is not None and binding.get("workflowVersion", 1) >= 2:
        ownership, explanation = review_log_ownership(repo, binding)
        if ownership != "owned":
            errors.append(
                f"review log 不属于当前 ticket epoch：{explanation}；"
                "下一步：按 review-log 生命周期归档旧日志并在当前绑定后重新初始化"
            )
            status["review_log"] = ownership
            return
    log_path = repo / REVIEW_LOG_DIR / "review-log.json"
    tool_path = repo / REVIEW_LOG_TOOL
    if not tool_path.is_file():
        raise GateError(f"review_log 工具缺失：{tool_path}")
    environment = os.environ.copy()
    environment["PYTHONDONTWRITEBYTECODE"] = "1"
    result = subprocess.run(
        [sys.executable, str(tool_path), "verify", "--directory", str(REVIEW_LOG_DIR)],
        cwd=str(repo), env=environment, capture_output=True, text=True, check=False,
    )
    if result.returncode != 0:
        detail = (result.stderr or result.stdout or f"exit {result.returncode}").strip()
        errors.append(
            f"review_log.verify 失败：{detail}；预期 verify 退出 0；"
            "下一步：修复 review log 后重跑 check"
        )
        status["review_log"] = "failed"
        return
    if not log_path.is_file():
        errors.append(
            f"review_log 文件缺失：{log_path}；预期 LocalArtifacts/code-review/review-log.json；"
            "下一步：运行 review_log.py 初始化/记录或修复后重跑 check"
        )
        status["review_log"] = "missing"
        return
    try:
        log = read_json(log_path, "review_log")
        findings = log.get("findings")
        if not isinstance(findings, dict):
            raise GateError("review-log.json 缺少 findings 对象")
        open_findings = []
        deferred = 0
        allowed_kinds = {"substantive", "suggestion"}
        allowed_rulings = {"valid", "deferred", "not-an-issue", "duplicate"}
        allowed_states = {"open", "fixed", "accepted", "deferred"}
        for finding_id, finding in findings.items():
            if not isinstance(finding, dict):
                errors.append(f"review_log finding {finding_id} 不是对象；下一步：修复台账后重跑 check")
                continue
            kind = finding.get("kind")
            ruling = finding.get("ruling")
            state = finding.get("state")
            if kind not in allowed_kinds:
                errors.append(f"review_log finding {finding_id} 的 kind={kind!r} 未知；预期 {sorted(allowed_kinds)}；下一步：修复台账后重跑 check")
                continue
            if ruling not in allowed_rulings:
                errors.append(f"review_log finding {finding_id} 的 ruling={ruling!r} 未知；预期 {sorted(allowed_rulings)}；下一步：修复台账后重跑 check")
                continue
            if state not in allowed_states:
                errors.append(f"review_log finding {finding_id} 的 state={state!r} 未知；预期 {sorted(allowed_states)}；下一步：修复台账后重跑 check")
                continue
            if kind == "substantive" and ruling == "valid":
                if state == "open":
                    open_findings.append(finding_id)
                elif state == "deferred":
                    deferred += 1
        if open_findings:
            errors.append(
                "review_log 存在未处理的 open 有效实质发现：" + ", ".join(sorted(open_findings))
                + "；预期无 open 实质发现；下一步：修复并用 set-state 裁定后重跑 check"
            )
        status["review_log"] = f"verified; open_valid_substantive={len(open_findings)}, deferred_valid_substantive={deferred}"
    except GateError as error:
        errors.append(str(error))
        status["review_log"] = "error"


def evaluate_plan_evidence(repo: Path, issue: int, binding: dict | None, status: dict):
    errors: list[str] = []
    gate_a_state = None
    try:
        gate_a_state = read_gate_state(repo, issue, "plan")
        status["gate_a"] = f"closed/PASS; headAtApproval={gate_a_state.get('headAtApproval')}"
    except GateError as error:
        errors.append(str(error))
    plan_path = repo / ".review-git" / ISSUE_DIR_PREFIX / f"#{issue}" / "plan" / "plan.md"
    plan_sha = None
    try:
        plan_bytes = plan_path.read_bytes()
        plan_sha = sha256_bytes(plan_bytes)
        status["plan_hash"] = plan_sha
    except OSError as error:
        errors.append(f"批准计划 plan.md 无法读取：{error}")
    if gate_a_state is not None:
        approved_hash = gate_a_state.get("planHash")
        if not isinstance(approved_hash, str) or not approved_hash:
            errors.append("Gate A state 缺少 planHash")
        elif plan_sha is not None and approved_hash != plan_sha:
            errors.append(
                f"Gate A planHash={approved_hash} 与当前 plan.md SHA-256={plan_sha} 不一致；"
                "预期两者相等；下一步：使 plan.md 与已批准计划一致或重新送审"
            )
        head_at_approval = gate_a_state.get("headAtApproval")
        if not isinstance(head_at_approval, str) or not head_at_approval:
            errors.append("Gate A state 缺少 headAtApproval")
        elif binding is not None and head_at_approval != binding["base"]:
            if binding["baseSource"] != "user-approved" or not binding.get("baseRef"):
                errors.append(
                    f"Gate A headAtApproval={head_at_approval} 与绑定 base={binding['base']} 不一致，"
                    "且绑定没有 baseSource=user-approved/baseRef；预期记录用户确认的 base 引用；"
                    "下一步：若用户已确认记录，bind --replace --base <base> --base-ref <issue 评论 URL>"
                )
    return errors, gate_a_state, plan_sha


def gate_b_identity_errors(gate_b_state: dict, binding: dict | None, plan_sha: str | None) -> list[str]:
    errors: list[str] = []
    approved_hash = gate_b_state.get("planHash")
    if not isinstance(approved_hash, str) or not approved_hash:
        errors.append("Gate B state 缺少 planHash")
    elif plan_sha is not None and approved_hash != plan_sha:
        errors.append(
            f"Gate B planHash={approved_hash} 与当前 plan.md SHA-256={plan_sha} 不一致；"
            "预期两者相等；下一步：使 plan.md 与已批准计划一致或重新送审"
        )
    if binding is not None and gate_b_state.get("base") != binding["base"]:
        errors.append(
            f"Gate B state base={gate_b_state.get('base')!r}；预期绑定 base={binding['base']}；"
            "下一步：以绑定 base 重新送 Gate B 或重新绑定"
        )
    return errors


def evaluate_evidence(repo: Path, binding: dict):
    errors: list[str] = []
    status = {
        "gate_a": "missing",
        "gate_b": "missing",
        "plan_hash": "missing",
        "review_log": "not-checked",
        "snapshot": "not-checked",
    }
    issue = binding["issue"]
    plan_errors, gate_a_state, plan_sha = evaluate_plan_evidence(repo, issue, binding, status)
    errors.extend(plan_errors)
    gate_b_state = None
    try:
        gate_b_state = read_gate_state(repo, issue, "implementation")
        status["gate_b"] = f"closed/PASS; blockingCount=0; base={gate_b_state.get('base')}"
    except GateError as error:
        errors.append(str(error))
    if gate_b_state is not None:
        errors.extend(gate_b_identity_errors(gate_b_state, binding, plan_sha))
    selected_paths: list[str] = []
    reviewed_tree = None
    if gate_b_state is not None:
        try:
            snapshot = snapshot_info(repo, issue, binding, gate_b_state)
            selected_paths = snapshot["selected_paths"]
            reviewed_tree = snapshot["reviewed_tree"]
            status["snapshot"] = f"verified; selected_paths={len(selected_paths)}; reviewed_tree={reviewed_tree}"
        except GateError as error:
            errors.append(str(error))
            status["snapshot"] = "error"
    try:
        run_review_log_verify(repo, errors, status, binding)
    except GateError as error:
        errors.append(str(error))
        status["review_log"] = "error"
    return {
        "errors": errors,
        "status": status,
        "selected_paths": selected_paths,
        "reviewed_tree": reviewed_tree,
    }


def validate_commit_content(repo: Path, binding: dict, evidence: dict) -> list[str]:
    errors = []
    reviewed_tree = evidence["reviewed_tree"]
    if not reviewed_tree:
        return ["缺少可验证的 Gate B 已评审内容身份"]
    base = binding["base"]
    head = current_head(repo)
    ancestor = git_run(repo, "merge-base", "--is-ancestor", base, head, check=False)
    if ancestor.returncode != 0:
        errors.append(f"当前 HEAD {head} 不包含绑定 base {base}")
        return errors
    with isolated_git(repo) as (env, index):
        real_index = git_absolute_path(repo, "index")
        if real_index.is_file():
            import shutil
            shutil.copyfile(real_index, index)
        else:
            git_run(repo, "read-tree", head, env=env)
        candidate_tree = git_run(repo, "write-tree", env=env).stdout.strip()
        touched = changed_paths(repo, base, candidate_tree, env=env)
        unexpected = sorted(set(touched) - set(evidence["selected_paths"]))
        if unexpected:
            errors.append(
                "暂存内容包含未在 Gate B 审阅路径集合中的路径：" + ", ".join(unexpected)
                + f"；预期只包含 {len(evidence['selected_paths'])} 个审阅路径；"
                "下一步：取消暂存这些路径或在新评审中包含它们"
            )
    return errors


def validate_push_content(repo: Path, binding: dict, evidence: dict, push_refs) -> list[str]:
    errors = []
    reviewed_tree = evidence["reviewed_tree"]
    if not reviewed_tree:
        return ["缺少可验证的 Gate B 已评审内容身份"]
    refs = push_refs or [(f"refs/heads/{binding['branch']}", current_head(repo), f"refs/heads/{binding['branch']}")]
    for local_ref, local_sha, _remote_ref in refs:
        if local_ref != f"refs/heads/{binding['branch']}":
            errors.append(f"推送 ref {local_ref} 与绑定分支 {binding['branch']} 不一致")
            continue
        if not local_sha or set(local_sha) == {"0"}:
            errors.append(f"推送 ref {local_ref} 指向删除或无效对象")
            continue
        try:
            tip = resolve_commit(repo, local_sha)
        except GateError as error:
            errors.append(str(error))
            continue
        ancestor = git_run(repo, "merge-base", "--is-ancestor", binding["base"], tip, check=False)
        if ancestor.returncode != 0:
            errors.append(f"待推送提交 {tip} 不包含绑定 base {binding['base']}")
            continue
        candidate_tree = git_run(repo, "rev-parse", f"{tip}^{{tree}}").stdout.strip()
        if candidate_tree != reviewed_tree:
            errors.append(f"待推送范围最终内容与 Gate B 已评审内容不一致：{candidate_tree} != {reviewed_tree}")
    return errors


def binding_identity(binding: dict) -> tuple:
    return tuple(
        binding.get(field)
        for field in (
            "generation", "workflowId", "workflowVersion", "definitionSha256",
            "issue", "base", "baseSource", "baseRef", "worktree", "branch",
        )
    )


def verify_binding_unchanged(repo: Path, initial_binding: dict) -> None:
    current = load_binding(repo)
    if current is None:
        raise GateError("检查期间实例绑定被移除")
    if binding_identity(current) != binding_identity(initial_binding):
        raise GateError("检查期间实例绑定发生变化（generation 或绑定字段改变）")
    try:
        actual_branch = current_branch(repo)
    except GateError as error:
        raise GateError(f"检查期间无法确认分支：{error}") from error
    if actual_branch != initial_binding["branch"]:
        raise GateError(f"检查期间分支从 {initial_binding['branch']} 变为 {actual_branch}")
    actual_repo = repository_root()
    if actual_repo != repo or str(actual_repo) != initial_binding["worktree"]:
        raise GateError(f"检查期间 worktree 路径与绑定不一致：{actual_repo}")


def has_heading_level_two(body: str, heading_test) -> bool:
    for line in body.splitlines():
        stripped = line.strip()
        if not stripped.startswith("## "):
            continue
        if heading_test(stripped[3:].strip()):
            return True
    return False


def parse_comment_match(comments: list[dict], predicate):
    found = None
    for comment in comments:
        if isinstance(comment, dict) and predicate(str(comment.get("body", ""))):
            found = comment
    return found


def comment_sections(comments: list[dict]):
    environment = parse_comment_match(
        comments, lambda body: has_heading_level_two(body, lambda heading: heading.startswith("环境预检"))
    )
    approval = parse_comment_match(
        comments,
        lambda body: has_heading_level_two(body, lambda heading: heading.startswith("用户批准"))
        and "模型请求上限" in body and "行数上限" in body,
    )
    acceptance = parse_comment_match(
        comments,
        lambda body: has_heading_level_two(
            body, lambda heading: "验收映射" in heading or "acceptance map" in heading.casefold()
        ),
    )
    return {"environment_preflight": environment, "user_approval": approval, "acceptance_map": acceptance}


def read_issue_data(repo: Path, issue: int):
    try:
        result = subprocess.run(
            ["gh", "issue", "view", str(issue), "--json", "body,comments"],
            cwd=str(repo), capture_output=True, text=True, check=False,
        )
    except OSError:
        return None
    if result.returncode != 0:
        return None
    try:
        data = json.loads(result.stdout)
    except json.JSONDecodeError:
        return None
    if not isinstance(data, dict) or not isinstance(data.get("comments"), list):
        return None
    body = data.get("body")
    return {"body": body if isinstance(body, str) else "", "comments": data["comments"]}


def comment_url(comment) -> str:
    if not isinstance(comment, dict):
        return "not-found"
    return str(comment.get("url") or comment.get("html_url") or "(no url)")


def describe_binding(binding, binding_error, binding_errors, *, detailed: bool):
    missing: list[str] = []
    if binding_error:
        binding_text = f"invalid ({binding_error})"
        missing.append(f"实例绑定无效：{binding_error}")
    elif binding is None:
        binding_text = "absent"
        missing.append("未绑定工作流实例")
    else:
        if detailed:
            binding_text = (
                f"present generation={binding['generation']} issue=#{binding['issue']} base={binding['base']} "
                f"baseSource={binding['baseSource']} baseRef={binding.get('baseRef')} worktree={binding['worktree']} branch={binding['branch']}"
            )
        else:
            binding_text = (
                f"present generation={binding['generation']} issue=#{binding['issue']} "
                f"base={binding['base']} branch={binding['branch']}"
            )
        missing.extend(binding_errors)
    return binding_text, missing


def _is_v2_definition(definition: dict) -> bool:
    return definition.get("version", 1) >= 2


def _matching_back_edge(definition: dict, view: str, conditions: dict):
    for edge in definition.get("back_edges", []):
        if view in edge.get("applies_to", []) and conditions.get(edge.get("when")):
            return edge
    return None


def _back_edge_target(definition: dict, view: str, conditions: dict):
    edge = _matching_back_edge(definition, view, conditions)
    return edge.get("to") if edge is not None else None


def _gate_a_plan_relation(repo: Path, issue: int):
    try:
        state = read_gate_state(repo, issue, "plan")
    except GateError:
        return None
    plan_path = (
        repo
        / ".review-git"
        / ISSUE_DIR_PREFIX
        / f"#{issue}"
        / "plan"
        / "plan.md"
    )
    try:
        plan_sha = sha256_bytes(plan_path.read_bytes())
    except OSError:
        plan_sha = None
    approved_hash = state.get("planHash")
    approved_hash_valid = isinstance(approved_hash, str) and bool(approved_hash)
    return {
        "state": state,
        "plan_sha": plan_sha,
        "plan_current": bool(
            plan_sha is not None and approved_hash_valid and approved_hash == plan_sha
        ),
        "plan_mismatch": bool(
            plan_sha is not None and approved_hash_valid and approved_hash != plan_sha
        ),
    }


def _owned_stop_gate_status(repo: Path, binding, binding_ready: bool):
    if not binding_ready:
        return None
    ownership, _ = review_log_ownership(repo, binding)
    if ownership != "owned":
        return None
    try:
        return read_stop_gate_status(repo)
    except GateError:
        return None


def _v2_kickoff_fields(repo: Path, definition: dict, issue: int, binding, binding_ready: bool):
    current_stage = "unknown"
    stop_gate = "unknown"
    if not binding_ready:
        return current_stage, stop_gate
    stop_status = _owned_stop_gate_status(repo, binding, binding_ready)
    if stop_status is not None:
        stop_gate = "active" if stop_status["active"] else "clear"
    relation = _gate_a_plan_relation(repo, issue)
    plan_approved = relation is not None and (
        relation["plan_current"] or relation["plan_mismatch"]
    )
    conditions = {
        "plan-hash-not-current": bool(
            plan_approved and relation["plan_mismatch"]
        ),
        "stop-gate-active": bool(
            plan_approved and stop_status is not None and stop_status["active"]
        ),
        "stop-gate-acknowledged": bool(
            plan_approved
            and relation["plan_current"]
            and stop_status is not None
            and not stop_status["active"]
            and stop_status["acknowledged"]
        ),
    }
    target = _back_edge_target(definition, "stop-gate-cursor", conditions)
    if target is not None:
        current_stage = target
    return current_stage, stop_gate


def _previous_stage(definition: dict, stage_id: str):
    stages = definition.get("stages", [])
    for index, stage in enumerate(stages):
        if stage.get("id") == stage_id and index > 0:
            return stages[index - 1].get("id")
    return None


def render_kickoff(repo: Path, definition: dict, definition_sha: str, issue: int, binding, binding_error, binding_errors, evidence):
    try:
        branch = current_branch(repo)
    except GateError as error:
        branch = f"unavailable ({error})"
    try:
        head = current_head(repo)
    except GateError as error:
        head = f"unavailable ({error})"
    status = git_run(repo, "status", "--porcelain", check=False)
    clean = "yes" if status.returncode == 0 and not status.stdout.strip() else "no"

    binding_text, gate_missing = describe_binding(
        binding, binding_error, binding_errors, detailed=True
    )
    if binding is not None and evidence is not None:
        gate_missing.extend(evidence["errors"])
    missing = list(gate_missing)
    uses_v2 = _is_v2_definition(definition)
    binding_ready = binding is not None and not binding_error and not binding_errors
    if uses_v2:
        current_stage, stop_gate = _v2_kickoff_fields(
            repo, definition, issue, binding, binding_ready
        )

    issue_data = read_issue_data(repo, issue)
    if issue_data is None:
        comments = None
        issue_body = None
    else:
        comments = issue_data["comments"]
        issue_body = issue_data["body"]
    sections = comment_sections(comments) if comments is not None else {
        "environment_preflight": None,
        "user_approval": None,
        "acceptance_map": None,
    }
    if comments is None:
        missing.append("issue 评论不可用（gh 读取失败），需人工核对开工评论记录")
    else:
        for key, label in (
            ("environment_preflight", "环境预检"),
            ("user_approval", "用户批准（预算）"),
            ("acceptance_map", "验收映射"),
        ):
            if not sections.get(key):
                missing.append(f"缺少开工评论记录：{label}（标题约定见 WorkflowGate）")

    if binding is None and not binding_error:
        slice_status = "not-managed"
        evidence_text = ["not-evaluated (unbound)"]
        next_step = f"python3 Tools/Workflow/workflow_gate.py bind --issue {issue}"
    elif binding is None:
        slice_status = "blocked"
        evidence_text = ["not-evaluated (invalid binding)"]
        next_step = f"修复实例绑定：python3 Tools/Workflow/workflow_gate.py bind --issue {issue} --replace"
    else:
        slice_status = "gate-b-passed" if not gate_missing else "blocked"
        evidence_text = [f"{key}: {value}" for key, value in (evidence or {}).get("status", {}).items()]
        if slice_status == "gate-b-passed":
            next_step = "python3 Tools/Workflow/workflow_gate.py check --phase commit（提交批准仍需按 CommitProtocol 单独取得）"
        else:
            joined = " ".join(gate_missing)
            if any(word in joined for word in ("Gate A", "Gate plan", "planHash", "plan.md", "headAtApproval")):
                next_step = "按 stages 中 plan-gate 的阅读入口完成方案与 Gate A 要求后重跑 kickoff"
            elif any(word in joined for word in ("Gate B", "Gate implementation", "review_log", "snapshot", "open")):
                if uses_v2:
                    gate_b_stage = definition["managed_transition"]["from"]
                    implementation_stage = _previous_stage(definition, gate_b_stage) or gate_b_stage
                    next_step = (
                        f"按 stages 中 {implementation_stage} 的阅读入口完成自主双轴审查，"
                        f"并按 {gate_b_stage} 的阅读入口完成 Gate B 要求后重跑 kickoff"
                    )
                else:
                    next_step = "按 stages 中 self-review-gate-b 的阅读入口完成自审与 Gate B 要求后重跑 kickoff"
            elif any(word in joined for word in ("binding", "绑定", "worktree", "分支")):
                next_step = f"修复绑定后重跑 kickoff：python3 Tools/Workflow/workflow_gate.py bind --issue {issue} --replace"
            else:
                next_step = "完成 missing 中的项后重跑 kickoff"
    if uses_v2 and stop_gate == "active":
        next_step = (
            "停止门禁 active：完成设计检查并向用户说明触发证据、未解决风险和建议范围；"
            "取得明确决定后，若继续评审则用 "
            "`python3 Tools/CodeReview/review_log.py start-round --stop-gate-user-decision` "
            "记录再开始下一轮；若用户选择改方案，先更新计划并重新走 Gate A；"
            "决定前暂停新的审查轮次，不推进 commit/push"
        )

    lines = [
        f"# 流程游标 — #{issue}",
        f"workflow: {definition['id']} v{definition['version']} sha256={definition_sha}",
    ]
    lines += [
        f"binding: {binding_text}",
        f"worktree: {repo}",
        f"branch: {branch}",
        f"head: {head}",
        f"clean: {clean}",
        f"managed_slice: {definition['managed_transition']['id']}",
        f"slice_status: {slice_status}",
    ]
    if uses_v2:
        lines.append(f"current_stage: {current_stage}")
        lines.append(f"stop_gate: {stop_gate}")
    lines.append("stages:")
    for stage in definition["stages"]:
        marker = " [需人工确认/不可机械验证]" if stage.get("manual_confirmation") else ""
        lines.append(f"  - {stage['id']} {stage['title']}{marker}: " + "; ".join(stage["reading_entries"]))
    lines.append("evidence:")
    for item in evidence_text:
        lines.append(f"  - {item}")
    lines.append("issue_body:")
    if issue_body is None:
        lines.append("  (unavailable)")
    elif not issue_body.strip():
        lines.append("  (empty)")
    else:
        for raw_line in issue_body.splitlines():
            lines.append("  " + raw_line)
    lines.append("comments:")
    for key in ("environment_preflight", "user_approval", "acceptance_map"):
        found = sections.get(key)
        lines.append(f"  - {key}: " + (f"found {comment_url(found)}" if found else "not-found"))
    lines.append("missing:")
    if missing:
        for item in missing:
            lines.append(f"  - {item}")
    else:
        lines.append("  - none")
    lines.append(f"next: {next_step}")
    if slice_status == "gate-b-passed":
        lines.append("note: 用户提交批准不是本检查的机械判定项")
    return "\n".join(lines) + "\n"


def _bind_command(issue: int, base: str | None, replace: bool) -> str:
    command = f"python3 Tools/Workflow/workflow_gate.py bind --issue {issue}"
    if replace:
        command += " --replace"
    if base:
        command += f" --base {base} --base-ref <用户确认该 base 的 issue 评论引用>"
    return command


def render_gate_b_result(
    repo: Path,
    definition: dict,
    definition_sha: str,
    issue: int,
    binding,
    binding_error,
    binding_errors: list[str],
    gate_b_state: dict,
    result_kind: str,
):
    stages = {stage["id"]: stage for stage in definition["stages"]}
    binding_text, missing = describe_binding(
        binding, binding_error, binding_errors, detailed=False
    )

    binding_ready = binding is not None and not binding_error and not binding_errors
    uses_v2 = _is_v2_definition(definition)
    plan_relation = (
        _gate_a_plan_relation(repo, issue) if uses_v2 and binding_ready else None
    )
    plan_errors: list[str] = []
    if result_kind == "reviewed/blocking":
        plan_binding = binding if binding_ready else None
        status = {"gate_a": "missing", "plan_hash": "missing"}
        plan_errors, _gate_a_state, plan_sha = evaluate_plan_evidence(
            repo, issue, plan_binding, status
        )
        plan_errors.extend(gate_b_identity_errors(gate_b_state, plan_binding, plan_sha))
        missing.extend(plan_errors)
    elif binding_ready:
        evidence = evaluate_evidence(repo, binding)
        missing.extend(evidence["errors"])

    clean = (
        binding_ready and result_kind == "closed/PASS" and not missing
    )
    if clean:
        slice_status = "gate-b-passed"
        next_stage = "commit-push"
    elif binding is None and not binding_error:
        slice_status = "not-managed"
        next_stage = "none"
    else:
        slice_status = "blocked"
        next_stage = "none"

    plan_hash_changed = bool(
        uses_v2 and plan_relation is not None and plan_relation["plan_mismatch"]
    )
    if uses_v2:
        current_stage = "unknown"
        next_stage = "none"
        if binding_ready:
            plan_approved = plan_relation is not None and (
                plan_relation["plan_current"] or plan_relation["plan_mismatch"]
            )
            conditions = {
                "plan-hash-not-current": bool(
                    plan_approved and plan_relation["plan_mismatch"]
                ),
                "gate-b-rejected": bool(
                    plan_approved and result_kind == "reviewed/blocking"
                ),
            }
            edge = _matching_back_edge(definition, "gate-b-result", conditions)
            if edge is not None:
                current_stage = edge["to"]
                if edge["when"] == "plan-hash-not-current":
                    next_stage = edge["to"]
            elif result_kind == "closed/PASS":
                current_stage = definition["managed_transition"]["from"]
                next_stage = (
                    definition["managed_transition"]["to"] if clean else "none"
                )
        reading_stage = next_stage if next_stage != "none" else current_stage
        reading_entries = (
            stages.get(reading_stage, {}).get("reading_entries", [])
            if reading_stage != "unknown"
            else []
        )
    else:
        current_stage = "self-review-gate-b"
        reading_stage = "commit-push" if next_stage == "commit-push" else "self-review-gate-b"
        reading_entries = stages.get(reading_stage, {}).get("reading_entries", [])
    base = gate_b_state.get("base")
    if not isinstance(base, str) or not base:
        base = None
    bind_command = _bind_command(issue, base, replace=False)
    replace_command = _bind_command(issue, base, replace=True)
    binding_invalid = binding_error is not None or bool(binding_errors)

    if plan_hash_changed:
        next_step = (
            "先按 missing 修复 Gate A/planHash，重新走 Gate A；"
            "不要 commit/push 或送 Gate B"
        )
    elif clean:
        next_step = (
            "按 completion gate 与 CommitProtocol 核对验收并发起提交批准请求；"
            "用户明确批准并暂存后运行 `python3 Tools/Workflow/workflow_gate.py check --phase commit`，"
            "推送前运行 `python3 Tools/Workflow/workflow_gate.py check --phase push`"
        )
    elif result_kind == "reviewed/blocking":
        binding_step = ""
        if binding_invalid:
            binding_step = replace_command
        elif binding is None:
            binding_step = bind_command
        plan_step = "先按 missing 修复 Gate A/planHash/证据缺项" if plan_errors else ""
        if binding_step and plan_step:
            next_step = (
                f"{binding_step}；{plan_step}，再按 review.md 的 blocking 修复并重送 Gate B；"
                "不要 commit/push"
            )
        elif binding_step:
            next_step = (
                f"{binding_step}；按 review.md 的 blocking 修复并重送 Gate B；不要 commit/push"
            )
        elif plan_step:
            next_step = (
                f"{plan_step}，再按 review.md 的 blocking 修复并重送 Gate B；不要 commit/push"
            )
        else:
            next_step = (
                "按 review.md 的 blocking 修复，重跑自主双轴审查并重送 Gate B；不要 commit/push"
            )
    elif binding_error:
        next_step = f"{replace_command}；然后重跑 result --gate B"
    elif binding is None:
        next_step = f"{bind_command}；然后重跑 result --gate B"
    elif binding_errors:
        next_step = f"{replace_command}；然后重跑 result --gate B"
    else:
        next_step = "按 missing 修复证据/绑定后重跑 result --gate B"

    notice = (
        "本输出是 Gate B 结果的流程游标（结果时视图），不是新的阶段真源；"
        "执行 commit/push/重送前须重新运行 kickoff/check 核验当前证据。"
    )
    if clean:
        notice += " Gate B PASS 不等于提交批准；仍须按 CommitProtocol 取得用户明确批准。"
    elif result_kind == "reviewed/blocking":
        notice += " Gate B 尚未 closed；blocking 由 review.md 给出，不列入 missing；不要 commit/push。"
    else:
        notice += " 当前缺失/无效项见 missing；修复前不得把本视图当作阶段推进或 commit/push 准入。"
    if binding is None and not binding_error:
        notice += " 当前 worktree 未绑定工作流实例，不受门禁管理。"
    elif binding_invalid:
        notice += " 当前实例绑定无效或不一致；修复前不得依赖受管门禁。"

    lines = [
        f"# Gate B 结果流程游标 — #{issue}",
        f"workflow: {definition['id']} v{definition['version']} sha256={definition_sha}",
        f"gate_b_result: {result_kind}",
        f"binding: {binding_text}",
        f"current_stage: {current_stage}",
        f"next_stage: {next_stage}",
        f"slice_status: {slice_status}",
        "reading_entries:",
    ]
    for entry in reading_entries:
        lines.append(f"  - {entry}")
    lines.append("missing:")
    if missing:
        for item in missing:
            lines.append(f"  - {item}")
    else:
        lines.append("  - none")
    lines.append(f"next: {next_step}")
    lines.append(f"notice: {notice}")
    return "\n".join(lines) + "\n"


def load_binding_definition_context(repo: Path, issue: int):
    binding = None
    binding_error = None
    try:
        binding = load_binding(repo)
    except GateError as error:
        binding_error = str(error)
    definition, definition_sha = load_definition(
        repo, version=binding["workflowVersion"] if binding is not None else None
    )
    binding_errors = []
    if binding is not None:
        binding_errors = binding_consistency_errors(
            repo, binding, definition, definition_sha, issue
        )
    return binding, binding_error, binding_errors, definition, definition_sha


def cmd_result(args) -> int:
    repo = repository_root()
    issue = args.issue
    binding, binding_error, binding_errors, definition, definition_sha = (
        load_binding_definition_context(repo, issue)
    )
    gate_b_state = read_gate_b_result_state(repo, issue)
    result_kind = gate_b_result_kind(gate_b_state)
    text = render_gate_b_result(
        repo,
        definition,
        definition_sha,
        issue,
        binding,
        binding_error,
        binding_errors,
        gate_b_state,
        result_kind,
    )
    sys.stdout.write(text)
    return 0


def cmd_bind(args) -> int:
    repo = repository_root()
    definition, definition_sha = load_definition(repo)
    head = current_head(repo)
    branch = current_branch(repo)
    path = binding_path(repo)
    exists = path.exists() or path.is_symlink()
    if exists and not args.replace:
        raise GateError("当前 worktree 已有实例绑定；替换必须显式使用 --replace")
    if not exists and args.replace:
        raise GateError("当前 worktree 没有可替换的实例绑定")
    existing = None
    if exists:
        try:
            existing = load_binding(repo)
        except GateError:
            existing = None
    latest_version = definition["version"]
    same_issue = existing is not None and existing.get("issue") == args.issue
    if latest_version >= 2 and same_issue:
        try:
            parse_timestamp(existing.get("boundAt"), "实例绑定 boundAt")
        except GateError:
            same_issue = False
    if latest_version >= 2 and not same_issue and review_log_file(repo).exists():
        raise GateError(
            "当前 worktree 存在活动 review log；新的 ticket 绑定要求先按生命周期归档该日志"
            "（active stop gate 未解决时不得归档/清除）；旧绑定未改变"
        )
    if (
        args.replace
        and existing is not None
        and existing.get("definitionSha256") != definition_sha
        and definition["version"] <= existing["workflowVersion"]
    ):
        raise GateError(
            "工作流定义内容已变化但 version 未提升（旧 "
            f"{existing['workflowVersion']}，新 {definition['version']}）；"
            "预期先提升 version 再 bind --replace 迁移"
        )
    if args.base is not None:
        if not args.base_ref:
            raise GateError("显式 --base 必须同时提供 --base-ref（用户确认 base 的 issue 评论引用）")
        base = resolve_commit(repo, args.base)
        base_source = "user-approved"
        base_ref = args.base_ref
    else:
        if args.base_ref:
            raise GateError("--base-ref 只能与 --base 同时使用")
        base = head
        base_source = "head"
        base_ref = None
    now = datetime.now(timezone.utc).isoformat().replace("+00:00", "Z")
    bound_at = now
    if latest_version >= 2 and same_issue:
        bound_at = existing["boundAt"]
    binding = {
        "version": BINDING_VERSION,
        "workflowId": definition["id"],
        "workflowVersion": definition["version"],
        "definitionSha256": definition_sha,
        "generation": uuid.uuid4().hex,
        "issue": args.issue,
        "base": base,
        "baseSource": base_source,
        "baseRef": base_ref,
        "worktree": str(repo),
        "branch": branch,
        "boundAt": bound_at,
    }
    written = write_binding(repo, binding)
    print(f"实例绑定已写入：{written}")
    print(f"generation={binding['generation']} issue=#{args.issue} base={base} branch={branch}")
    return 0


def print_gate_errors(errors: list[str]) -> None:
    print("准入检查未通过：", file=sys.stderr)
    for item in errors:
        print(f"- {item}", file=sys.stderr)
    print(
        "下一步：修复上述项后重跑 check；绑定/分支/worktree 不一致时使用 "
        "`python3 Tools/Workflow/workflow_gate.py bind --issue <N> --replace`。",
        file=sys.stderr,
    )


def cmd_check(args) -> int:
    repo = repository_root()
    binding_file = binding_path(repo)
    if not binding_file.exists() and not binding_file.is_symlink():
        try:
            appeared = load_binding(repo)
        except GateError as error:
            print_gate_errors([f"检查期间出现损坏的实例绑定：{error}"])
            return 1
        if appeared is not None:
            print_gate_errors(["检查期间出现新的实例绑定；本次未绑定检查拒绝"])
            return 1
        print("未绑定工作流实例；当前 worktree 不受门禁管理。")
        return 0
    try:
        binding = load_binding(repo)
    except GateError as error:
        print_gate_errors([str(error)])
        return 1
    if binding is None:
        print_gate_errors(["检查期间实例绑定被移除；下一步：确认绑定后重跑 check"])
        return 1
    try:
        definition, definition_sha = load_definition(repo, binding["workflowVersion"])
    except GateError as error:
        print_gate_errors([str(error)])
        return 1
    errors = binding_consistency_errors(repo, binding, definition, definition_sha, args.issue)
    evidence = None
    if not errors:
        evidence = evaluate_evidence(repo, binding)
        errors.extend(evidence["errors"])
    if not errors:
        if args.phase == "commit":
            errors.extend(validate_commit_content(repo, binding, evidence))
        else:
            errors.extend(validate_push_content(repo, binding, evidence, args.push_ref))
    if not errors:
        try:
            verify_binding_unchanged(repo, binding)
        except GateError as error:
            errors.append(str(error))
    if errors:
        print_gate_errors(errors)
        return 1
    print(f"准入检查通过：phase={args.phase} binding={binding['generation']}")
    log_status = evidence["status"].get("review_log", "") if evidence else ""
    if "deferred_valid_substantive=" in log_status:
        print(f"提示：{log_status}")
    return 0


def cmd_kickoff(args) -> int:
    repo = repository_root()
    binding, binding_error, binding_errors, definition, definition_sha = (
        load_binding_definition_context(repo, args.issue)
    )
    evidence = None
    if binding is not None:
        try:
            evidence = evaluate_evidence(repo, binding)
        except GateError as error:
            evidence = {
                "errors": [str(error)],
                "status": {"evidence": "error"},
                "selected_paths": [],
                "reviewed_tree": None,
            }
    text = render_kickoff(repo, definition, definition_sha, args.issue, binding, binding_error, binding_errors, evidence)
    sys.stdout.write(text)
    return 0


def positive_int(value: str) -> int:
    try:
        number = int(value)
    except ValueError as error:
        raise argparse.ArgumentTypeError("必须是正整数") from error
    if number <= 0:
        raise argparse.ArgumentTypeError("必须是正整数")
    return number


def make_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    bind_parser = commands.add_parser("bind", help="在当前 worktree 创建或替换工作流实例绑定")
    bind_parser.add_argument("--issue", type=positive_int, required=True)
    bind_parser.add_argument("--base", help="用户确认的任务 base commit；默认取当前 HEAD")
    bind_parser.add_argument("--base-ref", help="用户确认该 base 的 issue 评论引用")
    bind_parser.add_argument("--replace", action="store_true", help="显式替换已有绑定")
    bind_parser.set_defaults(handler=cmd_bind)
    kickoff_parser = commands.add_parser("kickoff", help="只读输出开工流程游标块")
    kickoff_parser.add_argument("--issue", type=positive_int, required=True)
    kickoff_parser.set_defaults(handler=cmd_kickoff)
    result_parser = commands.add_parser("result", help="只读输出 Gate B 结果触发的流程游标")
    result_parser.add_argument("--issue", type=positive_int, required=True)
    result_parser.add_argument("--gate", choices=("B",), required=True)
    result_parser.set_defaults(handler=cmd_result)
    check_parser = commands.add_parser("check", help="检查 Gate B → commit/push 准入")
    check_parser.add_argument("--phase", choices=("commit", "push"), required=True)
    check_parser.add_argument("--issue", type=positive_int)
    check_parser.add_argument("--push-ref", nargs=3, action="append", metavar=("LOCAL_REF", "LOCAL_SHA", "REMOTE_REF"), default=[])
    check_parser.set_defaults(handler=cmd_check)
    return parser


def main(argv=None) -> int:
    parser = make_parser()
    arguments = parser.parse_args(argv)
    try:
        return arguments.handler(arguments)
    except GateError as error:
        print(f"workflow gate: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
