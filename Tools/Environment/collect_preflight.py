#!/usr/bin/env python3
"""Print a read-only environment preflight draft for an issue comment.

The collector only reads Git facts, environment variables, files already in the
worktree, and version/status output from local tools. It does not write
repository files, Git state, or GitHub content. Task-specific builds, tests,
Editor launches, and publication remain the caller's responsibility.

Exit status: 0 READY, 1 BLOCKED (the report is still printed), 2 usage or
internal error.
"""
from __future__ import annotations

import argparse
import dataclasses
import datetime
import json
import os
import platform
import re
import shlex
import shutil
import subprocess
import sys
from pathlib import Path
from typing import Sequence

COMMAND_TIMEOUT_SECONDS = 30
CORE_TOOLS = ("python3", "git", "gh", "bash")
GIT_ENV = {"GIT_OPTIONAL_LOCKS": "0"}
DOTNET_ENV = {
    "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
    "DOTNET_NOLOGO": "1",
    "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
}
EXPECTED_HEAD = re.compile(r"^[0-9A-Fa-f]{7,40}$")
PROJECT_VERSION = re.compile(r"^m_EditorVersion:\s*(\S+)\s*$", re.MULTILINE)


@dataclasses.dataclass
class CommandResult:
    argv: tuple[str, ...]
    executable: str | None
    returncode: int | None = None
    stdout: str = ""
    stderr: str = ""
    failure: str | None = None

    @property
    def ok(self) -> bool:
        return self.failure is None and self.returncode == 0

    @property
    def display(self) -> str:
        return shlex.join(self.argv)

    def output(self) -> str:
        return (self.stdout if self.stdout.strip() else self.stderr).strip()


@dataclasses.dataclass
class GitFacts:
    root: Path | None
    worktree: CommandResult
    branch: CommandResult | None
    head: CommandResult | None
    hooks: CommandResult | None


def _text(value: object) -> str:
    if value is None:
        return ""
    if isinstance(value, bytes):
        return value.decode("utf-8", "replace")
    return str(value)


def _first_line(value: str) -> str:
    for line in value.splitlines():
        stripped = line.strip()
        if stripped:
            return stripped
    return ""


def _problem(result: CommandResult) -> str:
    if result.failure == "not-found":
        return "未找到工具"
    if result.failure == "timeout":
        return f"超时（{COMMAND_TIMEOUT_SECONDS} 秒）"
    if result.failure:
        return result.failure
    if result.returncode != 0:
        detail = _first_line(result.output())
        return f"退出码 {result.returncode}" + (f"：{detail}" if detail else "")
    return ""


def summary(result: CommandResult) -> str:
    problem = _problem(result)
    if problem:
        return problem
    return _first_line(result.output()) or "（无输出）"


def _status_text(result: CommandResult) -> str:
    if result.failure == "not-found":
        return "未找到工具"
    if result.failure == "timeout":
        return f"超时（{COMMAND_TIMEOUT_SECONDS} 秒）"
    if result.failure:
        return result.failure
    if result.returncode != 0:
        return f"退出码 {result.returncode}"
    return "成功"


def _evidence(result: CommandResult, detail: str) -> str:
    executable = f"（{result.executable}）" if result.executable else ""
    return f"{result.display} → {detail}{executable}"


def cell(value: object, limit: int = 400) -> str:
    text = " ".join(str(value).split())
    if len(text) > limit:
        text = text[: limit - 1].rstrip() + "…"
    return text.replace("|", "\\|")


def code(value: str) -> str:
    return "`" + value.replace("`", "\\`") + "`"


def run_command(
    argv: Sequence[str],
    cwd: Path,
    env_extra: dict[str, str] | None = None,
) -> CommandResult:
    arguments = tuple(argv)
    executable = shutil.which(arguments[0])
    if executable is None:
        return CommandResult(arguments, None, failure="not-found")
    environment = os.environ.copy()
    if env_extra:
        environment.update(env_extra)
    try:
        completed = subprocess.run(
            [executable, *arguments[1:]],
            cwd=cwd,
            env=environment,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=COMMAND_TIMEOUT_SECONDS,
            check=False,
        )
    except subprocess.TimeoutExpired as error:
        return CommandResult(
            arguments,
            executable,
            stdout=_text(error.stdout),
            stderr=_text(error.stderr),
            failure="timeout",
        )
    except OSError as error:
        return CommandResult(arguments, executable, failure=str(error))
    return CommandResult(
        arguments,
        executable,
        completed.returncode,
        completed.stdout or "",
        completed.stderr or "",
    )


