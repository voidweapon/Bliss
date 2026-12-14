import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CHECKER = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "check_duplication.py"

SPEC = importlib.util.spec_from_file_location("check_duplication", CHECKER)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)

SAMPLE = {
    "statistics": {
        "total": {
            "clones": 2,
            "duplicatedLines": 20,
            "lines": 200,
            "percentage": 10.0,
            "percentageTokens": 12.5,
            "sources": 3,
        }
    },
    "duplicates": [
        {
            "lines": 6,
            "tokens": 40,
            "firstFile": {"name": "A.cs", "start": 3},
            "secondFile": {"name": "B.cs", "start": 9},
        },
        {
            "lines": 14,
            "tokens": 90,
            "firstFile": {"name": "C.cs", "start": 1},
            "secondFile": {"name": "D.cs", "start": 5},
        },
    ],
}


class CheckDuplicationTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.report = Path(self.temporary_directory.name) / "jscpd-report.json"
        self.report.write_text(json.dumps(SAMPLE), encoding="utf-8")

    def tearDown(self):
        self.temporary_directory.cleanup()

    def test_summarize_reads_totals(self):
        summary = MODULE.summarize(SAMPLE)
        self.assertEqual(summary["clones"], 2)
        self.assertEqual(summary["duplicated_lines"], 20)
        self.assertEqual(summary["percentage"], 10.0)
        self.assertEqual(summary["percentage_tokens"], 12.5)

    def test_top_clones_sorts_by_lines_and_limits(self):
        clones = MODULE.top_clones(SAMPLE, 1)
        self.assertEqual(len(clones), 1)
        self.assertEqual(clones[0]["lines"], 14)
        self.assertEqual(clones[0]["first"], "C.cs:1")
        self.assertEqual(clones[0]["second"], "D.cs:5")

    def test_report_only_passes_by_default(self):
        result = subprocess.run(
            [sys.executable, str(CHECKER), "--no-run", "--report", str(self.report)],
            capture_output=True, text=True, check=False, cwd=REPOSITORY_ROOT,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("10.00%", result.stdout)

    def test_max_percentage_fails_when_exceeded(self):
        result = subprocess.run(
            [sys.executable, str(CHECKER), "--no-run", "--report", str(self.report), "--max-percentage", "5"],
            capture_output=True, text=True, check=False, cwd=REPOSITORY_ROOT,
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("exceeds", result.stderr)

    def test_missing_report_returns_two(self):
        result = subprocess.run(
            [sys.executable, str(CHECKER), "--no-run", "--report", str(self.report) + ".missing"],
            capture_output=True, text=True, check=False, cwd=REPOSITORY_ROOT,
        )
        self.assertEqual(result.returncode, 2)


if __name__ == "__main__":
    unittest.main()
