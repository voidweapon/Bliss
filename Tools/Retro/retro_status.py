#!/usr/bin/env python3
"""Aggregate environment-improvement candidates from session retrospectives.

The retrospective is the source of truth for each candidate's status:

    **状态（YYYY-MM-DD）：** 未实施 | 部分 | 已实施 | 已放弃 ...

This tool renders one read-only STATUS.md from those lines so progress can be
checked in a single place. Edit the retrospective, then re-run with --write.

Views:
    STATUS.md groups open items by priority and keeps a separate 需复核 list.
    --open / --priority 中,低 / --review print filtered tables to stdout.
"""

import argparse
import datetime as dt
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RETRO_DIR = ROOT / "docs/agents/sessions/retrospectives"
STATUS_FILE = RETRO_DIR / "STATUS.md"
STALE_DAYS = 14

STATUS_RE = re.compile(r"\*\*状态（([^）]+)）[：:]\*\*\s*(.+)")
INLINE_RE = re.compile(r"状态[：:]\s*([^。\n]+)")
CANDIDATE_RE = re.compile(r"^### (\d+)\.\s*(.+?)\s*$", re.M)
DATE_RE = re.compile(r"(\d{4}-\d{2}-\d{2})")

STATUS_ORDER = ["未实施", "部分", "未标注", "待判定", "已实施", "已放弃"]
OPEN_STATUS = {"未实施", "部分", "未标注", "待判定"}
PRIORITY_ORDER = ["高", "中高", "中", "低", "待评估", "未标"]


def normalize(text):
    if re.search(r"已放弃|撤回|不实施|不做", text):
        return "已放弃"
    if "部分" in text:
        return "部分"
    if re.search(r"尚未|未实施|未落地|未执行|未做|未完成|待实施", text):
        return "未实施"
    if re.search(r"已实施|已落地|已完成|已通过|已创建|已将|已达成", text):
        return "已实施"
    return "待判定"


def priority(title):
    head = title.split("：", 1)[0].strip()
    return head if head in {"高", "中高", "中", "低", "待评估"} else "未标"


def parse_file(path):
    text = path.read_text(encoding="utf-8")
    date_match = DATE_RE.search(path.name)
    retro_date = date_match.group(1) if date_match else ""
    rows = []
    starts = list(CANDIDATE_RE.finditer(text))
    for i, match in enumerate(starts):
        end = starts[i + 1].start() if i + 1 < len(starts) else len(text)
        block = text[match.end():end]
        title = match.group(2).strip()
        status_matches = STATUS_RE.findall(block)
        if status_matches:
            status_date, status_text = status_matches[-1][0].strip(), status_matches[-1][1].strip()
        else:
            inline = INLINE_RE.search(block)
            status_date = retro_date if inline else ""
            status_text = inline.group(1).strip() if inline else ""
        status = normalize(status_text) if status_text else "未标注"
        age = None
        if status != "未标注" and status_date:
            try:
                age = (dt.date.today() - dt.date.fromisoformat(status_date)).days
            except ValueError:
                age = None
        stale = status == "未标注" or (age is not None and age > STALE_DAYS)
        if status == "未标注":
            reason = "没有状态行"
        elif age is None:
            reason = "状态日期无法解析"
        elif age > STALE_DAYS:
            reason = f"状态已 {age} 天未更新"
        else:
            reason = ""
        rows.append({
            "id": f"ENV-{retro_date}-{int(match.group(1)):02d}",
            "title": title,
            "priority": priority(title),
            "status": status,
            "date": status_date or "-",
            "stale": stale,
            "reason": reason,
            "source": path.name,
            "retro_date": retro_date,
            "detail": " ".join(status_text.split()),
        })
    return rows


def day(row):
    try:
        return dt.date.fromisoformat(row["retro_date"]).toordinal()
    except ValueError:
        return 0


def collect():
    rows = []
    for path in sorted(RETRO_DIR.glob("Bliss.AgentSessionRetrospective.*.md")):
        rows.extend(parse_file(path))
    return rows


def sort_rows(rows):
    priority_rank = {p: i for i, p in enumerate(PRIORITY_ORDER)}
    return sorted(rows, key=lambda r: (STATUS_ORDER.index(r["status"]),
                                       priority_rank[r["priority"]], -day(r), r["id"]))


def cell(text, limit=80):
    text = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", text)
    text = text.replace("`", "").replace("|", "\\|")
    return text if len(text) <= limit else text[: limit - 1] + "…"


