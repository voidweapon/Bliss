#!/usr/bin/env python3
"""Run jscpd over test and benchmark sources and print a duplication summary.

Report-only by default: exits 0 unless --max-percentage is exceeded. The jscpd
version is pinned so local and CI numbers stay comparable.
"""

import argparse
import json
import subprocess
import sys
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[2]
REPORT_DIRECTORY = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "duplication-report"
REPORT_PATH = REPORT_DIRECTORY / "jscpd-report.json"
SOURCES = ("Bliss.UnitTest", "BlissBenchMark")
JSCPD_VERSION = "5.4.3"


def run_jscpd():
    REPORT_DIRECTORY.mkdir(parents=True, exist_ok=True)
    command = ["npx", "--yes", f"jscpd@{JSCPD_VERSION}", "--config", ".jscpd.json", *SOURCES]
    return subprocess.run(command, cwd=REPOSITORY_ROOT, check=False)


def load_report(path=REPORT_PATH):
    return json.loads(Path(path).read_text(encoding="utf-8"))


def summarize(report):
    totals = report["statistics"]["total"]
    return {
        "clones": totals["clones"],
        "duplicated_lines": totals["duplicatedLines"],
        "lines": totals["lines"],
        "percentage": totals["percentage"],
        "percentage_tokens": totals.get("percentageTokens", 0.0),
        "sources": totals.get("sources", 0),
    }


def top_clones(report, limit=10):
    clones = sorted(report.get("duplicates", []), key=lambda clone: clone.get("lines", 0), reverse=True)
    result = []
    for clone in clones[:limit]:
        result.append({
            "lines": clone.get("lines", 0),
            "tokens": clone.get("tokens", 0),
            "first": f"{clone['firstFile']['name']}:{clone['firstFile']['start']}",
            "second": f"{clone['secondFile']['name']}:{clone['secondFile']['start']}",
        })
    return result


def render(summary, clones):
    print(f"jscpd: {summary['clones']} clone(s), {summary['duplicated_lines']}/{summary['lines']} lines "
          f"({summary['percentage']:.2f}%), tokens {summary['percentage_tokens']:.2f}%, sources {summary['sources']}")
    for clone in clones:
        print(f"  {clone['lines']} lines / {clone['tokens']} tokens: {clone['first']} -> {clone['second']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", default=str(REPORT_PATH), help="parse an existing jscpd JSON report")
    parser.add_argument("--no-run", action="store_true", help="skip invoking jscpd")
    parser.add_argument("--max-percentage", type=float, help="fail when duplicated line percentage exceeds this value")
    parser.add_argument("--top", type=int, default=10)
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()

    if not arguments.no_run:
        result = run_jscpd()
        if result.returncode != 0:
            print("check_duplication: jscpd failed; install Node/npm or run with network access.", file=sys.stderr)
            return 2
    if not Path(arguments.report).is_file():
        print(f"check_duplication: report not found: {arguments.report}", file=sys.stderr)
        return 2

    report = load_report(arguments.report)
    summary = summarize(report)
    clones = top_clones(report, arguments.top)
    if arguments.json:
        print(json.dumps({"summary": summary, "clones": clones}, ensure_ascii=False, indent=2))
    else:
        render(summary, clones)
    if arguments.max_percentage is not None and summary["percentage"] > arguments.max_percentage:
        print(f"check_duplication: {summary['percentage']:.2f}% exceeds {arguments.max_percentage:.2f}%", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
