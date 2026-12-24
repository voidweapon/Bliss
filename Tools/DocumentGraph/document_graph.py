"""Read-only validation and impact queries for the shared document graph.

This module is the public CLI seam. It discovers explicitly declared nodes,
builds typed relations and derived backlinks, validates the graph, and answers
impact queries. It never writes files, uses Git, or accesses the network.
"""
from __future__ import annotations
import argparse
import json
import os
import re
import sys
from collections import defaultdict, deque
from pathlib import Path
SCHEMA_VERSION = 1
KIND_PREFIX = {'requirement': 'REQ', 'decision': 'DEC', 'design': 'DES', 'implementation': 'IMPL', 'prompt_or_generator': 'PGEN', 'evidence': 'EVID'}
RELATIONS = ('implements', 'derives_from', 'depends_on', 'blocked_by', 'supersedes', 'validated_by')
DELIVERY_KINDS = frozenset({'design', 'implementation', 'prompt_or_generator'})
NON_EVIDENCE = frozenset(KIND_PREFIX) - {'evidence'}
ID_RE = re.compile('^(REQ|DEC|DES|IMPL|PGEN|EVID)-[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)*$')
_ALLOWED = {'implements': {('design', 'requirement'), ('implementation', 'requirement'), ('implementation', 'design'), ('prompt_or_generator', 'requirement'), ('prompt_or_generator', 'design')}, 'derives_from': {(source, target) for source in NON_EVIDENCE for target in ('requirement', 'decision', 'design')}, 'depends_on': {(source, target) for source in KIND_PREFIX for target in KIND_PREFIX}, 'blocked_by': {(source, target) for source in KIND_PREFIX for target in KIND_PREFIX}, 'supersedes': {(kind, kind) for kind in KIND_PREFIX}, 'validated_by': {(source, 'evidence') for source in NON_EVIDENCE}}
_DOCUMENT_FIELDS = frozenset({'id', 'kind', 'title', 'relations'})
_SIDECAR_FIELDS = frozenset({'id', 'kind', 'title', 'sources', 'relations'})
_REQUIRED = ('id', 'kind', 'title')
_WALK_EXCLUDES = {'.git', '.review-git'}

class RepositoryError(Exception):
    """The requested repository root cannot be read."""

class YamlSubsetError(ValueError):
    """Input is outside the restricted YAML subset."""
_INT_RE = re.compile('^[+-]?(?:0|[1-9][0-9_]*)$')
_FLOAT_RE = re.compile('^[+-]?(?:[0-9][0-9_]*(?:\\.[0-9_]*)?|\\.[0-9_]+)(?:[eE][+-]?[0-9]+)?$')
_NULL = frozenset({'~', 'null', 'Null', 'NULL'})
_TRUE = frozenset({'true', 'True', 'TRUE'})
_FALSE = frozenset({'false', 'False', 'FALSE'})

def _quote_starts(text, index):
    return index == 0 or text[index - 1].isspace() or text[index - 1] in '[,{:'

def _strip_comment(line):
    quote = None
    index = 0
    while index < len(line):
        char = line[index]
        if quote == '"':
            if char == '\\':
                index += 2
                continue
            if char == '"':
                quote = None
        elif quote == "'":
            if char == "'":
                if index + 1 < len(line) and line[index + 1] == "'":
                    index += 2
                    continue
                quote = None
        elif char in '"\'' and _quote_starts(line, index):
            quote = char
        elif char == '#' and (index == 0 or line[index - 1].isspace()):
            return line[:index]
        index += 1
    return line

def _parse_quoted(text):
    if text[0] == '"':
        if len(text) < 2 or text[-1] != '"':
            raise YamlSubsetError('unterminated double-quoted scalar')
        try:
            value = json.loads(text)
        except json.JSONDecodeError as error:
            raise YamlSubsetError('invalid double-quoted scalar') from error
        if not isinstance(value, str):
            raise YamlSubsetError('quoted scalar must be a string')
        if any(0xD800 <= ord(char) <= 0xDFFF for char in value):
            raise YamlSubsetError('quoted scalar contains an invalid Unicode surrogate')
        return value
    if text[0] == "'":
        if len(text) < 2 or text[-1] != "'":
            raise YamlSubsetError('unterminated single-quoted scalar')
        value = []
        index = 1
        while index < len(text):
            char = text[index]
            if char == "'":
                if index + 1 < len(text) and text[index + 1] == "'":
                    value.append("'")
                    index += 2
                    continue
                if index == len(text) - 1:
                    return ''.join(value)
                raise YamlSubsetError('unexpected quote inside single-quoted scalar')
            value.append(char)
            index += 1
        raise YamlSubsetError('unterminated single-quoted scalar')
    raise YamlSubsetError('expected a quoted scalar')

