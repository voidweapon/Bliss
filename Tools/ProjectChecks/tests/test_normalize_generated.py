import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
NORMALIZER = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "normalize_generated.py"


class NormalizeGeneratedTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_tool(self, *paths):
        return subprocess.run(
            [sys.executable, str(NORMALIZER), *[str(path) for path in paths]],
            capture_output=True,
            text=True,
            check=False,
        )

    def test_strips_trailing_whitespace_and_eof_blank_lines(self):
        source = self.root / "Sample.cs"
        source.write_text("public class Sample {  \n    public int Value;   \n\n\n", encoding="utf-8")

        result = self.run_tool(self.root)

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(source.read_text(encoding="utf-8"), "public class Sample {\n    public int Value;\n")

    def test_idempotent(self):
        source = self.root / "Sample.cs"
        source.write_text("public class Sample {  \n\n", encoding="utf-8")
        self.run_tool(self.root)
        after_first = source.read_text(encoding="utf-8")

        result = self.run_tool(self.root)

        self.assertIn("0 file(s) normalized", result.stdout)
        self.assertEqual(source.read_text(encoding="utf-8"), after_first)

    def test_ignores_non_target_extensions(self):
        text = self.root / "notes.txt"
        text.write_text("trailing   \n\n", encoding="utf-8")

        self.run_tool(self.root)

        self.assertEqual(text.read_text(encoding="utf-8"), "trailing   \n\n")

    def test_walks_directories(self):
        nested = self.root / "nested"
        nested.mkdir()
        source = nested / "Data.json"
        source.write_text('{\n  "a": 1  \n}\n\n', encoding="utf-8")

        self.run_tool(self.root)

        self.assertEqual(source.read_text(encoding="utf-8"), '{\n  "a": 1\n}\n')


if __name__ == "__main__":
    unittest.main()
