import shutil
import subprocess
import sys
import tempfile
import unittest
import uuid
from collections import Counter
from pathlib import Path


GENERATOR = Path(__file__).resolve().parents[1] / "generate_solution.py"
CSHARP_PROJECT_TYPE = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}"
SOLUTION_FOLDER_TYPE = "{2150E333-8FDC-42A3-9474-1A3956D46DE8}"

TRACKED_PROJECTS = [
    "Bliss.ProjectRule/Bliss.ProjectRule.Test/Bliss.ProjectRule.Test.csproj",
    "Bliss.ProjectRule/Bliss.ProjectRule.TestData/Bliss.ProjectRule.TestData.csproj",
    "Bliss.ProjectRule/Bliss.ProjectRule/Bliss.ProjectRule.csproj",
    "Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj",
    "Bliss.UnitTest/Bliss.ServerE2ETest/Bliss.ServerE2ETest.csproj",
    "Bliss.UnitTest/Bliss.UnitTest/Bliss.UnitTest.csproj",
    "BlissBenchMark.Test/BlissBenchMark.Test.csproj",
    "BlissBenchMark/BlissBenchmark.csproj",
    "Server/App/App.csproj",
    "Server/Base/Base.csproj",
    "Server/Core/Core.csproj",
    "Server/Logic/Logic.csproj",
    "Server/Model/Model.csproj",
    "Server/ThirdParty/ThirdParty.csproj",
    "Tools/FileServer/FileServer.csproj",
    "Tools/ProtoGenerator/ProtoGenerator/ProtoGenerator.csproj",
    "Tools/TreeAccessAudit/TreeAccessAudit.csproj",
    "Tools/TreeAccessAudit/TreeAccessAudit.Tests/TreeAccessAudit.Tests.csproj",
]

UNITY_PROJECTS = [
    "Bliss.Core",
    "Bliss.Base",
    "QFSW.QC",
    "QFSW.QC.UI",
    "Bliss.Model",
    "Bliss.BuildTool",
    "Bliss.ViewModel",
    "QFSW.QC.Serializers",
    "QFSW.QC.Extras",
    "Bliss.ViewLogic",
    "Assembly-CSharp",
    "QFSW.QC.Parsers",
    "QFSW.QC.Grammar",
    "Bliss.ThirdParty",
    "QFSW.QC.Suggestors",
    "Bliss.Logic",
    "Bliss.Unity",
    "QFSW.QC.Editor",
    "Bliss.Tool.LevelEditor",
    "Bliss.UnityTests",
    "Bliss.RealServerLoginProbe",
    "Assembly-CSharp-Editor",
    "QFSW.QC.QGUI",
    "QFSW.QC.ScanRules",
    "Sirenix.OdinInspector.Modules.UnityMathematics",
    "Bliss.ProtocolPlayModeTests",
    "Bliss.Tool.LevelEditor.Editor",
    "QFSW.QC.Editor.Tools",
    "Assembly-CSharp-firstpass",
    "Assembly-CSharp-Editor-firstpass",
]