def _parse_scalar(text):
    text = text.strip()
    if not text:
        return None
    if text[0] in '"\'':
        return _parse_quoted(text)
    if text[0] in '[{':
        raise YamlSubsetError('nested flow collections are not supported')
    if text[0] in '&*!|>':
        raise YamlSubsetError('anchors, aliases, tags and block scalars are not supported')
    if text in _NULL:
        return None
    if text in _TRUE:
        return True
    if text in _FALSE:
        return False
    if _INT_RE.fullmatch(text):
        return int(text.replace('_', ''))
    if _FLOAT_RE.fullmatch(text) or text.lower() in {'.inf', '+.inf', '-.inf', '.nan'}:
        return float(text.replace('_', ''))
    if ': ' in text or text.endswith(':'):
        raise YamlSubsetError("plain scalar cannot contain ': ' or end with ':'")
    return text

def _split_flow_items(text):
    items = []
    start = 0
    quote = None
    index = 0
    while index < len(text):
        char = text[index]
        if quote == '"':
            if char == '\\':
                index += 2
                continue
            if char == '"':
                quote = None
        elif quote == "'":
            if char == "'":
                if index + 1 < len(text) and text[index + 1] == "'":
                    index += 2
                    continue
                quote = None
        elif char in '"\'' and _quote_starts(text, index):
            quote = char
        elif char == ',':
            items.append(text[start:index])
            start = index + 1
        elif char in '[]{}':
            raise YamlSubsetError('nested flow collections are not supported')
        index += 1
    if quote is not None:
        raise YamlSubsetError('unterminated quoted scalar in inline sequence')
    items.append(text[start:])
    if any((not item.strip() for item in items)):
        raise YamlSubsetError('empty item in inline sequence')
    return items

def _parse_inline(text):
    text = text.strip()
    if not text:
        raise YamlSubsetError('missing value')
    if text.startswith('['):
        if not text.endswith(']'):
            raise YamlSubsetError('unterminated inline sequence')
        inner = text[1:-1]
        if not inner.strip():
            return []
        values = []
        for item in _split_flow_items(inner):
            item = item.strip()
            if not item or item[0] in '[{':
                raise YamlSubsetError('inline sequences may contain scalars only')
            values.append(_parse_scalar(item))
        return values
    if text.startswith('{'):
        raise YamlSubsetError('flow mappings are not supported')
    return _parse_scalar(text)

def _split_mapping_entry(content):
    quote = None
    index = 0
    while index < len(content):
        char = content[index]
        if quote == '"':
            if char == '\\':
                index += 2
                continue
            if char == '"':
                quote = None
        elif quote == "'":
            if char == "'":
                if index + 1 < len(content) and content[index + 1] == "'":
                    index += 2
                    continue
                quote = None
        elif char in '"\'' and _quote_starts(content, index):
            quote = char
        elif char == ':' and (index + 1 == len(content) or content[index + 1].isspace()):
            key_text = content[:index].strip()
            if not key_text:
                raise YamlSubsetError('mapping key must not be empty')
            key = _parse_quoted(key_text) if key_text[0] in '"\'' else key_text
            return (key, content[index + 1:].strip())
        index += 1
    raise YamlSubsetError("expected 'key: value'")

def _preprocess_yaml(text):
    lines = []
    for lineno, raw in enumerate(text.splitlines(), 1):
        line = _strip_comment(raw).rstrip()
        if not line.strip():
            continue
        stripped = line.lstrip(' \t')
        indent_text = line[:len(line) - len(stripped)]
        if '\t' in indent_text:
            raise YamlSubsetError(f'line {lineno}: tabs are not allowed in indentation')
        lines.append((len(indent_text), stripped, lineno))
    return lines

def _is_sequence(content):
    return content == '-' or content.startswith('- ')

