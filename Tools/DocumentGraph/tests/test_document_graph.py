"""Black-box acceptance tests for the document graph CLI.

Every test executes the public CLI in a subprocess and asserts only exit codes,
stdout/stderr JSON or text, and the fixture filesystem.
"""
import json
import os
import subprocess
import sys
import tempfile
import textwrap
import unittest
from pathlib import Path
REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CLI = REPOSITORY_ROOT / 'Tools' / 'DocumentGraph' / 'document_graph.py'
RELATION_NAMES = ('implements', 'derives_from', 'depends_on', 'blocked_by', 'supersedes', 'validated_by')
KIND_PREFIX = {'requirement': 'REQ', 'decision': 'DEC', 'design': 'DES', 'implementation': 'IMPL', 'prompt_or_generator': 'PGEN', 'evidence': 'EVID'}

def doc_text(node_id, kind, title=None, relations=None):
    lines = ['---', 'graph:', f'  id: {node_id}', f'  kind: {kind}', f'  title: {json.dumps(title or node_id)}']
    if relations:
        lines.append('  relations:')
        for relation, targets in relations.items():
            lines.append(f"    {relation}: [{', '.join(targets)}]")
    lines += ['---', '', 'Body.', '']
    return '\n'.join(lines) + '\n'

def sidecar_text(node_id, kind, sources, title=None, relations=None):
    lines = [f'id: {node_id}', f'kind: {kind}', f'title: {json.dumps(title or node_id)}', 'sources:']
    lines.extend((f'  - {json.dumps(source)}' for source in sources))
    if relations:
        lines.append('relations:')
        for relation, targets in relations.items():
            lines.append(f"  {relation}: [{', '.join(targets)}]")
    return '\n'.join(lines) + '\n'

def valid_files():
    return {'docs/req.md': doc_text('REQ-ALPHA', 'requirement', 'Alpha requirement'), 'docs/design/design.md': doc_text('DES-ALPHA', 'design', 'Alpha design', {'implements': ['REQ-ALPHA']}), 'src/alpha.py': "print('alpha')\n", 'tests/test_alpha.py': 'def test_alpha():\n    pass\n', 'docs/graph/nodes/IMPL-ALPHA.yaml': sidecar_text('IMPL-ALPHA', 'implementation', ['src/alpha.py'], 'Alpha implementation', {'implements': ['DES-ALPHA'], 'validated_by': ['EVID-ALPHA']}), 'docs/graph/nodes/EVID-ALPHA.yaml': sidecar_text('EVID-ALPHA', 'evidence', ['tests/test_alpha.py'], 'Alpha evidence')}

def impact_files():
    return {'docs/req.md': doc_text('REQ-A', 'requirement'), 'docs/design.md': doc_text('DES-A', 'design', relations={'implements': ['REQ-A']}), 'src/shared.py': 'value = 1\n', 'docs/graph/nodes/IMPL-A.yaml': sidecar_text('IMPL-A', 'implementation', ['src/shared.py'], relations={'implements': ['DES-A'], 'validated_by': ['EVID-A']}), 'docs/graph/nodes/EVID-A.yaml': sidecar_text('EVID-A', 'evidence', ['src/shared.py'])}

def write_tree(root, files):
    items = files.items() if isinstance(files, dict) else files
    for relative, content in items:
        path = root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(textwrap.dedent(content).lstrip('\n'), encoding='utf-8')

def invoke(*args, cwd=REPOSITORY_ROOT):
    return subprocess.run([sys.executable, str(CLI), *args], cwd=cwd, text=True, capture_output=True, check=False)

def run_cli(root, *args):
    return invoke(*args, '--root', str(root))

def run_case(files, *args):
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        write_tree(root, files)
        return run_cli(root, *args)

def diagnostic_key(item):
    return tuple((item.get(key, '') for key in ('code', 'nodeId', 'targetId', 'relation', 'source', 'message')))

def relation_allowed(source, relation, target):
    if relation == 'implements':
        return source == 'design' and target == 'requirement' or (source in ('implementation', 'prompt_or_generator') and target in ('requirement', 'design'))
    if relation == 'derives_from':
        return source != 'evidence' and target in ('requirement', 'decision', 'design')
    if relation in ('depends_on', 'blocked_by'):
        return True
    if relation == 'supersedes':
        return source == target
    if relation == 'validated_by':
        return source != 'evidence' and target == 'evidence'
    raise AssertionError(relation)

