import hashlib
import importlib.util
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import types
import unittest
from contextlib import redirect_stderr, redirect_stdout
from datetime import datetime, timezone
from pathlib import Path
from unittest import mock

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CLI = REPOSITORY_ROOT / "Tools" / "Workflow" / "workflow_gate.py"
DEFINITION_DIRECTORY = REPOSITORY_ROOT / "Tools" / "Workflow" / "definitions" / "issue-delivery"
DEFINITION = DEFINITION_DIRECTORY / "v1.json"
V2_DEFINITION = DEFINITION_DIRECTORY / "v2.json"
REVIEW_SNAPSHOT = REPOSITORY_ROOT / "Tools" / "CodeReview" / "review_snapshot.py"
ISSUE = 170


class WorkflowGateTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)
        self.run_git("init", "-q", "-b", "main")
        self.run_git("config", "user.email", "workflow@example.test")
        self.run_git("config", "user.name", "Workflow Test")
        tools = self.root / "Tools" / "Workflow"
        tools.mkdir(parents=True)
        definitions = tools / "definitions" / "issue-delivery"
        definitions.mkdir(parents=True)
        shutil.copy2(DEFINITION, definitions / "v1.json")
        shutil.copy2(CLI, tools / "workflow_gate.py")
        code_review = self.root / "Tools" / "CodeReview"
        code_review.mkdir(parents=True)
        (code_review / "review_log.py").write_text(
            "import json, pathlib, sys\n"
            "root = pathlib.Path(__file__).resolve().parents[2]\n"
            "artifacts = root / 'LocalArtifacts/code-review'\n"
            "if sys.argv[1:2] == ['stop-gate-status']:\n"
            "    active = (artifacts / 'stop-gate-active').exists()\n"
            "    acknowledged = (artifacts / 'stop-gate-ack').exists()\n"
            "    print(json.dumps({'active': active, 'acknowledged': acknowledged, 'triggers': []}))\n"
            "    sys.exit(0)\n"
            "marker = root / 'LocalArtifacts/code-review/verify-rc'\n"
            "if marker.exists():\n"
            "    print('review log stub failure', file=sys.stderr)\n"
            "    sys.exit(int(marker.read_text().strip() or '1'))\n"
            "sys.exit(0)\n",
            encoding="utf-8",
        )
        shutil.copytree(REPOSITORY_ROOT / ".githooks", self.root / ".githooks")
        self.write("src/app.txt", "base\n")
        self.write("src/lib.txt", "base lib\n")
        self.write("src/replaced.txt", "base replaced\n")
        self.run_git("add", ".")
        self.run_git("commit", "-q", "-m", "initial")
        self.base = self.head()
        self.fake_bin = self.root / "fake-bin"
        self.fake_bin.mkdir()
        (self.fake_bin / "gh").write_text(
            '#!/bin/sh\n'
            'if [ -n "${FAKE_GH_LOG:-}" ]; then printf "%s\\n" "$*" >> "$FAKE_GH_LOG"; fi\n'
            'if [ -n "${FAKE_GH_FAIL:-}" ]; then exit 1; fi\n'
            'cat "$FAKE_GH_ISSUE_JSON"\n',
            encoding="utf-8",
        )
        (self.fake_bin / "gh").chmod(0o755)
        self.issue_json = self.root / "issue.json"
        self.issue_json.write_text(json.dumps({"body": "issue", "comments": []}), encoding="utf-8")

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_git(self, *arguments, env=None):
        result = subprocess.run(
            ["git", *arguments], cwd=self.root, env=env, capture_output=True, text=True, check=False
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return result

    def git_result(self, *arguments, env=None):
        return subprocess.run(
            ["git", *arguments], cwd=self.root, env=env, capture_output=True, text=True, check=False
        )

    def head(self):
        return self.run_git("rev-parse", "HEAD").stdout.strip()

    def write(self, relative, content):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")
        return path

    def enable_v2(self):
        definitions = self.root / "Tools" / "Workflow" / "definitions" / "issue-delivery"
        shutil.copy2(V2_DEFINITION, definitions / "v2.json")

    def set_stop_gate_status(self, *, active=False, acknowledged=False):
        for name in ("stop-gate-active", "stop-gate-ack"):
            marker = self.root / "LocalArtifacts" / "code-review" / name
            if marker.exists():
                marker.unlink()
        if active:
            self.write("LocalArtifacts/code-review/stop-gate-active", "1\n")
        if acknowledged:
            self.write("LocalArtifacts/code-review/stop-gate-ack", "1\n")

    def review_log_path(self):
        return self.root / "LocalArtifacts" / "code-review" / "review-log.json"

    def initialize_review_log(self):
        result = subprocess.run(
            [
                sys.executable,
                str(REPOSITORY_ROOT / "Tools" / "CodeReview" / "review_log.py"),
                "init",
                "--directory",
                str(self.root / "LocalArtifacts" / "code-review"),
            ],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)

    def archive_review_log(self, issue=ISSUE):
        source = self.review_log_path()
        destination = (
            self.root
            / "LocalArtifacts"
            / "code-review"
            / "archive"
            / f"issue-{issue}"
            / "review-log.json"
        )
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(source), str(destination))
        return destination

    def write_stop_gate_trigger_log(self):
        self.write_json(
            "LocalArtifacts/code-review/review-log.json",
            {
                "version": 1,
                "created_at": datetime.now(timezone.utc).isoformat(),
                "rounds": [
                    {
                        "id": f"R{number}",
                        "status": "completed",
                        "mode": "full",
                        "occurrences": [
                            {
                                "finding_id": f"F-00{number}",
                                "ruling": "valid",
                                "kind": "substantive",
                                "origin": "reviewer",
                            }
                        ],
                    }
                    for number in range(1, 4)
                ],
                "findings": {f"F-00{number}": {} for number in range(1, 4)},
                "next_finding": 4,
                "stop_gate_acknowledgements": [],
            },
        )

    def review_log_bytes(self):
        return self.review_log_path().read_bytes()

    def v2_review(self, gate_b=True):
        self.enable_v2()
        result = self.bind()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.prepare_review(gate_b=gate_b)

    def environment(self, extra=None):
        environment = os.environ.copy()
        environment["PATH"] = str(self.fake_bin) + os.pathsep + environment["PATH"]
        environment["FAKE_GH_ISSUE_JSON"] = str(self.issue_json)
        environment["PYTHONDONTWRITEBYTECODE"] = "1"
        if extra:
            environment.update(extra)
        return environment

    def cli(self, *arguments, extra_env=None):
        return subprocess.run(
            [sys.executable, str(self.root / "Tools" / "Workflow" / "workflow_gate.py"), *arguments],
            cwd=self.root,
            env=self.environment(extra_env),
            capture_output=True,
            text=True,
            check=False,
        )

    def bind(self, *extra):
        return self.cli("bind", "--issue", str(ISSUE), *extra)

    def binding_file(self):
        return Path(self.run_git("rev-parse", "--absolute-git-dir").stdout.strip()) / "bliss-workflow-instance.json"

    def binding(self):
        return json.loads(self.binding_file().read_text(encoding="utf-8"))

    def plan_hash(self):
        path = self.root / ".review-git" / "issues" / f"#{ISSUE}" / "plan" / "plan.md"
        return hashlib.sha256(path.read_bytes()).hexdigest()

    def write_gate_a(self, head_at_approval=None, issue=ISSUE):
        self.write(f".review-git/issues/#{issue}/plan/plan.md", "# plan\n")
        state = {
            "issue": issue,
            "kind": "plan",
            "status": "closed",
            "verdict": "PASS",
            "planHash": self.plan_hash(),
            "headAtApproval": head_at_approval or self.base,
        }
        self.write_json(f".review-git/issues/#{issue}/plan/state.json", state)
        return state

    def write_gate_b(self, issue=ISSUE, base=None, snapshot="snapshots/round-1"):
        state = {
            "issue": issue,
            "kind": "implementation",
            "status": "closed",
            "verdict": "PASS",
            "blockingCount": 0,
            "planHash": self.plan_hash(),
            "base": base or self.base,
            "snapshot": snapshot,
        }
        self.write_json(f".review-git/issues/#{issue}/implementation/state.json", state)
        return state

    def write_json(self, relative, data):
        self.write(relative, json.dumps(data, ensure_ascii=False, indent=2) + "\n")

    def write_review_log(self, findings=None, created_at=None):
        self.write_json(
            "LocalArtifacts/code-review/review-log.json",
            {
                "version": 1,
                "created_at": created_at or datetime.now(timezone.utc).isoformat(),
                "rounds": [],
                "findings": findings or {},
            },
        )

    def capture_review_snapshot(self, tracked, untracked=(), issue=ISSUE):
        arguments = [
            sys.executable, str(REVIEW_SNAPSHOT), "capture", "--base", self.base,
        ]
        for path in tracked:
            arguments += ["--tracked", path]
        for path in untracked:
            arguments += ["--untracked", path]
        result = subprocess.run(
            arguments, cwd=self.root, env=self.environment(), capture_output=True, text=True, check=False
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        source = self.root / "LocalArtifacts" / "code-review" / "snapshot-r1"
        destination = self.root / ".review-git" / "issues" / f"#{issue}" / "implementation" / "snapshots" / "round-1"
        shutil.copytree(source, destination)
        return "snapshots/round-1"

    def prepare_review(
        self,
        tracked_changes=None,
        untracked_changes=None,
        gate_b=True,
        head_at_approval=None,
        findings=None,
    ):
        tracked_changes = tracked_changes if tracked_changes is not None else {"src/app.txt": "reviewed\n"}
        untracked_changes = untracked_changes or {}
        self.write_gate_a(head_at_approval=head_at_approval)
        for path, content in tracked_changes.items():
            self.write(path, content)
        for path, content in untracked_changes.items():
            self.write(path, content)
        snapshot = self.capture_review_snapshot(
            list(tracked_changes), list(untracked_changes)
        )
        if gate_b:
            self.write_gate_b(snapshot=snapshot)
        self.write_review_log(findings)
        return snapshot

    def write_reviewed_gate_b(self, verdict="CONDITIONAL", blocking=1):
        state = {
            "issue": ISSUE,
            "kind": "implementation",
            "status": "reviewed",
            "verdict": verdict,
            "blockingCount": blocking,
            "planHash": self.plan_hash(),
            "base": self.base,
            "snapshot": "snapshots/round-1",
        }
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/state.json", state)
        return state

    def snapshot_tree(self):
        return {
            str(path.relative_to(self.root)): hashlib.sha256(path.read_bytes()).hexdigest()
            for path in sorted(self.root.rglob("*"))
            if path.is_file()
        }

    def commit(self, message="change", env=None, expect=0):
        environment = self.environment({"SKIP_MECHANICAL": "1"})
        if env:
            environment.update(env)
        result = self.git_result("commit", "-m", message, env=environment)
        self.assertEqual(result.returncode, expect, result.stdout + result.stderr)
        return result

    def configure_hooks(self):
        self.run_git("config", "core.hooksPath", ".githooks")

    def test_bind_defaults_and_requires_explicit_replace(self):
        result = self.bind()
        self.assertEqual(result.returncode, 0, result.stderr)
        first = self.binding()
        self.assertEqual(first["base"], self.base)
        self.assertEqual(first["branch"], "main")
        self.assertEqual(first["issue"], ISSUE)
        self.assertEqual(first["baseSource"], "head")
        self.assertEqual(first["definitionSha256"], hashlib.sha256(DEFINITION.read_bytes()).hexdigest())

        duplicate = self.bind()
        self.assertNotEqual(duplicate.returncode, 0)
        self.assertIn("--replace", duplicate.stderr)

        replaced = self.bind("--replace")
        self.assertEqual(replaced.returncode, 0, replaced.stderr)
        second = self.binding()
        self.assertNotEqual(second["generation"], first["generation"])
        self.assertEqual(second["base"], self.base)

    def test_explicit_base_requires_reference_and_replace_requires_existing(self):
        missing = self.bind("--base", self.base)
        self.assertNotEqual(missing.returncode, 0)
        self.assertIn("--base-ref", missing.stderr)
        no_existing = self.bind("--replace")
        self.assertNotEqual(no_existing.returncode, 0)
        self.assertIn("没有可替换", no_existing.stderr)
        created = self.bind("--base", self.base, "--base-ref", "https://example.test/comment/1")
        self.assertEqual(created.returncode, 0, created.stderr)
        self.assertEqual(self.binding()["baseSource"], "user-approved")
        self.assertEqual(self.binding()["baseRef"], "https://example.test/comment/1")

    def test_bind_and_check_do_not_change_hooks_path(self):
        self.assertNotEqual(self.git_result("config", "--get", "core.hooksPath").returncode, 0)
        self.assertEqual(self.bind().returncode, 0)
        result = self.git_result("config", "--get", "core.hooksPath")
        self.assertNotEqual(result.returncode, 0)

    def test_check_unbound_is_noop_and_corrupt_binding_rejects(self):
        result = self.cli("check", "--phase", "commit")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("未绑定", result.stdout)
        self.binding_file().write_text("{broken", encoding="utf-8")
        checked = self.cli("check", "--phase", "commit")
        self.assertNotEqual(checked.returncode, 0)
        self.assertIn("实例绑定", checked.stderr)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(kickoff.returncode, 0, kickoff.stderr)
        self.assertIn("binding: invalid", kickoff.stdout)
        self.assertIn("slice_status: blocked", kickoff.stdout)

    def test_missing_gate_b_is_rejected_and_gate_a_plan_hash_is_checked(self):
        self.write_gate_a()
        self.bind()
        self.run_git("add", "src/app.txt")
        result = self.cli("check", "--phase", "commit")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Gate implementation 状态缺失", result.stderr)

        self.prepare_review()
        self.write(f".review-git/issues/#{ISSUE}/plan/plan.md", "# changed plan\n")
        changed = self.cli("check", "--phase", "commit")
        self.assertNotEqual(changed.returncode, 0)
        self.assertIn("planHash", changed.stderr)

    def test_review_log_failure_and_open_finding_reject(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        self.write("LocalArtifacts/code-review/verify-rc", "1\n")
        failed = self.cli("check", "--phase", "commit")
        self.assertNotEqual(failed.returncode, 0)
        self.assertIn("review_log.verify", failed.stderr)
        (self.root / "LocalArtifacts/code-review/verify-rc").unlink()
        self.write_review_log({
            "F-001": {"kind": "substantive", "ruling": "valid", "state": "open", "description": "open"}
        })
        opened = self.cli("check", "--phase", "commit")
        self.assertNotEqual(opened.returncode, 0)
        self.assertIn("F-001", opened.stderr)
        self.write_review_log({
            "F-001": {"kind": "substantive", "ruling": "valid", "state": "deferred", "description": "deferred"}
        })
        deferred = self.cli("check", "--phase", "commit")
        self.assertEqual(deferred.returncode, 0, deferred.stderr)
        self.assertIn("deferred_valid_substantive=1", deferred.stdout)

    def test_pre_commit_accepts_staged_subset_and_rejects_unreviewed_path(self):
        self.prepare_review(tracked_changes={"src/app.txt": "reviewed\n", "src/lib.txt": "reviewed lib\n"})
        self.bind()
        self.run_git("add", "src/app.txt")
        partial = self.cli("check", "--phase", "commit")
        self.assertEqual(partial.returncode, 0, partial.stderr)
        self.write("other.txt", "not reviewed\n")
        self.run_git("add", "other.txt")
        extra = self.cli("check", "--phase", "commit")
        self.assertNotEqual(extra.returncode, 0)
        self.assertIn("other.txt", extra.stderr)

    def test_pre_push_accepts_multi_commit_and_rejects_tampered_final_content(self):
        self.prepare_review(tracked_changes={"src/app.txt": "reviewed\n", "src/lib.txt": "reviewed lib\n"})
        self.bind()
        self.configure_hooks()
        self.run_git("add", "src/app.txt")
        self.commit("first reviewed change")
        self.run_git("add", "src/lib.txt")
        self.commit("second reviewed change")
        final_head = self.head()
        push_ok = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", final_head, "refs/heads/main")
        self.assertEqual(push_ok.returncode, 0, push_ok.stderr)
        self.write("src/app.txt", "tampered\n")
        self.run_git("add", "src/app.txt")
        self.commit("unreviewed tamper")
        push_bad = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertNotEqual(push_bad.returncode, 0)
        self.assertIn("已评审内容不一致", push_bad.stderr)

    def test_pre_push_requires_final_tree_identity_not_just_paths(self):
        self.prepare_review()
        self.bind()
        self.configure_hooks()
        self.run_git("add", "src/app.txt")
        self.commit("reviewed change")
        self.write("src/app.txt", "different final\n")
        self.run_git("add", "src/app.txt")
        self.commit("different final")
        result = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("已评审内容不一致", result.stderr)

    def test_commit_hook_rejects_without_gate_b_and_accepts_with_evidence(self):
        self.configure_hooks()
        self.bind()
        self.write_gate_a()
        self.write("src/app.txt", "reviewed\n")
        self.run_git("add", "src/app.txt")
        rejected = self.commit("should fail", expect=1)
        self.assertIn("Gate implementation", rejected.stderr + rejected.stdout)

        self.prepare_review()
        self.run_git("add", "src/app.txt")
        accepted = self.commit("reviewed change", expect=0)
        self.assertEqual(accepted.returncode, 0)

    def test_pre_commit_runs_project_checks_before_gate(self):
        self.configure_hooks()
        self.bind()
        self.write("Tools/ProjectChecks/check_commit.py",
                   "import pathlib, sys\n"
                   "pathlib.Path.cwd().joinpath('projectchecks-ran').write_text('yes')\n"
                   "sys.exit(7)\n")
        self.write("src/app.txt", "change\n")
        self.run_git("add", "src/app.txt")
        result = self.git_result("commit", "-m", "ordering", env=self.environment())
        self.assertNotEqual(result.returncode, 0)
        self.assertTrue((self.root / "projectchecks-ran").exists())
        self.assertNotIn("准入检查未通过", result.stderr + result.stdout)

    def test_pre_push_hook_rejects_after_tamper(self):
        self.prepare_review()
        self.bind()
        self.configure_hooks()
        remote = self.root / "remote.git"
        subprocess.run(["git", "init", "--bare", "-q", str(remote)], check=True)
        self.run_git("remote", "add", "origin", str(remote))
        self.run_git("add", "src/app.txt")
        self.commit("reviewed change")
        first_push = self.git_result("push", "-u", "origin", "main", env=self.environment({"SKIP_MECHANICAL": "1"}))
        self.assertEqual(first_push.returncode, 0, first_push.stdout + first_push.stderr)
        self.write("src/app.txt", "tampered\n")
        self.run_git("add", "src/app.txt")
        self.commit("tamper")
        rejected = self.git_result("push", "origin", "main", env=self.environment({"SKIP_MECHANICAL": "1"}))
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("准入检查未通过", rejected.stderr + rejected.stdout)
        self.write("src/app.txt", "reviewed\n")
        self.run_git("add", "src/app.txt")
        self.commit("restore reviewed content")
        recovered = self.git_result("push", "origin", "main", env=self.environment({"SKIP_MECHANICAL": "1"}))
        self.assertEqual(recovered.returncode, 0, recovered.stdout + recovered.stderr)

    def test_branch_rename_and_worktree_move_invalidate_binding(self):
        self.prepare_review()
        self.bind()
        self.run_git("branch", "-m", "renamed")
        renamed = self.cli("check", "--phase", "commit")
        self.assertNotEqual(renamed.returncode, 0)
        self.assertIn("绑定分支", renamed.stderr)
        rebound = self.bind("--replace")
        self.assertEqual(rebound.returncode, 0, rebound.stderr)
        rebound_check = self.cli("check", "--phase", "commit")
        self.assertEqual(rebound_check.returncode, 0, rebound_check.stderr)

        other_root = self.root.parent / f"workflow-worktree-{self.root.name}"
        moved = Path(str(other_root) + "-moved")
        try:
            self.run_git("worktree", "add", "-q", "-b", "worktree-test", str(other_root), "renamed")
            nested = subprocess.run(
                [sys.executable, str(other_root / "Tools" / "Workflow" / "workflow_gate.py"), "bind", "--issue", str(ISSUE)],
                cwd=other_root, env=self.environment(), capture_output=True, text=True, check=False,
            )
            self.assertEqual(nested.returncode, 0, nested.stderr)
            self.run_git("worktree", "move", str(other_root), str(moved))
            checked = subprocess.run(
                [sys.executable, str(moved / "Tools" / "Workflow" / "workflow_gate.py"), "check", "--phase", "commit"],
                cwd=moved, env=self.environment(), capture_output=True, text=True, check=False,
            )
            self.assertNotEqual(checked.returncode, 0)
            self.assertIn("worktree", checked.stderr)
            rebound = subprocess.run(
                [sys.executable, str(moved / "Tools" / "Workflow" / "workflow_gate.py"), "bind", "--issue", str(ISSUE), "--replace"],
                cwd=moved, env=self.environment(), capture_output=True, text=True, check=False,
            )
            self.assertEqual(rebound.returncode, 0, rebound.stderr)
            git_dir = subprocess.run(["git", "rev-parse", "--absolute-git-dir"], cwd=moved, capture_output=True, text=True, check=True).stdout.strip()
            moved_binding = json.loads((Path(git_dir) / "bliss-workflow-instance.json").read_text(encoding="utf-8"))
            self.assertEqual(moved_binding["worktree"], str(moved.resolve()))
            self.assertEqual(moved_binding["branch"], "worktree-test")
        finally:
            if moved.exists():
                self.run_git("worktree", "remove", "--force", str(moved))
            elif other_root.exists():
                self.run_git("worktree", "remove", "--force", str(other_root))
            shutil.rmtree(other_root, ignore_errors=True)
            shutil.rmtree(moved, ignore_errors=True)

    def test_definition_change_requires_rebind(self):
        self.prepare_review()
        self.bind()
        definition = json.loads(DEFINITION.read_text(encoding="utf-8"))
        definition["stages"][0]["title"] = "changed"
        self.write_json("Tools/Workflow/definitions/issue-delivery/v1.json", definition)
        result = self.cli("check", "--phase", "commit")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("定义摘要", result.stderr)

    def test_base_mismatch_requires_user_approved_reference(self):
        other = self.run_git("commit-tree", f"{self.base}^{{tree}}", "-m", "other").stdout.strip()
        self.prepare_review(head_at_approval=other)
        self.bind()
        rejected = self.cli("check", "--phase", "commit")
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("headAtApproval", rejected.stderr)
        rebound = self.bind("--replace", "--base", self.base, "--base-ref", "https://example.test/base")
        self.assertEqual(rebound.returncode, 0, rebound.stderr)
        accepted = self.cli("check", "--phase", "commit")
        self.assertEqual(accepted.returncode, 0, accepted.stderr)

    def test_check_is_read_only_for_git_state(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        index_path = Path(self.run_git("rev-parse", "--path-format=absolute", "--git-path", "index").stdout.strip())
        objects = Path(self.run_git("rev-parse", "--path-format=absolute", "--git-path", "objects").stdout.strip())
        before_index = index_path.read_bytes()
        before_objects = sorted(str(path.relative_to(objects)) for path in objects.rglob("*") if path.is_file())
        result = self.cli("check", "--phase", "commit")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(index_path.read_bytes(), before_index)
        after_objects = sorted(str(path.relative_to(objects)) for path in objects.rglob("*") if path.is_file())
        self.assertEqual(after_objects, before_objects)

    def test_untracked_reviewed_file_is_included_in_identity(self):
        self.prepare_review(untracked_changes={"src/new.txt": "new reviewed\n"})
        self.bind()
        self.run_git("add", "src/app.txt", "src/new.txt")
        self.commit("reviewed new file")
        result = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_file_mode_change_is_part_of_identity(self):
        self.write_gate_a()
        self.write("src/app.txt", "reviewed mode\n")
        os.chmod(self.root / "src/app.txt", 0o755)
        snapshot = self.capture_review_snapshot(["src/app.txt"])
        self.write_gate_b(snapshot=snapshot)
        self.write_review_log()
        self.bind()
        self.run_git("add", "src/app.txt")
        self.commit("mode change")
        accepted = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertEqual(accepted.returncode, 0, accepted.stderr)
        os.chmod(self.root / "src/app.txt", 0o644)
        self.run_git("add", "src/app.txt")
        self.commit("mode restored")
        rejected = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("已评审内容不一致", rejected.stderr)

    def test_replace_default_base_requires_approved_ref(self):
        self.prepare_review()
        self.bind()
        self.run_git("commit", "--allow-empty", "-m", "new head")
        new_head = self.head()
        replaced = self.bind("--replace")
        self.assertEqual(replaced.returncode, 0, replaced.stderr)
        self.assertEqual(self.binding()["base"], new_head)
        rejected = self.cli("check", "--phase", "commit")
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("headAtApproval", rejected.stderr)
        rebound = self.bind("--replace", "--base", self.base, "--base-ref", "https://example.test/base")
        self.assertEqual(rebound.returncode, 0, rebound.stderr)
        accepted = self.cli("check", "--phase", "commit")
        self.assertEqual(accepted.returncode, 0, accepted.stderr)

    def test_failed_replace_preserves_binding(self):
        self.bind()
        original = self.binding()
        module = self.load_gate_module()
        old_cwd = os.getcwd()
        os.chdir(self.root)
        try:
            with mock.patch.object(module.os, "replace", side_effect=OSError("disk full")):
                with self.assertRaises(module.GateError):
                    module.cmd_bind(types.SimpleNamespace(issue=ISSUE, base=None, base_ref=None, replace=True))
        finally:
            os.chdir(old_cwd)
        self.assertEqual(self.binding(), original)

    def test_post_check_change_not_retroactive(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        first = self.cli("check", "--phase", "commit")
        self.assertEqual(first.returncode, 0, first.stderr)
        self.bind("--replace")
        second = self.cli("check", "--phase", "commit")
        self.assertEqual(second.returncode, 0, second.stderr)
        self.write(".review-git/issues/#170/plan/plan.md", "# changed\n")
        third = self.cli("check", "--phase", "commit")
        self.assertNotEqual(third.returncode, 0)
        self.assertIn("planHash", third.stderr)

    def test_untracked_replacement_of_base_file_is_supported(self):
        self.write_gate_a()
        self.write("src/replaced.txt", "replacement\n")
        self.run_git("rm", "--cached", "-q", "src/replaced.txt")
        snapshot = self.capture_review_snapshot(["src/replaced.txt"], ["src/replaced.txt"])
        self.write_gate_b(snapshot=snapshot)
        self.write_review_log()
        self.bind()
        self.run_git("add", "src/replaced.txt")
        result = self.cli("check", "--phase", "commit")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_unknown_finding_state_is_rejected(self):
        self.prepare_review(findings={
            "F-001": {"kind": "substantive", "ruling": "valid", "state": "pending", "description": "corrupt state"}
        })
        self.bind()
        self.run_git("add", "src/app.txt")
        result = self.cli("check", "--phase", "commit")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("pending", result.stderr)
        self.assertIn("未知", result.stderr)

    def test_dangling_binding_symlink_is_not_unbound(self):
        path = self.binding_file()
        os.symlink(self.root / "missing-binding-target", path)
        checked = self.cli("check", "--phase", "commit")
        self.assertNotEqual(checked.returncode, 0)
        self.assertIn("实例绑定", checked.stderr)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(kickoff.returncode, 0, kickoff.stderr)
        self.assertIn("binding: invalid", kickoff.stdout)
        self.assertIn("slice_status: blocked", kickoff.stdout)

    def test_definition_change_requires_version_bump_to_migrate(self):
        self.bind()
        definition = json.loads(DEFINITION.read_text(encoding="utf-8"))
        definition["stages"][0]["title"] = "changed without version bump"
        self.write_json("Tools/Workflow/definitions/issue-delivery/v1.json", definition)
        rejected = self.bind("--replace")
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("version", rejected.stderr)
        self.enable_v2()
        accepted = self.bind("--replace")
        self.assertEqual(accepted.returncode, 0, accepted.stderr)
        self.assertEqual(self.binding()["workflowVersion"], 2)

    def test_kickoff_missing_comment_headings_are_listed_but_do_not_block_gate_status(self):
        self.prepare_review()
        self.bind()
        result = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("slice_status: gate-b-passed", result.stdout)
        self.assertIn("缺少开工评论记录：环境预检", result.stdout)
        self.assertIn("缺少开工评论记录：用户批准", result.stdout)
        self.assertIn("缺少开工评论记录：验收映射", result.stdout)
        self.assertIn("issue_body:", result.stdout)
        self.assertIn("  issue", result.stdout)

    def test_kickoff_comment_matching_requires_h2_and_keeps_keyworded_approval(self):
        self.prepare_review()
        self.bind()
        self.issue_json.write_text(json.dumps({
            "body": "issue",
            "comments": [
                {"body": "## 用户批准 — old\n模型请求上限：360\n行数上限：2200", "url": "https://example.test/old"},
                {"body": "## 用户批准 — later without budget", "url": "https://example.test/later"},
                {"body": "### 用户批准 — h3\n模型请求上限：360\n行数上限：2200", "url": "https://example.test/h3"},
                {"body": "### 环境预检 — h3", "url": "https://example.test/h3env"},
            ],
        }), encoding="utf-8")
        result = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("user_approval: found https://example.test/old", result.stdout)
        self.assertIn("environment_preflight: not-found", result.stdout)

    def test_kickoff_is_read_only_for_index_bytes(self):
        self.prepare_review()
        self.bind()
        self.issue_json.write_text(json.dumps({
            "body": "issue",
            "comments": [
                {"body": "## 环境预检 — x", "url": "u1"},
                {"body": "## 用户批准 — x\n模型请求上限：1\n行数上限：2", "url": "u2"},
                {"body": "## 验收映射 — x", "url": "u3"},
            ],
        }), encoding="utf-8")
        index_path = Path(self.run_git("rev-parse", "--path-format=absolute", "--git-path", "index").stdout.strip())
        before = index_path.read_bytes()
        result = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(index_path.read_bytes(), before)

    def test_unbound_check_does_not_need_definition(self):
        self.write("Tools/Workflow/definitions/issue-delivery/v1.json", "{broken")
        result = self.cli("check", "--phase", "commit")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("未绑定", result.stdout)

    def test_invalid_utf8_binding_is_structured_and_replace_recovers(self):
        self.binding_file().write_bytes(b"\xff\xfe")
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(kickoff.returncode, 0, kickoff.stderr)
        self.assertIn("binding: invalid", kickoff.stdout)
        checked = self.cli("check", "--phase", "commit")
        self.assertNotEqual(checked.returncode, 0)
        self.assertIn("实例绑定", checked.stderr)
        self.assertNotIn("Traceback", checked.stderr)
        replaced = self.bind("--replace")
        self.assertEqual(replaced.returncode, 0, replaced.stderr)

    def test_gate_state_requires_issue_closed_pass_and_zero_blocking(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        plan_path = self.root / ".review-git" / "issues" / f"#{ISSUE}" / "plan" / "state.json"
        original_plan = json.loads(plan_path.read_text(encoding="utf-8"))
        original_plan.pop("issue")
        self.write_json(f".review-git/issues/#{ISSUE}/plan/state.json", original_plan)
        missing_issue = self.cli("check", "--phase", "commit")
        self.assertNotEqual(missing_issue.returncode, 0)
        self.assertIn("state.issue", missing_issue.stderr)
        self.write_gate_a()
        plan = json.loads(plan_path.read_text(encoding="utf-8"))
        plan.update({"status": "reviewed", "verdict": "CONDITIONAL"})
        self.write_json(f".review-git/issues/#{ISSUE}/plan/state.json", plan)
        gate_a_conditional = self.cli("check", "--phase", "commit")
        self.assertNotEqual(gate_a_conditional.returncode, 0)
        self.assertIn("Gate plan", gate_a_conditional.stderr)
        self.write_gate_a()
        impl_path = self.root / ".review-git" / "issues" / f"#{ISSUE}" / "implementation" / "state.json"
        impl = json.loads(impl_path.read_text(encoding="utf-8"))
        impl["status"] = "reviewed"
        impl["verdict"] = "CONDITIONAL"
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/state.json", impl)
        conditional = self.cli("check", "--phase", "commit")
        self.assertNotEqual(conditional.returncode, 0)
        self.assertIn("预期 status=closed, verdict=PASS", conditional.stderr)
        impl = json.loads(impl_path.read_text(encoding="utf-8"))
        impl.update({"status": "closed", "verdict": "PASS", "blockingCount": 1})
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/state.json", impl)
        blocking = self.cli("check", "--phase", "commit")
        self.assertNotEqual(blocking.returncode, 0)
        self.assertIn("blockingCount", blocking.stderr)
        self.write_gate_b()
        impl = json.loads(impl_path.read_text(encoding="utf-8"))
        impl["targetHash"] = "must-not-be-consulted"
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/state.json", impl)
        accepted = self.cli("check", "--phase", "commit")
        self.assertEqual(accepted.returncode, 0, accepted.stderr)

    def test_snapshot_manifest_corruption_and_missing_paths_reject(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        manifest_path = self.root / ".review-git" / "issues" / f"#{ISSUE}" / "implementation" / "snapshots" / "round-1" / "manifest.json"
        original = json.loads(manifest_path.read_text(encoding="utf-8"))
        bad_base = dict(original)
        bad_base["base_commit"] = "0" * 40
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/snapshots/round-1/manifest.json", bad_base)
        wrong_base = self.cli("check", "--phase", "commit")
        self.assertNotEqual(wrong_base.returncode, 0)
        self.assertIn("base_commit", wrong_base.stderr)
        bad_patch = json.loads(json.dumps(original))
        bad_patch["patch"]["sha256"] = "0" * 64
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/snapshots/round-1/manifest.json", bad_patch)
        wrong_patch = self.cli("check", "--phase", "commit")
        self.assertNotEqual(wrong_patch.returncode, 0)
        self.assertIn("patch SHA-256", wrong_patch.stderr)
        bad_paths = json.loads(json.dumps(original))
        bad_paths["tracked_paths"] = ["../outside"]
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/snapshots/round-1/manifest.json", bad_paths)
        wrong_path = self.cli("check", "--phase", "commit")
        self.assertNotEqual(wrong_path.returncode, 0)
        self.assertIn("非规范路径", wrong_path.stderr)

    def test_pre_push_rejects_missing_reviewed_content(self):
        self.prepare_review()
        self.bind()
        result = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("已评审内容不一致", result.stderr)

    def test_gate_a_missing_state_and_issue_mismatch_rejected(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        plan_state = self.root / ".review-git" / "issues" / f"#{ISSUE}" / "plan" / "state.json"
        plan_state.unlink()
        missing = self.cli("check", "--phase", "commit")
        self.assertNotEqual(missing.returncode, 0)
        self.assertIn("Gate plan 状态缺失", missing.stderr)
        self.write_gate_a()
        mismatch = self.cli("check", "--phase", "commit", "--issue", "171")
        self.assertNotEqual(mismatch.returncode, 0)
        self.assertIn("绑定 issue #170；预期 #171", mismatch.stderr)

    def test_pre_push_extra_unreviewed_path_rejected(self):
        self.prepare_review()
        self.bind()
        self.write("extra.txt", "not reviewed\n")
        self.run_git("add", "extra.txt")
        self.commit("extra path")
        result = self.cli("check", "--phase", "push", "--push-ref", "refs/heads/main", self.head(), "refs/heads/main")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("已评审内容不一致", result.stderr)

    def test_binding_removed_during_check_rejects(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        module = self.load_gate_module()
        initial = self.binding()
        code, err, _ = self.run_in_process(module, binding_side_effect=[initial, None])
        self.assertNotEqual(code, 0)
        self.assertIn("检查期间实例绑定被移除", err)

    def test_pre_push_noop_push_and_unbound_worktree(self):
        self.prepare_review()
        self.bind()
        self.configure_hooks()
        remote = self.root / "remote.git"
        subprocess.run(["git", "init", "--bare", "-q", str(remote)], check=True)
        self.run_git("remote", "add", "origin", str(remote))
        self.run_git("add", "src/app.txt")
        self.commit("reviewed change")
        first = self.git_result("push", "-u", "origin", "main", env=self.environment({"SKIP_MECHANICAL": "1"}))
        self.assertEqual(first.returncode, 0, first.stdout + first.stderr)
        noop = self.git_result("push", "origin", "main", env=self.environment({"SKIP_MECHANICAL": "1"}))
        self.assertEqual(noop.returncode, 0, noop.stdout + noop.stderr)
        self.assertNotIn("unbound variable", noop.stderr)
        self.binding_file().unlink()
        self.write("src/app.txt", "unbound change\n")
        self.run_git("add", "src/app.txt")
        self.commit("unbound change")
        unbound_push = self.git_result("push", "origin", "main", env=self.environment({"SKIP_MECHANICAL": "1"}))
        self.assertEqual(unbound_push.returncode, 0, unbound_push.stdout + unbound_push.stderr)

    def test_kickoff_corrupt_gate_evidence_is_blocked(self):
        self.prepare_review()
        self.bind()
        self.issue_json.write_text(json.dumps({
            "body": "issue",
            "comments": [
                {"body": "## 环境预检 — x", "url": "u1"},
                {"body": "## 用户批准 — x\n模型请求上限：1\n行数上限：2", "url": "u2"},
                {"body": "## 验收映射 — x", "url": "u3"},
            ],
        }), encoding="utf-8")
        self.write(".review-git/issues/#170/plan/state.json", "{broken")
        result = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("slice_status: blocked", result.stdout)
        self.assertIn("Gate plan 状态", result.stdout)

    def test_kickoff_renders_status_and_comment_links_read_only(self):
        self.prepare_review()
        self.bind()
        self.issue_json.write_text(json.dumps({
            "body": "issue",
            "comments": [
                {"body": "## 环境预检 — #170 — 2026-12-28", "url": "https://example.test/preflight"},
                {"body": "## 用户批准 — #170\n模型请求上限：360\n行数上限：2200", "url": "https://example.test/approval"},
                {"body": "## 开工前验收映射 — #170", "url": "https://example.test/map"},
            ],
        }), encoding="utf-8")
        before_status = self.git_result("status", "--porcelain").stdout
        result = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("slice_status: gate-b-passed", result.stdout)
        self.assertIn("environment_preflight: found https://example.test/preflight", result.stdout)
        self.assertIn("user_approval: found https://example.test/approval", result.stdout)
        self.assertIn("acceptance_map: found https://example.test/map", result.stdout)
        self.assertIn("gate_a: closed/PASS", result.stdout)
        self.assertIn("gate_b: closed/PASS", result.stdout)
        self.assertEqual(self.git_result("status", "--porcelain").stdout, before_status)

    def load_gate_module(self):
        path = self.root / "Tools" / "Workflow" / "workflow_gate.py"
        spec = importlib.util.spec_from_file_location("workflow_gate_under_test", path)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        return module

    def run_in_process(self, module, binding_side_effect=None, branch_side_effect=None, root_side_effect=None):
        old_cwd = os.getcwd()
        os.chdir(self.root)
        load_patcher = mock.patch.object(module, "load_binding", side_effect=binding_side_effect) if binding_side_effect is not None else None
        branch_patcher = mock.patch.object(module, "current_branch", side_effect=branch_side_effect) if branch_side_effect else None
        root_patcher = mock.patch.object(module, "repository_root", side_effect=root_side_effect) if root_side_effect else None
        try:
            if load_patcher:
                load_patcher.start()
            if branch_patcher:
                branch_patcher.start()
            if root_patcher:
                root_patcher.start()
            stderr = io.StringIO()
            stdout = io.StringIO()
            with redirect_stderr(stderr), redirect_stdout(stdout):
                code = module.cmd_check(types.SimpleNamespace(phase="commit", issue=None, push_ref=[]))
            return code, stderr.getvalue(), stdout.getvalue()
        finally:
            if root_patcher:
                root_patcher.stop()
            if branch_patcher:
                branch_patcher.stop()
            if load_patcher:
                load_patcher.stop()
            os.chdir(old_cwd)

    def test_check_rejects_binding_replaced_during_validation(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        module = self.load_gate_module()
        initial = self.binding()
        replaced = dict(initial)
        replaced["generation"] = "replaced-generation"
        code, err, _ = self.run_in_process(module, binding_side_effect=[initial, replaced])
        self.assertNotEqual(code, 0)
        self.assertIn("检查期间实例绑定发生变化", err)

    def test_unbound_check_rejects_binding_that_appears_during_check(self):
        module = self.load_gate_module()
        appeared = {"generation": "appeared"}
        code, err, _ = self.run_in_process(module, binding_side_effect=[appeared])
        self.assertNotEqual(code, 0)
        self.assertIn("检查期间出现新的实例绑定", err)

    def test_check_rejects_branch_renamed_during_check(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        module = self.load_gate_module()
        code, err, _ = self.run_in_process(module, branch_side_effect=["main", "renamed"])
        self.assertNotEqual(code, 0)
        self.assertIn("检查期间分支", err)

    def test_check_rejects_worktree_move_during_check(self):
        self.prepare_review()
        self.bind()
        self.run_git("add", "src/app.txt")
        module = self.load_gate_module()
        code, err, _ = self.run_in_process(module, root_side_effect=[self.root.resolve(), self.root.resolve() / "moved"])
        self.assertNotEqual(code, 0)
        self.assertIn("检查期间 worktree", err)

    def test_kickoff_unavailable_gh_and_unbound_are_explicit(self):
        unbind = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(unbind.returncode, 0, unbind.stderr)
        self.assertIn("slice_status: not-managed", unbind.stdout)
        self.prepare_review()
        self.bind()
        failed = self.cli("kickoff", "--issue", str(ISSUE), extra_env={"FAKE_GH_FAIL": "1"})
        self.assertEqual(failed.returncode, 0, failed.stderr)
        self.assertIn("issue 评论不可用", failed.stdout)
        self.assertIn("slice_status: gate-b-passed", failed.stdout)

    def test_result_closed_pass_renders_commit_stage_and_commands(self):
        self.prepare_review()
        self.bind()

        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(f"# Gate B 结果流程游标 — #{ISSUE}", result.stdout)
        self.assertIn("workflow: issue-delivery v1 sha256=", result.stdout)
        self.assertIn("gate_b_result: closed/PASS", result.stdout)
        self.assertIn("binding: present generation=", result.stdout)
        self.assertIn("current_stage: self-review-gate-b", result.stdout)
        self.assertIn("next_stage: commit-push", result.stdout)
        self.assertIn("slice_status: gate-b-passed", result.stdout)
        self.assertIn("docs/agents/issue-tracker.md#completion-gate", result.stdout)
        self.assertIn("docs/agents/workflows/Bliss.CommitProtocol.md", result.stdout)
        self.assertIn("docs/templates/review-followup.md", result.stdout)
        self.assertIn("missing:\n  - none", result.stdout)
        self.assertIn("check --phase commit", result.stdout)
        self.assertIn("check --phase push", result.stdout)
        self.assertIn("Gate B PASS 不等于提交批准", result.stdout)

    def test_result_reviewed_blocking_keeps_self_review_and_rejects_incomplete(self):
        self.write_gate_a()
        self.write_reviewed_gate_b()
        self.bind()

        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("gate_b_result: reviewed/blocking", result.stdout)
        self.assertIn("current_stage: self-review-gate-b", result.stdout)
        self.assertIn("next_stage: none", result.stdout)
        self.assertIn("slice_status: blocked", result.stdout)
        self.assertIn("docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md", result.stdout)
        self.assertNotIn("Bliss.CommitProtocol.md", result.stdout)
        self.assertIn("missing:\n  - none", result.stdout)
        self.assertIn("按 review.md 的 blocking 修复", result.stdout)
        self.assertIn("不要 commit/push", result.stdout)
        self.assertNotIn("check --phase commit", result.stdout)

        self.write_reviewed_gate_b(verdict="INCOMPLETE", blocking=2)
        incomplete = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertNotEqual(incomplete.returncode, 0)
        self.assertIn("INCOMPLETE", incomplete.stderr)
        self.assertIn("协议提示", incomplete.stderr)

    def test_result_unbound_and_invalid_binding_are_explicit(self):
        self.prepare_review()
        unbound = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(unbound.returncode, 0, unbound.stderr)
        self.assertIn("binding: absent", unbound.stdout)
        self.assertIn("next_stage: none", unbound.stdout)
        self.assertIn("slice_status: not-managed", unbound.stdout)
        self.assertIn("未绑定工作流实例", unbound.stdout)
        self.assertIn(f"bind --issue {ISSUE} --base {self.base}", unbound.stdout)

        self.bind()
        self.binding_file().write_text("{broken", encoding="utf-8")
        invalid = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(invalid.returncode, 0, invalid.stderr)
        self.assertIn("binding: invalid", invalid.stdout)
        self.assertIn("slice_status: blocked", invalid.stdout)
        self.assertIn("实例绑定无效", invalid.stdout)
        self.assertIn(" --replace --base ", invalid.stdout)

    def test_result_bind_command_omits_base_ref_when_gate_b_state_has_no_base(self):
        self.write_gate_a()
        state = self.write_reviewed_gate_b()
        state.pop("base", None)
        self.write_json(f".review-git/issues/#{ISSUE}/implementation/state.json", state)

        unbound = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(unbound.returncode, 0, unbound.stderr)
        self.assertIn("binding: absent", unbound.stdout)
        self.assertIn(f"bind --issue {ISSUE}；", unbound.stdout)
        self.assertNotIn("--base", unbound.stdout)
        self.assertNotIn("--base-ref", unbound.stdout)

        self.bind()
        self.binding_file().write_text("{broken", encoding="utf-8")
        invalid = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(invalid.returncode, 0, invalid.stderr)
        self.assertIn(f"bind --issue {ISSUE} --replace；", invalid.stdout)
        self.assertNotIn("--base", invalid.stdout)
        self.assertNotIn("--base-ref", invalid.stdout)

    def test_result_closed_pass_with_changed_evidence_does_not_advance(self):
        self.prepare_review()
        self.bind()
        self.write(f".review-git/issues/#{ISSUE}/plan/plan.md", "# changed plan\n")

        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("slice_status: blocked", result.stdout)
        self.assertIn("next_stage: none", result.stdout)
        self.assertIn("planHash", result.stdout)
        self.assertIn("按 missing 修复", result.stdout)
        self.assertNotIn("slice_status: gate-b-passed", result.stdout)
        self.assertNotIn("check --phase commit", result.stdout)

    def test_result_reviewed_blocking_reports_stale_gate_a_or_plan(self):
        self.write_gate_a()
        self.write_reviewed_gate_b()
        self.bind()
        self.write(f".review-git/issues/#{ISSUE}/plan/plan.md", "# changed plan\n")

        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("gate_b_result: reviewed/blocking", result.stdout)
        self.assertIn("slice_status: blocked", result.stdout)
        self.assertIn("next_stage: none", result.stdout)
        self.assertIn("planHash", result.stdout)
        self.assertIn("先按 missing 修复 Gate A/planHash", result.stdout)
        self.assertNotIn("check --phase commit", result.stdout)

    def test_result_reviewed_blocking_checks_plan_evidence_without_valid_binding(self):
        self.write_gate_a()
        self.write_reviewed_gate_b()
        (self.root / f".review-git/issues/#{ISSUE}/plan/state.json").unlink()
        (self.root / f".review-git/issues/#{ISSUE}/plan/plan.md").unlink()
        gh_log = self.root / "gh.log"

        unbound = self.cli(
            "result", "--issue", str(ISSUE), "--gate", "B",
            extra_env={"FAKE_GH_LOG": str(gh_log)},
        )

        self.assertEqual(unbound.returncode, 0, unbound.stderr)
        self.assertFalse(gh_log.exists())
        self.assertIn("binding: absent", unbound.stdout)
        self.assertIn("gate_b_result: reviewed/blocking", unbound.stdout)
        self.assertIn("Gate plan 状态缺失", unbound.stdout)
        self.assertIn("批准计划 plan.md 无法读取", unbound.stdout)
        self.assertIn("bind --issue", unbound.stdout)
        self.assertIn("先按 missing 修复 Gate A/planHash", unbound.stdout)
        self.assertNotIn("check --phase commit", unbound.stdout)

        self.write_gate_a()
        self.write_reviewed_gate_b()
        self.write(f".review-git/issues/#{ISSUE}/plan/plan.md", "# changed plan\n")
        self.bind()
        self.binding_file().write_text("{broken", encoding="utf-8")

        invalid = self.cli("result", "--issue", str(ISSUE), "--gate", "B")

        self.assertEqual(invalid.returncode, 0, invalid.stderr)
        self.assertIn("binding: invalid", invalid.stdout)
        self.assertIn("planHash", invalid.stdout)
        self.assertIn(" --replace --base ", invalid.stdout)
        self.assertIn("先按 missing 修复 Gate A/planHash", invalid.stdout)
        self.assertNotIn("check --phase commit", invalid.stdout)

    def test_result_is_read_only_for_worktree_git_review_and_local_artifacts(self):
        self.prepare_review()
        self.bind()
        before = self.snapshot_tree()

        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.snapshot_tree(), before)

    def test_result_rejects_unsupported_gate_and_state(self):
        invalid_gate = self.cli("result", "--issue", str(ISSUE), "--gate", "A")
        self.assertNotEqual(invalid_gate.returncode, 0)
        self.assertIn("invalid choice", invalid_gate.stderr)

        self.write_gate_a()
        self.write_reviewed_gate_b(verdict="CONDITIONAL", blocking=0)
        self.bind()
        unsupported = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertNotEqual(unsupported.returncode, 0)
        self.assertIn("不是本切片支持", unsupported.stderr)

    def test_versioned_definitions_preserve_v1_and_define_v2_stage_model(self):
        v1 = json.loads(DEFINITION.read_text(encoding="utf-8"))
        v2 = json.loads(V2_DEFINITION.read_text(encoding="utf-8"))
        self.assertEqual(
            hashlib.sha256(DEFINITION.read_bytes()).hexdigest(),
            "ce7b95b07a83e9ec28c470bfbebd5ddae1069bd3dd562d26f49cd2f92011cadf",
        )
        self.assertEqual([stage["id"] for stage in v1["stages"]], [
            "prepare", "plan-gate", "implement-verify", "self-review-gate-b",
            "commit-push", "close",
        ])
        self.assertEqual([stage["id"] for stage in v2["stages"]], [
            "prepare", "plan-gate", "implement-verify", "gate-b-review",
            "commit-push", "close",
        ])
        stages = {stage["id"]: stage for stage in v2["stages"]}
        self.assertEqual(stages["implement-verify"]["title"], "实施、验证与自主双轴审查")
        self.assertEqual(stages["gate-b-review"]["title"], "Gate B 评审")
        self.assertIn(
            "docs/agents/workflows/Bliss.WorktreeCodeReviewWorkflow.md",
            stages["implement-verify"]["reading_entries"],
        )
        self.assertIn(
            "docs/templates/review-entry-checkpoint.md",
            stages["implement-verify"]["reading_entries"],
        )
        self.assertEqual(
            stages["gate-b-review"]["reading_entries"],
            ["docs/templates/gate-b-brief.md"],
        )
        self.assertEqual(v2["managed_transition"]["from"], "gate-b-review")
        self.assertTrue(all("status" not in edge for edge in v2["back_edges"]))
        self.assertEqual(
            [
                (edge["when"], edge["from"], edge["to"], edge["applies_to"])
                for edge in v2["back_edges"]
            ],
            [
                ("plan-hash-not-current", "*", "plan-gate",
                 ["stop-gate-cursor", "gate-b-result"]),
                ("stop-gate-active", "implement-verify", "implement-verify",
                 ["stop-gate-cursor"]),
                ("stop-gate-acknowledged", "implement-verify", "implement-verify",
                 ["stop-gate-cursor"]),
                ("gate-b-rejected", "gate-b-review", "implement-verify",
                 ["gate-b-result"]),
            ],
        )

    def test_v2_bind_without_log_creates_epoch(self):
        self.enable_v2()
        before = datetime.now(timezone.utc)
        result = self.bind()
        after = datetime.now(timezone.utc)
        self.assertEqual(result.returncode, 0, result.stderr)
        binding = self.binding()
        bound_at = datetime.fromisoformat(binding["boundAt"].replace("Z", "+00:00"))
        self.assertEqual(binding["workflowVersion"], 2)
        self.assertEqual(
            binding["definitionSha256"],
            hashlib.sha256(V2_DEFINITION.read_bytes()).hexdigest(),
        )
        self.assertLessEqual(before, bound_at)
        self.assertLessEqual(bound_at, after)
        self.assertFalse(self.review_log_path().exists())
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("workflow: issue-delivery v2", kickoff.stdout)
        self.assertIn("current_stage: unknown", kickoff.stdout)
        self.assertIn("stop_gate: unknown", kickoff.stdout)

    def test_v2_bind_refuses_existing_log(self):
        self.enable_v2()
        self.write_review_log()
        result = self.bind()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("活动 review log", result.stderr)
        self.assertFalse(self.binding_file().exists())

    def test_v2_bind_preblocks_log_initialized_before_bind(self):
        self.enable_v2()
        self.initialize_review_log()
        result = self.bind()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("活动 review log", result.stderr)
        self.assertFalse(self.binding_file().exists())

    def test_v2_same_issue_rebind_preserves_epoch_and_log(self):
        self.enable_v2()
        self.assertEqual(self.bind().returncode, 0)
        self.prepare_review()
        original = self.binding()
        log = self.review_log_bytes()
        result = self.bind("--replace")
        self.assertEqual(result.returncode, 0, result.stderr)
        binding = self.binding()
        self.assertNotEqual(binding["generation"], original["generation"])
        self.assertEqual(binding["boundAt"], original["boundAt"])
        self.assertEqual(binding["issue"], original["issue"])
        self.assertEqual(self.review_log_bytes(), log)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("stop_gate: clear", kickoff.stdout)

    def test_v2_repeated_same_issue_rebinds_keep_epoch(self):
        self.enable_v2()
        self.bind()
        self.prepare_review()
        original = self.binding()
        log = self.review_log_bytes()
        generations = {original["generation"]}
        for _ in range(2):
            result = self.bind("--replace")
            self.assertEqual(result.returncode, 0, result.stderr)
            binding = self.binding()
            self.assertEqual(binding["boundAt"], original["boundAt"])
            generations.add(binding["generation"])
            self.assertEqual(self.review_log_bytes(), log)
        self.assertEqual(len(generations), 3)

    def test_v2_same_issue_rebind_keeps_stop_gate(self):
        self.enable_v2()
        self.bind()
        self.prepare_review(gate_b=False)
        self.set_stop_gate_status(active=True)
        original = self.binding()
        log = self.review_log_bytes()
        result = self.bind("--replace")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.binding()["boundAt"], original["boundAt"])
        self.assertNotEqual(self.binding()["generation"], original["generation"])
        self.assertEqual(self.review_log_bytes(), log)
        self.assertTrue((self.root / "LocalArtifacts" / "code-review" / "stop-gate-active").exists())
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: implement-verify", kickoff.stdout)
        self.assertIn("stop_gate: active", kickoff.stdout)
        self.assertIn("停止门禁 active", kickoff.stdout)
        self.assertIn("start-round --stop-gate-user-decision", kickoff.stdout)
        self.assertNotIn("check --phase commit", kickoff.stdout)

    def test_v2_issue_change_refuses_active_log(self):
        self.enable_v2()
        self.bind()
        self.prepare_review()
        original = self.binding()
        log = self.review_log_bytes()
        result = self.cli("bind", "--issue", str(ISSUE + 1), "--replace")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("活动 review log", result.stderr)
        self.assertEqual(self.binding(), original)
        self.assertEqual(self.review_log_bytes(), log)

    def test_v2_archive_then_new_ticket_bind_initializes_new_log(self):
        self.enable_v2()
        self.bind()
        self.prepare_review()
        original = self.binding()
        old_log = self.review_log_bytes()
        archived = self.archive_review_log()
        self.assertFalse(self.review_log_path().exists())
        result = self.cli("bind", "--issue", str(ISSUE + 1), "--replace")
        self.assertEqual(result.returncode, 0, result.stderr)
        binding = self.binding()
        self.assertEqual(binding["issue"], ISSUE + 1)
        self.assertNotEqual(binding["boundAt"], original["boundAt"])
        self.assertGreater(
            datetime.fromisoformat(binding["boundAt"].replace("Z", "+00:00")),
            datetime.fromisoformat(original["boundAt"].replace("Z", "+00:00")),
        )
        missing = self.cli("kickoff", "--issue", str(ISSUE + 1))
        self.assertIn("stop_gate: unknown", missing.stdout)
        self.assertIn("current_stage: unknown", missing.stdout)
        self.initialize_review_log()
        initialized = self.cli("kickoff", "--issue", str(ISSUE + 1))
        self.assertIn("stop_gate: clear", initialized.stdout)
        created_at = json.loads(self.review_log_path().read_text(encoding="utf-8"))["created_at"]
        self.assertGreaterEqual(
            datetime.fromisoformat(created_at.replace("Z", "+00:00")),
            datetime.fromisoformat(binding["boundAt"].replace("Z", "+00:00")),
        )
        self.assertEqual(archived.read_bytes(), old_log)

    def test_v2_bind_repair_requires_no_active_log(self):
        self.enable_v2()
        self.bind()
        self.prepare_review()
        self.binding_file().write_text("{broken", encoding="utf-8")
        rejected = self.bind("--replace")
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("活动 review log", rejected.stderr)
        self.assertEqual(self.binding_file().read_bytes(), b"{broken")
        self.archive_review_log()
        repaired = self.bind("--replace")
        self.assertEqual(repaired.returncode, 0, repaired.stderr)
        self.assertEqual(self.binding()["issue"], ISSUE)
        self.assertEqual(self.binding()["workflowVersion"], 2)
        self.assertFalse(self.review_log_path().exists())

    def test_v2_definition_versions_fail_closed_without_fallback(self):
        self.enable_v2()
        self.bind()
        definitions = self.root / "Tools" / "Workflow" / "definitions" / "issue-delivery"
        definitions.joinpath("v2.json").unlink()
        missing = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertNotEqual(missing.returncode, 0)
        self.assertIn("v2 不存在", missing.stderr)
        shutil.copy2(V2_DEFINITION, definitions / "v2.json")
        definition = json.loads((definitions / "v2.json").read_text(encoding="utf-8"))
        definition["version"] = 3
        self.write_json("Tools/Workflow/definitions/issue-delivery/v2.json", definition)
        mismatch = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertNotEqual(mismatch.returncode, 0)
        self.assertIn("内部 version=3 与文件名版本 v2 不一致", mismatch.stderr)
        shutil.copy2(V2_DEFINITION, definitions / "v2.json")
        (definitions / "v2.json").write_bytes((definitions / "v2.json").read_bytes() + b"\n")
        digest = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(digest.returncode, 0, digest.stderr)
        self.assertIn("绑定定义摘要与当前定义不一致", digest.stdout)
        self.assertIn("slice_status: blocked", digest.stdout)

    def test_v2_required_back_edge_is_enforced_before_result(self):
        self.enable_v2()
        self.bind()
        self.prepare_review()
        self.write_reviewed_gate_b()
        definition = json.loads(V2_DEFINITION.read_text(encoding="utf-8"))
        definition["back_edges"] = [
            edge for edge in definition["back_edges"] if edge["when"] != "gate-b-rejected"
        ]
        self.write_json("Tools/Workflow/definitions/issue-delivery/v2.json", definition)
        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("gate-b-rejected/gate-b-result", result.stderr)

    def test_v2_kickoff_unbound_unknown(self):
        self.enable_v2()
        self.write_gate_a()
        self.write(".review-git/issues/#170/plan/plan.md", "# changed plan\n")
        unbound = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("workflow: issue-delivery v2", unbound.stdout)
        self.assertIn("current_stage: unknown", unbound.stdout)
        self.assertIn("stop_gate: unknown", unbound.stdout)
        self.assertEqual(self.bind().returncode, 0)
        self.binding_file().write_text("{broken", encoding="utf-8")
        invalid = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("binding: invalid", invalid.stdout)
        self.assertIn("current_stage: unknown", invalid.stdout)
        self.assertIn("stop_gate: unknown", invalid.stdout)

    def test_v2_kickoff_missing_or_unowned_log(self):
        self.enable_v2()
        self.bind()
        self.write_gate_a()
        self.write(".review-git/issues/#170/plan/plan.md", "# changed plan\n")
        missing = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: plan-gate", missing.stdout)
        self.assertIn("stop_gate: unknown", missing.stdout)
        self.write_review_log(created_at="2000-01-01T00:00:00+00:00")
        unowned = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: plan-gate", unowned.stdout)
        self.assertIn("stop_gate: unknown", unowned.stdout)
        self.write_gate_a()
        self.write_review_log()
        owned = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: unknown", owned.stdout)
        self.assertIn("stop_gate: clear", owned.stdout)
        (self.root / ".review-git" / "issues" / f"#{ISSUE}" / "plan" / "state.json").unlink()
        no_gate = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: unknown", no_gate.stdout)
        self.assertIn("stop_gate: clear", no_gate.stdout)

    def test_v2_kickoff_untriggered_clear_unknown_stage(self):
        self.v2_review()
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: unknown", kickoff.stdout)
        self.assertIn("stop_gate: clear", kickoff.stdout)
        self.assertIn("slice_status: gate-b-passed", kickoff.stdout)

    def test_v2_kickoff_active_gate(self):
        self.v2_review()
        self.set_stop_gate_status(active=True)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: implement-verify", kickoff.stdout)
        self.assertIn("stop_gate: active", kickoff.stdout)

    def test_v2_kickoff_acknowledged_gate(self):
        self.v2_review()
        self.set_stop_gate_status(acknowledged=True)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: implement-verify", kickoff.stdout)
        self.assertIn("stop_gate: clear", kickoff.stdout)

    def test_v2_kickoff_active_gate_and_changed_plan(self):
        self.v2_review()
        self.set_stop_gate_status(active=True)
        self.write(".review-git/issues/#170/plan/plan.md", "# changed plan\n")
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: plan-gate", kickoff.stdout)
        self.assertIn("stop_gate: active", kickoff.stdout)
        self.assertIn("停止门禁 active", kickoff.stdout)

    def test_v2_log_created_after_bind_is_owned(self):
        self.enable_v2()
        self.bind()
        self.write_review_log()
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: unknown", kickoff.stdout)
        self.assertIn("stop_gate: clear", kickoff.stdout)

    def test_v2_ownership_timestamp_boundary(self):
        self.enable_v2()
        self.bind()
        binding = self.binding()
        binding["boundAt"] = "2026-12-29T09:00:00.123456Z"
        self.binding_file().write_text(json.dumps(binding), encoding="utf-8")
        self.write_review_log(created_at="2026-12-29T09:00:00.123456+00:00")
        equal = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("stop_gate: clear", equal.stdout)
        self.write_review_log(created_at="2026-12-29T09:00:00.123455+00:00")
        earlier = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("stop_gate: unknown", earlier.stdout)

    def test_v2_clock_rollback_fails_closed(self):
        self.v2_review()
        self.write_review_log(created_at="2000-01-01T00:00:00+00:00")
        log = self.review_log_bytes()
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("stop_gate: unknown", kickoff.stdout)
        checked = self.cli("check", "--phase", "commit")
        self.assertNotEqual(checked.returncode, 0)
        self.assertIn("review log 不属于当前 ticket epoch", checked.stderr)
        self.assertIn("早于当前绑定", checked.stderr)
        self.assertEqual(self.review_log_bytes(), log)

    def test_v2_check_rejects_missing_or_unowned_log(self):
        self.v2_review()
        self.review_log_path().unlink()
        missing = self.cli("check", "--phase", "commit")
        self.assertNotEqual(missing.returncode, 0)
        self.assertIn("review log 不属于当前 ticket epoch", missing.stderr)
        self.assertIn("review log 缺失", missing.stderr)
        self.assertFalse(self.review_log_path().exists())
        self.write_review_log(created_at="2000-01-01T00:00:00+00:00")
        unowned = self.cli("check", "--phase", "commit")
        self.assertNotEqual(unowned.returncode, 0)
        self.assertIn("早于当前绑定", unowned.stderr)
        self.assertTrue(self.review_log_path().exists())

    def test_v2_same_issue_rebind_start_round_still_blocked(self):
        self.enable_v2()
        self.bind()
        self.write_gate_a()
        self.write_stop_gate_trigger_log()
        self.set_stop_gate_status(active=True)
        original = self.binding()
        log = self.review_log_bytes()
        result = self.bind("--replace")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.binding()["boundAt"], original["boundAt"])
        self.assertEqual(self.review_log_bytes(), log)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("stop_gate: active", kickoff.stdout)
        blocked = subprocess.run(
            [
                sys.executable,
                str(REPOSITORY_ROOT / "Tools" / "CodeReview" / "review_log.py"),
                "start-round",
                "--directory",
                str(self.root / "LocalArtifacts" / "code-review"),
                "--mode",
                "incremental",
                "--snapshot",
                str(self.root / "missing-snapshot"),
                "--scope",
                "must stay blocked",
            ],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertNotEqual(blocked.returncode, 0)
        self.assertIn("Review stop gate is active", blocked.stderr)
        self.assertEqual(self.review_log_bytes(), log)

    def test_v2_result_stage_output(self):
        self.v2_review()
        clean = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(clean.returncode, 0, clean.stderr)
        self.assertIn("workflow: issue-delivery v2", clean.stdout)
        self.assertIn("current_stage: gate-b-review", clean.stdout)
        self.assertIn("next_stage: commit-push", clean.stdout)
        self.assertIn("docs/agents/workflows/Bliss.CommitProtocol.md", clean.stdout)
        self.assertNotIn("self-review-gate-b", clean.stdout)
        (self.root / ".review-git" / "issues" / f"#{ISSUE}" / "implementation"
         / "snapshots" / "round-1" / "manifest.json").unlink()
        incomplete = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: gate-b-review", incomplete.stdout)
        self.assertIn("next_stage: none", incomplete.stdout)
        self.assertIn("docs/templates/gate-b-brief.md", incomplete.stdout)
        self.write_reviewed_gate_b()
        rejected = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(rejected.returncode, 0, rejected.stderr)
        self.assertIn("current_stage: implement-verify", rejected.stdout)
        self.assertIn("next_stage: none", rejected.stdout)
        self.assertIn("CODING_STANDARDS.md", rejected.stdout)
        self.assertIn("Bliss.WorktreeCodeReviewWorkflow.md", rejected.stdout)
        self.assertNotIn("next_stage: commit-push", rejected.stdout)

    def test_v2_result_plan_hash_priority(self):
        self.v2_review()
        self.write(".review-git/issues/#170/plan/plan.md", "# changed plan\n")
        passed = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: plan-gate", passed.stdout)
        self.assertIn("next_stage: plan-gate", passed.stdout)
        self.assertIn("docs/templates/worker-kickoff.md", passed.stdout)
        self.assertIn("先按 missing 修复 Gate A/planHash", passed.stdout)
        self.assertNotIn("check --phase commit", passed.stdout)
        self.write_reviewed_gate_b()
        rejected = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: plan-gate", rejected.stdout)
        self.assertIn("next_stage: plan-gate", rejected.stdout)
        self.assertIn("先按 missing 修复 Gate A/planHash", rejected.stdout)

    def test_v2_result_ownership_and_stage_output(self):
        self.v2_review()
        before = self.snapshot_tree()
        clean = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(self.snapshot_tree(), before)
        self.assertIn("next_stage: commit-push", clean.stdout)
        self.write_review_log(created_at="2000-01-01T00:00:00+00:00")
        old_log = self.review_log_bytes()
        unowned = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertEqual(self.review_log_bytes(), old_log)
        self.assertIn("current_stage: gate-b-review", unowned.stdout)
        self.assertIn("next_stage: none", unowned.stdout)
        self.assertIn("review log 不属于当前 ticket epoch", unowned.stdout)
        self.assertIn("docs/templates/gate-b-brief.md", unowned.stdout)

    def test_v2_result_unbound_and_invalid_binding(self):
        self.enable_v2()
        self.write_gate_a()
        self.write_gate_b()
        unbound = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: unknown", unbound.stdout)
        self.assertIn("next_stage: none", unbound.stdout)
        self.assertIn("slice_status: not-managed", unbound.stdout)
        self.assertIn("reading_entries:\nmissing:", unbound.stdout)
        self.bind()
        (self.root / ".review-git" / "issues" / f"#{ISSUE}" / "plan" / "state.json").unlink()
        valid_no_gate_a = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: gate-b-review", valid_no_gate_a.stdout)
        self.assertIn("next_stage: none", valid_no_gate_a.stdout)
        self.assertIn("Gate plan 状态缺失", valid_no_gate_a.stdout)
        self.binding_file().write_text("{broken", encoding="utf-8")
        invalid = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("binding: invalid", invalid.stdout)
        self.assertIn("current_stage: unknown", invalid.stdout)
        self.assertIn("next_stage: none", invalid.stdout)
        self.assertIn("reading_entries:\nmissing:", invalid.stdout)

    def test_v2_missing_gate_a_plan_hash_does_not_advance_stop_or_rejected(self):
        self.v2_review()
        state_path = (
            self.root / ".review-git" / "issues" / f"#{ISSUE}" / "plan" / "state.json"
        )
        state = json.loads(state_path.read_text(encoding="utf-8"))
        state.pop("planHash")
        state_path.write_text(json.dumps(state), encoding="utf-8")
        self.write_reviewed_gate_b()
        self.set_stop_gate_status(active=True)
        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: unknown", result.stdout)
        self.assertIn("next_stage: none", result.stdout)
        self.assertIn("Gate A state 缺少 planHash", result.stdout)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: unknown", kickoff.stdout)
        self.assertIn("stop_gate: active", kickoff.stdout)

    def test_v2_cursor_follows_definition_targets(self):
        self.enable_v2()
        definition = json.loads(V2_DEFINITION.read_text(encoding="utf-8"))
        definition["version"] = 3
        definition["managed_transition"]["to"] = "implement-verify"
        targets = {
            "plan-hash-not-current": "prepare",
            "stop-gate-active": "gate-b-review",
            "gate-b-rejected": "close",
        }
        for edge in definition["back_edges"]:
            edge["to"] = targets.get(edge["when"], edge["to"])
        order = {
            "stop-gate-active": 0,
            "plan-hash-not-current": 1,
            "stop-gate-acknowledged": 2,
            "gate-b-rejected": 3,
        }
        definition["back_edges"].sort(key=lambda edge: order[edge["when"]])
        self.write_json("Tools/Workflow/definitions/issue-delivery/v3.json", definition)
        self.bind()
        self.assertEqual(self.binding()["workflowVersion"], 3)
        legacy = self.binding()
        missing_bound_at = dict(legacy)
        missing_bound_at.pop("boundAt")
        self.binding_file().write_text(json.dumps(missing_bound_at), encoding="utf-8")
        missing = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertEqual(missing.returncode, 0, missing.stderr)
        self.assertIn("实例绑定 v3 缺少必要字符串字段：boundAt", missing.stdout)
        self.binding_file().write_text(json.dumps(legacy), encoding="utf-8")
        self.prepare_review()
        clean = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: gate-b-review", clean.stdout)
        self.assertIn("next_stage: implement-verify", clean.stdout)
        self.assertIn("CODING_STANDARDS.md", clean.stdout)
        self.write_reviewed_gate_b()
        rejected = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: close", rejected.stdout)
        self.assertIn("next_stage: none", rejected.stdout)
        self.assertIn("scripts/check-acceptance-checkboxes.sh", rejected.stdout)
        self.write(".review-git/issues/#170/plan/plan.md", "# changed plan\n")
        mismatch = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("current_stage: prepare", mismatch.stdout)
        self.assertIn("next_stage: prepare", mismatch.stdout)
        self.assertIn("docs/agents/workflows/Bliss.AgentSessionStartup.md", mismatch.stdout)
        self.write_gate_a()
        self.set_stop_gate_status(active=True)
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: gate-b-review", kickoff.stdout)
        self.assertIn("stop_gate: active", kickoff.stdout)
        self.write(".review-git/issues/#170/plan/plan.md", "# changed under active gate\n")
        ordered = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("current_stage: gate-b-review", ordered.stdout)
        self.assertIn("stop_gate: active", ordered.stdout)

    def test_v1_binding_keeps_legacy_outputs_with_v2_present(self):
        self.prepare_review()
        self.bind()
        legacy = self.binding()
        legacy.pop("boundAt")
        self.binding_file().write_text(json.dumps(legacy), encoding="utf-8")
        self.enable_v2()
        kickoff = self.cli("kickoff", "--issue", str(ISSUE))
        self.assertIn("workflow: issue-delivery v1", kickoff.stdout)
        self.assertIn("self-review-gate-b", kickoff.stdout)
        self.assertNotIn("current_stage:", kickoff.stdout)
        self.assertNotIn("stop_gate:", kickoff.stdout)
        result = self.cli("result", "--issue", str(ISSUE), "--gate", "B")
        self.assertIn("workflow: issue-delivery v1", result.stdout)
        self.assertIn("current_stage: self-review-gate-b", result.stdout)
        self.assertIn("next_stage: commit-push", result.stdout)
        self.assertNotIn("stop_gate:", result.stdout)


if __name__ == "__main__":
    unittest.main()