def _parse_yaml_mapping(lines, index, indent):
    mapping = {}
    while index < len(lines) and lines[index][0] == indent:
        _, content, lineno = lines[index]
        if _is_sequence(content):
            raise YamlSubsetError(f'line {lineno}: unexpected sequence entry')
        try:
            key, value_text = _split_mapping_entry(content)
        except YamlSubsetError as error:
            raise YamlSubsetError(f'line {lineno}: {error}') from error
        if key in mapping:
            raise YamlSubsetError(f"line {lineno}: duplicate key '{key}'")
        index += 1
        if value_text:
            try:
                value = _parse_inline(value_text)
            except YamlSubsetError as error:
                raise YamlSubsetError(f'line {lineno}: {error}') from error
            if index < len(lines) and lines[index][0] > indent:
                raise YamlSubsetError(f'line {lineno}: multiline or indented continuation is not supported')
        elif index < len(lines) and (lines[index][0] > indent or (lines[index][0] == indent and _is_sequence(lines[index][1]))):
            value, index = _parse_yaml_block(lines, index, lines[index][0])
        else:
            value = None
        mapping[key] = value
    if index < len(lines) and lines[index][0] > indent:
        raise YamlSubsetError(f'line {lines[index][2]}: unexpected indentation')
    return (mapping, index)

def _parse_yaml_sequence(lines, index, indent):
    items = []
    while index < len(lines) and lines[index][0] == indent and _is_sequence(lines[index][1]):
        _, content, lineno = lines[index]
        item_text = content[1:].strip()
        if not item_text:
            raise YamlSubsetError(f'line {lineno}: nested sequence entries are not supported')
        try:
            items.append(_parse_inline(item_text))
        except YamlSubsetError as error:
            raise YamlSubsetError(f'line {lineno}: {error}') from error
        index += 1
        if index < len(lines) and lines[index][0] > indent:
            raise YamlSubsetError(f'line {lineno}: multiline or nested sequence items are not supported')
    return (items, index)

def _parse_yaml_block(lines, index, indent):
    if _is_sequence(lines[index][1]):
        return _parse_yaml_sequence(lines, index, indent)
    return _parse_yaml_mapping(lines, index, indent)

def parse_yaml_subset(text):
    lines = _preprocess_yaml(text)
    if not lines:
        return {}
    value, index = _parse_yaml_block(lines, 0, lines[0][0])
    if index != len(lines):
        raise YamlSubsetError(f'line {lines[index][2]}: unexpected content')
    return value

def _diag(code, message, *, node_id=None, relation=None, target_id=None, source=None):
    diagnostic = {'code': code, 'message': message}
    if node_id is not None:
        diagnostic['nodeId'] = node_id
    if relation is not None:
        diagnostic['relation'] = relation
    if target_id is not None:
        diagnostic['targetId'] = target_id
    if source is not None:
        diagnostic['source'] = source
    return diagnostic

def _diag_sort_key(diagnostic):
    return (diagnostic.get('code', ''), diagnostic.get('nodeId', ''), diagnostic.get('targetId', ''), diagnostic.get('relation', ''), diagnostic.get('source', ''), diagnostic.get('message', ''))

def _front_matter_lines(text):
    lines = text.splitlines()
    if not lines or lines[0].rstrip() != '---':
        return None
    for index in range(1, len(lines)):
        if lines[index].rstrip() == '---':
            return lines[1:index]
    return None

def _graph_block_span(front):
    hits = []
    for index, line in enumerate(front):
        if not line or line[0].isspace():
            continue
        cleaned = _strip_comment(line).rstrip()
        if not cleaned.strip():
            continue
        try:
            key, value = _split_mapping_entry(cleaned)
        except YamlSubsetError:
            continue
        if key == 'graph':
            if value.strip():
                return ('error', f"top-level 'graph' must be a block mapping (line {index + 2})")
            hits.append(index)
    if not hits:
        return None
    if len(hits) > 1:
        return ('error', "front matter contains more than one top-level 'graph' block")
    start = hits[0] + 1
    stop = start
    while stop < len(front):
        line = front[stop]
        if line and (not line[0].isspace()) and _strip_comment(line).strip():
            break
        stop += 1
    return ('span', start, stop)