def collect_git(cwd: Path) -> GitFacts:
    worktree = run_command(("git", "rev-parse", "--show-toplevel"), cwd, GIT_ENV)
    root = None
    if worktree.ok:
        first = _first_line(worktree.stdout)
        root = Path(first).resolve() if first else None
    if root is None:
        return GitFacts(root, worktree, None, None, None)
    prefix = ("git", "-C", str(root))
    branch = run_command((*prefix, "branch", "--show-current"), cwd, GIT_ENV)
    head = run_command((*prefix, "rev-parse", "HEAD"), cwd, GIT_ENV)
    hooks = run_command((*prefix, "config", "--get", "core.hooksPath"), cwd, GIT_ENV)
    return GitFacts(root, worktree, branch, head, hooks)


def parse_json_with_banner(stdout: str) -> tuple[object | None, str, str]:
    """Return (data, error, note); tolerate only a text preamble before JSON."""
    text = stdout.strip()
    if not text:
        return None, "空输出", ""
    try:
        return json.loads(text), "", ""
    except json.JSONDecodeError as direct_error:
        start = text.find("{")
        if start < 0:
            return None, f"不是合法 JSON（{direct_error.msg}）", ""
        try:
            data = json.loads(text[start:])
        except json.JSONDecodeError as banner_error:
            if start == 0:
                return None, f"不是合法 JSON（{banner_error.msg}）", ""
            return None, f"banner 前缀后的输出不是合法 JSON（{banner_error.msg}）", ""
        note = "检测到 banner 前缀并已跳过" if text[:start].strip() else ""
        return data, "", note


def _json_envelope(result: CommandResult) -> tuple[dict | None, str, str]:
    if not result.ok:
        return None, _status_text(result), ""
    data, error, note = parse_json_with_banner(result.stdout)
    if error:
        return None, error, note
    if not isinstance(data, dict):
        return None, "JSON 顶层不是对象", note
    return data, "", note


def _positive_int(value: str) -> int:
    try:
        number = int(value)
    except ValueError as error:
        raise argparse.ArgumentTypeError("issue 必须是正整数") from error
    if number <= 0:
        raise argparse.ArgumentTypeError("issue 必须是正整数")
    return number


def _expected_head(value: str) -> str:
    if not EXPECTED_HEAD.fullmatch(value):
        raise argparse.ArgumentTypeError("--expect-head 需要 7–40 位十六进制 SHA")
    return value.lower()


def _non_empty(value: str) -> str:
    if not value.strip():
        raise argparse.ArgumentTypeError("值不能为空")
    return value


def _expected_worktree(value: str) -> str:
    _non_empty(value)
    if not os.path.isabs(os.path.expanduser(value)):
        raise argparse.ArgumentTypeError("--expect-worktree 需要绝对路径")
    return value