EXPECTED_PROJECT_FOLDERS = {
    "Bliss.ProjectRule/Bliss.ProjectRule.Test/Bliss.ProjectRule.Test.csproj": "Shared/Tests",
    "Bliss.ProjectRule/Bliss.ProjectRule.TestData/Bliss.ProjectRule.TestData.csproj": "Shared/Tests",
    "Bliss.ProjectRule/Bliss.ProjectRule/Bliss.ProjectRule.csproj": "Shared",
    "Bliss.UnitTest/Bliss.GameplayIntegrationTest/Bliss.GameplayIntegrationTest.csproj": "Server/Tests/Integration",
    "Bliss.UnitTest/Bliss.ServerE2ETest/Bliss.ServerE2ETest.csproj": "Server/Tests/E2E",
    "Bliss.UnitTest/Bliss.UnitTest/Bliss.UnitTest.csproj": "Server/Tests",
    "BlissBenchMark.Test/BlissBenchMark.Test.csproj": "Benchmarks",
    "BlissBenchMark/BlissBenchmark.csproj": "Benchmarks",
    "Server/App/App.csproj": "Server",
    "Server/Base/Base.csproj": "Server",
    "Server/Core/Core.csproj": "Server",
    "Server/Logic/Logic.csproj": "Server",
    "Server/Model/Model.csproj": "Server",
    "Server/ThirdParty/ThirdParty.csproj": "Server/ThirdParty",
    "Tools/FileServer/FileServer.csproj": "Tools",
    "Tools/ProtoGenerator/ProtoGenerator/ProtoGenerator.csproj": "Tools",
    "Tools/TreeAccessAudit/TreeAccessAudit.csproj": "Tools",
    "Tools/TreeAccessAudit/TreeAccessAudit.Tests/TreeAccessAudit.Tests.csproj": "Tools/Tests",
    "Unity/Bliss.Core.csproj": "Client",
    "Unity/Bliss.Base.csproj": "Client",
    "Unity/Bliss.Model.csproj": "Client",
    "Unity/Bliss.ViewModel.csproj": "Client",
    "Unity/Bliss.ViewLogic.csproj": "Client",
    "Unity/Bliss.ThirdParty.csproj": "Client",
    "Unity/Bliss.Logic.csproj": "Client",
    "Unity/Bliss.Unity.csproj": "Client",
    "Unity/Assembly-CSharp.csproj": "Client/Generated",
    "Unity/Assembly-CSharp-Editor.csproj": "Client/Generated",
    "Unity/Assembly-CSharp-firstpass.csproj": "Client/Generated",
    "Unity/Assembly-CSharp-Editor-firstpass.csproj": "Client/Generated",
    "Unity/QFSW.QC.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.UI.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Serializers.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Extras.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Parsers.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Grammar.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Suggestors.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Editor.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.QGUI.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.ScanRules.csproj": "Client/ThirdParty",
    "Unity/QFSW.QC.Editor.Tools.csproj": "Client/ThirdParty",
    "Unity/Sirenix.OdinInspector.Modules.UnityMathematics.csproj": "Client/ThirdParty",
    "Unity/Bliss.BuildTool.csproj": "Client/Tools",
    "Unity/Bliss.Tool.LevelEditor.csproj": "Client/Tools",
    "Unity/Bliss.Tool.LevelEditor.Editor.csproj": "Client/Tools",
    "Unity/Bliss.UnityTests.csproj": "Client/Tests/Unit",
    "Unity/Bliss.ProtocolPlayModeTests.csproj": "Client/Tests/PlayMode",
    "Unity/Bliss.RealServerLoginProbe.csproj": "Client/Tests/RealServerLoginProbe",
}

EXPECTED_FOLDER_PARENTS = {
    "Server": None,
    "Server/ThirdParty": "Server",
    "Server/Tests": "Server",
    "Server/Tests/Integration": "Server/Tests",
    "Server/Tests/E2E": "Server/Tests",
    "Client": None,
    "Client/Generated": "Client",
    "Client/ThirdParty": "Client",
    "Client/Tools": "Client",
    "Client/Tests": "Client",
    "Client/Tests/Unit": "Client/Tests",
    "Client/Tests/PlayMode": "Client/Tests",
    "Client/Tests/RealServerLoginProbe": "Client/Tests",
    "Shared": None,
    "Shared/Tests": "Shared",
    "Tools": None,
    "Tools/Tests": "Tools",
    "Benchmarks": None,
}


class GenerateSolutionTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)
        tool = self.root / "Tools" / "Dev"
        tool.mkdir(parents=True)
        shutil.copy2(GENERATOR, tool / GENERATOR.name)
        self.run_git("init", "-q")
        for path in TRACKED_PROJECTS:
            project = self.root / path
            project.parent.mkdir(parents=True, exist_ok=True)
            project.write_text("<Project />\n", encoding="utf-8")
        self.run_git("add", *TRACKED_PROJECTS)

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

    def create_unity_solution(self, projects=None):
        unity = self.root / "Unity"
        unity.mkdir(exist_ok=True)
        entries = []
        for i, name in enumerate(projects or UNITY_PROJECTS):
            path = f"{name}.csproj"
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

    def parse_solution(self):
        project_entries = []
        folder_entries = []
        configurations = Counter()
        nested_projects = []
        section = None
        text = (self.root / "Bliss.sln").read_text(encoding="utf-8")
        for line in text.splitlines():
            if line == "\tGlobalSection(NestedProjects) = preSolution":
                section = "nesting"
                continue
            if line == "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution":
                section = "configuration"
                continue
            if line == "\tEndGlobalSection":
                section = None
                continue
            if section == "nesting":
                child, parent = line.strip().split(" = ")
                nested_projects.append((child, parent))
                continue
            if section == "configuration":
                configurations[line.strip()] += 1
                continue
            if not line.startswith("Project("):
                continue
            fields = line.split('"')
            entry = {
                "type": fields[1],
                "name": fields[3],
                "path": fields[5].replace("\\", "/"),
                "guid": fields[7],
            }
            if entry["type"].upper() == SOLUTION_FOLDER_TYPE:
                folder_entries.append(entry)
            else:
                project_entries.append(entry)

        paths = [entry["path"] for entry in project_entries]
        duplicate_paths = sorted(
            path for path, count in Counter(paths).items() if count > 1
        )
        self.assertFalse(
            duplicate_paths, f"duplicate project paths: {duplicate_paths}"
        )
        guids = [entry["guid"] for entry in project_entries + folder_entries]
        duplicate_guids = sorted(
            guid for guid, count in Counter(guids).items() if count > 1
        )
        self.assertFalse(
            duplicate_guids, f"duplicate project GUIDs: {duplicate_guids}"
        )
        projects = {entry["path"]: entry for entry in project_entries}
        folders_by_guid = {entry["guid"]: entry for entry in folder_entries}

        parents_by_guid = dict(nested_projects)

        def folder_path(guid):
            entry = folders_by_guid[guid]
            parent_guid = parents_by_guid.get(guid)
            if parent_guid is None:
                return entry["name"]
            return f"{folder_path(parent_guid)}/{entry['name']}"

        folders = {
            folder_path(guid): entry for guid, entry in folders_by_guid.items()
        }
        return configurations, projects, folders, nested_projects

    def add_duplicate_project(self, source_path, *, path=None, guid=None):
        solution = self.root / "Bliss.sln"
        lines = solution.read_text(encoding="utf-8").splitlines()
        index = next(
            i for i, line in enumerate(lines)
            if line.startswith("Project(")
            and line.split('"')[5].replace("\\", "/") == source_path
        )
        fields = lines[index].split('"')
        if path is not None:
            fields[5] = path
        if guid is not None:
            fields[7] = guid
        end = next(
            i for i in range(index, len(lines)) if lines[i] == "EndProject"
        )
        lines[end + 1:end + 1] = ['"'.join(fields), "EndProject"]
        solution.write_text("\n".join(lines) + "\n", encoding="utf-8")
        return fields[5].replace("\\", "/"), fields[7]

    def assert_solution_grouping(self):
        configurations, projects, folders, nested_projects = self.parse_solution()
        folder_guids = {path: entry["guid"] for path, entry in folders.items()}
        folder_paths = set(EXPECTED_FOLDER_PARENTS)
        self.assertEqual(set(folders), folder_paths)
        self.assertEqual(set(projects), set(EXPECTED_PROJECT_FOLDERS))
        self.assertEqual(len(projects), 48)
        self.assertEqual(len({entry["guid"] for entry in projects.values()} |
                             {entry["guid"] for entry in folders.values()}), 48 + len(folders))

        expected_relationships = {
            (projects[path]["guid"], folder_guids[folder])
            for path, folder in EXPECTED_PROJECT_FOLDERS.items()
        } | {
            (folder_guids[path], folder_guids[parent])
            for path, parent in EXPECTED_FOLDER_PARENTS.items() if parent is not None
        }
        self.assertSetEqual(set(nested_projects), expected_relationships)
        self.assertEqual(len(nested_projects), len(expected_relationships))
        return configurations, projects

    def test_generation_is_deterministic_and_selects_expected_projects(self):
        self.create_unity_solution()
        (self.root / "Server/Untracked.csproj").write_text("<Project />\n", encoding="utf-8")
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

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(repeated.returncode, 0, repeated.stderr)
        self.assertEqual(check.returncode, 0, check.stderr)
        self.assertEqual((self.root / "Bliss.sln").read_bytes(), solution)
        configurations, projects = self.assert_solution_grouping()
        self.assertNotIn("Server/Untracked.csproj", projects)
        self.assertNotIn("Unity/Stale.csproj", projects)

        expected_guids = {}
        for line in unity_sln.read_text(encoding="utf-8").splitlines():
            if line.startswith("Project("):
                fields = line.split('"')
                if fields[5].endswith(".csproj"):
                    expected_guids[f"Unity/{fields[5]}"] = fields[7]
        for path in TRACKED_PROJECTS:
            guid = uuid.uuid5(uuid.NAMESPACE_URL, f"github.com/voidweapon/Bliss/{path}")
            expected_guids[path] = "{" + str(guid).upper() + "}"
        self.assertEqual({path: entry["guid"] for path, entry in projects.items()}, expected_guids)

        expected_configurations = Counter()
        for path, guid in expected_guids.items():
            for config in ("Debug|Any CPU", "Release|Any CPU"):
                expected_configurations[f"{guid}.{config}.ActiveCfg = {config}"] += 1
                if path in TRACKED_PROJECTS:
                    expected_configurations[f"{guid}.{config}.Build.0 = {config}"] += 1
        self.assertEqual(configurations, expected_configurations)

    def test_unclassified_project_fails_closed_without_overwriting_output(self):
        self.create_unity_solution(UNITY_PROJECTS[:-1] + ["Unknown.UnityProject"])
        output = self.root / "Bliss.sln"
        output.write_text("existing solution\n", encoding="utf-8")

        result = self.run_generator()

        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Unknown.UnityProject.csproj", result.stderr)
        self.assertEqual(output.read_text(encoding="utf-8"), "existing solution\n")

    def test_check_rejects_stale_solution_folder_relationship(self):
        self.create_unity_solution()
        self.assertEqual(self.run_generator().returncode, 0)
        _, projects, folders, _ = self.parse_solution()
        project_guid = projects["Bliss.UnitTest/Bliss.UnitTest/Bliss.UnitTest.csproj"]["guid"]
        server_folder_guid = folders["Server/Tests"]["guid"]
        old_relationship = f"\t\t{project_guid} = {server_folder_guid}"
        replacement = f"\t\t{project_guid} = {folders['Client/Tests/Unit']['guid']}"
        output = self.root / "Bliss.sln"
        self.assertIn(old_relationship, output.read_text(encoding="utf-8"))
        output.write_text(
            output.read_text(encoding="utf-8").replace(old_relationship, replacement),
            encoding="utf-8",
        )

        result = self.run_generator("--check")

        self.assertNotEqual(result.returncode, 0)
        self.assertIn("out of date", result.stderr)

    def test_missing_or_inconsistent_unity_solution_fails_without_overwriting(self):
        output = self.root / "Bliss.sln"
        output.write_text("existing solution\n", encoding="utf-8")
        for args in ((), ("--check",)):
            result = self.run_generator(*args)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Unity/Unity.sln", result.stderr)
            self.assertEqual(output.read_text(encoding="utf-8"), "existing solution\n")

        self.create_unity_solution(UNITY_PROJECTS[:-1])
        result = self.run_generator()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("found 18 and 29", result.stderr)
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

    def test_parse_solution_rejects_duplicate_project_path(self):
        self.create_unity_solution()
        result = self.run_generator()
        self.assertEqual(result.returncode, 0, result.stderr)
        duplicate_path, _ = self.add_duplicate_project(
            "Unity/Bliss.Core.csproj",
            guid="{11111111-1111-1111-1111-111111111111}",
        )
        with self.assertRaises(AssertionError) as raised:
            self.parse_solution()
        self.assertIn(duplicate_path, str(raised.exception))

    def test_parse_solution_rejects_duplicate_project_guid(self):
        self.create_unity_solution()
        result = self.run_generator()
        self.assertEqual(result.returncode, 0, result.stderr)
        _, duplicate_guid = self.add_duplicate_project(
            "Unity/Bliss.Core.csproj", path="Unity/DuplicateOnly.csproj"
        )
        with self.assertRaises(AssertionError) as raised:
            self.parse_solution()
        self.assertIn(duplicate_guid, str(raised.exception))


if __name__ == "__main__":
    unittest.main()