def _candidate_from_mapping(raw, source, origin, filename_stem=None):
    if not isinstance(raw, dict):
        return (None, [_diag('schema_invalid', 'node declaration must be a mapping', source=source)])
    id_hint = raw.get('id') if isinstance(raw.get('id'), str) and raw.get('id').strip() else None
    diagnostics = []

    def add(message, relation=None):
        diagnostics.append(_diag('schema_invalid', message, node_id=id_hint, relation=relation, source=source))
    allowed = _DOCUMENT_FIELDS if origin == 'document' else _SIDECAR_FIELDS
    for field in sorted(raw):
        if field not in allowed:
            add(f"unknown field '{field}'")
    required = _REQUIRED + (('sources',) if origin == 'sidecar' else ())
    for field in sorted(required):
        if field not in raw:
            add(f"missing required field '{field}'")
    id_value = raw.get('id')
    id_valid = False
    if 'id' in raw:
        if not isinstance(id_value, str) or not id_value.strip():
            add("'id' must be a non-empty string")
        elif ID_RE.fullmatch(id_value) is None:
            add(f"'id' {id_value!r} does not match the required node ID syntax")
        else:
            id_valid = True
    kind_value = raw.get('kind')
    kind_valid = False
    if 'kind' in raw:
        if not isinstance(kind_value, str) or kind_value not in KIND_PREFIX:
            add(f"'kind' must be one of: {', '.join(KIND_PREFIX)}")
        else:
            kind_valid = True
    if id_valid and kind_valid:
        expected_prefix = KIND_PREFIX[kind_value]
        actual_prefix = id_value.split('-', 1)[0]
        if actual_prefix != expected_prefix:
            diagnostics.append(_diag('id_prefix_kind_mismatch', f'kind {kind_value!r} requires ID prefix {expected_prefix!r}', node_id=id_value, source=source))
    if 'title' in raw:
        title_value = raw.get('title')
        if not isinstance(title_value, str) or not title_value.strip():
            add("'title' must be a non-empty string")
    relations = {}
    if 'relations' in raw:
        raw_relations = raw.get('relations')
        if not isinstance(raw_relations, dict):
            add("'relations' must be a mapping of relation names to target ID lists")
        else:
            for relation in sorted(raw_relations):
                targets = raw_relations[relation]
                if relation not in RELATIONS:
                    add(f"unknown relation '{relation}'", relation=str(relation))
                elif not isinstance(targets, list) or not targets:
                    add(f"relation '{relation}' must be a non-empty list of target IDs", relation=relation)
                elif any((not isinstance(target, str) or not target.strip() for target in targets)):
                    add(f"relation '{relation}' targets must be non-empty strings", relation=relation)
                else:
                    relations[relation] = list(targets)
    sources = [source]
    if origin == 'sidecar':
        if 'sources' in raw:
            raw_sources = raw.get('sources')
            if not isinstance(raw_sources, list) or not raw_sources:
                add("'sources' must be a non-empty list of repository-relative paths")
            elif any((not isinstance(path, str) or not path.strip() for path in raw_sources)):
                add("'sources' entries must be non-empty strings")
            else:
                sources = list(raw_sources)
        if filename_stem is not None and id_hint is not None and (filename_stem != id_value):
            add(f"sidecar filename must be '{id_value}.yaml'")
    if diagnostics:
        return (None, diagnostics)
    normalized_relations = {relation: sorted(relations.get(relation, [])) for relation in RELATIONS}
    return ({'id': id_value, 'kind': kind_value, 'title': raw['title'], 'sources': sources, 'relations': normalized_relations, 'path': source, 'origin': origin}, diagnostics)

def _discover_documents(root, candidates, errors):

    def raise_walk_error(error):
        raise error
    for dirpath, dirnames, filenames in os.walk(root, onerror=raise_walk_error):
        current = Path(dirpath)
        kept = []
        for name in dirnames:
            if name in _WALK_EXCLUDES:
                continue
            relative = (current / name).relative_to(root).as_posix()
            if relative == 'docs/templates':
                continue
            kept.append(name)
        dirnames[:] = sorted(kept)
        for name in sorted(filenames):
            if not name.endswith('.md'):
                continue
            path = current / name
            relative = path.relative_to(root).as_posix()
            try:
                raw_bytes = path.read_bytes()
            except OSError as error:
                errors.append(_diag('schema_invalid', f'cannot read markdown file: {error.strerror or type(error).__name__}', source=relative))
                continue
            if raw_bytes.startswith(b'\xef\xbb\xbf'):
                raw_bytes = raw_bytes[3:]
            front = _front_matter_lines(raw_bytes.decode('utf-8', 'surrogateescape'))
            if front is None:
                continue
            span = _graph_block_span(front)
            if span is None:
                continue
            if span[0] == 'error':
                errors.append(_diag('schema_invalid', span[1], source=relative))
                continue
            _, start, stop = span
            block_text = '\n'.join(front[start:stop])
            try:
                block_text.encode('utf-8')
            except UnicodeEncodeError:
                errors.append(_diag('schema_invalid', 'graph block is not valid UTF-8', source=relative))
                continue
            try:
                raw = parse_yaml_subset(block_text)
            except YamlSubsetError as error:
                errors.append(_diag('schema_invalid', f'invalid graph YAML: {error}', source=relative))
                continue
            candidate, diagnostics = _candidate_from_mapping(raw, relative, 'document')
            errors.extend(diagnostics)
            if candidate is not None:
                candidates.append(candidate)

