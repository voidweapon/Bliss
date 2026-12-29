import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
REVIEW_LOG_TOOL = REPOSITORY_ROOT / "Tools" / "CodeReview" / "review_log.py"


class ReviewLogCliTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)
        self.session = self.root / "task"
        self.reports = self.root / "reports"
        self.reports.mkdir()

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_tool(self, *arguments, cwd=None, check=True):
        result = subprocess.run(
            [sys.executable, str(REVIEW_LOG_TOOL), *arguments],
            cwd=cwd or self.root,
            capture_output=True,
            text=True,
            check=False,
        )
        if check:
            self.assertEqual(result.returncode, 0, result.stderr)
        return result

    def invoke(self, command, *arguments, check=True):
        return self.run_tool(command, "--directory", str(self.session), *arguments, check=check)

    def init_and_start(self, mode="full"):
        self.run_tool("init", "--directory", str(self.session))
        snapshot = self.root / "snapshot"
        snapshot.mkdir()
        (snapshot / "manifest.json").write_text(
            json.dumps(
                {
                    "patch": {"sha256": "a" * 64},
                    "base_commit": "base",
                    "captured_head": "head",
                    "tracked_paths": ["changed.cs"],
                    "untracked_paths": [],
                }
            ),
            encoding="utf-8",
        )
        self.invoke(
            "start-round",
            "--mode",
            mode,
            "--snapshot",
            str(snapshot),
            "--scope",
            "selected change",
        )
        return "R1"

    def test_default_directory_is_local_artifacts_code_review(self):
        result = self.run_tool("init")

        self.assertEqual(result.returncode, 0, result.stderr)
        directory = self.root / "LocalArtifacts" / "code-review"
        self.assertTrue((directory / "review-log.json").is_file())
        self.assertTrue((directory / "review-summary.md").is_file())

    def test_default_directory_uses_worktree_root_from_subdirectory(self):
        subprocess.run(["git", "init", "--quiet"], cwd=self.root, check=True, capture_output=True)
        subdirectory = self.root / "nested"
        subdirectory.mkdir()

        result = self.run_tool("init", cwd=subdirectory)

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertTrue(
            (self.root / "LocalArtifacts" / "code-review" / "review-log.json").is_file()
        )

    def add_report(self, round_id, axis, name, finding_count, text):
        source = self.reports / name
        source.write_text(text, encoding="utf-8")
        result = self.invoke(
            "add-report",
            "--round",
            round_id,
            "--axis",
            axis,
            "--reviewer",
            f"{axis} reviewer",
            "--file",
            str(source),
            "--finding-count",
            str(finding_count),
        )
        return source, result.stdout.split()[1].rstrip(":")

    def new_snapshot(self):
        number = len(list(self.root.glob("snapshot-*"))) + 1
        snapshot = self.root / f"snapshot-{number}"
        snapshot.mkdir()
        (snapshot / "manifest.json").write_text(
            json.dumps(
                {
                    "patch": {"sha256": "a" * 64},
                    "base_commit": "base",
                    "captured_head": "head",
                    "tracked_paths": ["changed.cs"],
                    "untracked_paths": [],
                }
            ),
            encoding="utf-8",
        )
        return snapshot

    def next_round(self, mode="incremental"):
        snapshot = self.new_snapshot()
        result = self.invoke(
            "start-round",
            "--mode",
            mode,
            "--snapshot",
            str(snapshot),
            "--scope",
            "next change",
        )
        return result.stdout.split()[1]

    def complete_round_with_new_finding(self, round_id, item, category=""):
        _, report = self.add_report(
            round_id,
            "Standards",
            f"{round_id}-standards.md",
            1,
            f"{item}\n",
        )
        arguments = [
            "add-finding",
            "--round",
            round_id,
            "--report",
            report,
            "--item",
            item,
        ]
        if category:
            arguments.extend(["--category", category])
        self.invoke(*arguments)
        self.add_report(round_id, "Spec", f"{round_id}-spec.md", 0, "none\n")
        self.invoke("complete-round", "--round", round_id)

    def test_round_records_reports_occurrences_deduplication_and_measured_time(self):
        round_id = self.init_and_start()
        standards_source, standards_report = self.add_report(
            round_id,
            "Standards",
            "standards.md",
            1,
            "Standards finding: invalid owner access.\n",
        )
        self.invoke(
            "add-finding",
            "--round",
            round_id,
            "--report",
            standards_report,
            "--item",
            "Owner access is not serialized.",
        )
        stable_id = "F-001"

        self.invoke("pause", "--round", round_id, "--reason", "Waiting for a decision")
        self.invoke("resume", "--round", round_id)
        spec_source, spec_report = self.add_report(
            round_id,
            "Spec",
            "spec.md",
            1,
            "Spec finding: same owner-access defect.\n",
        )
        self.invoke(
            "add-finding",
            "--round",
            round_id,
            "--report",
            spec_report,
            "--item",
            "The same owner access violates the acceptance criterion.",
            "--finding-id",
            stable_id,
            "--ruling",
            "duplicate",
        )
        self.invoke(
            "set-state",
            "--finding-id",
            stable_id,
            "--state",
            "fixed",
            "--evidence",
            "Regression test passed.",
        )
        self.invoke("complete-round", "--round", round_id)
        self.invoke("verify")

        session = json.loads((self.session / "review-log.json").read_text(encoding="utf-8"))
        review = session["rounds"][0]
        self.assertEqual(review["status"], "completed")
        self.assertGreaterEqual(review["excluded_pause_seconds"], 0)
        self.assertGreaterEqual(review["net_seconds"], 0)
        self.assertEqual([item["id"] for item in review["occurrences"]], ["R1-S-001", "R1-P-001"])
        self.assertEqual(review["occurrences"][1]["finding_id"], stable_id)
        self.assertEqual(
            (self.session / review["reports"][0]["path"]).read_bytes(),
            standards_source.read_bytes(),
        )
        self.assertEqual(
            review["reports"][0]["sha256"],
            hashlib.sha256(standards_source.read_bytes()).hexdigest(),
        )
        self.assertEqual((self.session / review["reports"][1]["path"]).read_bytes(), spec_source.read_bytes())
        summary = (self.session / "review-summary.md").read_text(encoding="utf-8")
        self.assertIn("Duplicate occurrences: 1/2 (50.00%)", summary)
        self.assertIn("Unique valid substantive findings: 1 (fixed 1", summary)
        self.assertIn("Waiting for a decision", summary)
        self.assertNotIn("TODO", summary)

    def test_completed_round_requires_exact_report_occurrence_count(self):
        round_id = self.init_and_start()
        _, report = self.add_report(round_id, "Standards", "standards.md", 1, "One finding\n")
        self.add_report(round_id, "Spec", "spec.md", 0, "No findings\n")

        result = self.invoke("complete-round", "--round", round_id, check=False)

        self.assertNotEqual(result.returncode, 0)
        self.assertIn("declared 1 findings but 0 occurrences", result.stderr)
        self.assertIn("R1-SR1", report)
        self.invoke(
            "set-report-count",
            "--round",
            round_id,
            "--report",
            report,
            "--finding-count",
            "0",
        )
        self.invoke("complete-round", "--round", round_id)
        self.invoke("verify")

    def test_interrupted_round_retains_n_a_instead_of_estimating_duration(self):
        round_id = self.init_and_start("incremental")
        self.invoke("interrupt-round", "--round", round_id, "--reason", "Review was cancelled.")
        self.invoke("verify")

        session = json.loads((self.session / "review-log.json").read_text(encoding="utf-8"))
        review = session["rounds"][0]
        self.assertEqual(review["status"], "interrupted")
        self.assertIsNone(review["completed_at"])
        self.assertIsNone(review["net_seconds"])
        summary = (self.session / "review-summary.md").read_text(encoding="utf-8")
        self.assertIn("Interrupted rounds and legacy records without event timestamps", summary)
        self.assertIn("N/A", summary)
        self.assertIn("Review was cancelled.", summary)

    def test_verify_detects_raw_report_modification(self):
        round_id = self.init_and_start()
        source, report = self.add_report(round_id, "Standards", "standards.md", 0, "No findings\n")
        self.assertTrue(report.startswith("R1-SR"))
        self.add_report(round_id, "Spec", "spec.md", 0, "No findings\n")
        self.invoke("complete-round", "--round", round_id)
        self.invoke("verify")

        raw_copy = self.session / "raw-reports" / f"{report}.md"
        raw_copy.write_text("changed after capture\n", encoding="utf-8")
        result = self.invoke("verify", check=False)

        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Raw report changed", result.stderr)

    def test_marginal_yield_counts_and_stop_hint(self):
        round_id = self.init_and_start()
        _, report = self.add_report(round_id, "Standards", "r1s.md", 1, "one finding\n")
        self.invoke("add-finding", "--round", round_id, "--report", report, "--item", "new defect")
        self.add_report(round_id, "Spec", "r1p.md", 0, "none\n")
        self.invoke("complete-round", "--round", round_id)

        second = self.next_round()
        self.add_report(second, "Standards", "r2s.md", 0, "none\n")
        self.add_report(second, "Spec", "r2p.md", 0, "none\n")
        self.invoke("complete-round", "--round", second)

        third = self.next_round()
        self.add_report(third, "Standards", "r3s.md", 0, "none\n")
        self.add_report(third, "Spec", "r3p.md", 0, "none\n")
        self.invoke("complete-round", "--round", third)

        summary = (self.session / "review-summary.md").read_text(encoding="utf-8")
        self.assertIn("| R1 | full | 1 | 0 | 0 | 0 | 继续 |", summary)
        self.assertIn("| R3 | incremental | 0 | 0 | 0 | 0 | 建议停止 |", summary)
        self.assertIn("建议停止派发新审查轮", summary)
        self.assertIn("Status: **BLOCKED**", summary)

        blocked = self.invoke(
            "start-round",
            "--mode",
            "incremental",
            "--snapshot",
            str(self.new_snapshot()),
            "--scope",
            "should be blocked",
            check=False,
        )
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn("marginal-yield", blocked.stderr)

    def test_stop_gate_blocks_third_full_review_with_new_substantive(self):
        first = self.init_and_start()
        self.complete_round_with_new_finding(first, "first finding")

        second = self.next_round("full")
        self.complete_round_with_new_finding(second, "second finding")

        third = self.next_round("full")
        self.complete_round_with_new_finding(third, "third finding")

        snapshot = self.new_snapshot()
        blocked = self.invoke(
            "start-round",
            "--mode",
            "incremental",
            "--snapshot",
            str(snapshot),
            "--scope",
            "should be blocked",
            check=False,
        )
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn("design-convergence-third-full", blocked.stderr)
        self.assertIn("R3", blocked.stderr)

        summary = (self.session / "review-summary.md").read_text(encoding="utf-8")
        self.assertIn("Status: **BLOCKED**", summary)
        self.assertIn("design-convergence-third-full", summary)

        self.invoke(
            "start-round",
            "--mode",
            "incremental",
            "--snapshot",
            str(snapshot),
            "--scope",
            "user-approved continuation",
            "--stop-gate-user-decision",
            "User confirmed the design convergence checkpoint and approved continuing.",
        )
        session = json.loads((self.session / "review-log.json").read_text(encoding="utf-8"))
        acknowledged = session["stop_gate_acknowledgements"][0]
        self.assertEqual(acknowledged["through_round"], "R3")
        self.assertEqual(acknowledged["through_round_number"], 3)
        self.assertIn(
            "design-convergence-third-full",
            [trigger["code"] for trigger in acknowledged["triggers"]],
        )
        self.invoke("verify")

    def test_stop_gate_blocks_same_category_in_consecutive_completed_reviews(self):
        first = self.init_and_start()
        self.complete_round_with_new_finding(
            first,
            "conditional access is not analyzed",
            "conditional-access",
        )

        second = self.next_round("full")
        self.complete_round_with_new_finding(
            second,
            "conditional access assignment is still not analyzed",
            "conditional-access",
        )

        blocked = self.invoke(
            "start-round",
            "--mode",
            "incremental",
            "--snapshot",
            str(self.new_snapshot()),
            "--scope",
            "should be blocked",
            check=False,
        )
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn("design-convergence-same-category", blocked.stderr)
        self.assertIn("conditional-access", blocked.stderr)

    def test_probe_is_counted_separately_from_new_findings(self):
        round_id = self.init_and_start()
        _, report = self.add_report(round_id, "Standards", "probe.md", 2, "two findings\n")
        self.invoke("add-finding", "--round", round_id, "--report", report, "--item", "reviewer finding")
        self.invoke(
            "add-finding",
            "--round",
            round_id,
            "--report",
            report,
            "--item",
            "implementer probe",
            "--origin",
            "implementer-probe",
        )
        self.add_report(round_id, "Spec", "probe-spec.md", 0, "none\n")
        self.invoke("complete-round", "--round", round_id)

        summary = (self.session / "review-summary.md").read_text(encoding="utf-8")
        self.assertIn("| R1 | full | 1 | 0 | 1 | 0 | 继续 |", summary)

    def test_legacy_occurrence_without_origin_defaults_to_reviewer(self):
        round_id = self.init_and_start()
        _, report = self.add_report(round_id, "Standards", "legacy.md", 1, "one finding\n")
        self.invoke("add-finding", "--round", round_id, "--report", report, "--item", "legacy finding")
        self.add_report(round_id, "Spec", "legacy-spec.md", 0, "none\n")
        self.invoke("complete-round", "--round", round_id)

        log_path = self.session / "review-log.json"
        session = json.loads(log_path.read_text(encoding="utf-8"))
        for review in session["rounds"]:
            for occurrence in review["occurrences"]:
                occurrence.pop("origin", None)
        for finding in session["findings"].values():
            finding.pop("origin", None)
        log_path.write_text(json.dumps(session), encoding="utf-8")

        self.invoke("render")
        self.invoke("verify")
        summary = (self.session / "review-summary.md").read_text(encoding="utf-8")
        self.assertIn("| R1 | full | 1 | 0 | 0 | 0 | 继续 |", summary)

    def test_stop_gate_status_is_read_only_and_tracks_acknowledgement(self):
        def session_files():
            return {
                path.relative_to(self.session).as_posix(): path.read_bytes()
                for path in self.session.rglob("*")
                if path.is_file()
            }

        first = self.init_and_start()
        before = session_files()
        clean = self.invoke("stop-gate-status")
        self.assertEqual(
            json.loads(clean.stdout),
            {"active": False, "acknowledged": False, "triggers": []},
        )
        self.assertEqual(session_files(), before)
        self.complete_round_with_new_finding(first, "first finding")
        second = self.next_round("full")
        self.complete_round_with_new_finding(second, "second finding")
        third = self.next_round("full")
        self.complete_round_with_new_finding(third, "third finding")
        before = session_files()
        active = self.invoke("stop-gate-status")
        active_data = json.loads(active.stdout)
        self.assertTrue(active_data["active"])
        self.assertFalse(active_data["acknowledged"])
        self.assertIn(
            "design-convergence-third-full",
            [trigger["code"] for trigger in active_data["triggers"]],
        )
        self.assertEqual(session_files(), before)
        self.invoke(
            "start-round",
            "--mode",
            "incremental",
            "--snapshot",
            str(self.new_snapshot()),
            "--scope",
            "user-approved continuation",
            "--stop-gate-user-decision",
            "User confirmed continuing after the convergence checkpoint.",
        )
        before = session_files()
        acknowledged = self.invoke("stop-gate-status")
        acknowledged_data = json.loads(acknowledged.stdout)
        self.assertFalse(acknowledged_data["active"])
        self.assertTrue(acknowledged_data["acknowledged"])
        self.assertEqual(acknowledged_data["triggers"], [])
        self.assertEqual(session_files(), before)
        self.invoke("verify")

    def test_init_refuses_existing_log_without_resetting_it(self):
        self.run_tool("init", "--directory", str(self.session))
        before = {
            path.name: path.read_bytes()
            for path in (self.session / "review-log.json", self.session / "review-summary.md")
        }
        duplicate = self.run_tool(
            "init", "--directory", str(self.session), check=False
        )
        self.assertNotEqual(duplicate.returncode, 0)
        self.assertIn("Review log already exists", duplicate.stderr)
        self.assertEqual(
            {
                path.name: path.read_bytes()
                for path in (self.session / "review-log.json", self.session / "review-summary.md")
            },
            before,
        )


if __name__ == "__main__":
    unittest.main()
