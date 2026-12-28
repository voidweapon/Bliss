"""Black-box tests for the human-guided graph registration helper."""
import json
import os
import subprocess
import sys
import tempfile
import textwrap
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
HELPER = REPOSITORY_ROOT / "Tools" / "DocumentGraph" / "graph_register.py"
CORE = REPOSITORY_ROOT / "Tools" / "DocumentGraph" / "document_graph.py"


def doc_text(node_id, kind, title=None, relations=None, body="# Node\n"):
    lines = ["---", "graph:", f"  id: {node_id}", f"  kind: {kind}", f"  title: {json.dumps(title or node_id)}"]
    if relations:
        lines.append("  relations:")
        for relation, targets in relations.items():
            lines.append(f"    {relation}: [{', '.join(targets)}]")
    lines.extend(["---", body])
    return "\n".join(lines) + "\n"


def sidecar_text(node_id, kind, sources, title=None, relations=None):
    lines = [f"id: {node_id}", f"kind: {kind}", f"title: {json.dumps(title or node_id)}", "sources:"]
    lines.extend(f"  - {json.dumps(source)}" for source in sources)
    if relations:
        lines.append("relations:")
        for relation, targets in relations.items():
            lines.append(f"  {relation}: [{', '.join(targets)}]")
    return "\n".join(lines) + "\n"