def _discover_sidecars(root, candidates, errors):
    nodes_dir = root / 'docs' / 'graph' / 'nodes'
    if not nodes_dir.is_dir():
        return
    for path in sorted(nodes_dir.iterdir(), key=lambda item: item.name):
        if not path.name.endswith('.yaml') or not path.is_file():
            continue
        relative = path.relative_to(root).as_posix()
        try:
            text = path.read_text(encoding='utf-8-sig')
        except (OSError, UnicodeError) as error:
            errors.append(_diag('schema_invalid', f'cannot read sidecar: {error}', source=relative))
            continue
        try:
            raw = parse_yaml_subset(text)
        except YamlSubsetError as error:
            errors.append(_diag('schema_invalid', f'invalid sidecar YAML: {error}', source=relative))
            continue
        candidate, diagnostics = _candidate_from_mapping(raw, relative, 'sidecar', filename_stem=path.name[:-len('.yaml')])
        errors.extend(diagnostics)
        if candidate is not None:
            candidates.append(candidate)

def _source_error(root, source):
    if not source or '\x00' in source or '\\' in source:
        return 'not a POSIX repository-relative path'
    if source.startswith('/'):
        return 'an absolute path'
    if any((not part or part in ('.', '..')) for part in source.split('/')):
        return 'not a canonical repository-relative path'
    try:
        resolved = (root / source).resolve(strict=False)
    except (OSError, RuntimeError):
        return 'not resolvable'
    try:
        resolved.relative_to(root)
    except ValueError:
        return 'outside the repository'
    if not resolved.exists():
        return 'missing'
    if not resolved.is_file():
        return 'not a regular file'
    return None

def _validate_relations(nodes, errors):
    for node_id in sorted(nodes):
        node = nodes[node_id]
        for relation in RELATIONS:
            for target_id in node['relations'][relation]:
                target = nodes.get(target_id)
                if target is None:
                    errors.append(_diag('unresolved_target', f'{node_id} {relation} target {target_id} does not exist', node_id=node_id, relation=relation, target_id=target_id, source=node['path']))
                    continue
                if target_id == node_id:
                    errors.append(_diag('self_reference', f'{node_id} {relation} references itself', node_id=node_id, relation=relation, target_id=target_id, source=node['path']))
                if (node['kind'], target['kind']) not in _ALLOWED[relation]:
                    errors.append(_diag('relation_kind_mismatch', f"{relation} is not allowed from {node['kind']} to {target['kind']}", node_id=node_id, relation=relation, target_id=target_id, source=node['path']))

def _mark_cycles(nodes, errors):
    adjacency = {}
    for node_id, node in nodes.items():
        edges = {(relation, target_id) for relation in RELATIONS for target_id in node['relations'][relation] if target_id in nodes and target_id != node_id}
        adjacency[node_id] = sorted(edges)
    colors = {}
    reported = set()
    for start in sorted(nodes):
        if start in colors:
            continue
        colors[start] = 1
        stack = [start]
        edge_stack = []
        iterators = [iter(adjacency[start])]
        while iterators:
            try:
                relation, target_id = next(iterators[-1])
            except StopIteration:
                finished = stack.pop()
                iterators.pop()
                colors[finished] = 2
                if edge_stack:
                    edge_stack.pop()
                continue
            color = colors.get(target_id, 0)
            if color == 0:
                colors[target_id] = 1
                edge_stack.append((stack[-1], relation, target_id))
                stack.append(target_id)
                iterators.append(iter(adjacency[target_id]))
            elif color == 1:
                index = stack.index(target_id)
                cycle = tuple(edge_stack[index:] + [(stack[-1], relation, target_id)])
                if cycle in reported:
                    continue
                reported.add(cycle)
                path = '; '.join((f'{a} -[{r}]-> {b}' for a, r, b in cycle))
                errors.append(_diag('cycle', f'relation cycle detected: {path}', node_id=stack[-1], relation=relation, target_id=target_id, source=nodes[stack[-1]]['path']))

def _check_stale_references(nodes, errors):
    superseded = set()
    for node in nodes.values():
        for target_id in node['relations']['supersedes']:
            if target_id in nodes and target_id != node['id']:
                superseded.add(target_id)
    for node_id in sorted(nodes):
        if node_id in superseded:
            continue
        node = nodes[node_id]
        for relation in RELATIONS:
            if relation == 'supersedes':
                continue
            for target_id in node['relations'][relation]:
                if target_id in superseded:
                    errors.append(_diag('stale_reference', f'{node_id} {relation} references superseded node {target_id}', node_id=node_id, relation=relation, target_id=target_id, source=node['path']))