class DocumentGraphCliTests(unittest.TestCase):

    def setUp(self):
        self._temp = tempfile.TemporaryDirectory()
        self.root = Path(self._temp.name)

    def tearDown(self):
        self._temp.cleanup()

    def write(self, relative, content):
        write_tree(self.root, {relative: content})

    def validate_json(self, *args):
        result = run_cli(self.root, 'validate', '--json', *args)
        return (result, json.loads(result.stdout))

    def impact_json(self, *args):
        result = run_cli(self.root, 'impact', '--json', *args)
        return (result, json.loads(result.stdout))

    def test_valid_fixture_contract_and_discovery_exclusions(self):
        files = valid_files()
        files.update({'README.md': '# no front matter\n', 'docs/plain.md': '---\ntitle: Not a node\n---\n', 'docs/templates/sample.md': doc_text('REQ-TEMPLATE', 'requirement'), '.git/ignored.md': doc_text('REQ-GIT', 'requirement'), '.review-git/ignored.md': doc_text('REQ-REVIEW', 'requirement'), 'docs/graph/nodes/REQ-IGNORED.yml': sidecar_text('REQ-IGNORED', 'requirement', ['README.md']), 'docs/graph/nodes/nested/REQ-NESTED.yaml': sidecar_text('REQ-NESTED', 'requirement', ['README.md'])})
        write_tree(self.root, files)
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(set(payload), {'schemaVersion', 'command', 'summary', 'nodes', 'errors', 'warnings'})
        self.assertEqual(payload['schemaVersion'], 1)
        self.assertEqual(payload['command'], 'validate')
        self.assertEqual(payload['summary'], {'nodes': 4, 'relationships': 3, 'errors': 0, 'warnings': 0})
        self.assertEqual([node['id'] for node in payload['nodes']], ['DES-ALPHA', 'EVID-ALPHA', 'IMPL-ALPHA', 'REQ-ALPHA'])
        nodes = {node['id']: node for node in payload['nodes']}
        for node in payload['nodes']:
            self.assertEqual(set(node), {'id', 'kind', 'title', 'sources', 'relations', 'backlinks'})
            self.assertEqual(set(node['relations']), set(RELATION_NAMES))
            self.assertEqual(set(node['backlinks']), set(RELATION_NAMES))
            for mapping in (node['relations'], node['backlinks']):
                for values in mapping.values():
                    self.assertEqual(values, sorted(values))
        self.assertEqual(nodes['DES-ALPHA']['sources'], ['docs/design/design.md'])
        self.assertEqual(nodes['IMPL-ALPHA']['sources'], ['src/alpha.py'])
        self.assertEqual(nodes['IMPL-ALPHA']['relations']['validated_by'], ['EVID-ALPHA'])
        self.assertEqual(nodes['REQ-ALPHA']['backlinks']['implements'], ['DES-ALPHA'])
        self.assertEqual(nodes['DES-ALPHA']['backlinks']['implements'], ['IMPL-ALPHA'])
        self.assertEqual(nodes['EVID-ALPHA']['backlinks']['validated_by'], ['IMPL-ALPHA'])
        self.assertEqual(nodes['REQ-ALPHA']['relations'], {name: [] for name in RELATION_NAMES})
        human = run_cli(self.root, 'validate')
        self.assertEqual(0, human.returncode)
        self.assertIn('Result: VALID', human.stdout)
        self.assertIn('DES-ALPHA', human.stdout)

    def test_front_matter_outside_graph_and_bom_crlf(self):
        text = '\n'.join(['---', 'description: |', '  graph: not a node', '  multi: line', 'status: accepted', 'tags: [one, two]', 'graph:', '  id: REQ-FM', '  kind: requirement', '  title: "Quoted: # title"', '---', 'body', ''])
        self.write('docs/fm.md', text)
        bom_text = '\ufeff' + doc_text('REQ-CRLF', 'requirement').replace('\n', '\r\n')
        self.write('docs/crlf.md', bom_text)
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-CRLF', 'REQ-FM'])
        by_id = {node['id']: node for node in payload['nodes']}
        self.assertEqual(by_id['REQ-FM']['title'], 'Quoted: # title')

    def test_help_documents_contract_and_invocation_errors(self):
        top = invoke('--help')
        self.assertEqual(0, top.returncode)
        for term in ('docs/graph/nodes', 'schemaVersion', 'Exit codes', 'no writes', '--root', '--json'):
            self.assertIn(term, top.stdout)
        for command in ('validate', 'impact'):
            help_result = invoke(command, '--help')
            self.assertEqual(0, help_result.returncode)
            for term in ('--root', '--json', 'docs/graph/nodes', 'schemaVersion'):
                self.assertIn(term, help_result.stdout)
        for arguments in (('validate', '--bogus'), ('validate', str(self.root)), ('impact', '--root', str(self.root), '--json'), ('nonsense',)):
            with self.subTest(arguments=arguments):
                result = invoke(*arguments)
                self.assertEqual(2, result.returncode)
                self.assertTrue(result.stderr.strip())
        file_root = self.root / 'file.txt'
        file_root.write_text('not a directory\n', encoding='utf-8')
        for missing in (self.root / 'missing', file_root):
            result = invoke('validate', '--json', '--root', str(missing))
            self.assertEqual(2, result.returncode)
            self.assertTrue(result.stderr.strip())
            self.assertEqual('', result.stdout)
        loop = self.root / 'loop'
        os.symlink('loop', loop)
        result = invoke('validate', '--json', '--root', str(loop))
        self.assertEqual(2, result.returncode)
        self.assertTrue(result.stderr.strip())
        self.assertEqual('', result.stdout)

    def test_default_root_is_current_directory(self):
        write_tree(self.root, {'docs/req.md': doc_text('REQ-CWD', 'requirement')})
        result = invoke('validate', '--json', cwd=self.root)
        self.assertEqual(0, result.returncode, result.stderr)
        payload = json.loads(result.stdout)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-CWD'])

    def test_schema_invalid_declarations_keep_other_parsing_going(self):
        cases = {'missing title': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n---\n', 'numeric title': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n  title: 123\n---\n', 'unknown kind': '---\ngraph:\n  id: REQ-X\n  kind: epic\n  title: X\n---\n', 'unknown graph field': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n  title: X\n  sources: [README.md]\n---\n', 'unknown relation': doc_text('REQ-X', 'requirement', relations={'related_to': ['REQ-Y']}), 'empty relation list': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n  title: X\n  relations:\n    depends_on: []\n---\n', 'duplicate key': '---\ngraph:\n  id: REQ-X\n  id: REQ-Y\n  kind: requirement\n  title: X\n---\n', 'block scalar title': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n  title: |\n    multiline\n---\n', 'flow mapping': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n  title: X\n  relations: {depends_on: [REQ-Y]}\n---\n', 'syntax error': '---\ngraph:\n  id: REQ-X\n  kind: requirement\n  title X\n---\n', 'sidecar missing sources': 'id: EVID-X\nkind: evidence\ntitle: X\n', 'sidecar empty sources': 'id: EVID-X\nkind: evidence\ntitle: X\nsources: []\n', 'sidecar non-string source': 'id: EVID-X\nkind: evidence\ntitle: X\nsources:\n  - 12\n'}
        for name, document in cases.items():
            with self.subTest(name=name):
                files = {'docs/graph/nodes/EVID-X.yaml': document} if name.startswith('sidecar') else {'docs/x.md': document}
                result = run_case(files, 'validate', '--json')
                self.assertEqual(1, result.returncode, result.stdout + result.stderr)
                payload = json.loads(result.stdout)
                self.assertTrue(payload['errors'], name)
                self.assertIn('schema_invalid', [d['code'] for d in payload['errors']])
                self.assertEqual([], payload['nodes'])
                self.assertTrue(all((d.get('source') for d in payload['errors'])))

    def test_id_syntax_and_prefix_mismatch(self):
        invalid_ids = ['REQ-', 'REQ--X', 'REQ-X-', 'REQ-1', 'REQ-1X', 'req-x', 'REQ_x', 'REQ-X_1', 'X-REQ']
        for invalid in invalid_ids:
            with self.subTest(invalid=invalid):
                result = run_case({'docs/x.md': doc_text(invalid, 'requirement')}, 'validate', '--json')
                self.assertEqual(1, result.returncode)
                payload = json.loads(result.stdout)
                self.assertIn('schema_invalid', [d['code'] for d in payload['errors']])
                self.assertEqual([], payload['nodes'])
        for kind, prefix in KIND_PREFIX.items():
            with self.subTest(kind=kind):
                wrong = next((value for value in KIND_PREFIX.values() if value != prefix))
                result = run_case({'docs/x.md': doc_text(f'{wrong}-MISMATCH', kind)}, 'validate', '--json')
                payload = json.loads(result.stdout)
                self.assertEqual(1, result.returncode)
                self.assertEqual([d['code'] for d in payload['errors']], ['id_prefix_kind_mismatch'])
                self.assertEqual([], payload['nodes'])

    def test_all_kinds_and_valid_id_boundary_validate(self):
        files = {'docs/req.md': doc_text('REQ-ROOT', 'requirement'), 'docs/req2.md': doc_text('REQ-A1-B2', 'requirement'), 'docs/dec.md': doc_text('DEC-ROOT', 'decision', relations={'derives_from': ['REQ-ROOT']}), 'docs/des.md': doc_text('DES-ROOT', 'design', relations={'implements': ['REQ-ROOT']}), 'docs/impl.md': doc_text('IMPL-ROOT', 'implementation', relations={'implements': ['DES-ROOT'], 'validated_by': ['EVID-ROOT']}), 'docs/pgen.md': doc_text('PGEN-ROOT', 'prompt_or_generator', relations={'implements': ['REQ-ROOT']}), 'docs/evid.md': doc_text('EVID-ROOT', 'evidence')}
        result = run_case(files, 'validate', '--json')
        self.assertEqual(0, result.returncode, result.stdout)
        payload = json.loads(result.stdout)
        self.assertEqual(payload['summary']['nodes'], 7)
        self.assertEqual(payload['summary']['relationships'], 5)
        self.assertEqual(payload['summary']['errors'], 0)
        self.assertEqual(payload['summary']['warnings'], 0)
        self.assertEqual([node['id'] for node in payload['nodes']], ['DEC-ROOT', 'DES-ROOT', 'EVID-ROOT', 'IMPL-ROOT', 'PGEN-ROOT', 'REQ-A1-B2', 'REQ-ROOT'])

    def test_relation_kind_matrix_covers_all_combinations(self):
        for source in KIND_PREFIX:
            for relation in RELATION_NAMES:
                for target in KIND_PREFIX:
                    with self.subTest(source=source, relation=relation, target=target):
                        source_id = f'{KIND_PREFIX[source]}-SRC'
                        target_id = f'{KIND_PREFIX[target]}-TGT'
                        files = {'docs/src.md': doc_text(source_id, source, relations={relation: [target_id]}), 'docs/tgt.md': doc_text(target_id, target)}
                        result = run_case(files, 'validate', '--json')
                        payload = json.loads(result.stdout)
                        mismatches = [d for d in payload['errors'] if d['code'] == 'relation_kind_mismatch']
                        self.assertEqual(relation_allowed(source, relation, target), not mismatches, (source, relation, target, payload['errors']))

    def test_self_reference_cycle_unresolved_and_retained_edges(self):
        result = run_case({'docs/a.md': doc_text('REQ-A', 'requirement', relations={'depends_on': ['REQ-A']})}, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual([d['code'] for d in payload['errors']], ['self_reference'])
        self.assertEqual(payload['errors'][0]['targetId'], 'REQ-A')
        result = run_case({'docs/a.md': doc_text('REQ-A', 'requirement', relations={'depends_on': ['REQ-B']}), 'docs/b.md': doc_text('REQ-B', 'requirement', relations={'depends_on': ['REQ-A']})}, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual([d['code'] for d in payload['errors']], ['cycle'])
        cycle = payload['errors'][0]
        self.assertEqual(cycle['nodeId'], 'REQ-B')
        self.assertEqual(cycle['relation'], 'depends_on')
        self.assertEqual(cycle['targetId'], 'REQ-A')
        self.assertEqual(cycle['source'], 'docs/b.md')
        files = {'docs/a.md': doc_text('REQ-A', 'requirement', relations={'depends_on': ['REQ-MISSING'], 'implements': ['DES-B']}), 'docs/b.md': doc_text('DES-B', 'design')}
        result = run_case(files, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual({d['code'] for d in payload['errors']}, {'unresolved_target', 'relation_kind_mismatch', 'orphan_delivery'})
        unresolved = next((d for d in payload['errors'] if d['code'] == 'unresolved_target'))
        self.assertEqual((unresolved['nodeId'], unresolved['relation'], unresolved['targetId'], unresolved['source']), ('REQ-A', 'depends_on', 'REQ-MISSING', 'docs/a.md'))
        mismatch = next((d for d in payload['errors'] if d['code'] == 'relation_kind_mismatch'))
        self.assertEqual((mismatch['nodeId'], mismatch['relation'], mismatch['targetId'], mismatch['source']), ('REQ-A', 'implements', 'DES-B', 'docs/a.md'))
        self.assertEqual(payload['summary'], {'nodes': 2, 'relationships': 2, 'errors': 3, 'warnings': 0})
        nodes = {node['id']: node for node in payload['nodes']}
        self.assertEqual(nodes['REQ-A']['relations']['depends_on'], ['REQ-MISSING'])
        self.assertEqual(nodes['DES-B']['backlinks']['implements'], ['REQ-A'])
        human = run_case(files, 'validate')
        self.assertEqual(1, human.returncode)
        self.assertIn('[unresolved_target]', human.stdout)
        self.assertIn('target=REQ-MISSING', human.stdout)

    def test_orphan_delivery_and_stale_history(self):
        files = {'docs/req.md': doc_text('REQ-A', 'requirement'), 'docs/des.md': doc_text('DES-ORPHAN', 'design', relations={'depends_on': ['REQ-A']}), 'docs/impl.md': doc_text('IMPL-ORPHAN', 'implementation', relations={'depends_on': ['REQ-A']}), 'docs/pgen.md': doc_text('PGEN-ORPHAN', 'prompt_or_generator', relations={'depends_on': ['REQ-A']}), 'docs/dec.md': doc_text('DEC-FREE', 'decision')}
        result = run_case(files, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual(1, result.returncode)
        orphaned = sorted((d['nodeId'] for d in payload['errors'] if d['code'] == 'orphan_delivery'))
        self.assertEqual(orphaned, ['DES-ORPHAN', 'IMPL-ORPHAN', 'PGEN-ORPHAN'])
        self.assertEqual({d['code'] for d in payload['errors']}, {'orphan_delivery'})
        files = {'docs/req-old.md': doc_text('REQ-OLD', 'requirement'), 'docs/req-new.md': doc_text('REQ-NEW', 'requirement', relations={'supersedes': ['REQ-OLD']}), 'docs/des-old.md': doc_text('DES-OLD', 'design', relations={'implements': ['REQ-OLD']}), 'docs/des-new.md': doc_text('DES-NEW', 'design', relations={'supersedes': ['DES-OLD'], 'implements': ['REQ-NEW']}), 'docs/des-stale.md': doc_text('DES-STALE', 'design', relations={'implements': ['REQ-OLD']})}
        result = run_case(files, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual(1, result.returncode)
        self.assertEqual(len(payload['errors']), 1)
        stale = payload['errors'][0]
        self.assertEqual((stale['code'], stale['nodeId'], stale['relation'], stale['targetId'], stale['source']), ('stale_reference', 'DES-STALE', 'implements', 'REQ-OLD', 'docs/des-stale.md'))

    def test_unreferenced_evidence_warns_only(self):
        self.write('docs/req.md', doc_text('REQ-A', 'requirement'))
        self.write('src/evid.txt', 'evidence\n')
        self.write('docs/graph/nodes/EVID-A.yaml', sidecar_text('EVID-A', 'evidence', ['src/evid.txt']))
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([], payload['errors'])
        self.assertEqual([warning['code'] for warning in payload['warnings']], ['unreferenced_evidence'])
        self.assertEqual(payload['summary']['warnings'], 1)
        self.assertEqual(payload['summary']['errors'], 0)
        human = run_cli(self.root, 'validate')
        self.assertIn('warning [unreferenced_evidence]', human.stdout)
        self.assertIn('EVID-A', human.stdout)

    def test_bad_record_does_not_hide_others(self):
        files = {'docs/good.md': doc_text('REQ-GOOD', 'requirement'), 'docs/bad.md': '---\ngraph:\n  id: REQ-BAD\n  kind: requirement\n---\n', 'docs/graph/nodes/BAD.yaml': 'id: [unterminated\n'}
        result = run_case(files, 'validate', '--json')
        self.assertEqual(1, result.returncode)
        payload = json.loads(result.stdout)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-GOOD'])
        self.assertEqual(len(payload['errors']), 2)
        self.assertTrue(all((d['code'] == 'schema_invalid' for d in payload['errors'])))
        self.assertEqual({d['source'] for d in payload['errors']}, {'docs/bad.md', 'docs/graph/nodes/BAD.yaml'})
        self.assertEqual(payload['summary']['nodes'], 1)
        self.assertEqual(payload['summary']['errors'], 2)

    def test_duplicate_ids_removed_with_stable_order_and_counts(self):
        files = {'docs/dup-a.md': doc_text('REQ-DUP', 'requirement', relations={'depends_on': ['REQ-OTHER']}), 'docs/dup-b.md': doc_text('REQ-DUP', 'requirement', relations={'depends_on': ['REQ-OTHER']}), 'docs/ref.md': doc_text('REQ-REF', 'requirement', relations={'depends_on': ['REQ-DUP']}), 'docs/other.md': doc_text('REQ-OTHER', 'requirement')}
        names = list(files)
        outputs = []
        for order in (names, list(reversed(names))):
            with tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                write_tree(root, [(name, files[name]) for name in order])
                result = run_cli(root, 'validate', '--json')
                outputs.append(result.stdout)
        self.assertEqual(outputs[0], outputs[1])
        payload = json.loads(outputs[0])
        self.assertEqual(payload['summary'], {'nodes': 2, 'relationships': 1, 'errors': 3, 'warnings': 0})
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-OTHER', 'REQ-REF'])
        codes = [d['code'] for d in payload['errors']]
        self.assertEqual(codes.count('duplicate_id'), 2)
        self.assertEqual(codes.count('unresolved_target'), 1)
        self.assertEqual({d['source'] for d in payload['errors'] if d['code'] == 'duplicate_id'}, {'docs/dup-a.md', 'docs/dup-b.md'})
        unresolved = next((d for d in payload['errors'] if d['code'] == 'unresolved_target'))
        self.assertEqual((unresolved['nodeId'], unresolved['relation'], unresolved['targetId']), ('REQ-REF', 'depends_on', 'REQ-DUP'))
        nodes = {node['id']: node for node in payload['nodes']}
        self.assertEqual(nodes['REQ-OTHER']['backlinks']['depends_on'], [])
        self.assertEqual(nodes['REQ-REF']['relations']['depends_on'], ['REQ-DUP'])
        self.assertEqual(payload['errors'], sorted(payload['errors'], key=diagnostic_key))

    def test_source_path_validation_keeps_indexable_node(self):
        self.write('docs/a.txt', 'a\n')
        self.write('docs/graph/nodes/EVID-BAD.yaml', sidecar_text('EVID-BAD', 'evidence', ['missing.txt', 'docs', '../outside.txt', '/etc/hosts', 'docs\\x', 'docs/a.txt/', 'docs/a.txt/.', './docs/a.txt']))
        result, payload = self.validate_json()
        self.assertEqual(1, result.returncode)
        diagnostics = [d for d in payload['errors'] if d['code'] == 'source_path_invalid']
        self.assertEqual(len(diagnostics), 8)
        self.assertEqual({d['source'] for d in diagnostics}, {'missing.txt', 'docs', '../outside.txt', '/etc/hosts', 'docs\\x', 'docs/a.txt/', 'docs/a.txt/.', './docs/a.txt'})
        self.assertTrue(all((d['nodeId'] == 'EVID-BAD' for d in diagnostics)))
        self.assertIn('EVID-BAD', [node['id'] for node in payload['nodes']])
        self.assertEqual([warning['code'] for warning in payload['warnings']], ['unreferenced_evidence'])

    def test_relative_and_symlink_source_paths_resolve_inside_repository(self):
        with tempfile.TemporaryDirectory() as top_raw:
            top = Path(top_raw)
            repo = top / 'repo'
            (repo / 'docs').mkdir(parents=True)
            (repo / 'docs' / 'inside.txt').write_text('inside\n', encoding='utf-8')
            (top / 'outside.txt').write_text('outside\n', encoding='utf-8')
            os.symlink('inside.txt', repo / 'docs' / 'inside-link.txt')
            os.symlink(top / 'outside.txt', repo / 'docs' / 'outside-link.txt')
            (repo / 'docs' / 'graph' / 'nodes').mkdir(parents=True)
            (repo / 'docs' / 'graph' / 'nodes' / 'EVID-LINK.yaml').write_text(sidecar_text('EVID-LINK', 'evidence', ['docs/inside-link.txt', 'docs/outside-link.txt']), encoding='utf-8')
            result = run_cli(repo, 'validate', '--json')
            self.assertEqual(1, result.returncode)
            payload = json.loads(result.stdout)
            diagnostics = [d for d in payload['errors'] if d['code'] == 'source_path_invalid']
            self.assertEqual(len(diagnostics), 1)
            self.assertEqual(diagnostics[0]['source'], 'docs/outside-link.txt')
        self.write('docs/req.md', doc_text('REQ-A', 'requirement'))
        self.write('docs/graph/nodes/EVID-OK.yaml', sidecar_text('EVID-OK', 'evidence', ['docs/req.md']))
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stdout)
        self.assertEqual(payload['errors'], [])
        self.assertEqual([warning['code'] for warning in payload['warnings']], ['unreferenced_evidence'])

    def test_impact_propagation_shortest_paths_and_fields(self):
        write_tree(self.root, valid_files())
        result, payload = self.impact_json('--node', 'REQ-ALPHA')
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(set(payload), {'schemaVersion', 'command', 'seeds', 'affected', 'errors', 'warnings'})
        self.assertEqual(payload['command'], 'impact')
        self.assertEqual(payload['seeds'], ['REQ-ALPHA'])
        self.assertEqual(payload['errors'], [])
        self.assertEqual(payload['warnings'], [])
        self.assertEqual([item['id'] for item in payload['affected']], ['DES-ALPHA', 'EVID-ALPHA', 'IMPL-ALPHA'])
        affected = {item['id']: item for item in payload['affected']}
        expected = {'DES-ALPHA': [('REQ-ALPHA', 'implements', 'DES-ALPHA', 'reverse')], 'IMPL-ALPHA': [('REQ-ALPHA', 'implements', 'DES-ALPHA', 'reverse'), ('DES-ALPHA', 'implements', 'IMPL-ALPHA', 'reverse')], 'EVID-ALPHA': [('REQ-ALPHA', 'implements', 'DES-ALPHA', 'reverse'), ('DES-ALPHA', 'implements', 'IMPL-ALPHA', 'reverse'), ('IMPL-ALPHA', 'validated_by', 'EVID-ALPHA', 'forward')]}
        for node_id, expected_steps in expected.items():
            item = affected[node_id]
            self.assertEqual(set(item), {'id', 'kind', 'title', 'why'})
            actual = [(step['from'], step['relation'], step['to'], step['direction']) for step in item['why']]
            self.assertEqual(actual, expected_steps)
            for first, second in zip(item['why'], item['why'][1:]):
                self.assertEqual(first['to'], second['from'])
            self.assertEqual(item['why'][0]['from'], 'REQ-ALPHA')
            self.assertEqual(item['why'][-1]['to'], node_id)
        result, reverse = self.impact_json('--node', 'EVID-ALPHA')
        self.assertEqual(0, result.returncode)
        reverse_affected = {item['id']: item for item in reverse['affected']}
        self.assertEqual([item['id'] for item in reverse['affected']], ['IMPL-ALPHA'])
        self.assertEqual(len(reverse_affected['IMPL-ALPHA']['why']), 1)
        self.assertEqual(reverse_affected['IMPL-ALPHA']['why'][0], {'from': 'EVID-ALPHA', 'relation': 'validated_by', 'to': 'IMPL-ALPHA', 'direction': 'reverse'})
        human = run_cli(self.root, 'impact', '--node', 'REQ-ALPHA')
        self.assertEqual(0, human.returncode)
        self.assertIn('implements:reverse', human.stdout)
        self.assertIn('validated_by:forward', human.stdout)

    def test_impact_path_seeds_union_and_declaration_paths(self):
        write_tree(self.root, impact_files())
        result, payload = self.impact_json('--path', 'src/shared.py')
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(payload['seeds'], ['EVID-A', 'IMPL-A'])
        self.assertEqual(payload['affected'], [])
        result, payload = self.impact_json('--node', 'REQ-A', '--path', 'src/shared.py', '--path', 'docs/graph/nodes/IMPL-A.yaml')
        self.assertEqual(0, result.returncode)
        self.assertEqual(payload['seeds'], ['EVID-A', 'IMPL-A', 'REQ-A'])
        self.assertEqual([item['id'] for item in payload['affected']], ['DES-A'])
        result, payload = self.impact_json('--path', 'docs/req.md')
        self.assertEqual(0, result.returncode)
        self.assertEqual(payload['seeds'], ['REQ-A'])

    def test_unregistered_path_warning_and_warning_only_query(self):
        write_tree(self.root, valid_files())
        result, payload = self.impact_json('--path', 'not/registered.txt')
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(payload['seeds'], [])
        self.assertEqual(payload['affected'], [])
        self.assertEqual(payload['errors'], [])
        self.assertEqual([warning['code'] for warning in payload['warnings']], ['unregistered_path'])
        self.assertEqual(payload['warnings'][0]['source'], 'not/registered.txt')
        result, payload = self.impact_json('--path', './docs/design/design.md')
        self.assertEqual(0, result.returncode)
        self.assertEqual(payload['seeds'], [])
        self.assertEqual([warning['code'] for warning in payload['warnings']], ['unregistered_path'])
        result, payload = self.impact_json('--node', 'REQ-ALPHA', '--path', 'not/registered.txt')
        self.assertEqual(0, result.returncode)
        self.assertEqual(payload['seeds'], ['REQ-ALPHA'])
        self.assertEqual(len(payload['affected']), 3)
        self.assertEqual([warning['code'] for warning in payload['warnings']], ['unregistered_path'])

    def test_unknown_seed_keeps_valid_seeds_and_blocks_closure(self):
        write_tree(self.root, valid_files())
        result, payload = self.impact_json('--node', 'REQ-ALPHA', '--node', 'REQ-NOPE')
        self.assertEqual(1, result.returncode)
        self.assertEqual(payload['seeds'], ['REQ-ALPHA'])
        self.assertEqual(payload['affected'], [])
        self.assertEqual(len(payload['errors']), 1)
        error = payload['errors'][0]
        self.assertEqual(error['code'], 'unknown_seed_node')
        self.assertEqual(error['nodeId'], 'REQ-NOPE')
        result, payload = self.impact_json('--node', 'REQ-NOPE')
        self.assertEqual(1, result.returncode)
        self.assertEqual(payload['seeds'], [])
        self.assertEqual(payload['affected'], [])

    def test_graph_validation_errors_block_impact_closure(self):
        files = {'docs/a.md': doc_text('REQ-A', 'requirement'), 'docs/b.md': doc_text('REQ-REF', 'requirement', relations={'depends_on': ['REQ-MISSING']})}
        result = run_case(files, 'impact', '--json', '--node', 'REQ-REF')
        self.assertEqual(1, result.returncode)
        payload = json.loads(result.stdout)
        self.assertEqual(payload['seeds'], ['REQ-REF'])
        self.assertEqual(payload['affected'], [])
        self.assertIn('unresolved_target', [error['code'] for error in payload['errors']])

    def test_derives_depends_blocked_reverse_and_supersedes_no_propagation(self):
        files = {'docs/req-a.md': doc_text('REQ-A', 'requirement'), 'docs/dec.md': doc_text('DEC-A', 'decision', relations={'derives_from': ['REQ-A']}), 'docs/req-b.md': doc_text('REQ-B', 'requirement', relations={'depends_on': ['REQ-A']}), 'docs/req-c.md': doc_text('REQ-C', 'requirement', relations={'blocked_by': ['REQ-A']}), 'docs/req-old.md': doc_text('REQ-OLD', 'requirement'), 'docs/req-new.md': doc_text('REQ-NEW', 'requirement', relations={'supersedes': ['REQ-OLD']})}
        result = run_case(files, 'validate', '--json')
        self.assertEqual(0, result.returncode, result.stdout)
        result = run_case(files, 'impact', '--json', '--node', 'REQ-A')
        self.assertEqual(0, result.returncode, result.stderr)
        payload = json.loads(result.stdout)
        self.assertEqual([item['id'] for item in payload['affected']], ['DEC-A', 'REQ-B', 'REQ-C'])
        for item in payload['affected']:
            self.assertEqual(len(item['why']), 1)
            self.assertEqual(item['why'][0]['direction'], 'reverse')
        result = run_case(files, 'impact', '--json', '--node', 'REQ-NEW')
        payload = json.loads(result.stdout)
        self.assertEqual(0, result.returncode)
        self.assertEqual(payload['affected'], [])
        result = run_case(files, 'impact', '--json', '--node', 'REQ-OLD')
        payload = json.loads(result.stdout)
        self.assertEqual(0, result.returncode)
        self.assertEqual(payload['affected'], [])

    def test_shortest_path_tie_break_and_sorted_outputs(self):
        files = {'docs/req.md': doc_text('REQ-A', 'requirement'), 'docs/des1.md': doc_text('DES-A1', 'design', relations={'implements': ['REQ-A'], 'validated_by': ['EVID-DIAMOND']}), 'docs/des2.md': doc_text('DES-A2', 'design', relations={'implements': ['REQ-A'], 'validated_by': ['EVID-DIAMOND']}), 'tests/diamond.txt': 'diamond\n', 'docs/graph/nodes/EVID-DIAMOND.yaml': sidecar_text('EVID-DIAMOND', 'evidence', ['tests/diamond.txt'])}
        result = run_case(files, 'validate', '--json')
        self.assertEqual(0, result.returncode, result.stdout)
        result = run_case(files, 'impact', '--json', '--node', 'REQ-A')
        payload = json.loads(result.stdout)
        self.assertEqual([item['id'] for item in payload['affected']], ['DES-A1', 'DES-A2', 'EVID-DIAMOND'])
        evid = next((item for item in payload['affected'] if item['id'] == 'EVID-DIAMOND'))
        self.assertEqual([(step['from'], step['relation'], step['to'], step['direction']) for step in evid['why']], [('REQ-A', 'implements', 'DES-A1', 'reverse'), ('DES-A1', 'validated_by', 'EVID-DIAMOND', 'forward')])
        result = run_case(files, 'impact', '--json', '--node', 'DES-A2', '--node', 'REQ-A')
        payload = json.loads(result.stdout)
        self.assertEqual(payload['seeds'], ['DES-A2', 'REQ-A'])
        self.assertEqual([item['id'] for item in payload['affected']], sorted((item['id'] for item in payload['affected'])))

    def test_read_only_commands_leave_repository_and_outside_file_unchanged(self):
        with tempfile.TemporaryDirectory() as top_raw:
            top = Path(top_raw)
            repo = top / 'repo'
            write_tree(repo, valid_files())
            (top / 'outside.txt').write_text('untouched\n', encoding='utf-8')

            def snapshot():
                entries = []
                for path in sorted(top.rglob('*')):
                    relative = path.relative_to(top).as_posix()
                    if path.is_file():
                        entries.append((relative, 'file', path.read_bytes()))
                    elif path.is_dir():
                        entries.append((relative, 'dir', b''))
                return entries
            before = snapshot()
            for arguments in (('validate', '--json'), ('impact', '--node', 'REQ-ALPHA', '--json'), ('validate',), ('impact', '--node', 'REQ-ALPHA')):
                result = run_cli(repo, *arguments)
                self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(before, snapshot())

    def test_sidecar_filename_mismatch_and_unknown_field_are_schema_invalid(self):
        result = run_case({'docs/graph/nodes/EVID-WRONG.yaml': sidecar_text('EVID-OTHER', 'evidence', ['README.md'])}, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual(1, result.returncode)
        self.assertEqual([d['code'] for d in payload['errors']], ['schema_invalid'])
        self.assertEqual(payload['errors'][0]['nodeId'], 'EVID-OTHER')
        self.assertEqual(payload['errors'][0]['source'], 'docs/graph/nodes/EVID-WRONG.yaml')
        self.assertEqual(payload['nodes'], [])
        result = run_case({'docs/graph/nodes/EVID-X.yaml': 'id: EVID-X\nkind: evidence\ntitle: X\nsources: [README.md]\nextra: true\n'}, 'validate', '--json')
        payload = json.loads(result.stdout)
        self.assertEqual(1, result.returncode)
        self.assertIn('schema_invalid', [d['code'] for d in payload['errors']])
        self.assertEqual(payload['nodes'], [])

    def test_invalid_utf8_body_does_not_hide_valid_declaration(self):
        binary = self.root / 'docs' / 'binary-body.md'
        binary.parent.mkdir(parents=True, exist_ok=True)
        binary.write_bytes(b'---\ngraph:\n  id: REQ-BIN\n  kind: requirement\n  title: Binary body\n---\nbody\xff\n')
        self.write('docs/req.md', doc_text('REQ-OK', 'requirement'))
        (self.root / 'docs' / 'unregistered.md').write_bytes(b'---\n\xff\xfe\n---\nbody\n')
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-BIN', 'REQ-OK'])
        self.assertEqual(payload['errors'], [])

    def test_duplicate_sidecar_candidates_still_report_invalid_sources(self):
        files = {
            'docs/a.md': doc_text('REQ-A', 'requirement'),
            'docs/graph/nodes/REQ-A.yaml': sidecar_text('REQ-A', 'requirement', ['missing.txt']),
        }
        result = run_case(files, 'validate', '--json')
        self.assertEqual(1, result.returncode)
        payload = json.loads(result.stdout)
        codes = [d['code'] for d in payload['errors']]
        self.assertEqual(codes.count('duplicate_id'), 2)
        self.assertEqual(codes.count('source_path_invalid'), 1)
        self.assertEqual(payload['nodes'], [])

    def test_multi_value_sorting_and_warning_order_are_byte_stable(self):
        files = {
            'docs/a.md': doc_text('REQ-A', 'requirement', relations={'depends_on': ['REQ-C', 'REQ-B']}),
            'docs/b.md': doc_text('REQ-B', 'requirement', relations={'depends_on': ['REQ-C']}),
            'docs/c.md': doc_text('REQ-C', 'requirement'),
            'src/e.txt': 'evidence\n',
            'docs/graph/nodes/EVID-Z.yaml': sidecar_text('EVID-Z', 'evidence', ['src/e.txt']),
            'docs/graph/nodes/EVID-A.yaml': sidecar_text('EVID-A', 'evidence', ['src/e.txt']),
        }
        first = run_case(files, 'validate', '--json')
        payload = json.loads(first.stdout)
        self.assertEqual(0, first.returncode, first.stderr)
        nodes = {node['id']: node for node in payload['nodes']}
        self.assertEqual(nodes['REQ-A']['relations']['depends_on'], ['REQ-B', 'REQ-C'])
        self.assertEqual(nodes['REQ-C']['backlinks']['depends_on'], ['REQ-A', 'REQ-B'])
        self.assertEqual([warning['nodeId'] for warning in payload['warnings']], ['EVID-A', 'EVID-Z'])
        self.assertEqual(payload['summary']['warnings'], 2)
        second = run_case(list(reversed(list(files.items()))), 'validate', '--json')
        self.assertEqual(first.stdout, second.stdout)

    def test_unreadable_markdown_reports_diagnostic_and_continues(self):
        self.write('docs/ok.md', doc_text('REQ-OK', 'requirement'))
        os.symlink('does-not-exist.md', self.root / 'docs' / 'broken.md')
        result, payload = self.validate_json()
        self.assertEqual(1, result.returncode)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-OK'])
        self.assertEqual([d['code'] for d in payload['errors']], ['schema_invalid'])
        self.assertEqual(payload['errors'][0]['source'], 'docs/broken.md')

    def test_unrelated_front_matter_bytes_do_not_hide_valid_graph_block(self):
        path = self.root / 'docs' / 'mixed.md'
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b'---\nnotes: \xff\n\ngraph:\n  id: REQ-FM\n  kind: requirement\n  title: FM\n---\nbody\n')
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-FM'])
        self.assertEqual(payload['errors'], [])
        bad = self.root / 'docs' / 'bad-graph.md'
        bad.write_bytes(b'---\ngraph:\n  id: REQ-\xff\n  kind: requirement\n  title: X\n---\n')
        result, payload = self.validate_json()
        self.assertEqual(1, result.returncode)
        self.assertEqual([d['code'] for d in payload['errors']], ['schema_invalid'])
        self.assertEqual(payload['errors'][0]['source'], 'docs/bad-graph.md')

    def test_unicode_line_separator_in_front_matter_stays_consistent(self):
        path = self.root / 'docs' / 'separator.md'
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes('---\n# note\u2028graph:\n  id: REQ-SEP\n  kind: requirement\n  title: SEP\n---\nbody\n'.encode('utf-8'))
        result, payload = self.validate_json()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-SEP'])


    def test_lone_surrogate_title_is_schema_invalid_and_json_remains_valid(self):
        files = {'docs/x.md': doc_text('REQ-X', 'requirement', title='\ud800'), 'docs/ok.md': doc_text('REQ-OK', 'requirement')}
        result = run_case(files, 'validate', '--json')
        self.assertEqual(1, result.returncode, result.stderr)
        payload = json.loads(result.stdout)
        self.assertIn('schema_invalid', [d['code'] for d in payload['errors']])
        self.assertEqual([node['id'] for node in payload['nodes']], ['REQ-OK'])

if __name__ == '__main__':
    unittest.main()
