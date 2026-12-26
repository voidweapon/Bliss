import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CHECKER = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "check_test_hygiene.py"


def new_file_patch(path, content):
    lines = content.splitlines()
    patch = (
        f"diff --git a/{path} b/{path}\n"
        "new file mode 100644\n"
        "--- /dev/null\n"
        f"+++ b/{path}\n"
        f"@@ -0,0 +1,{len(lines)} @@\n"
    )
    patch += "".join(f"+{line}\n" for line in lines)
    return patch


class CheckTestHygieneTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_check(self, path, content, *arguments):
        source = self.root / path
        source.parent.mkdir(parents=True, exist_ok=True)
        source.write_text(content, encoding="utf-8")
        patch = self.root / "change.patch"
        patch.write_text(new_file_patch(path, content), encoding="utf-8")
        return subprocess.run(
            [sys.executable, str(CHECKER), "--diff", str(patch), "--root", str(self.root), *arguments],
            capture_output=True,
            text=True,
            check=False,
            cwd=REPOSITORY_ROOT,
        )

    def test_direct_root_construction_fails(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n',
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R1]", result.stdout)

    def test_root_reflection_fails(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    public void Build()\n    {\n"
            "        var ctor = typeof(Root).GetConstructor(BindingFlags.Instance);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R1]", result.stdout)

    def test_root_construction_in_support_path_passes(self):
        result = self.run_check(
            "Bliss.UnitTest/Support/RootFactory.cs",
            "public class RootFactory\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n',
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_thread_sleep_in_test_body_fails(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    [Test]\n    public void Works()\n    {\n"
            "        Thread.Sleep(10);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R2]", result.stdout)

    def test_spin_until_in_test_body_fails(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    [TestCase(1)]\n    public void Works()\n    {\n"
            "        Assert.That(SpinWait.SpinUntil(() => true, TimeSpan.FromSeconds(TIMEOUT)), Is.True);\n"
            "    }\n}\n",
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R2]", result.stdout)

    def test_sleep_in_helper_method_passes(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    private void Wait()\n    {\n"
            "        Thread.Sleep(10);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_sleep_deep_in_test_body_fails(self):
        body = "".join(f"        var value{index} = {index};\n" for index in range(6))
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    [Test]\n    public void Works()\n    {\n"
            + body
            + "        Thread.Sleep(10);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R2]", result.stdout)

    def test_driver_setup_in_benchmark_body_fails(self):
        result = self.run_check(
            "BlissBenchMark/Bar.cs",
            "public class Bar\n{\n    [Benchmark]\n    public void Run()\n    {\n"
            "        var driver = new UdpNetDriver();\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R3]", result.stdout)

    def test_driver_setup_in_cleanup_passes(self):
        result = self.run_check(
            "BlissBenchMark/Bar.cs",
            "public class Bar\n{\n    [GlobalCleanup]\n    public void Cleanup()\n    {\n"
            "        var driver = new UdpNetDriver();\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_workload_dispose_in_benchmark_passes(self):
        result = self.run_check(
            "BlissBenchMark/Bar.cs",
            "public class Bar\n{\n    [Benchmark]\n    public void Run()\n    {\n"
            "        this.unit.Dispose();\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_literal_timeout_fails(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    public void Wait()\n    {\n"
            "        var span = TimeSpan.FromSeconds(3);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R4]", result.stdout)

    def test_named_timeout_passes(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    private const int TIMEOUT_SECONDS = 3;\n"
            "    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(TIMEOUT_SECONDS);\n"
            "    public void Wait()\n    {\n"
            "        var span = TimeSpan.FromSeconds(TIMEOUT_SECONDS);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_out_of_scope_path_is_ignored(self):
        result = self.run_check(
            "Server/Core/Foo.cs",
            "public class Foo\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n'
            "        Thread.Sleep(10);\n    }\n}\n",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_warn_only_exits_zero(self):
        result = self.run_check(
            "Bliss.UnitTest/Foo.cs",
            "public class Foo\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n',
            "--warn-only",
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("WARN", result.stdout)

    def test_context_line_is_not_reported(self):
        path = "Bliss.UnitTest/Foo.cs"
        content = (
            "public class Foo\n{\n    [Test]\n    public void Works()\n    {\n"
            "        Thread.Sleep(10);\n    }\n}\n"
        )
        source = self.root / path
        source.parent.mkdir(parents=True, exist_ok=True)
        source.write_text(content, encoding="utf-8")
        patch = (
            f"diff --git a/{path} b/{path}\n"
            f"--- a/{path}\n"
            f"+++ b/{path}\n"
            "@@ -1,8 +1,8 @@\n"
            " public class Foo\n {\n     [Test]\n     public void Works()\n     {\n"
            "         Thread.Sleep(10);\n"
            "-    }\n+    }\n }\n"
        )
        patch_file = self.root / "change.patch"
        patch_file.write_text(patch, encoding="utf-8")
        result = subprocess.run(
            [sys.executable, str(CHECKER), "--diff", str(patch_file), "--root", str(self.root)],
            capture_output=True,
            text=True,
            check=False,
            cwd=REPOSITORY_ROOT,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_unity_test_directory_is_scoped(self):
        content = (
            "public class Foo\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n'
        )
        result = self.run_check("Unity/Assets/Scripts/Tests/Foo.cs", content)
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R1]", result.stdout)

    def test_unity_nested_tests_directory_is_scoped(self):
        content = (
            "public class Foo\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n'
        )
        result = self.run_check("Unity/Assets/Scripts/Logic/Client/Tests/Foo.cs", content)
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R1]", result.stdout)

    def test_unity_test_sleep_in_unity_test_body_fails(self):
        content = (
            "public class Foo\n{\n    [UnityTest]\n    public IEnumerator Works()\n    {\n"
            "        Thread.Sleep(10);\n    }\n}\n"
        )
        result = self.run_check("Unity/Assets/Scripts/PlayModeTests/Foo.cs", content)
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R2]", result.stdout)

    def test_unity_support_path_passes(self):
        content = (
            "public class Factory\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n'
        )
        result = self.run_check("Unity/Assets/Scripts/Tests/Support/Factory.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_unity_non_test_path_is_ignored(self):
        content = (
            "public class Foo\n{\n    public void Build()\n    {\n"
            '        this.root = new Root(1, 1, ELogicSceneType.Main, "x");\n    }\n}\n'
        )
        result = self.run_check("Unity/Assets/Scripts/Core/Foo.cs", content)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_unity_literal_timeout_fails(self):
        content = (
            "public class Foo\n{\n    public void Wait()\n    {\n"
            "        var span = TimeSpan.FromSeconds(3);\n    }\n}\n"
        )
        result = self.run_check("Unity/Assets/Scripts/Tests/Foo.cs", content)
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertIn("[R4]", result.stdout)


if __name__ == "__main__":
    unittest.main()