def build_report(arguments: argparse.Namespace) -> tuple[str, bool]:
    now = datetime.datetime.now().astimezone()
    cwd = Path.cwd()
    git = collect_git(cwd)
    workdir = git.root or cwd
    tools = {name: run_command((name, "--version"), workdir) for name in CORE_TOOLS}
    rows: list[tuple[str, str, str, str]] = []
    blockers: list[str] = []
    not_compared: list[str] = []

    def add_row(label: str, expected: str, actual: str, result: str) -> None:
        rows.append((label, expected, actual, result))

    if git.root is None:
        blockers.append("无法确定 Git worktree")
    else:
        if not git.branch.ok:
            blockers.append("无法读取当前分支")
        if not git.head.ok:
            blockers.append("无法读取当前 HEAD")
        if git.hooks is None:
            blockers.append("无法读取 Git hooks 配置")
        elif not git.hooks.ok and not (git.hooks.returncode == 1 and not git.hooks.output()):
            blockers.append("读取 Git hooks 配置失败")

    for name in CORE_TOOLS:
        result = tools[name]
        actual = _evidence(result, summary(result))
        if result.ok and result.output():
            add_row(f"基础工具 `{name}`", code(f"{name} --version"), cell(actual), "通过")
        else:
            if result.ok:
                blockers.append(f"基础工具 {name} 无版本输出")
            else:
                blockers.append(f"基础工具 {name} 不可用")
            add_row(
                f"基础工具 `{name}`",
                code(f"{name} --version"),
                cell(actual),
                "BLOCKED（" + ("无版本输出" if result.ok else "不可用") + "）",
            )

    branch_text = (
        _first_line(git.branch.stdout) or "（detached HEAD）"
        if git.branch and git.branch.ok
        else summary(git.branch) if git.branch else "未采集"
    )
    head_text = summary(git.head) if git.head else "未采集"
    actual_parts = [
        f"{git.worktree.display} → {summary(git.worktree)}",
        f"{git.branch.display if git.branch else 'git branch --show-current'} → {branch_text}",
        f"{git.head.display if git.head else 'git rev-parse HEAD'} → {head_text}",
    ]
    expected_values = []
    missing_expectations = []
    mismatches = []
    if arguments.expect_worktree is None:
        missing_expectations.append("worktree")
    else:
        expected_values.append(f"worktree={arguments.expect_worktree}")
        actual_root = os.path.realpath(str(git.root)) if git.root else ""
        if actual_root != os.path.realpath(os.path.expanduser(arguments.expect_worktree)):
            mismatches.append("worktree")
    if arguments.expect_branch is None:
        missing_expectations.append("branch")
    else:
        expected_values.append(f"branch={arguments.expect_branch}")
        actual_branch = _first_line(git.branch.stdout) if git.branch and git.branch.ok else ""
        if not arguments.expect_branch.strip() or actual_branch != arguments.expect_branch:
            mismatches.append("branch")
    if arguments.expect_head is None:
        missing_expectations.append("HEAD")
    else:
        expected_values.append(f"HEAD={arguments.expect_head}")
        actual_head = _first_line(git.head.stdout).lower() if git.head and git.head.ok else ""
        if not actual_head.startswith(arguments.expect_head):
            mismatches.append("HEAD")

    git_fact_errors = []
    if git.root is not None:
        if git.branch is None or not git.branch.ok:
            git_fact_errors.append("branch")
        if git.head is None or not git.head.ok:
            git_fact_errors.append("HEAD")
    if git.root is None:
        consistency_result = "BLOCKED（无法确定 Git worktree）"
    elif git_fact_errors:
        consistency_result = "BLOCKED（无法读取：" + "、".join(git_fact_errors) + "）"
    elif mismatches:
        blockers.extend(f"{field} 与期望值不一致" for field in mismatches)
        consistency_result = "不匹配：" + "、".join(mismatches)
    elif missing_expectations:
        not_compared.extend(missing_expectations)
        consistency_result = (
            "部分未比较（未提供：" + "、".join(missing_expectations) + "）"
            if expected_values
            else "未提供期望值（未比较）"
        )
    else:
        consistency_result = "通过"
    expected_text = "；".join(expected_values) if expected_values else "未提供期望值（未比较）"
    add_row(
        "worktree / branch / HEAD 一致",
        cell(expected_text),
        cell("；".join(actual_parts)),
        consistency_result,
    )

    hooks_text = "未采集"
    if git.hooks is not None:
        if git.hooks.ok:
            hooks_text = _first_line(git.hooks.output()) or "（空）"
        elif git.hooks.returncode == 1 and not git.hooks.output():
            hooks_text = "未设置（git config 返回 1）"
        else:
            hooks_text = summary(git.hooks)
        hooks_actual = f"{git.hooks.display} → {hooks_text}"
        if git.hooks.ok or (git.hooks.returncode == 1 and not git.hooks.output()):
            hooks_result = "记录（已设置）" if git.hooks.ok else "记录（未设置）"
        else:
            hooks_result = "BLOCKED（读取失败）"
    else:
        hooks_actual = "Git facts 未采集"
        hooks_result = "未采集"
    add_row("Git hooks 配置", code("git config --get core.hooksPath"), cell(hooks_actual), hooks_result)

    if arguments.probe_dotnet:
        dotnet = run_command(("dotnet", "--version"), workdir, DOTNET_ENV)
        actual = _evidence(dotnet, summary(dotnet))
        if dotnet.ok and dotnet.output():
            add_row("`.NET SDK`（可选探测）", code("dotnet --version"), cell(actual), "通过")
        else:
            blockers.append(".NET SDK 不可用")
            add_row("`.NET SDK`（可选探测）", code("dotnet --version"), cell(actual), "BLOCKED（不可用）")
    else:
        add_row("`.NET SDK`（可选探测）", code("--probe-dotnet"), "未选择", "未运行（不计入结论）")

    if arguments.probe_unity:
        project_file = workdir / "Unity" / "ProjectSettings" / "ProjectVersion.txt"
        project_version = ""
        project_error = ""
        try:
            text = project_file.read_text(encoding="utf-8")
        except (OSError, UnicodeError) as error:
            project_error = f"无法读取项目版本文件：{error}"
        else:
            match = PROJECT_VERSION.search(text)
            if match:
                project_version = match.group(1)
            else:
                project_error = "未找到 m_EditorVersion"
        if project_error:
            blockers.append("Unity 项目版本不可读")
            add_row(
                "Unity 项目版本（可选探测）",
                "读取 `Unity/ProjectSettings/ProjectVersion.txt`",
                cell(project_error),
                "BLOCKED",
            )
        else:
            add_row(
                "Unity 项目版本（可选探测）",
                "读取 `Unity/ProjectSettings/ProjectVersion.txt`",
                cell(f"m_EditorVersion → {project_version}"),
                "通过",
            )

        unity_version = run_command(("unity", "--version"), workdir)
        if unity_version.ok and unity_version.output():
            add_row(
                "Unity CLI 版本（可选探测）",
                code("unity --version"),
                cell(_evidence(unity_version, summary(unity_version))),
                "通过",
            )
        else:
            blockers.append("Unity CLI 不可用")
            add_row(
                "Unity CLI 版本（可选探测）",
                code("unity --version"),
                cell(_evidence(unity_version, summary(unity_version))),
                "BLOCKED（不可用）",
            )

        editors = run_command(
            ("unity", "editors", "--installed", "--format", "json", "--no-banner"), workdir
        )
        editor_data, editor_error, editor_note = _json_envelope(editors)
        editor_actual = f"{editors.display} → {editor_error or '命令成功'}"
        if editor_error:
            blockers.append("Unity Editor 列表不可用")
            add_row(
                "Unity Editor 匹配（可选探测）",
                code("unity editors --installed --format json --no-banner"),
                cell(editor_actual),
                "BLOCKED（" + editor_error + "）",
            )
        else:
            payload = editor_data.get("data") if editor_data else None
            items = payload.get("items") if isinstance(payload, dict) else None
            success = editor_data.get("success")
            success_text = f"success={str(success).lower()}"
            if editor_data.get("success") is not True:
                blockers.append("Unity Editor 列表 success 不为 true")
                add_row(
                    "Unity Editor 匹配（可选探测）",
                    code("unity editors --installed --format json --no-banner"),
                    cell(f"{editors.display} → {success_text}" + ("；" + editor_note if editor_note else "")),
                    "BLOCKED（success 不为 true）",
                )
            elif not isinstance(items, list):
                blockers.append("Unity Editor 列表缺少 data.items")
                add_row(
                    "Unity Editor 匹配（可选探测）",
                    code("unity editors --installed --format json --no-banner"),
                    cell(
                        f"{editors.display} → {success_text}；data.items 缺失"
                        + ("；" + editor_note if editor_note else "")
                    ),
                    "BLOCKED（缺少 data.items）",
                )
            elif not items:
                blockers.append("Unity Editor items 为空")
                add_row(
                    "Unity Editor 匹配（可选探测）",
                    code("unity editors --installed --format json --no-banner"),
                    cell(
                        f"{editors.display} → {success_text}；已安装条目：0"
                        + ("；" + editor_note if editor_note else "")
                    ),
                    "BLOCKED（items 为空）",
                )
            else:
                matches = []
                missing_location = False
                for item in items:
                    if (
                        isinstance(item, dict)
                        and item.get("installed") is True
                        and item.get("version") == project_version
                        and project_version
                    ):
                        location = item.get("location")
                        if isinstance(location, str) and location:
                            matches.append(location)
                        else:
                            missing_location = True
                if project_error:
                    blockers.append("Unity 项目版本缺失，无法匹配 Editor")
                    editor_result = "BLOCKED（项目版本缺失）"
                    match_text = "无法匹配（项目版本缺失）"
                elif missing_location:
                    blockers.append("Unity Editor 匹配项缺少 location")
                    editor_result = "BLOCKED（匹配项缺少 location）"
                    match_text = "匹配项缺少 location"
                elif not matches:
                    blockers.append("Unity Editor 未找到 installed 且版本匹配项")
                    editor_result = "BLOCKED（无匹配 Editor）"
                    match_text = "无匹配"
                elif len(matches) > 1:
                    blockers.append("Unity Editor 有多个版本匹配项")
                    editor_result = "BLOCKED（多个匹配 Editor）"
                    match_text = "多个匹配：" + "；".join(matches)
                else:
                    editor_result = "通过"
                    match_text = matches[0]
                add_row(
                    "Unity Editor 匹配（可选探测）",
                    code("unity editors --installed --format json --no-banner"),
                    cell(
                        f"{editors.display} → {success_text}；{len(items)} 个已安装条目；"
                        f"匹配 {project_version or '（项目版本缺失）'}：{match_text}"
                        + ("；" + editor_note if editor_note else "")
                    ),
                    editor_result,
                )

        license_result = run_command(
            ("unity", "license", "status", "--format", "json", "--no-banner"), workdir
        )
        license_data, license_error, license_note = _json_envelope(license_result)
        license_actual = f"{license_result.display} → {license_error or '命令成功'}"
        if license_error:
            blockers.append("Unity license 命令不可用")
            add_row(
                "Unity license（可选探测）",
                code("unity license status --format json --no-banner"),
                cell(license_actual),
                "BLOCKED（" + license_error + "）",
            )
        else:
            payload = license_data.get("data") if license_data else None
            active = payload.get("active") if isinstance(payload, dict) else None
            licenses = payload.get("licenses") if isinstance(payload, dict) else None
            entry_count = len(licenses) if isinstance(licenses, list) else 0
            if license_data.get("success") is not True:
                blockers.append("Unity license success 不为 true")
                license_verdict = "BLOCKED（success 不为 true）"
            elif active is True:
                license_verdict = "通过"
            elif active is False:
                blockers.append("Unity license active=false")
                license_verdict = "BLOCKED（active=false）"
            else:
                blockers.append("Unity license active 字段缺失或类型错误")
                license_verdict = "BLOCKED（active 缺失或类型错误）"
            add_row(
                "Unity license（可选探测）",
                code("unity license status --format json --no-banner"),
                cell(
                    f"{license_result.display} → success={str(license_data.get('success')).lower()}；"
                    f"active={str(active).lower()}；license 条目 {entry_count}"
                    + ("；" + license_note if license_note else "")
                ),
                license_verdict,
            )

        package_cache = workdir / "Unity" / "Library" / "PackageCache"
        cache_text = "存在" if package_cache.is_dir() else "不存在"
        add_row(
            "Unity PackageCache（可选探测）",
            "检查 `Unity/Library/PackageCache` 目录",
            cell(f"{package_cache} → {cache_text}"),
            "记录（不参与 BLOCKED 判定）",
        )
    else:
        add_row(
            "Unity 可选探测",
            code("--probe-unity"),
            "未选择",
            "未运行（不计入结论）",
        )

    add_row(
        "任务特定构建 / 测试 / Editor 验证",
        "按任务验收决定命令",
        "未运行",
        "调用方填写（本脚本不替代）",
    )
    uncovered = ["任务特定构建/测试", "Editor 批处理启动", "--editor-path 参数形式", "日志路径可写性"]
    unselected = []
    if not arguments.probe_dotnet:
        unselected.append("--probe-dotnet")
    if not arguments.probe_unity:
        unselected.append("--probe-unity")
    add_row(
        "未覆盖 / 环境缺项",
        "按任务边界明确",
        cell(
            "未运行：" + "、".join(uncovered)
            + ("；未选择可选探测：" + "、".join(unselected) if unselected else "")
        ),
        "记录",
    )

    blocked = bool(blockers)
    if blocked:
        conclusion = "BLOCKED（" + "；".join(blockers) + "）"
    else:
        conclusion = "READY（本脚本已选探测通过；任务构建/测试/Editor 验证未运行，不代表已完成）"
        if not_compared:
            conclusion += "；未比较：" + "、".join(not_compared)

    hooks_header = "未采集"
    if git.hooks is not None:
        if git.hooks.ok:
            hooks_header = _first_line(git.hooks.output()) or "（空）"
        elif git.hooks.returncode == 1 and not git.hooks.output():
            hooks_header = "未设置（git config 返回 1）"
        else:
            hooks_header = summary(git.hooks)
    root_text = code(str(git.root)) if git.root else "未确定（无法定位 Git worktree）"
    if git.branch and git.head and git.branch.ok and git.head.ok:
        branch_value = _first_line(git.branch.stdout) or "detached HEAD"
        head_value = _first_line(git.head.stdout) or "未采集"
        branch_head = f"{code(branch_value)} / {code(head_value)}"
    else:
        branch_head = "无法采集"
    zone = now.tzname() or ""
    lines = [
        f"## 环境预检 — {now.strftime('%Y-%m-%d %H:%M %z')} — #{arguments.issue}",
        "",
        f"- 记录时间（时区）：{now.isoformat(timespec='seconds')}" + (f"（{zone}）" if zone else ""),
        f"- 结论：{conclusion}",
        f"- 物理机 / OS / arch：{platform.node()} / {platform.system()} {platform.release()} / {platform.machine()}",
        f"- worktree（绝对路径）：{root_text}",
        f"- branch / HEAD：{branch_head}",
        (
            "- Gate A headAtApproval / 用户同意的 Gate B base：见开工流程游标"
            f"（{code(f'python3 Tools/Workflow/workflow_gate.py kickoff --issue {arguments.issue}')}；本脚本不判定）"
        ),
        f"- planHash：见开工流程游标（{code(f'python3 Tools/Workflow/workflow_gate.py kickoff --issue {arguments.issue}')}；本脚本不判定）",
        f"- Git hooks（{code('git config --get core.hooksPath')}）：{hooks_header}",
        "",
        "| 检查项 | 预期 / 命令形状 | 本机实际值与实测命令 | 结果 / 证据 |",
        "|---|---|---|---|",
    ]
    lines.extend("| " + " | ".join(row) + " |" for row in rows)
    lines.extend(
        [
            "",
            "证据位置：待发布为 issue 评论；发布后由 acceptance map／开工提示引用并填入 URL。",
        ]
    )
    return "\n".join(lines) + "\n", blocked


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description=(
            "只读采集本机 / worktree 环境事实并输出可粘贴的 ## 环境预检 Markdown 草稿；"
            "不写 issue、评论或仓库，不运行任务特定的构建 / 测试 / Editor 验证。"
        )
    )
    parser.add_argument("--issue", type=_positive_int, required=True, help="关联 issue 编号")
    parser.add_argument("--expect-worktree", type=_expected_worktree, help="期望的 worktree 绝对路径")
    parser.add_argument("--expect-branch", type=_non_empty, help="期望的当前分支名")
    parser.add_argument("--expect-head", type=_expected_head, help="期望 HEAD 的 7–40 位十六进制前缀")
    parser.add_argument("--probe-dotnet", action="store_true", help="额外运行 dotnet --version")
    parser.add_argument("--probe-unity", action="store_true", help="额外采集 Unity 版本、Editor、license 与缓存状态")
    arguments = parser.parse_args(argv)
    try:
        report, blocked = build_report(arguments)
    except Exception as error:  # keep usage failures separate from an unexpected probe crash
        print(f"collect_preflight 内部错误：{error}", file=sys.stderr)
        return 2
    print(report, end="")
    return 1 if blocked else 0


if __name__ == "__main__":
    raise SystemExit(main())