def _reaches_requirement(start, nodes):
    seen = {start}
    stack = [start]
    while stack:
        current = stack.pop()
        for relation in ('implements', 'derives_from'):
            for target_id in nodes[current]['relations'][relation]:
                if target_id not in nodes or target_id in seen:
                    continue
                if nodes[target_id]['kind'] == 'requirement':
                    return True
                seen.add(target_id)
                stack.append(target_id)
    return False

def _check_orphan_deliveries(nodes, errors):
    for node_id in sorted(nodes):
        node = nodes[node_id]
        if node['kind'] in DELIVERY_KINDS and (not _reaches_requirement(node_id, nodes)):
            errors.append(_diag('orphan_delivery', f"{node['kind']} node {node_id} has no implements/derives_from path to a requirement", node_id=node_id, source=node['path']))

def _warn_unreferenced_evidence(nodes, warnings):
    for node_id in sorted(nodes):
        node = nodes[node_id]
        if node['kind'] == 'evidence' and (not node['backlinks']['validated_by']):
            warnings.append(_diag('unreferenced_evidence', f'evidence node {node_id} has no incoming validated_by relation', node_id=node_id, source=node['path']))

def build_graph(root):
    candidates = []
    errors = []
    warnings = []
    _discover_documents(root, candidates, errors)
    _discover_sidecars(root, candidates, errors)
    for node in candidates:
        if node['origin'] != 'sidecar':
            continue
        for source_path in node['sources']:
            reason = _source_error(root, source_path)
            if reason is not None:
                errors.append(_diag('source_path_invalid', f"source path '{source_path}' of {node['id']} is {reason}", node_id=node['id'], source=source_path))
    groups = defaultdict(list)
    for candidate in candidates:
        groups[candidate['id']].append(candidate)
    remaining = []
    for node_id in sorted(groups):
        group = groups[node_id]
        if len(group) == 1:
            remaining.append(group[0])
            continue
        for candidate in sorted(group, key=lambda item: item['path']):
            errors.append(_diag('duplicate_id', f'node ID {node_id} is declared {len(group)} times', node_id=node_id, source=candidate['path']))
    nodes = {node['id']: node for node in remaining}
    for node in nodes.values():
        node['backlinks'] = {relation: [] for relation in RELATIONS}
    for node in nodes.values():
        for relation in RELATIONS:
            for target_id in node['relations'][relation]:
                if target_id in nodes:
                    nodes[target_id]['backlinks'][relation].append(node['id'])
    for node in nodes.values():
        for relation in RELATIONS:
            node['backlinks'][relation] = sorted(set(node['backlinks'][relation]))
    _validate_relations(nodes, errors)
    _mark_cycles(nodes, errors)
    _check_stale_references(nodes, errors)
    _check_orphan_deliveries(nodes, errors)
    _warn_unreferenced_evidence(nodes, warnings)
    errors.sort(key=_diag_sort_key)
    warnings.sort(key=_diag_sort_key)
    return {'nodes': nodes, 'errors': errors, 'warnings': warnings}

def validate_payload(graph):
    nodes = graph['nodes']
    node_rows = []
    relationships = 0
    for node_id in sorted(nodes):
        node = nodes[node_id]
        relationships += sum((len(node['relations'][relation]) for relation in RELATIONS))
        node_rows.append({'id': node_id, 'kind': node['kind'], 'title': node['title'], 'sources': list(node['sources']), 'relations': {relation: list(node['relations'][relation]) for relation in RELATIONS}, 'backlinks': {relation: list(node['backlinks'][relation]) for relation in RELATIONS}})
    return {'schemaVersion': SCHEMA_VERSION, 'command': 'validate', 'summary': {'nodes': len(nodes), 'relationships': relationships, 'errors': len(graph['errors']), 'warnings': len(graph['warnings'])}, 'nodes': node_rows, 'errors': graph['errors'], 'warnings': graph['warnings']}

