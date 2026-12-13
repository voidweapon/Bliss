#!/usr/bin/env bash
# check-ticket.sh — Issue Meta 单票门禁 / 全库审计
#
# 用法:
#   bash scripts/check-ticket.sh 50                 # 单票门禁：不合规退出 1
#   bash scripts/check-ticket.sh --all              # 全库审计：只报告，退出 0
#   bash scripts/check-ticket.sh --all --strict     # 全库审计：新票违规退出 1
#   bash scripts/check-ticket.sh --all --format markdown --output audit.md
#   bash scripts/check-ticket.sh --all --repo owner/name
#
# 状态说明:
#   OK       字段齐全
#   MISSING  新票缺字段（cutoff 之后），--strict 时阻断
#   LEGACY   旧票缺字段（cutoff 之前），只报告不阻断
#   EXEMPT   命中豁免标签，跳过检查
#
# 配置: docs/workflow/meta-audit.yml（缺失时使用内置默认值）
# 依赖: gh（已登录）、python3

set -euo pipefail

PY=python3
command -v python3 >/dev/null 2>&1 || PY=python

exec "$PY" - "$@" <<'PY'
import argparse
import json
import os
import re
import subprocess
import sys

DEFAULTS = {
    "cutoff": "",
    "required_fields": ["Sprint", "Part of", "Acceptance", "Write scope"],
    "exempt_labels": ["legacy", "icebox", "needs-triage", "ready-for-human", "epic"],
    "only_open": True,
    "backfill_batch": 5,
}

FIELDS = ["number", "title", "body", "labels", "createdAt", "state"]

FIELD_PATTERNS = {
    "Sprint": r"^[ \t]*-[ \t]*Sprint[ \t]*:[ \t]*(\S.*)$",
    "Part of": r"^[ \t]*-[ \t]*Part of[ \t]*:[ \t]*#(\d+)",
    "Acceptance": r"^[ \t]*-[ \t]*Acceptance[ \t]*:[ \t]*(\S.*)$",
    "Write scope": r"^[ \t]*-[ \t]*Write scope[ \t]*:[ \t]*(\S.*)$",
    "Blocked by": r"^[ \t]*-[ \t]*Blocked by[ \t]*:[ \t]*(\S.*)$",
}


def load_config(path):
    cfg = {k: (list(v) if isinstance(v, list) else v) for k, v in DEFAULTS.items()}
    if not path or not os.path.exists(path):
        return cfg
    with open(path, encoding="utf-8") as fh:
        for raw in fh:
            line = raw.split("#", 1)[0].strip()
            if not line or ":" not in line:
                continue
            key, val = line.split(":", 1)
            key, val = key.strip(), val.strip()
            if key not in cfg:
                continue
            if val.startswith("[") and val.endswith("]"):
                items = [x.strip().strip('"').strip("'") for x in val[1:-1].split(",")]
                cfg[key] = [x for x in items if x]
            elif val.lower() in ("true", "false"):
                cfg[key] = val.lower() == "true"
            else:
                cfg[key] = val.strip('"').strip("'")
    return cfg


def run(cmd):
    proc = subprocess.run(cmd, capture_output=True, text=True)
    if proc.returncode != 0:
        sys.stderr.write(proc.stderr or proc.stdout or "command failed\n")
        sys.exit(2)
    return proc.stdout


def detect_repo():
    try:
        proc = subprocess.run(
            ["git", "remote", "get-url", "origin"], capture_output=True, text=True
        )
    except FileNotFoundError:
        return None
    if proc.returncode != 0:
        return None
    match = re.search(r"github\.com[:/]([^/\s]+/[^/\s]+?)(?:\.git)?$", proc.stdout.strip())
    return match.group(1) if match else None


def missing_fields(body, required):
    body = body or ""
    missing = []
    for field in required:
        pattern = FIELD_PATTERNS.get(field)
        if pattern is None:
            pattern = r"^[ \t]*-[ \t]*" + re.escape(field) + r"[ \t]*:[ \t]*(\S.*)$"
        if not re.search(pattern, body, re.MULTILINE):
            missing.append(field)
    return missing


def classify(issue, cfg):
    """返回 (kind, reason)：kind 为 None / 'legacy' / 'exempt'。"""
    labels = {str(label.get("name", "")).lower() for label in issue.get("labels", [])}
    hits = sorted(labels & {str(x).lower() for x in cfg["exempt_labels"]})
    if hits:
        return "exempt", "label:" + ",".join(hits)
    cutoff = str(cfg.get("cutoff") or "").strip()
    created = str(issue.get("createdAt") or "")[:10]
    if cutoff and created and created < cutoff:
        return "legacy", "before-cutoff"
    return None, None


def fetch_one(repo, number):
    return json.loads(
        run(["gh", "issue", "view", str(number), "--repo", repo, "--json", ",".join(FIELDS)])
    )


def fetch_all(repo):
    return json.loads(
        run(
            [
                "gh", "issue", "list", "--repo", repo, "--state", "open",
                "--limit", "200", "--json", ",".join(FIELDS),
            ]
        )
    )