class GraphRegisterCliTests(unittest.TestCase):
    def setUp(self):
        self._temporary = tempfile.TemporaryDirectory()
        self.base = Path(self._temporary.name)
        self.root = self.base / "repo"
        self.root.mkdir()
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.com")
        self.git("config", "user.name", "Test")

    def tearDown(self):
        self._temporary.cleanup()

    def git(self, *args, check=True):
        result = subprocess.run(
            ["git", "-C", str(self.root), *args],
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
        if check and result.returncode != 0:
            self.fail(f"git {' '.join(args)} failed: {result.stderr}")
        return result

    def write(self, relative, content):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(textwrap.dedent(content).lstrip("\n"), encoding="utf-8")

    def commit(self):
        self.git("add", "-A")
        self.git("commit", "-qm", "fixture")

    def invoke(self, *args):
        return subprocess.run(
            [sys.executable, str(HELPER), *args],
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )

    def json_cli(self, *args):
        result = self.invoke(*args)
        return result, json.loads(result.stdout)

    def plan(self, nodes, name="plan.json"):
        path = self.base / name
        path.write_text(json.dumps({"version": 1, "nodes": nodes}), encoding="utf-8")
        return path

    def snapshot(self):
        return {
            path.relative_to(self.root).as_posix(): path.read_bytes()
            for path in sorted(self.root.rglob("*"))
            if path.is_file() and ".git" not in path.relative_to(self.root).parts
        }

    def validate(self):
        result = subprocess.run(
            [sys.executable, str(CORE), "validate", "--root", str(self.root), "--json"],
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
        return result, json.loads(result.stdout)
    def test_help_and_invocation_boundaries(self):
        for args in (("--help",), ("candidates", "--help"), ("suggest", "--help"), ("preview", "--help"), ("apply", "--help")):
            result = self.invoke(*args)
            self.assertEqual(0, result.returncode, args)
        help_text = {name: " ".join(self.invoke(name, "--help").stdout.split()) for name in ("candidates", "suggest", "preview", "apply")}
        self.assertIn("never writes", help_text["candidates"].lower())
        self.assertIn("idAvailable", help_text["suggest"])
        self.assertTrue(all(token in help_text["preview"] for token in ("plan", "document", "sources", "previewDigest")))
        self.assertIn("never commits", help_text["apply"])
        self.assertEqual(2, self.invoke().returncode)
        self.assertEqual(2, self.invoke("apply", "--root", str(self.root), "--plan", "x").returncode)
        result = self.invoke("candidates", "--root", str(self.root), "--json")
        self.assertEqual(2, result.returncode)
        self.assertIn("Git", result.stderr)
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        result, payload = self.json_cli("candidates", "--root", str(self.root), "--json", "--path", "docs/req.md")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["docs/req.md"], [row["path"] for row in payload["candidates"]])
        self.assertEqual("git_unavailable", payload["warnings"][0]["code"])
        self.write(".gitignore", "ignored.txt\n")
        self.write("ignored.txt", "ignored\n")
        result, payload = self.json_cli("candidates", "--root", str(self.root), "--json", "--path", ".")
        paths = [row["path"] for row in payload["candidates"]]
        self.assertIn("docs/req.md", paths)
        self.assertNotIn("ignored.txt", paths)
    def test_surrogate_plan_strings_return_json_diagnostics(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/new.md", "# New design\n")
        self.commit()
        for field, value in (("title", "Bad\ud800"), ("id", "REQ-\ud800")):
            node = {"id": "DES-SUR", "kind": "design", "title": "Surrogate", "document": "docs/new.md", "relations": {"implements": ["REQ-ROOT"]}}
            node[field] = value
            plan = self.plan([node], f"surrogate-{field}.json")
            result = self.invoke("preview", "--root", str(self.root), "--plan", str(plan), "--json")
            self.assertEqual(1, result.returncode)
            payload = json.loads(result.stdout)
            self.assertIn("plan_invalid", [error["code"] for error in payload["errors"]])
            self.assertNotIn("Traceback", result.stderr)
        bad_id = self.plan([{"id": 123, "kind": "design", "title": "Bad", "document": "docs/new.md", "relations": {}, "extra": True}], "bad-id.json")
        result = self.invoke("preview", "--root", str(self.root), "--plan", str(bad_id), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_invalid", [error["code"] for error in json.loads(result.stdout)["errors"]])
        self.assertNotIn("Traceback", result.stderr)
        bool_version = self.base / "bool-version.json"
        bool_version.write_text(json.dumps({"version": True, "nodes": []}), encoding="utf-8")
        result = self.invoke("preview", "--root", str(self.root), "--plan", str(bool_version), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_invalid", [error["code"] for error in json.loads(result.stdout)["errors"]])
    def test_candidates_working_tree_ignored_and_explicit_directory(self):
        self.write(".gitignore", "ignored.txt\n")
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("features/keep.txt", "keep\n")
        self.write("features/deleted.txt", "gone\n")
        self.commit()
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement", body="# Changed\n"))
        self.write("features/changed.txt", "changed\n")
        self.write("staged.txt", "staged\n")
        self.write("untracked.txt", "untracked\n")
        self.write("ignored.txt", "ignored\n")
        self.git("add", "staged.txt")
        before = self.snapshot()
        result, payload = self.json_cli("candidates", "--root", str(self.root), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(before, self.snapshot())
        self.assertEqual(
            ["docs/req.md", "features/changed.txt", "staged.txt", "untracked.txt"],
            [row["path"] for row in payload["candidates"]],
        )
        by_path = {row["path"]: row for row in payload["candidates"]}
        self.assertEqual(["REQ-ROOT"], [item["id"] for item in by_path["docs/req.md"]["registered"]])
        self.assertTrue(by_path["docs/req.md"]["changed"])
        (self.root / "features" / "deleted.txt").unlink()
        result, payload = self.json_cli("candidates", "--root", str(self.root), "--json", "--path", "features")
        self.assertEqual(0, result.returncode)
        self.assertEqual(["features/changed.txt", "features/keep.txt"], [row["path"] for row in payload["candidates"]])
        self.assertFalse(payload["candidates"][1]["changed"])
        result, payload = self.json_cli("candidates", "--root", str(self.root), "--json", "--path", "docs/req.md")
        self.assertEqual(["docs/req.md"], [row["path"] for row in payload["candidates"]])
        result, payload = self.json_cli("candidates", "--root", str(self.root), "--json", "--path", ".")
        self.assertIn("docs/req.md", [row["path"] for row in payload["candidates"]])
        self.assertIn("features/keep.txt", [row["path"] for row in payload["candidates"]])
    def test_suggest_uses_h1_and_reports_collision(self):
        self.write(
            "docs/req.md",
            '---\ngraph:\n  id: REQ-REQ\n  kind: requirement\n  title: "Headline"\n---\n# Requirement Headline\n',
        )
        self.commit()
        result, payload = self.json_cli("suggest", "--root", str(self.root), "--kind", "requirement", "--path", "docs/req.md", "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual({"id": "REQ-REQ", "title": "Requirement Headline", "idAvailable": False}, payload["suggestion"])
        self.write("src/my_tool.py", "x = 1\n")
        result, payload = self.json_cli("suggest", "--root", str(self.root), "--kind", "implementation", "--path", "src/my_tool.py", "--title", "My Tool", "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual({"id": "IMPL-MY-TOOL", "title": "My Tool", "idAvailable": True}, payload["suggestion"])
        self.write("docs/中文.md", "# My Design\n")
        result, payload = self.json_cli("suggest", "--root", str(self.root), "--kind", "design", "--path", "docs/中文.md", "--json")
        self.assertEqual({"id": "DES-MY-DESIGN", "title": "My Design", "idAvailable": True}, payload["suggestion"])
        (self.base / "outside.md").write_text("# Outside\n", encoding="utf-8")
        result, payload = self.json_cli("suggest", "--root", str(self.root), "--kind", "design", "--path", "../outside.md", "--json")
        self.assertEqual(1, result.returncode)
        self.assertEqual("candidate_invalid", payload["errors"][0]["code"])
        self.assertIsNone(payload["suggestion"]["id"])
    def test_preview_apply_new_nodes_and_idempotent_reapply(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/design.md", "---\nstatus: draft\n---\n# New Design\n\nDesign text.\n")
        self.commit()
        self.write("src/impl.py", "value = 1\n")
        self.write("tests/test_impl.py", "def test_it():\n    pass\n")
        plan = self.plan([
            {"id": "DES-NEW", "kind": "design", "title": "New Design", "document": "docs/design.md", "relations": {"implements": ["REQ-ROOT"]}},
            {"id": "IMPL-NEW", "kind": "implementation", "title": "New Impl", "sources": ["src/impl.py"], "relations": {"implements": ["DES-NEW"], "validated_by": ["EVID-NEW"]}},
            {"id": "EVID-NEW", "kind": "evidence", "title": "New Evidence", "sources": ["tests/test_impl.py"], "relations": {}},
            {"id": "REQ-ROOT", "kind": "requirement", "title": "REQ-ROOT", "document": "docs/req.md", "relations": {}},
        ])
        before = self.snapshot()
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(before, self.snapshot())
        self.assertEqual(64, len(preview["previewDigest"]))
        self.assertEqual(["create", "create", "create", "noop"], [item["action"] for item in preview["changes"]])
        self.assertEqual(["DES-NEW", "EVID-NEW", "IMPL-NEW", "REQ-ROOT"], [item["nodeId"] for item in preview["changes"]])
        by_id = {node["id"]: node for node in preview["nodes"]}
        self.assertEqual(["IMPL-NEW"], by_id["DES-NEW"]["backlinks"]["implements"])
        self.assertEqual(["IMPL-NEW"], by_id["EVID-NEW"]["backlinks"]["validated_by"])
        self.assertEqual(set(by_id), set(preview["impacts"]))
        reordered = json.loads(plan.read_text(encoding="utf-8"))
        reordered["nodes"].reverse()
        reordered_path = self.base / "reordered.json"
        reordered_path.write_text(json.dumps(reordered), encoding="utf-8")
        result, preview_reordered = self.json_cli("preview", "--root", str(self.root), "--plan", str(reordered_path), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(preview["previewDigest"], preview_reordered["previewDigest"])
        result, applied = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertTrue(applied["applied"])
        self.assertEqual(["docs/design.md", "docs/graph/nodes/EVID-NEW.yaml", "docs/graph/nodes/IMPL-NEW.yaml"], applied["changedPaths"])
        self.assertEqual(set(by_id), {node["id"] for node in applied["nodes"]})
        self.assertEqual(set(by_id), set(applied["impacts"]))
        after = self.snapshot()
        result, validation = self.validate()
        self.assertEqual(0, result.returncode, validation)
        self.assertEqual({"nodes": 4, "relationships": 3, "errors": 0, "warnings": 0}, validation["summary"])
        design = (self.root / "docs/design.md").read_text(encoding="utf-8")
        self.assertIn("status: draft", design)
        self.assertTrue(design.endswith("# New Design\n\nDesign text.\n"))
        result, repeated = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertFalse(repeated["applied"])
        self.assertTrue(repeated["alreadySatisfied"])
        self.assertEqual([], repeated["changedPaths"])
        self.assertEqual(after, self.snapshot())
    def test_apply_writes_unicode_titles_without_json_escapes(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/design.md", "# Design\n")
        self.commit()
        plan = self.plan([
            {"id": "DES-CJK", "kind": "design", "title": "机器人流程与接缝", "document": "docs/design.md",
             "relations": {"implements": ["REQ-ROOT"]}},
        ])
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        result, applied = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan),
                                        "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        text = (self.root / "docs/design.md").read_text(encoding="utf-8")
        self.assertIn('  title: "机器人流程与接缝"', text)
        self.assertNotIn(r"\u", text)

    def test_update_removes_relation_adds_source_and_preserves_other_frontmatter(self):
        self.write(
            "docs/req.md",
            '---\nstatus: draft\ngraph:\n  id: REQ-UPD\n  kind: requirement\n  title: "Old"\n  relations:\n    validated_by: [EVID-UPD]\n\n# keep this comment\ncustom: keep-me\n---\n# Old\n\nbody\n',
        )
        self.write("tests/e.py", "pass\n")
        self.write("tests/e2.py", "pass\n")
        self.write("docs/graph/nodes/EVID-UPD.yaml", sidecar_text("EVID-UPD", "evidence", ["tests/e.py"], "Old Evidence"))
        self.commit()
        plan = self.plan([
            {"id": "REQ-UPD", "kind": "requirement", "title": "New", "document": "docs/req.md", "relations": {}},
            {"id": "EVID-UPD", "kind": "evidence", "title": "Updated Evidence", "sources": ["tests/e.py", "tests/e2.py"], "relations": {}},
        ])
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["update", "update"], [item["action"] for item in preview["changes"]])
        diff = {item["nodeId"]: item for item in preview["changes"]}
        fields = {f["field"]: f for f in diff["REQ-UPD"]["fields"]}
        self.assertEqual(["EVID-UPD"], fields["relations.validated_by"]["before"])
        self.assertEqual([], fields["relations.validated_by"]["after"])
        self.assertEqual(["unreferenced_evidence"], [w["code"] for w in preview["warnings"]])
        result, applied = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(1, len(applied["warnings"]))
        req = (self.root / "docs/req.md").read_text(encoding="utf-8")
        self.assertIn("status: draft\n", req)
        self.assertIn("\n\n# keep this comment\ncustom: keep-me\n---\n", req)
        self.assertIn('  title: "New"', req)
        self.assertNotIn("validated_by", req)
        self.assertIn("# Old\n\nbody\n", req)
        sidecar = (self.root / "docs/graph/nodes/EVID-UPD.yaml").read_text(encoding="utf-8")
        self.assertIn('title: "Updated Evidence"', sidecar)
        self.assertIn("tests/e2.py", sidecar)
    def test_stale_preview_after_unrelated_declaration_change(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/other.md", doc_text("REQ-OTHER", "requirement", title="Other"))
        self.write("docs/new_design.md", "# New design\n")
        self.commit()
        plan = self.plan([
            {"id": "DES-NEW", "kind": "design", "title": "New design", "document": "docs/new_design.md", "relations": {"implements": ["REQ-ROOT"]}},
        ])
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.write("docs/other.md", doc_text("REQ-OTHER", "requirement", title="Other changed"))
        before = self.snapshot()
        result, payload = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("stale_preview", [error["code"] for error in payload["errors"]])
        self.assertEqual(before, self.snapshot())
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.write("docs/new_design.md", "# New design\n\nChanged body after preview.\n")
        before = self.snapshot()
        result, payload = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("stale_preview", [error["code"] for error in payload["errors"]])
        self.assertEqual(before, self.snapshot())
    def test_conflicts_and_zero_error_gate_do_not_write(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/other.md", doc_text("DES-OTHER", "design", relations={"implements": ["REQ-ROOT"]}))
        self.write("docs/new_design.md", "# New design\n")
        self.write("docs/new_design2.md", "# New design 2\n")
        self.write("src/shared.py", "shared = 1\n")
        self.write("docs/graph/nodes/IMPL-OWNER.yaml", sidecar_text("IMPL-OWNER", "implementation", ["src/shared.py"], "Owner", {"implements": ["REQ-ROOT"]}))
        self.write("src/orphan.py", "x = 1\n")
        self.commit()
        before = self.snapshot()
        path_move = self.plan([
            {"id": "DES-OTHER", "kind": "design", "title": "DES-OTHER", "document": "docs/new_design.md", "relations": {"implements": ["REQ-ROOT"]}},
        ], "path.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(path_move), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        self.assertIsNone(payload["previewDigest"])
        duplicate_doc = self.plan([
            {"id": "DES-NEW", "kind": "design", "title": "New", "document": "docs/other.md", "relations": {"implements": ["REQ-ROOT"]}},
        ], "doc.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(duplicate_doc), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        same_document = self.plan([
            {"id": "DES-NEW", "kind": "design", "title": "New", "document": "docs/new_design.md", "relations": {"implements": ["REQ-ROOT"]}},
            {"id": "DES-NEW-2", "kind": "design", "title": "New 2", "document": "docs/new_design.md", "relations": {"implements": ["REQ-ROOT"]}},
        ], "same-document.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(same_document), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        shared_source = self.plan([
            {"id": "IMPL-NEW", "kind": "implementation", "title": "Shared", "sources": ["src/shared.py"], "relations": {"implements": ["REQ-ROOT"]}},
        ], "shared.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(shared_source), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        missing_source = self.plan([
            {"id": "IMPL-MISSING", "kind": "implementation", "title": "Missing", "sources": ["src/missing.py"], "relations": {"implements": ["REQ-ROOT"]}},
        ], "missing.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(missing_source), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("source_path_invalid", [error["code"] for error in payload["errors"]])
        wrong_relation = self.plan([
            {"id": "REQ-BAD", "kind": "requirement", "title": "Bad", "document": "docs/new_design2.md", "relations": {"implements": ["REQ-ROOT"]}},
        ], "wrong-relation.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(wrong_relation), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("relation_kind_mismatch", [error["code"] for error in payload["errors"]])
        (self.root / "docs" / "alias").symlink_to(self.root / "docs", target_is_directory=True)
        aliased_doc = self.plan([
            {"id": "REQ-ALIAS", "kind": "requirement", "title": "Alias", "document": "docs/alias/req.md", "relations": {}},
        ], "alias-document.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(aliased_doc), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        if (self.root / "DOCS" / "req.md").exists():
            case_doc = self.plan([
                {"id": "REQ-CASE", "kind": "requirement", "title": "Case", "document": "DOCS/req.md", "relations": {}},
            ], "case-document.json")
            result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(case_doc), "--json")
            self.assertEqual(1, result.returncode)
            self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        aliased_source = self.plan([
            {"id": "IMPL-ALIAS", "kind": "implementation", "title": "Alias", "sources": ["docs/alias/req.md"], "relations": {"implements": ["REQ-ROOT"]}},
        ], "alias-source.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(aliased_source), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        carrier = self.plan([
            {"id": "DES-OTHER", "kind": "design", "title": "DES-OTHER", "sources": ["docs/new_design2.md"], "relations": {"implements": ["REQ-ROOT"]}},
        ], "carrier.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(carrier), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        changed_kind = self.plan([
            {"id": "DES-OTHER", "kind": "implementation", "title": "DES-OTHER", "document": "docs/other.md", "relations": {"implements": ["REQ-ROOT"]}},
        ], "changed-kind.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(changed_kind), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("id_prefix_kind_mismatch", [error["code"] for error in payload["errors"]])
        orphan = self.plan([
            {"id": "IMPL-ORPHAN", "kind": "implementation", "title": "Orphan", "sources": ["src/orphan.py"], "relations": {}},
        ], "orphan.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(orphan), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("orphan_delivery", [error["code"] for error in payload["errors"]])
        self.assertEqual(len(payload["errors"]), payload["summary"]["errors"])
        result, payload = self.json_cli("apply", "--root", str(self.root), "--plan", str(orphan), "--preview-digest", "0" * 64, "--json")
        self.assertEqual(1, result.returncode)
        self.assertEqual(before, self.snapshot())
    def test_partial_write_failure_is_rolled_back(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/a.md", "# A\n")
        self.write("src/a.py", "x = 1\n")
        self.commit()
        plan = self.plan([
            {"id": "REQ-FAIL", "kind": "requirement", "title": "A", "document": "docs/a.md", "relations": {}},
            {"id": "IMPL-FAIL", "kind": "implementation", "title": "A impl", "sources": ["src/a.py"], "relations": {"implements": ["REQ-FAIL"]}},
        ])
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        before = self.snapshot()
        before_mode = (self.root / "docs" / "a.md").stat().st_mode & 0o7777
        nodes_dir = self.root / "docs" / "graph" / "nodes"
        nodes_dir.mkdir(parents=True, exist_ok=True)
        try:
            os.chmod(nodes_dir, 0o555)
            result, payload = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        finally:
            os.chmod(nodes_dir, 0o755)
        self.assertEqual(1, result.returncode)
        self.assertIn("write_failed", [error["code"] for error in payload["errors"]])
        self.assertEqual(before_mode, (self.root / "docs" / "a.md").stat().st_mode & 0o7777)
        self.assertEqual(before, self.snapshot())
    def test_replace_failure_after_a_write_restores_earlier_file(self):
        if sys.platform != "darwin":
            self.skipTest("chflags immutable-file failure injection is macOS-specific")
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/a.md", "# New requirement\n")
        self.write("src/impl.py", "x = 1\n")
        self.write("docs/graph/nodes/IMPL-ROOT.yaml", sidecar_text("IMPL-ROOT", "implementation", ["src/impl.py"], "Old impl", {"implements": ["REQ-ROOT"]}))
        self.commit()
        plan = self.plan([
            {"id": "REQ-NEW", "kind": "requirement", "title": "New", "document": "docs/a.md", "relations": {}},
            {"id": "IMPL-ROOT", "kind": "implementation", "title": "New impl", "sources": ["src/impl.py"], "relations": {"implements": ["REQ-ROOT"]}},
        ])
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        before = self.snapshot()
        target = self.root / "docs" / "graph" / "nodes" / "IMPL-ROOT.yaml"
        try:
            subprocess.run(["chflags", "uchg", str(target)], check=True)
            result, payload = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        finally:
            subprocess.run(["chflags", "nouchg", str(target)], check=False)
        self.assertEqual(1, result.returncode)
        self.assertIn("write_failed", [error["code"] for error in payload["errors"]])
        self.assertEqual(before, self.snapshot())

    def test_invalid_current_graph_blocks_preview(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("docs/bad.md", doc_text("DES-BAD", "design", relations={"implements": ["REQ-MISSING"]}))
        self.commit()
        plan = self.plan([], "empty.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("unresolved_target", [error["code"] for error in payload["errors"]])

    def test_kinds_relation_matrix_supersedes_and_duplicate_id(self):
        self.write("docs/req.md", doc_text("REQ-A", "requirement"))
        self.write("docs/decision.md", "# Decision\n")
        self.write("docs/design.md", "# Design\n")
        self.write("docs/req_new.md", "# New requirement\n")
        self.write("docs/bad.md", "# Bad requirement\n")
        self.write("src/generator.py", "x = 1\n")
        self.write("src/impl.py", "x = 1\n")
        self.write("tests/evidence.py", "pass\n")
        self.commit()
        matrix = self.plan([
            {"id": "DEC-A", "kind": "decision", "title": "Decision", "document": "docs/decision.md", "relations": {"derives_from": ["REQ-A"]}},
            {"id": "DES-A", "kind": "design", "title": "Design", "document": "docs/design.md", "relations": {"implements": ["REQ-A"], "blocked_by": ["REQ-A"]}},
            {"id": "IMPL-A", "kind": "implementation", "title": "Impl", "sources": ["src/impl.py"], "relations": {"implements": ["DES-A"], "depends_on": ["PGEN-A"], "validated_by": ["EVID-A"]}},
            {"id": "PGEN-A", "kind": "prompt_or_generator", "title": "Generator", "sources": ["src/generator.py"], "relations": {"implements": ["REQ-A"]}},
            {"id": "EVID-A", "kind": "evidence", "title": "Evidence", "sources": ["tests/evidence.py"], "relations": {}},
        ], "matrix.json")
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(matrix), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual({"decision", "design", "implementation", "prompt_or_generator", "evidence"}, {node["kind"] for node in preview["nodes"]})
        supersedes = self.plan([
            {"id": "REQ-NEW", "kind": "requirement", "title": "New requirement", "document": "docs/req_new.md", "relations": {"supersedes": ["REQ-A"]}},
        ], "supersedes.json")
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(supersedes), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["REQ-A"], preview["nodes"][0]["relations"]["supersedes"])
        wrong_relation = self.plan([
            {"id": "REQ-BAD", "kind": "requirement", "title": "Bad", "document": "docs/bad.md", "relations": {"implements": ["REQ-A"]}},
        ], "wrong-kind.json")
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(wrong_relation), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("relation_kind_mismatch", [error["code"] for error in payload["errors"]])
        self.write("docs/duplicate.md", doc_text("REQ-A", "requirement"))
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(self.plan([], "empty.json")), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("duplicate_id", [error["code"] for error in payload["errors"]])

    def test_sidecar_symlink_outside_root_is_rejected(self):
        self.write("docs/req.md", doc_text("REQ-ROOT", "requirement"))
        self.write("src/x.py", "x = 1\n")
        self.commit()
        outside = self.base / "outside-nodes"
        outside.mkdir()
        link = self.root / "docs" / "graph" / "nodes"
        link.parent.mkdir(parents=True)
        link.symlink_to(outside, target_is_directory=True)
        plan = self.plan([
            {"id": "IMPL-LINK", "kind": "implementation", "title": "Link", "sources": ["src/x.py"], "relations": {"implements": ["REQ-ROOT"]}},
        ])
        before = self.snapshot()
        result, payload = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(1, result.returncode)
        self.assertIn("plan_conflict", [error["code"] for error in payload["errors"]])
        self.assertEqual([], list(outside.iterdir()))
        self.assertEqual(before, self.snapshot())

    def test_existing_symlinked_document_path_can_still_be_updated(self):
        self.write("docs/target.dat", doc_text("REQ-LINK", "requirement", title="Old"))
        (self.root / "docs" / "req.md").symlink_to("target.dat")
        self.commit()
        result, payload = self.validate()
        self.assertEqual(0, result.returncode, payload)
        plan = self.plan([
            {"id": "REQ-LINK", "kind": "requirement", "title": "New", "document": "docs/req.md", "relations": {}},
        ])
        result, preview = self.json_cli("preview", "--root", str(self.root), "--plan", str(plan), "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(["update"], [change["action"] for change in preview["changes"]])
        result, applied = self.json_cli("apply", "--root", str(self.root), "--plan", str(plan), "--preview-digest", preview["previewDigest"], "--json")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn('title: "New"', (self.root / "docs" / "req.md").read_text(encoding="utf-8"))

    def test_skill_contract_points_to_helper_and_confirmation_gate(self):
        skill = REPOSITORY_ROOT / ".agents" / "skills" / "graph-register" / "SKILL.md"
        self.assertTrue(skill.is_file(), skill)
        text = skill.read_text(encoding="utf-8")
        self.assertTrue(text.startswith("---\n"))
        frontmatter = text.split("---", 2)[1]
        self.assertIn("name: graph-register", frontmatter)
        description = next((line for line in frontmatter.splitlines() if line.startswith("description:")), "")
        self.assertGreater(len(description), 30)
        gate = "只有得到用户对这张 preview 的明确确认，才运行"
        self.assertIn(gate, text)
        self.assertLess(text.index(gate), text.index("apply --plan PLAN --preview-digest"))
        self.assertIn("graph_register.py", text)
        self.assertIn("previewDigest", text)
        self.assertIn("preview", text)
        self.assertIn("apply", text)
        self.assertIn("确认", text)


if __name__ == "__main__":
    unittest.main()