def _compute_affected(nodes, seeds):
    outgoing = defaultdict(set)
    for node_id, node in nodes.items():
        for relation in RELATIONS:
            if relation == 'supersedes':
                continue
            for target_id in node['relations'][relation]:
                if target_id not in nodes:
                    continue
                if relation == 'validated_by':
                    outgoing[node_id].add((relation, target_id, 'forward'))
                    outgoing[target_id].add((relation, node_id, 'reverse'))
                else:
                    outgoing[target_id].add((relation, node_id, 'reverse'))
    adjacency = {node_id: sorted(edges) for node_id, edges in outgoing.items()}
    distance = {seed: 0 for seed in seeds}
    why = {seed: [] for seed in seeds}
    queue = deque(seeds)
    while queue:
        current = queue.popleft()
        for relation, target_id, direction in adjacency.get(current, ()):
            if target_id in distance:
                continue
            distance[target_id] = distance[current] + 1
            why[target_id] = why[current] + [{'from': current, 'relation': relation, 'to': target_id, 'direction': direction}]
            queue.append(target_id)
    affected = []
    for node_id in sorted(distance):
        if node_id in seeds:
            continue
        node = nodes[node_id]
        affected.append({'id': node_id, 'kind': node['kind'], 'title': node['title'], 'why': why[node_id]})
    return affected

def impact_payload(root, node_ids, paths):
    graph = build_graph(root)
    nodes = graph['nodes']
    errors = list(graph['errors'])
    warnings = list(graph['warnings'])
    seeds = set()
    for node_id in sorted(set(node_ids)):
        if node_id in nodes:
            seeds.add(node_id)
        else:
            errors.append(_diag('unknown_seed_node', f"seed node '{node_id}' does not exist", node_id=node_id))
    nodes_by_path = defaultdict(set)
    for node_id, node in nodes.items():
        for path in {node['path'], *node['sources']}:
            nodes_by_path[path].add(node_id)
    for path in sorted(set(paths)):
        hits = nodes_by_path.get(path)
        if hits:
            seeds.update(hits)
        else:
            warnings.append(_diag('unregistered_path', f"path '{path}' matches no node declaration or source", source=path))
    errors.sort(key=_diag_sort_key)
    warnings.sort(key=_diag_sort_key)
    seed_list = sorted(seeds)
    affected = [] if errors else _compute_affected(nodes, seed_list)
    return {'schemaVersion': SCHEMA_VERSION, 'command': 'impact', 'seeds': seed_list, 'affected': affected, 'errors': errors, 'warnings': warnings}

def _format_diagnostic(level, diagnostic):
    parts = [f"{level} [{diagnostic['code']}]"]
    for label, key in (('node', 'nodeId'), ('relation', 'relation'), ('target', 'targetId'), ('source', 'source')):
        if key in diagnostic:
            parts.append(f'{label}={diagnostic[key]}')
    return ' '.join(parts) + f": {diagnostic['message']}"

def format_validate(payload):
    summary = payload['summary']
    lines = [f"Document graph: {summary['nodes']} nodes, {summary['relationships']} relationships, {summary['errors']} errors, {summary['warnings']} warnings"]
    for node in payload['nodes']:
        sources = ', '.join(node['sources'])
        lines.append(f"node {node['id']} ({node['kind']}): {node['title']} [sources: {sources}]")
    lines.extend((_format_diagnostic('warning', item) for item in payload['warnings']))
    lines.extend((_format_diagnostic('error', item) for item in payload['errors']))
    lines.append('Result: INVALID' if payload['errors'] else 'Result: VALID')
    return '\n'.join(lines) + '\n'

def format_impact(payload):
    lines = [f"Impact: {len(payload['seeds'])} seeds, {len(payload['affected'])} affected, {len(payload['errors'])} errors, {len(payload['warnings'])} warnings"]
    lines.extend((_format_diagnostic('warning', item) for item in payload['warnings']))
    lines.extend((_format_diagnostic('error', item) for item in payload['errors']))
    if payload['errors']:
        lines.append('Impact not computed because validation failed.')
    else:
        lines.append('Seeds: ' + (', '.join(payload['seeds']) or '(none)'))
        if not payload['affected']:
            lines.append('Affected: (none)')
        for item in payload['affected']:
            steps = ' | '.join((f"{step['from']} -[{step['relation']}:{step['direction']}]-> {step['to']}" for step in item['why']))
            lines.append(f"Affected {item['id']} ({item['kind']}): {item['title']}")
            lines.append(f'  why: {steps}')
    return '\n'.join(lines) + '\n'
