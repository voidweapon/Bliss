"""Human-guided registration for the shared document graph.

The helper is deliberately not a semantic inferencer.  It inventories explicit
candidate paths, builds a declarative desired-state plan, previews the exact
file changes and uses the read-only graph core to validate the hypothetical
result before any verified apply.
"""
from __future__ import annotations

import argparse
import copy
import difflib
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

import document_graph as dg

SCHEMA_VERSION = 1
PLAN_VERSION = 1
PLAN_NODE_FIELDS = frozenset({"id", "kind", "title", "relations", "document", "sources"})
DIAGNOSTIC_KEYS = ("code", "nodeId", "targetId", "relation", "source", "message")
class GitError(Exception):
    """Git cannot enumerate candidate paths for this root."""
def _diag(code, message, **kwargs):
    return dg._diag(code, message, **kwargs)
def _sort_diagnostics(items):
    items.sort(key=dg._diag_sort_key)
def _canonical(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
def _contains_surrogate(value):
    if isinstance(value, str):
        return any(0xD800 <= ord(char) <= 0xDFFF for char in value)
    if isinstance(value, list):
        return any(_contains_surrogate(item) for item in value)
    if isinstance(value, dict):
        return any(_contains_surrogate(key) or _contains_surrogate(item) for key, item in value.items())
    return False
def _digest(plan, before_payload, after_payload, file_digests):
    raw = _canonical(
        {"plan": plan, "before": before_payload, "after": after_payload, "files": file_digests}
    ).encode("utf-8")
    return hashlib.sha256(raw).hexdigest()
def _file_digests(root, paths):
    result = {}
    for relative in sorted(paths):
        path = root / relative
        try:
            result[relative] = hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else None
        except OSError:
            result[relative] = "unreadable"
    return result
def _root_display(root):
    return str(root)
def _relative_input(root, value):
    """Normalise an explicit CLI path and keep it inside the root."""
    candidate = Path(value)
    if not candidate.is_absolute():
        candidate = root / candidate
    try:
        resolved = candidate.resolve(strict=False)
        return resolved.relative_to(root).as_posix()
    except (OSError, RuntimeError, ValueError) as error:
        raise dg.RepositoryError(f"path '{value}' is outside repository root '{root}'") from error
def _inside_root(root, path):
    try:
        Path(path).resolve(strict=False).relative_to(root.resolve())
        return True
    except (OSError, RuntimeError, ValueError):
        return False
def _file_identity(root, relative):
    try:
        info = (root / relative).stat()
    except OSError:
        return ("path", relative)
    return ("inode", info.st_dev, info.st_ino)
def _literal_repo_path(root, relative):
    parts = relative.split("/")
    current = root
    for index, part in enumerate(parts):
        try:
            if part not in os.listdir(current):
                return False
        except OSError:
            return False
        current = current / part
        if current.is_symlink() and index < len(parts) - 1:
            return False
    return current.is_file()
def _git(root, *args, check=True):
    try:
        result = subprocess.run(
            ["git", "-C", str(root), *args],
            text=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
    except OSError as error:
        raise GitError(str(error)) from error
    if check and result.returncode != 0:
        message = (result.stderr or result.stdout).strip() or f"git {' '.join(args)} failed"
        raise GitError(message)
    return result
def _git_worktree_files(root):
    top = _git(root, "rev-parse", "--show-toplevel", check=False)
    if top.returncode != 0:
        raise GitError("candidate discovery requires a Git worktree")
    try:
        top_level = Path(top.stdout.strip()).resolve(strict=True)
    except (OSError, RuntimeError) as error:
        raise GitError("cannot resolve the Git worktree root") from error
    if top_level != root:
        raise GitError(f"root is not the Git worktree top-level ({top_level})")
    tracked_result = _git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard")
    return {item for item in tracked_result.stdout.split("\0") if item and (root / item).is_file()}
def _git_paths(root):
    existing = _git_worktree_files(root)
    changed_result = _git(root, "diff", "--name-only", "-z", "HEAD", check=False)
    if changed_result.returncode != 0:
        raise GitError("candidate discovery requires a Git commit (HEAD)")
    changed = {item for item in changed_result.stdout.split("\0") if item}
    untracked_result = _git(root, "ls-files", "--others", "--exclude-standard", "-z")
    untracked = {item for item in untracked_result.stdout.split("\0") if item}
    changed.update(untracked)
    return changed, existing
def _candidate_rows(root, explicit_paths):
    try:
        changed, existing = _git_paths(root)
        git_warning = None
    except GitError as error:
        if not explicit_paths:
            raise
        changed = set()
        try:
            existing = _git_worktree_files(root)
        except GitError:
            existing = None
        git_warning = _diag(
            "git_unavailable",
            f"Git change metadata unavailable ({error}); explicit paths are still listed and changed is false",
        )
    errors = []
    warnings = [git_warning] if git_warning is not None else []
    candidates = []
    if explicit_paths:
        selected = set()
        for value in explicit_paths:
            try:
                relative = _relative_input(root, value)
            except dg.RepositoryError as error:
                errors.append(_diag("candidate_invalid", str(error), source=value))
                continue
            target = root / relative
            if target.is_dir() or (target.exists() is False and value.endswith("/")):
                if existing is None:
                    errors.append(_diag("candidate_invalid", "directory enumeration requires a Git worktree; pass explicit files instead", source=value))
                    continue
                prefix = "" if relative in ("", ".") else relative.rstrip("/") + "/"
                selected.update(path for path in existing if path.startswith(prefix))
                continue
            selected.add(relative)
        candidates = sorted(selected)
    else:
        candidates = sorted(changed)

    graph = dg.build_graph(root)
    errors.extend(graph["errors"])
    warnings.extend(graph["warnings"])
    rows = []
    for relative in candidates:
        registered = []
        for node_id in sorted(graph["nodes"]):
            node = graph["nodes"][node_id]
            if relative in (node["path"], *node["sources"]):
                registered.append({
                    "id": node_id,
                    "kind": node["kind"],
                    "declaration": node["path"],
                })
        rows.append({
            "path": relative,
            "exists": (root / relative).is_file(),
            "changed": relative in changed,
            "registered": registered,
        })
    _sort_diagnostics(errors)
    _sort_diagnostics(warnings)
    return {
        "schemaVersion": SCHEMA_VERSION,
        "command": "candidates",
        "candidates": rows,
        "errors": errors,
        "warnings": warnings,
    }
def _ascii_slug(text):
    value = re.sub(r"[^A-Za-z0-9]+", "-", text).strip("-").upper()
    if not value:
        return ""
    parts = [part for part in value.split("-") if part]
    if not parts[0][0].isalpha():
        parts.insert(0, "NODE")
    return "-".join(parts)
def _markdown_h1(root, relative):
    path = root / relative
    if path.suffix.lower() != ".md":
        return None
    try:
        text = path.read_text(encoding="utf-8-sig")
    except (OSError, UnicodeError):
        return None
    lines = text.splitlines()
    index = 0
    if lines and lines[0].rstrip() == "---":
        for candidate in range(1, len(lines)):
            if lines[candidate].rstrip() == "---":
                index = candidate + 1
                break
    for line in lines[index:]:
        if line.startswith("# ") and line[2:].strip():
            return line[2:].strip()
    return None
def _suggestion(root, kind, path_value, title_value=None):
    try:
        relative = _relative_input(root, path_value)
    except dg.RepositoryError as error:
        return {
            "schemaVersion": SCHEMA_VERSION,
            "command": "suggest",
            "suggestion": {"id": None, "title": title_value or "", "idAvailable": False},
            "errors": [_diag("candidate_invalid", str(error), source=path_value)],
            "warnings": [],
        }, 1
    graph = dg.build_graph(root)
    errors = list(graph["errors"])
    warnings = list(graph["warnings"])
    title = title_value or _markdown_h1(root, relative) or re.sub(r"[_-]+", " ", Path(relative).stem).strip() or Path(relative).stem
    slug = _ascii_slug(Path(relative).stem) or _ascii_slug(title)
    node_id = f"{dg.KIND_PREFIX[kind]}-{slug}" if slug else None
    if node_id is not None and dg.ID_RE.fullmatch(node_id) is None:
        node_id = None
    if node_id is None:
        errors.append(_diag("suggestion_unavailable", "cannot derive a valid ID from the path; ask the user for an ID", source=relative))
    available = node_id is not None and node_id not in graph["nodes"]
    _sort_diagnostics(errors)
    _sort_diagnostics(warnings)
    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "command": "suggest",
        "suggestion": {"id": node_id, "title": title, "idAvailable": available},
        "errors": errors,
        "warnings": warnings,
    }
    return payload, (1 if errors else 0)
def _normalise_plan_relations(value, errors, node_id):
    if not isinstance(value, dict):
        errors.append(_diag("plan_invalid", "'relations' must be an object", node_id=node_id))
        return {}
    clean = {}
    for relation in sorted(value):
        targets = value[relation]
        if relation not in dg.RELATIONS:
            errors.append(_diag("plan_invalid", f"unknown relation '{relation}'", node_id=node_id, relation=relation))
            continue
        if not isinstance(targets, list) or any((not isinstance(target, str) or not target.strip()) for target in targets):
            errors.append(_diag("plan_invalid", f"relation '{relation}' must be a list of target ID strings", node_id=node_id, relation=relation))
            continue
        if targets:
            clean[relation] = sorted(set(targets))
    return clean
def _load_plan(value):
    try:
        plan = json.loads(Path(value).read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as error:
        return None, [_diag("plan_invalid", f"cannot read plan JSON: {error}")]
    if not isinstance(plan, dict):
        return None, [_diag("plan_invalid", "plan must be a JSON object")]
    if _contains_surrogate(plan):
        return None, [_diag("plan_invalid", "plan strings must not contain Unicode surrogate code points")]
    errors = []
    for field in sorted(plan):
        if field not in {"version", "nodes"}:
            errors.append(_diag("plan_invalid", f"unknown plan field '{field}'"))
    if type(plan.get("version")) is not int or plan.get("version") != PLAN_VERSION:
        errors.append(_diag("plan_invalid", f"plan version must be {PLAN_VERSION}"))
    if not isinstance(plan.get("nodes"), list):
        errors.append(_diag("plan_invalid", "plan 'nodes' must be a list"))
    return plan, errors
def _plan_node(raw, root, graph, errors):
    if not isinstance(raw, dict):
        errors.append(_diag("plan_invalid", "plan node must be an object"))
        return None
    id_hint = raw.get("id") if isinstance(raw.get("id"), str) else None
    for field in sorted(raw):
        if field not in PLAN_NODE_FIELDS:
            errors.append(_diag("plan_invalid", f"unknown plan node field '{field}'", node_id=id_hint))
    node_id = raw.get("id")
    if not isinstance(node_id, str) or not node_id.strip():
        errors.append(_diag("plan_invalid", "plan node needs a non-empty 'id'"))
        return None
    for field in ("id", "kind", "title", "relations"):
        if field not in raw:
            errors.append(_diag("plan_invalid", f"missing plan node field '{field}'", node_id=node_id))
    has_document = "document" in raw
    has_sources = "sources" in raw
    if has_document == has_sources:
        errors.append(_diag("plan_invalid", "plan node needs exactly one of 'document' or 'sources'", node_id=node_id))
        return None
    relations = _normalise_plan_relations(raw.get("relations"), errors, node_id)
    raw_for_core = {
        "id": raw.get("id"),
        "kind": raw.get("kind"),
        "title": raw.get("title"),
        "relations": relations,
    }
    if has_document:
        document = raw.get("document")
        if not isinstance(document, str) or not document.endswith(".md"):
            errors.append(_diag("plan_invalid", "'document' must be a repository-relative .md path", node_id=node_id))
            return None
        reason = dg._source_error(root, document)
        if reason is not None:
            errors.append(_diag("source_path_invalid", f"document '{document}' of {node_id} is {reason}", node_id=node_id, source=document))
            return None
        if not _literal_repo_path(root, document):
            errors.append(_diag("plan_conflict", f"document '{document}' must use its literal repository path", node_id=node_id, source=document))
            return None
        if any(part in {".git", ".review-git"} for part in document.split("/")) or document.startswith("docs/templates/"):
            errors.append(_diag("plan_invalid", f"document '{document}' is outside the graph discovery scope", node_id=node_id, source=document))
            return None
        candidate, diagnostics = dg._candidate_from_mapping(raw_for_core, document, "document")
    else:
        sources = raw.get("sources")
        if not isinstance(sources, list) or not sources or any((not isinstance(source, str) or not source.strip()) for source in sources):
            errors.append(_diag("plan_invalid", "'sources' must be a non-empty list of paths", node_id=node_id))
            return None
        sidecar_path = f"docs/graph/nodes/{node_id}.yaml"
        if not _inside_root(root, root / sidecar_path):
            errors.append(_diag("plan_conflict", f"sidecar path '{sidecar_path}' escapes the repository root", node_id=node_id, source=sidecar_path))
            return None
        raw_for_core["sources"] = sorted(set(sources))
        candidate, diagnostics = dg._candidate_from_mapping(raw_for_core, sidecar_path, "sidecar", filename_stem=node_id)
        if candidate is not None:
            for source in raw_for_core["sources"]:
                reason = dg._source_error(root, source)
                if reason is not None:
                    errors.append(_diag("source_path_invalid", f"source path '{source}' of {node_id} is {reason}", node_id=node_id, source=source))
            candidate["sources"] = raw_for_core["sources"]
    errors.extend(diagnostics)
    if candidate is None:
        return None
    return candidate
def _check_identity_conflicts(desired, current_nodes, errors):
    for node_id in sorted(desired):
        node = desired[node_id]
        current = current_nodes.get(node_id)
        if current is None:
            continue
        if current["kind"] != node["kind"]:
            errors.append(_diag("plan_conflict", f"cannot change kind of existing node {node_id}", node_id=node_id))
        if current["origin"] != node["origin"]:
            errors.append(_diag("plan_conflict", f"cannot change declaration carrier of existing node {node_id}", node_id=node_id))
        if node["origin"] == "document" and current["path"] != node["path"]:
            errors.append(_diag("plan_conflict", f"cannot change document path of existing node {node_id}", node_id=node_id))
def _check_document_conflicts(root, desired, current_nodes, errors):
    by_path = {}
    for node_id, node in current_nodes.items():
        for path in (node["path"], *node["sources"]):
            by_path.setdefault(_file_identity(root, path), set()).add(node_id)
    for node_id in sorted(desired):
        node = desired[node_id]
        for path in sorted({node["path"], *node["sources"]}):
            for owner in sorted(by_path.get(_file_identity(root, path), set()) - {node_id}):
                errors.append(_diag("plan_conflict", f"path '{path}' already belongs to node {owner}", node_id=node_id, source=path))
    desired_owners = {}
    for node_id in sorted(desired):
        for path in sorted({desired[node_id]["path"], *desired[node_id]["sources"]}):
            desired_owners.setdefault(_file_identity(root, path), set()).add(node_id)
    for owners in desired_owners.values():
        if len(owners) > 1:
            for node_id in sorted(owners):
                errors.append(_diag("plan_conflict", f"plan assigns one file to multiple nodes: {', '.join(sorted(owners))}", node_id=node_id))
def _backlinks(nodes):
    for node in nodes.values():
        node["backlinks"] = {relation: [] for relation in dg.RELATIONS}
    for node_id, node in nodes.items():
        for relation in dg.RELATIONS:
            for target_id in node["relations"][relation]:
                if target_id in nodes:
                    nodes[target_id]["backlinks"][relation].append(node_id)
    for node in nodes.values():
        for relation in dg.RELATIONS:
            node["backlinks"][relation] = sorted(set(node["backlinks"][relation]))
def _after_state(current_nodes, desired, root, plan_errors):
    nodes = copy.deepcopy(current_nodes)
    nodes.update(copy.deepcopy(desired))
    _backlinks(nodes)
    errors = list(plan_errors)
    warnings = []
    dg._validate_relations(nodes, errors)
    dg._mark_cycles(nodes, errors)
    dg._check_stale_references(nodes, errors)
    dg._check_orphan_deliveries(nodes, errors)
    dg._warn_unreferenced_evidence(nodes, warnings)
    _sort_diagnostics(errors)
    _sort_diagnostics(warnings)
    return nodes, errors, warnings
def _fields(before, after):
    rows = []
    for field in ("title", "sources"):
        if before is None or before[field] != after[field]:
            rows.append({"field": field, "before": None if before is None else before[field], "after": after[field]})
    for relation in dg.RELATIONS:
        before_targets = [] if before is None else before["relations"][relation]
        after_targets = after["relations"][relation]
        if before is None or before_targets != after_targets:
            rows.append({"field": f"relations.{relation}", "before": None if before is None else before_targets, "after": after_targets})
    return rows
def _quote(value):
    return json.dumps(value, ensure_ascii=False)
def _graph_block(node):
    lines = [
        "graph:",
        f"  id: {node['id']}",
        f"  kind: {node['kind']}",
        f"  title: {_quote(node['title'])}",
    ]
    relations = {relation: node["relations"][relation] for relation in dg.RELATIONS if node["relations"][relation]}
    if relations:
        lines.append("  relations:")
        for relation in dg.RELATIONS:
            if relation in relations:
                lines.append(f"    {relation}: [{', '.join(relations[relation])}]")
    return lines
def _sidecar_text(node):
    lines = [
        f"id: {node['id']}",
        f"kind: {node['kind']}",
        f"title: {_quote(node['title'])}",
        "sources:",
    ]
    lines.extend(f"  - {_quote(source)}" for source in node["sources"])
    relations = {relation: node["relations"][relation] for relation in dg.RELATIONS if node["relations"][relation]}
    if relations:
        lines.append("relations:")
        for relation in dg.RELATIONS:
            if relation in relations:
                lines.append(f"  {relation}: [{', '.join(relations[relation])}]")
    return "\n".join(lines) + "\n"
def _document_text(original, node):
    had_bom = original.startswith(b"\xef\xbb\xbf")
    text = original.decode("utf-8-sig")
    newline = "\r\n" if "\r\n" in text else "\n"
    lines = text.splitlines(keepends=True)
    block = [line + newline for line in _graph_block(node)]
    if not lines or lines[0].rstrip("\r\n").rstrip() != "---":
        new_text = "---" + newline + "".join(block) + "---" + newline + newline + text
    else:
        closing = None
        for index in range(1, len(lines)):
            if lines[index].rstrip("\r\n").rstrip() == "---":
                closing = index
                break
        if closing is None:
            raise ValueError("unterminated YAML front matter")
        front = [line.rstrip("\r\n") for line in lines[1:closing]]
        span = dg._graph_block_span(front)
        if span is None:
            insert = closing
            lines[insert:insert] = block
        elif span[0] == "span":
            block_stop = span[2]
            while block_stop > span[1]:
                candidate = front[block_stop - 1]
                if not candidate.strip():
                    block_stop -= 1
                    continue
                if not candidate[0].isspace() and not dg._strip_comment(candidate).strip():
                    block_stop -= 1
                    continue
                break
            start = span[1]
            stop = 1 + block_stop
            lines[start:stop] = block
        else:
            raise ValueError(span[1])
        new_text = "".join(lines)
    return (b"\xef\xbb\xbf" if had_bom else b"") + new_text.encode("utf-8")
def _desired_matches(current, desired):
    return (
        current is not None
        and current["kind"] == desired["kind"]
        and current["title"] == desired["title"]
        and current["origin"] == desired["origin"]
        and current["path"] == desired["path"]
        and set(current["sources"]) == set(desired["sources"])
        and all(current["relations"][r] == desired["relations"][r] for r in dg.RELATIONS)
    )
def _prepare_preview(root, plan_value, current_graph):
    """Return (plan, changes, after_nodes, errors, warnings, digest)."""
    errors = []
    warnings = list(current_graph["warnings"])
    plan, plan_errors = _load_plan(plan_value)
    errors.extend(plan_errors)
    if plan is None:
        _sort_diagnostics(errors)
        return None, [], {}, errors, warnings, None
    if current_graph["errors"]:
        errors.extend(current_graph["errors"])
    nodes_raw = plan.get("nodes")
    desired = {}
    if isinstance(nodes_raw, list):
        for raw in nodes_raw:
            node = _plan_node(raw, root, current_graph, errors)
            if node is None:
                continue
            if node["id"] in desired:
                errors.append(_diag("plan_invalid", f"duplicate node ID in plan: {node['id']}", node_id=node["id"]))
                continue
            desired[node["id"]] = node
    current_nodes = current_graph["nodes"]
    _check_identity_conflicts(desired, current_nodes, errors)
    _check_document_conflicts(root, desired, current_nodes, errors)
    if errors:
        _sort_diagnostics(errors)
        return plan, [], {}, errors, warnings, None

    node_errs = list(errors)
    after_nodes, node_errs, node_warnings = _after_state(current_nodes, desired, root, node_errs)
    errors = node_errs
    warnings = node_warnings
    changes = []
    for node_id in sorted(desired):
        desired_node = desired[node_id]
        current_node = current_nodes.get(node_id)
        action = "create" if current_node is None else ("noop" if _desired_matches(current_node, desired_node) else "update")
        declaration = desired_node["path"]
        original_path = root / declaration
        try:
            old = original_path.read_bytes() if original_path.exists() else b""
        except OSError as error:
            errors.append(_diag("write_failed", f"cannot read declaration '{declaration}': {error}", node_id=node_id, source=declaration))
            old = b""
        if desired_node["origin"] == "document":
            try:
                new = _document_text(old, desired_node) if action != "noop" else old
            except (UnicodeError, ValueError) as error:
                errors.append(_diag("plan_invalid", f"cannot edit document '{declaration}': {error}", node_id=node_id, source=declaration))
                new = old
        else:
            new = _sidecar_text(desired_node).encode("utf-8") if action != "noop" else old
        diff = ""
        if action != "noop":
            diff = "".join(difflib.unified_diff(
                old.decode("utf-8", "replace").splitlines(keepends=True),
                new.decode("utf-8", "replace").splitlines(keepends=True),
                fromfile="/dev/null" if action == "create" else f"a/{declaration}",
                tofile=f"b/{declaration}",
            ))
        changes.append({
            "nodeId": node_id,
            "path": declaration,
            "action": action,
            "fields": _fields(current_node, desired_node) if action != "noop" else [],
            "diff": diff,
        })
    if errors:
        _sort_diagnostics(errors)
        after_payload = dg.validate_payload({"nodes": after_nodes, "errors": errors, "warnings": warnings})
        plan_ids = set(desired)
        return plan, changes, {"nodes": [row for row in after_payload["nodes"] if row["id"] in plan_ids], "impacts": {}, "summary": after_payload["summary"], "desired": desired}, errors, warnings, None

    after_payload = dg.validate_payload({"nodes": after_nodes, "errors": [], "warnings": warnings})
    # validate_payload lists every node; the plan UI receives only the
    # nodes it touches plus the whole-graph summary.
    plan_ids = set(desired)
    after_nodes_rows = [row for row in after_payload["nodes"] if row["id"] in plan_ids]
    impacts = {node_id: dg._compute_affected(after_nodes, [node_id]) for node_id in sorted(desired)}
    relevant_paths = set()
    for node in current_nodes.values():
        relevant_paths.add(node["path"])
        relevant_paths.update(node["sources"])
    for node in desired.values():
        relevant_paths.add(node["path"])
        relevant_paths.update(node["sources"])
    digest = _digest(
        desired,
        dg.validate_payload(current_graph),
        after_payload,
        _file_digests(root, relevant_paths),
    )
    return plan, changes, {"nodes": after_nodes_rows, "impacts": impacts, "summary": after_payload["summary"], "digest": digest, "desired": desired}, errors, warnings, digest
def _preview_payload(root, plan_value):
    graph = dg.build_graph(root)
    plan, changes, extra, errors, warnings, digest = _prepare_preview(root, plan_value, graph)
    fallback_summary = dg.validate_payload(graph)["summary"]
    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "command": "preview",
        "previewDigest": digest,
        "changes": changes,
        "nodes": extra.get("nodes", []),
        "impacts": extra.get("impacts", {}),
        "summary": extra.get("summary", fallback_summary),
        "errors": errors,
        "warnings": warnings,
    }
    return payload, (1 if errors else 0), plan
def _apply_payload(root, plan_value, expected_digest):
    graph = dg.build_graph(root)
    plan, changes, extra, errors, warnings, digest = _prepare_preview(root, plan_value, graph)
    base = {
        "schemaVersion": SCHEMA_VERSION,
        "command": "apply",
        "applied": False,
        "changedPaths": [],
        "nodes": extra.get("nodes", []),
        "impacts": extra.get("impacts", {}),
        "summary": extra.get("summary"),
        "errors": errors,
        "warnings": warnings,
    }
    if errors:
        return base, 1
    if not any(change["action"] != "noop" for change in changes):
        base["alreadySatisfied"] = True
        return base, 0
    if digest != expected_digest:
        errors = list(errors) + [_diag("stale_preview", "current plan or graph state no longer matches previewDigest")]
        base.update({"errors": errors, "previewDigest": digest, "summary": extra.get("summary")})
        return base, 1
    old_files = {}
    old_modes = {}
    new_files = {}
    for change in changes:
        if change["action"] == "noop":
            continue
        path = root / change["path"]
        try:
            old_files[path] = path.read_bytes() if path.is_file() else None
            old_modes[path] = path.stat().st_mode & 0o7777 if path.is_file() else None
        except OSError as error:
            base["errors"] = list(errors) + [_diag("write_failed", f"cannot read existing file '{change['path']}': {error}", source=change["path"])]
            return base, 1
        desired = extra["desired"][change["nodeId"]]
        if desired["origin"] == "document":
            new_files[path] = _document_text(old_files[path] or b"", desired)
        else:
            new_files[path] = _sidecar_text(desired).encode("utf-8")
    wrote = False
    try:
        _atomic_write(root, old_files, new_files)
        wrote = True
        after_graph = dg.build_graph(root)
        if after_graph["errors"]:
            _restore(root, old_files, old_modes)
            errors = list(after_graph["errors"]) + [_diag("write_failed", "post-apply validation failed; files restored")]
            base.update({"errors": errors, "summary": dg.validate_payload(after_graph)["summary"]})
            return base, 1
        validate = dg.validate_payload(after_graph)
        after_ids = {change["nodeId"] for change in changes}
        touched = [row for row in validate["nodes"] if row["id"] in after_ids]
        impacts = {node_id: dg._compute_affected(after_graph["nodes"], [node_id]) for node_id in sorted(after_ids)}
        base.update({
            "applied": True,
            "changedPaths": sorted(path.relative_to(root).as_posix() for path in new_files if old_files.get(path) != new_files[path]),
            "nodes": touched,
            "impacts": impacts,
            "summary": validate["summary"],
            "errors": [],
            "warnings": validate["warnings"],
        })
        return base, 0
    except OSError as error:
        if wrote:
            _restore(root, old_files, old_modes)
        base["errors"] = list(errors) + [_diag("write_failed", f"apply failed and changed files were restored: {error}")]
        return base, 1
def _stage_file(path, content, mode):
    """Write and set permissions on a sibling temp file before any replace."""
    fd, temporary = tempfile.mkstemp(prefix=path.name + ".", suffix=".tmp", dir=str(path.parent))
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(content)
        os.chmod(temporary, 0o644 if mode is None else mode)
        return temporary
    except BaseException:
        try:
            os.unlink(temporary)
        except OSError:
            pass
        raise
def _atomic_write(root, old_files, new_files):
    """Stage every replacement before the first replace; restore on failure."""
    created_dirs = []
    staged = []
    written = []
    modes = {
        path: path.stat().st_mode & 0o7777 if path.is_file() else None
        for path in new_files
        if path.exists()
    }
    try:
        for path in sorted(new_files):
            if not _inside_root(root, path):
                raise OSError(f"refusing to write outside repository root: {path}")
        for path in sorted(new_files):
            directory = path.parent
            missing = []
            current = directory
            while not current.exists():
                missing.append(current)
                if current == root:
                    break
                current = current.parent
            for missing_dir in reversed(missing):
                missing_dir.mkdir()
                created_dirs.append(missing_dir)
        for path in sorted(new_files):
            staged.append((path, _stage_file(path, new_files[path], modes.get(path))))
        for path, temporary in staged:
            os.replace(temporary, path)
            written.append(path)
        return
    except BaseException:
        for path in reversed(written):
            restore = old_files.get(path)
            try:
                if restore is None:
                    path.unlink(missing_ok=True)
                else:
                    temporary = _stage_file(path, restore, modes.get(path))
                    try:
                        os.replace(temporary, path)
                    except BaseException:
                        try:
                            os.unlink(temporary)
                        except OSError:
                            pass
                        raise
            except OSError:
                pass
        for _, temporary in staged:
            try:
                os.unlink(temporary)
            except OSError:
                pass
        for directory in reversed(created_dirs):
            try:
                directory.rmdir()
            except OSError:
                pass
        raise
def _restore(root, old_files, old_modes):
    for path in sorted(old_files, reverse=True):
        original = old_files[path]
        temporary = None
        try:
            if original is None:
                path.unlink(missing_ok=True)
            else:
                temporary = _stage_file(path, original, old_modes.get(path))
                os.replace(temporary, path)
                temporary = None
        except OSError:
            if temporary is not None:
                try:
                    os.unlink(temporary)
                except OSError:
                    pass
def _format_diagnostics(items):
    return "\n".join(f"[{item['code']}] {item.get('message', '')}" for item in items)
def _format_candidates(payload):
    lines = [f"Candidates: {len(payload['candidates'])}"]
    for row in payload["candidates"]:
        registered = ', '.join(item["id"] for item in row["registered"]) or "unregistered"
        lines.append(f"{row['path']} (changed={row['changed']}, exists={row['exists']}; {registered})")
    lines.extend(_format_diagnostics(payload["warnings"]))
    lines.extend(_format_diagnostics(payload["errors"]))
    return "\n".join(lines) + "\n"
def _format_preview(payload):
    lines = [f"Preview: {len(payload['changes'])} planned node(s)"]
    if payload.get("summary"):
        s = payload["summary"]
        lines.append(f"Graph: {s['nodes']} nodes, {s['relationships']} relationships, {s['errors']} errors, {s['warnings']} warnings")
    for change in payload["changes"]:
        lines.append(f"{change['action']} {change['nodeId']} -> {change['path']}")
        for field in change["fields"]:
            lines.append(f"  {field['field']}: {field['before']!r} -> {field['after']!r}")
    lines.extend(_format_diagnostics(payload["warnings"]))
    lines.extend(_format_diagnostics(payload["errors"]))
    for seed in sorted(payload.get("impacts", {})):
        lines.append(f"Impact {seed}: " + (", ".join(item["id"] for item in payload["impacts"][seed]) or "(none)"))
    if payload["previewDigest"]:
        lines.append(f"previewDigest: {payload['previewDigest']}")
    return "\n".join(lines) + "\n"
def _format_apply(payload):
    lines = [f"Apply: applied={payload['applied']} changed={len(payload['changedPaths'])}"]
    lines.extend(f"  {path}" for path in payload["changedPaths"])
    if payload.get("summary"):
        s = payload["summary"]
        lines.append(f"Graph: {s['nodes']} nodes, {s['relationships']} relationships, {s['errors']} errors, {s['warnings']} warnings")
    for seed in sorted(payload.get("impacts", {})):
        lines.append(f"Impact {seed}: " + (", ".join(item["id"] for item in payload["impacts"][seed]) or "(none)"))
    lines.extend(_format_diagnostics(payload["warnings"]))
    lines.extend(_format_diagnostics(payload["errors"]))
    return "\n".join(lines) + "\n"
def _help_description():
    return (
        "Human-guided registration helper for the shared document graph.\n\n"
        "The helper never infers semantic decisions.  A person decides candidate "
        "inclusion, kind and required relations; preview is read-only and apply "
        "only writes a validated, unchanged preview."
    )
def _build_parser():
    parser = argparse.ArgumentParser(
        prog="graph_register.py",
        description=_help_description(),
        epilog=(
            "Exit codes: 0 success/warnings; 1 invalid plan, conflict, validation error "
            "or stale preview; 2 unreadable root, Git unavailable or invocation error.\n"
            "All commands accept --root PATH and --json."
        ),
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    commands = parser.add_subparsers(dest="command", required=True)
    candidates = commands.add_parser("candidates", help="list explicit or Git-changed candidate files",
        description="Read-only candidate inventory. With --path (file or directory, repeatable), these inputs replace the default Git change set; without --path lists staged, unstaged and untracked non-ignored files vs HEAD. Each row has path, exists, changed and registered nodes. Never writes or chooses inclusion. Explicit directories need a Git worktree; without Git only explicit files work.",
        epilog="JSON: schemaVersion, command, candidates [{path, exists, changed, registered [{id, kind, declaration}]}], errors, warnings. Exit: 0 success, 1 graph validation errors, 2 Git/root/usage. This command writes nothing.")
    candidates.add_argument("--root", metavar="PATH", help="repository root (default: current directory)")
    candidates.add_argument("--json", action="store_true", help="emit machine-readable JSON to stdout")
    candidates.add_argument("--path", action="append", default=[], metavar="PATH", help="explicit file or directory; repeatable")
    suggest = commands.add_parser("suggest", help="suggest a stable ID and title from a confirmed kind",
        description="Read-only ID and title suggestion from a human-confirmed kind and path. ID = kind prefix plus ASCII slug from the filename (falling back to the confirmed title); title = --title, first Markdown H1, or filename stem. Reports idAvailable; collisions never get a numeric suffix and this command never writes files. The human still chooses the kind, id and relations.",
        epilog="JSON: schemaVersion, command, suggestion {id, title, idAvailable}, errors, warnings. id may be null with suggestion_unavailable. Exit: 0 suggestion produced (including idAvailable false), 1 validation/suggestion error, 2 usage/unreadable root. Does not create or update nodes.")
    suggest.add_argument("--root", metavar="PATH", help="repository root (default: current directory)")
    suggest.add_argument("--json", action="store_true", help="emit machine-readable JSON to stdout")
    suggest.add_argument("--kind", choices=tuple(dg.KIND_PREFIX), required=True)
    suggest.add_argument("--path", required=True, metavar="PATH")
    suggest.add_argument("--title", metavar="TEXT")
    preview = commands.add_parser("preview", help="validate a plan and show exact changes without writing",
        description="Read-only plan preview. The plan JSON is {version:1, nodes:[...]}; every node needs id, kind, title, relations and exactly one of document (Markdown front matter) or sources (sidecar). Plan is a complete target state: a listed existing node may update title, sources or relations, but not id, kind, document path or declaration carrier. Validates the hypothetical after-state with the shared document-graph core and refuses any error; warnings are shown. Writes nothing.",
        epilog="JSON: previewDigest (null when errors), changes [{nodeId, path, action, fields, diff}], nodes (after state and backlinks for plan nodes), impacts, summary, errors, warnings. Apply requires this exact previewDigest. Exit: 0 no errors, 1 plan/validation/conflict/stale state diagnostics, 2 unreadable root or invocation error.")
    preview.add_argument("--root", metavar="PATH", help="repository root (default: current directory)")
    preview.add_argument("--json", action="store_true", help="emit machine-readable JSON to stdout")
    preview.add_argument("--plan", required=True, metavar="PLAN")
    apply = commands.add_parser("apply", help="recheck a preview and atomically write its plan",
        description="Write one confirmed plan. Recomputes the same preview against current graph and declaration bytes; requires --preview-digest from that preview and refuses stale or invalid input. Stages every replacement temp file before replacing, restores earlier files on a write or post-write validation failure, then reruns core validation. Only declaration files in the plan are written; never commits or pushes; does not delete nodes. An already satisfied plan is a successful no-op.",
        epilog="JSON: applied, changedPaths, nodes and impacts for all plan nodes, summary, errors, warnings; stale_preview includes the new previewDigest. Exit: 0 applied or no-op, 1 conflict/validation/stale/write_failed, 2 unreadable root or invocation error.")
    apply.add_argument("--root", metavar="PATH", help="repository root (default: current directory)")
    apply.add_argument("--json", action="store_true", help="emit machine-readable JSON to stdout")
    apply.add_argument("--plan", required=True, metavar="PLAN")
    apply.add_argument("--preview-digest", required=True, metavar="DIGEST")
    return parser
def main(argv=None):
    parser = _build_parser()
    args = parser.parse_args(argv)
    try:
        root = dg._resolve_root(args.root)
        if args.command == "candidates":
            try:
                payload = _candidate_rows(root, args.path)
            except GitError as error:
                print(f"graph_register: {error}", file=sys.stderr)
                return 2
            sys.stdout.write(json.dumps(payload, ensure_ascii=False, indent=2) + "\n" if args.json else _format_candidates(payload))
            return 1 if payload["errors"] else 0
        if args.command == "suggest":
            payload, code = _suggestion(root, args.kind, args.path, args.title)
            if args.json:
                sys.stdout.write(json.dumps(payload, ensure_ascii=False, indent=2) + "\n")
            else:
                item = payload["suggestion"]
                sys.stdout.write(f"Suggested {item['id']} / {item['title']} (available={item['idAvailable']})\n")
                sys.stdout.write(_format_diagnostics(payload["warnings"]))
                sys.stdout.write(_format_diagnostics(payload["errors"]))
            return code
        if args.command == "preview":
            payload, code, _ = _preview_payload(root, args.plan)
            sys.stdout.write(json.dumps(payload, ensure_ascii=False, indent=2) + "\n" if args.json else _format_preview(payload))
            return code
        payload, code = _apply_payload(root, args.plan, args.preview_digest)
        sys.stdout.write(json.dumps(payload, ensure_ascii=False, indent=2) + "\n" if args.json else _format_apply(payload))
        return code
    except (dg.RepositoryError, OSError) as error:
        print(f"graph_register: {error}", file=sys.stderr)
        return 2

if __name__ == "__main__":
    sys.exit(main())
