import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


GENERATOR = Path(__file__).resolve().parents[1] / "generate_solution.py"


class GenerateSolutionTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)
        tool = self.root / "Tools" / "Dev"
        tool.mkdir(parents=True)
        shutil.copy2(GENERATOR, tool / GENERATOR.name)
        self.run_git("init", "-q")
        for path in [f"src/Project{i:02}.csproj" for i in range(14)] + [
            "BlissBenchMark.Test/BlissBenchMark.Test.csproj"
        ]:
            project = self.root / path
            project.parent.mkdir(parents=True, exist_ok=True)
            project.write_text("<Project />\n", encoding="utf-8")
        self.run_git("add", "src", "BlissBenchMark.Test")

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_git(self, *args):
        result = subprocess.run(
            ["git", *args], cwd=self.root, capture_output=True, text=True, check=False
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def run_generator(self, *args):
        return subprocess.run(
            [sys.executable, str(self.root / "Tools/Dev/generate_solution.py"), *args],
            cwd=self.root, capture_output=True, text=True, check=False
        )

    def create_unity_solution(self, count=30):
        unity = self.root / "Unity"
        unity.mkdir(exist_ok=True)
        entries = []
        for i in range(count):
            name, path = f"UnityProject{i:02}", f"UnityProject{i:02}.csproj"
            guid = f"{{00000000-0000-0000-0000-{i + 1:012X}}}"
            (unity / path).write_text("<Project />\n", encoding="utf-8")
            entries.append(
                f'Project("{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}") = '
                f'"{name}", "{path}", "{guid}"\nEndProject'
            )
        (unity / "Unity.sln").write_text(
            "Microsoft Visual Studio Solution File, Format Version 12.00\n"
            + "\n".join(entries) + "\n",
            encoding="utf-8",
        )

    def test_generation_is_deterministic_and_selects_expected_projects(self):
        self.create_unity_solution()
        (self.root / "src/Untracked.csproj").write_text("<Project />\n", encoding="utf-8")
        (self.root / "Unity/Stale.csproj").write_text("<Project />\n", encoding="utf-8")
        self.run_git("add", "Unity/Stale.csproj")
        unity_sln = self.root / "Unity/Unity.sln"
        first = next(line for line in unity_sln.read_text().splitlines() if line.startswith("Project("))
        with unity_sln.open("a") as output:
            output.write(first + "\nEndProject\n")

        result = self.run_generator()
        solution = (self.root / "Bliss.sln").read_bytes()
        repeated = self.run_generator()
        check = self.run_generator("--check")
        text = solution.decode("utf-8")
        entries = [line for line in text.splitlines() if line.startswith("Project(")]
        paths = [line.split('"')[5] for line in entries]

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(repeated.returncode, 0, repeated.stderr)
        self.assertEqual(check.returncode, 0, check.stderr)
        self.assertEqual((self.root / "Bliss.sln").read_bytes(), solution)
        self.assertEqual(len(entries), 45)
        self.assertEqual(paths, sorted(paths, key=lambda path: path.replace("\\", "/")))
        self.assertIn("BlissBenchMark.Test.csproj", text)
        self.assertNotIn("Untracked.csproj", text)
        self.assertNotIn("Stale.csproj", text)
        for entry in entries:
            path, guid = entry.split('"')[5], entry.split('"')[7]
            build_entries = [line for line in text.splitlines() if guid in line and ".Build.0" in line]
            self.assertEqual(bool(build_entries), not path.startswith("Unity\\"))

    def test_missing_or_inconsistent_unity_solution_fails_without_overwriting(self):
        output = self.root / "Bliss.sln"
        output.write_text("existing solution\n", encoding="utf-8")
        for args in ((), ("--check",)):
            result = self.run_generator(*args)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Unity/Unity.sln", result.stderr)
            self.assertEqual(output.read_text(encoding="utf-8"), "existing solution\n")

        self.create_unity_solution(count=29)
        result = self.run_generator()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("found 15 and 29", result.stderr)
        self.assertEqual(output.read_text(encoding="utf-8"), "existing solution\n")

    def test_check_rejects_missing_or_stale_aggregate_solution(self):
        self.create_unity_solution()
        self.assertEqual(self.run_generator().returncode, 0)
        self.assertEqual(self.run_generator("--check").returncode, 0)
        output = self.root / "Bliss.sln"
        output.write_text(output.read_text() + "# stale\n", encoding="utf-8")
        self.assertNotEqual(self.run_generator("--check").returncode, 0)
        output.unlink()
        result = self.run_generator("--check")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Bliss.sln is missing", result.stderr)


if __name__ == "__main__":
    unittest.main()