_DESCRIPTION = 'Read-only shared document graph core.\n\nDiscovery sources (no other manifest exists):\n  * Markdown files (.md) whose leading YAML front matter has a top-level\n    `graph` block; `.git/`, `.review-git/` and `docs/templates/` are excluded.\n  * Sidecar declarations in docs/graph/nodes/*.yaml (direct children only).\n\n`validate` checks the whole graph. `impact` validates first, then resolves all\nseeds (repeatable --node ID / --path PATH) and computes the shortest-path\naffected closure. Propagation follows implements, derives_from, depends_on and\nblocked_by backwards, follows validated_by both ways, and ignores supersedes.\nPaths are matched exactly, at whole-file granularity, against a node document,\nits sidecar declaration path, or a sidecar `sources` entry.\n\nBoth subcommands accept --root PATH (default: current directory) and --json.\nThe tool reads only the working tree: no writes, no Git, no network, and no\ncompilation or semantic review.'
_EPILOG = 'JSON fields:\n  validate: schemaVersion, command, summary, nodes, errors, warnings\n  impact:   schemaVersion, command, seeds, affected, errors, warnings\n  Node: id, kind, title, sources, relations, backlinks\n  Affected: id, kind, title, why; each why step has from, relation, to,\n  direction. Diagnostics have code and message, plus nodeId, targetId,\n  relation or source where applicable.\n\nYAML limits: only the restricted subset is supported (block mappings,\nblock sequences, inline scalar sequences, quoted or plain scalars, comments).\nFlow mappings, block scalars, anchors, aliases, tags, duplicate keys and\nmultiline scalars are schema errors. JSON output is deterministic and sorted.\n\nExit codes: 0 = no errors (warnings allowed), 1 = validation errors,\n2 = unreadable repository or invocation error.'

def _build_parser():
    parser = argparse.ArgumentParser(prog='document_graph.py', description=_DESCRIPTION, epilog=_EPILOG, formatter_class=argparse.RawDescriptionHelpFormatter)
    subparsers = parser.add_subparsers(dest='command', required=True)
    validate = subparsers.add_parser('validate', help='discover and validate the whole document graph', description='Validate every explicitly declared document graph node.\n\n' + _DESCRIPTION, epilog=_EPILOG, formatter_class=argparse.RawDescriptionHelpFormatter)
    validate.add_argument('--root', metavar='PATH', help='repository root to read (default: current directory)')
    validate.add_argument('--json', action='store_true', help='emit the stable machine-readable JSON report (schemaVersion 1)')
    impact = subparsers.add_parser('impact', help='validate, resolve seeds and query the affected closure', description='Resolve document/path seeds and compute affected nodes.\n\n' + _DESCRIPTION, epilog=_EPILOG, formatter_class=argparse.RawDescriptionHelpFormatter)
    impact.add_argument('--root', metavar='PATH', help='repository root to read (default: current directory)')
    impact.add_argument('--json', action='store_true', help='emit the stable machine-readable JSON report (schemaVersion 1)')
    impact.add_argument('--node', action='append', default=[], metavar='ID', help='seed node ID; repeatable (an unknown ID is a validation error)')
    impact.add_argument('--path', action='append', default=[], metavar='PATH', help='exact repository-relative file path seed; repeatable')
    return parser

def _resolve_root(value):
    candidate = Path(value) if value is not None else Path.cwd()
    try:
        root = candidate.resolve(strict=True)
    except (OSError, RuntimeError) as error:
        raise RepositoryError(f"cannot access repository root '{candidate}': {error}") from error
    if not root.is_dir():
        raise RepositoryError(f'repository root is not a directory: {root}')
    try:
        with os.scandir(root) as entries:
            next(entries, None)
    except OSError as error:
        raise RepositoryError(f"cannot read repository root '{root}': {error}") from error
    return root

def main(argv=None):
    parser = _build_parser()
    args = parser.parse_args(argv)
    if args.command == 'impact' and (not args.node) and (not args.path):
        parser.error('impact requires at least one --node or --path')
    try:
        root = _resolve_root(args.root)
        if args.command == 'validate':
            graph = build_graph(root)
            payload = validate_payload(graph)
            if args.json:
                print(json.dumps(payload, ensure_ascii=False, indent=2))
            else:
                sys.stdout.write(format_validate(payload))
            return 1 if payload['errors'] else 0
        payload = impact_payload(root, args.node, args.path)
        if args.json:
            print(json.dumps(payload, ensure_ascii=False, indent=2))
        else:
            sys.stdout.write(format_impact(payload))
        return 1 if payload['errors'] else 0
    except (RepositoryError, OSError) as error:
        print(f'document_graph: {error}', file=sys.stderr)
        return 2
if __name__ == '__main__':
    sys.exit(main())