def table(rows):
    lines = ["| ID | 候选 | 状态 | 状态日期 | 说明 |", "|---|---|---|---|---|"]
    for r in rows:
        ident = f"[{r['id']}]({r['source']})"
        lines.append(f"| {ident} | {cell(r['title'], 46)} | {r['status']} | {r['date']} | {cell(r['detail'])} |")
    return "\n".join(lines)


def review_table(rows):
    lines = ["| ID | 候选 | 优先级 | 状态 | 状态日期 | 原因 |", "|---|---|---|---|---|---|"]
    for r in rows:
        ident = f"[{r['id']}]({r['source']})"
        lines.append(f"| {ident} | {cell(r['title'], 40)} | {r['priority']} | {r['status']} | {r['date']} | {r['reason']} |")
    return "\n".join(lines)


def render(rows):
    rows = sort_rows(rows)
    counts = {s: 0 for s in STATUS_ORDER}
    for r in rows:
        counts[r["status"]] += 1
    stale = [r for r in rows if r["stale"]]
    open_rows = [r for r in rows if r["status"] in OPEN_STATUS]
    done_rows = [r for r in rows if r["status"] not in OPEN_STATUS]

    lines = [
        "# 环境改进建议进度总表",
        "",
        "> 自动生成，请勿手工编辑：`python3 Tools/Retro/retro_status.py --write`。",
        "> 状态来源：各复盘条目下的 `**状态（日期）：**` 行；「次级观察」不在表中。",
        f"> 「需复核」= 没有状态行，或状态日期超过 {STALE_DAYS} 天。",
        "",
        "## 总览",
        "",
        f"- 候选 {len(rows)} 条："
        + "、".join(f"{s} {counts[s]}" for s in STATUS_ORDER if counts[s])
        + f"；需复核 {len(stale)} 条。",
        "",
        "## 未完成（按优先级）",
        "",
    ]
    for pri in PRIORITY_ORDER:
        group = [r for r in open_rows if r["priority"] == pri]
        if not group:
            continue
        lines += [f"### {pri}", "", table(group), ""]
    if not open_rows:
        lines += ["（无）", ""]

    lines += ["## 已实施 / 已放弃", "", table(done_rows) if done_rows else "（无）", ""]
    lines += ["## 需复核", "", review_table(stale) if stale else "（无）", ""]
    lines += [
        "## 视图与维护",
        "",
        "```bash",
        "python3 Tools/Retro/retro_status.py            # 完整视图（本文件）",
        "python3 Tools/Retro/retro_status.py --open     # 只看未完成",
        "python3 Tools/Retro/retro_status.py --priority 中,低   # 只看指定优先级",
        "python3 Tools/Retro/retro_status.py --review   # 只看需复核",
        "python3 Tools/Retro/retro_status.py --write    # 更新本文件",
        "python3 Tools/Retro/retro_status.py --check    # 校验本文件是否最新（供 CI）",
        "```",
        "",
        "状态更新写在对应复盘条目下（`**状态（YYYY-MM-DD）：**`），提交前重跑 `--write`；"
        "进入实施时在状态行写关联 issue/commit（如 `#52`、`f92f826`）。",
        "",
    ]
    return "\n".join(lines)


def filtered(rows, args):
    rows = sort_rows(rows)
    if args.open:
        rows = [r for r in rows if r["status"] in OPEN_STATUS]
    if args.review:
        rows = [r for r in rows if r["stale"]]
    if args.priority:
        wanted = {p.strip() for p in args.priority.split(",") if p.strip()}
        rows = [r for r in rows if r["priority"] in wanted]
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--write", action="store_true", help="写入 STATUS.md")
    group.add_argument("--check", action="store_true", help="校验 STATUS.md 是否为最新")
    parser.add_argument("--open", action="store_true", help="只显示未完成条目")
    parser.add_argument("--review", action="store_true", help="只显示需复核条目")
    parser.add_argument("--priority", help="只看指定优先级，逗号分隔，如 中,低")
    args = parser.parse_args()

    rows = collect()
    if args.write:
        STATUS_FILE.write_text(render(rows), encoding="utf-8")
        print(f"wrote {STATUS_FILE.relative_to(ROOT)} ({len(rows)} candidates)")
        return 0
    if args.check:
        current = STATUS_FILE.read_text(encoding="utf-8") if STATUS_FILE.exists() else ""
        if current != render(rows):
            print(f"{STATUS_FILE.relative_to(ROOT)} is stale; run --write", file=sys.stderr)
            return 1
        print("STATUS.md is up to date")
        return 0
    if args.open or args.review or args.priority:
        selected = filtered(rows, args)
        print(table(selected) if selected else "（无）")
        return 0
    sys.stdout.write(render(rows) + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