def evaluate(issues, cfg, apply_exemptions):
    rows = []
    for issue in issues:
        kind, reason = classify(issue, cfg) if apply_exemptions else (None, None)
        missing = [] if kind == "exempt" else missing_fields(issue.get("body"), cfg["required_fields"])
        rows.append(
            {
                "number": issue.get("number"),
                "title": issue.get("title", ""),
                "missing": missing,
                "kind": kind,
                "reason": reason,
            }
        )
    return rows


def status_of(row):
    if row["kind"] == "exempt":
        return "EXEMPT"
    if row["kind"] == "legacy":
        return "LEGACY" if row["missing"] else "LEGACY-OK"
    return "MISSING" if row["missing"] else "OK"


def render_table(rows):
    lines = [f"{'#':>5}  {'STATUS':<10}  {'DETAIL':<38}  TITLE", "-" * 100]
    for row in rows:
        detail = row["reason"] if row["kind"] == "exempt" else ", ".join(row["missing"])
        lines.append(f"{row['number']:>5}  {status_of(row):<10}  {detail:<38}  {row['title']}")
    return "\n".join(lines) + "\n"


def render_markdown(repo, rows):
    violations = [r for r in rows if r["kind"] is None and r["missing"]]
    legacy = [r for r in rows if r["kind"] == "legacy" and r["missing"]]
    exempted = [r for r in rows if r["kind"] == "exempt"]
    compliant = len(rows) - len(violations) - len(legacy) - len(exempted)
    lines = [
        f"## Issue Meta Audit — {repo}",
        "",
        f"- 检查: {len(rows)}",
        f"- 合规: {compliant}",
        f"- 新票违规（阻断）: {len(violations)}",
        f"- 旧票待补（不阻断）: {len(legacy)}",
        f"- 豁免: {len(exempted)}",
        "",
    ]
    if violations:
        lines += ["### 新票违规（必须补齐）", "", "| # | 缺失字段 | 标题 |", "|---|---|---|"]
        for row in violations:
            title = str(row["title"]).replace("|", "\\|")
            lines.append(f"| #{row['number']} | {', '.join(row['missing'])} | {title} |")
    else:
        lines.append("新票均合规。")
    if legacy:
        lines += ["", "### 过渡期旧票（只报告，不阻断）", "", "| # | 缺失字段 | 标题 |", "|---|---|---|"]
        for row in legacy:
            title = str(row["title"]).replace("|", "\\|")
            lines.append(f"| #{row['number']} | {', '.join(row['missing'])} | {title} |")
    if exempted:
        lines += ["", "### 豁免明细", "", "| # | 原因 | 标题 |", "|---|---|---|"]
        for row in exempted:
            title = str(row["title"]).replace("|", "\\|")
            lines.append(f"| #{row['number']} | {row['reason']} | {title} |")
    return "\n".join(lines) + "\n"


def render_json(rows):
    return json.dumps(rows, ensure_ascii=False, indent=2) + "\n"


def emit(text, output):
    if output:
        with open(output, "w", encoding="utf-8") as fh:
            fh.write(text)
    else:
        sys.stdout.write(text)


def main():
    parser = argparse.ArgumentParser(
        prog="check-ticket.sh",
        description="检查 GitHub issue 是否包含 ticket Meta 字段。",
    )
    parser.add_argument("issue", nargs="?", type=int, help="单个 issue 编号（门禁模式）")
    parser.add_argument("--all", action="store_true", dest="scan_all", help="全库审计模式")
    parser.add_argument("--strict", action="store_true", help="全库模式下新票有违规返回 1")
    parser.add_argument("--repo", help="owner/name；缺省时用 GH_REPO 或 git remote")
    parser.add_argument(
        "--config", default="docs/workflow/meta-audit.yml", help="审计配置路径"
    )
    parser.add_argument(
        "--format", choices=["table", "markdown", "json"], default="table"
    )
    parser.add_argument("--output", help="把报告写到文件")
    args = parser.parse_args()

    if args.issue is None and not args.scan_all:
        parser.error("请提供 issue 编号，或使用 --all")
    if args.issue is not None and args.scan_all:
        parser.error("issue 编号与 --all 不能同时使用")

    repo = args.repo or os.environ.get("GH_REPO") or detect_repo()
    if not repo:
        sys.stderr.write("无法确定仓库：请用 --repo owner/name，或设置 GH_REPO\n")
        return 2

    cfg = load_config(args.config)

    if args.scan_all:
        rows = evaluate(fetch_all(repo), cfg, apply_exemptions=True)
        if args.format == "markdown":
            text = render_markdown(repo, rows)
        elif args.format == "json":
            text = render_json(rows)
        else:
            text = render_table(rows)
        emit(text, args.output)
        violations = [r for r in rows if r["kind"] is None and r["missing"]]
        if args.strict and violations:
            return 1
        return 0

    issue = fetch_one(repo, args.issue)
    missing = missing_fields(issue.get("body"), cfg["required_fields"])
    if missing:
        print(f"Issue #{issue['number']} — {issue.get('title', '')}")
        print(f"缺失字段: {', '.join(missing)}")
        print("参考模板: docs/templates/ticket.md")
        print(f"修复后重跑: bash scripts/check-ticket.sh {issue['number']}")
        return 1
    print(f"Issue #{issue['number']} 合规。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
PY
