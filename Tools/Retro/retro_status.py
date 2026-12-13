#!/usr/bin/env python3
"""Aggregate environment-improvement candidates from session retrospectives.

The retrospective is the source of truth for each candidate's status:

    **状态（YYYY-MM-DD）：** 未实施 | 部分 | 已实施 | 已放弃 ...

This tool renders one read-only STATUS.md from those lines so progress can be
checked in a single place. Edit the retrospective, then re-run with --write.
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
            explicit = True
        else:
            inline = INLINE_RE.search(block)
            status_date = retro_date if inline else ""
            status_text = inline.group(1).strip() if inline else ""
            explicit = False
        status = normalize(status_text) if status_text else "未标注"
        stale = status == "未标注"
        if status != "未标注" and status_date:
            try:
                age = (dt.date.today() - dt.date.fromisoformat(status_date)).days
                stale = age > STALE_DAYS
            except ValueError:
                stale = True
        rows.append({
            "id": f"ENV-{retro_date}-{int(match.group(1)):02d}",
            "title": title,
            "priority": priority(title),
            "status": status,
            "date": status_date or "-",
            "stale": stale,
            "source": path.name,
            "retro_date": retro_date,
            "detail": " ".join(status_text.split()),
            "explicit": explicit,
        })
    return rows


def collect():
    rows = []
    for path in sorted(RETRO_DIR.glob("Bliss.AgentSessionRetrospective.*.md")):
        rows.extend(parse_file(path))
    priority_rank = {"高": 0, "中高": 1, "中": 2, "低": 3, "待评估": 4, "未标": 5}

    def day(r):
        try:
            return dt.date.fromisoformat(r["retro_date"]).toordinal()
        except ValueError:
            return 0

    rows.sort(key=lambda r: (STATUS_ORDER.index(r["status"]), priority_rank[r["priority"]],
                             -day(r), r["id"]))
    return rows


def cell(text, limit=80):
    text = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", text)
    text = text.replace("`", "").replace("|", "\\|")
    return text if len(text) <= limit else text[: limit - 1] + "…"


def render(rows):
    counts = {s: 0 for s in STATUS_ORDER}
    for r in rows:
        counts[r["status"]] += 1
    stale = sum(1 for r in rows if r["stale"])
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
        + f"；需复核 {stale} 条。",
        "",
        "## 明细",
        "",
        "| ID | 候选 | 优先级 | 状态 | 状态日期 | 复核 | 说明 |",
        "|---|---|---|---|---|---|---|",
    ]
    for r in rows:
        flag = "需复核" if r["stale"] else ""
        ident = f"[{r['id']}]({r['source']})"
        lines.append(
            f"| {ident} | {cell(r['title'], 46)} | {r['priority']} | {r['status']} | "
            f"{r['date']} | {flag} | {cell(r['detail'])} |"
        )
    lines += [
        "",
        "## 维护",
        "",
        "1. 在对应复盘条目下更新 `**状态（YYYY-MM-DD）：**`，写清是未实施、部分、已实施（附证据）还是已放弃。",
        "2. 重新运行 `python3 Tools/Retro/retro_status.py --write` 刷新本表。",
        "3. `python3 Tools/Retro/retro_status.py --check` 可校验本表是否与复盘一致（供 CI 使用）。",
        "4. 进入实施时，在状态行里写关联 issue/commit（如 `#52`、`f92f826`），表格会随说明显示。",
        "",
    ]
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--write", action="store_true", help="写入 STATUS.md")
    group.add_argument("--check", action="store_true", help="校验 STATUS.md 是否为最新")
    parser.add_argument("--open", action="store_true", help="只显示未完成条目")
    args = parser.parse_args()

    rows = collect()
    if args.open:
        rows = [r for r in rows if r["status"] in {"未实施", "部分", "未标注", "待判定"}]
    content = render(rows)

    if args.write:
        STATUS_FILE.write_text(content, encoding="utf-8")
        print(f"wrote {STATUS_FILE.relative_to(ROOT)} ({len(rows)} candidates)")
        return 0
    if args.check:
        current = STATUS_FILE.read_text(encoding="utf-8") if STATUS_FILE.exists() else ""
        if current != content:
            print(f"{STATUS_FILE.relative_to(ROOT)} is stale; run --write", file=sys.stderr)
            return 1
        print("STATUS.md is up to date")
        return 0
    sys.stdout.write(content + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
