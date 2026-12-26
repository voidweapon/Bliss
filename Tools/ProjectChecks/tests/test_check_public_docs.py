import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CHECKER = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "check_public_docs.py"


def new_file_patch(path, content):
    lines = content.rstrip("\n").split("\n")
    body = "".join(f"+{line}\n" for line in lines)
    return (
        f"diff --git a/{path} b/{path}\n"
        "new file mode 100644\n"
        "index 0000000..1111111\n"
        "--- /dev/null\n"
        f"+++ b/{path}\n"
        f"@@ -0,0 +1,{len(lines)} @@\n"
        f"{body}"
    )


class CheckPublicDocsTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_check(self, path, content, *arguments):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content, encoding="utf-8")
        patch = self.root / "change.patch"
        patch.write_text(new_file_patch(path, content), encoding="utf-8")
        return subprocess.run(
            [sys.executable, str(CHECKER), "--diff", str(patch), *arguments],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )

    def test_public_method_without_doc_fails(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 1)
        self.assertIn("Sample.cs:4", result.stdout)

    def test_public_property_without_doc_fails(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    public int Value { get; }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 1)
        self.assertIn("Sample.cs:4", result.stdout)

    def test_public_field_without_doc_fails(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    public int Value;\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 1)

    def test_documented_member_passes(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    /// <summary>Runs.</summary>\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout)

    def test_override_is_exempt(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    public override string ToString() => \"foo\";\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout)

    def test_attribute_between_doc_and_declaration_passes(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    /// <summary>Runs.</summary>\n"
            "    [System.Obsolete]\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout)

    def test_blank_line_breaks_doc_association(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    /// <summary>Runs.</summary>\n"
            "\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 1)
        self.assertIn("Sample.cs:6", result.stdout)

    def test_internal_member_is_ignored(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    internal void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout)

    def test_generated_file_is_skipped(self):
        content = (
            "public class Generated\n"
            "{\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("obj/Generated.g.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout)

    def test_warn_only_exits_zero(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content, "--warn-only")
        self.assertEqual(result.returncode, 0)
        self.assertIn("missing XML doc", result.stdout)

    def test_json_output(self):
        content = (
            "/// <summary>Foo.</summary>\n"
            "public class Foo\n"
            "{\n"
            "    public void Run()\n"
            "    {\n"
            "    }\n"
            "}\n"
        )
        result = self.run_check("Sample.cs", content, "--json")
        payload = json.loads(result.stdout)
        self.assertEqual(payload[0]["line"], 4)


if __name__ == "__main__":
    unittest.main()
