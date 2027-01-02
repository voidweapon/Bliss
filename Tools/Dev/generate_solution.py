import argparse
import re
import subprocess
import sys
import uuid
from dataclasses import dataclass
from pathlib import Path, PurePosixPath


ROOT = Path(__file__).resolve().parents[2]
UNITY_SOLUTION = PurePosixPath("Unity/Unity.sln")
OUTPUT = ROOT / "Bliss.sln"
EXPECTED_COUNTS = (18, 30)
CSHARP_PROJECT_TYPE = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}"
SOLUTION_FOLDER_TYPE = "{2150E333-8FDC-42A3-9474-1A3956D46DE8}"
PROJECT_LINE = re.compile(
    r'^Project\("([^"]+)"\)\s*=\s*"([^"]+)",\s*"([^"]+)",\s*"([^"]+)"$'
)
PROJECT_FOLDERS = {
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


@dataclass(frozen=True)
class SolutionFolder:
    name: str
    path: str
    guid: str


class GenerationError(Exception):
    pass


@dataclass(frozen=True)
class Project:
    name: str
    path: str
    type_guid: str
    guid: str
    unity: bool


def _unity_projects(path):
    if not path.is_file():
        raise GenerationError(f"Required solution is missing: {UNITY_SOLUTION}")
    projects = {}
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        match = PROJECT_LINE.match(line)
        if not match or PurePosixPath(match[3].replace("\\", "/")).suffix.lower() != ".csproj":
            continue
        type_guid, name, project_path, guid = match.groups()
        project_path = PurePosixPath("Unity", project_path.replace("\\", "/")).as_posix()
        project = Project(name, project_path, type_guid.upper(), "{" + guid.strip("{}").upper() + "}", True)
        if project_path in projects and projects[project_path] != project:
            raise GenerationError(f"Conflicting Unity solution entries for {project_path}")
        projects[project_path] = project
    return list(projects.values())


def _tracked_projects(root):
    result = subprocess.run(
        ["git", "ls-files", "-z", "--", "*.csproj"], cwd=root, capture_output=True
    )
    if result.returncode:
        raise GenerationError(result.stderr.decode("utf-8").strip() or "git ls-files failed")
    projects = []
    for path in result.stdout.decode("utf-8").split("\0"):
        if not path or path.startswith("Unity/"):
            continue
        path = PurePosixPath(path).as_posix()
        guid = str(uuid.uuid5(uuid.NAMESPACE_URL, f"github.com/voidweapon/Bliss/{path}")).upper()
        projects.append(Project(PurePosixPath(path).stem, path, CSHARP_PROJECT_TYPE, "{" + guid + "}", False))
    return projects


def _solution_folders(projects):
    project_paths = {project.path for project in projects}
    expected_paths = set(PROJECT_FOLDERS)
    if project_paths != expected_paths:
        unclassified = sorted(project_paths - expected_paths)
        stale = sorted(expected_paths - project_paths)
        details = []
        if unclassified:
            details.append(f"Unclassified projects: {', '.join(unclassified)}")
        if stale:
            details.append(f"Configured projects not found: {', '.join(stale)}")
        raise GenerationError("; ".join(details))

    folders = {}
    project_folders = {}
    for project in projects:
        folder_path = PROJECT_FOLDERS[project.path]
        project_folders[project.guid] = folder_path
        parts = folder_path.split("/")
        for index in range(1, len(parts) + 1):
            path = "/".join(parts[:index])
            name = parts[index - 1]
            guid = str(
                uuid.uuid5(uuid.NAMESPACE_URL, f"github.com/voidweapon/Bliss/solution-folder/{path}")
            ).upper()
            folders[path] = SolutionFolder(name, path, "{" + guid + "}")
    return folders, project_folders


def _render_solution(projects, folders, project_folders):
    lines = [
        "Microsoft Visual Studio Solution File, Format Version 12.00",
        "# Visual Studio Version 17",
        "VisualStudioVersion = 17.0.31903.59",
        "MinimumVisualStudioVersion = 10.0.40219.1",
    ]
    for folder in sorted(folders.values(), key=lambda item: item.path):
        lines += [
            f'Project("{SOLUTION_FOLDER_TYPE}") = "{folder.name}", '
            f'"{folder.name}", "{folder.guid}"',
            "EndProject",
        ]
    for project in projects:
        solution_path = project.path.replace("/", "\\")
        lines += [
            f'Project("{project.type_guid}") = "{project.name}", '
            f'"{solution_path}", "{project.guid}"',
            "EndProject",
        ]
    lines += [
        "Global",
        "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution",
        "\t\tDebug|Any CPU = Debug|Any CPU",
        "\t\tRelease|Any CPU = Release|Any CPU",
        "\tEndGlobalSection",
        "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution",
    ]
    for project in projects:
        for config in ("Debug", "Release"):
            prefix = f"\t\t{project.guid}.{config}|Any CPU"
            lines.append(f"{prefix}.ActiveCfg = {config}|Any CPU")
            if not project.unity:
                lines.append(f"{prefix}.Build.0 = {config}|Any CPU")
    lines += [
        "\tEndGlobalSection",
        "\tGlobalSection(SolutionProperties) = preSolution",
        "\t\tHideSolutionNode = FALSE",
        "\tEndGlobalSection",
    ]
    folder_guids = {path: folder.guid for path, folder in folders.items()}
    relationships = []
    for project in projects:
        relationships.append((project.guid, folder_guids[project_folders[project.guid]]))
    for folder in folders.values():
        if "/" in folder.path:
            parent_path = folder.path.rsplit("/", 1)[0]
            relationships.append((folder.guid, folder_guids[parent_path]))
    if relationships:
        lines += [
            "\tGlobalSection(NestedProjects) = preSolution",
            *[
                f"\t\t{child} = {parent}"
                for child, parent in sorted(relationships)
            ],
            "\tEndGlobalSection",
        ]
    lines += ["EndGlobal", ""]
    return "\n".join(lines)


def _expected_solution():
    tracked = _tracked_projects(ROOT)
    unity = _unity_projects(ROOT / UNITY_SOLUTION)
    if (len(tracked), len(unity)) != EXPECTED_COUNTS:
        raise GenerationError(
            f"Expected {EXPECTED_COUNTS[0]} tracked non-Unity and {EXPECTED_COUNTS[1]} Unity "
            f"projects, found {len(tracked)} and {len(unity)}; update expected counts "
            "when the approved project set changes."
        )
    projects = sorted(tracked + unity, key=lambda project: project.path)
    paths, guids = set(), set()
    for project in projects:
        if project.path in paths or project.guid in guids:
            raise GenerationError(f"Duplicate project path or GUID: {project.path}")
        paths.add(project.path)
        guids.add(project.guid)
    folders, project_folders = _solution_folders(projects)
    for folder in folders.values():
        if folder.guid in guids:
            raise GenerationError(f"Duplicate project or solution-folder GUID: {folder.path}")
        guids.add(folder.guid)
    return _render_solution(projects, folders, project_folders)


def main(arguments=None):
    parser = argparse.ArgumentParser(description="Generate the local Rider aggregate solution.")
    parser.add_argument("--check", action="store_true", help="fail if Bliss.sln is missing or stale")
    options = parser.parse_args(arguments)
    try:
        expected = _expected_solution().encode("utf-8")
        if options.check:
            if not OUTPUT.is_file():
                raise GenerationError("Bliss.sln is missing; run generate_solution.py first.")
            if OUTPUT.read_bytes() != expected:
                raise GenerationError("Bliss.sln is out of date; run generate_solution.py.")
            print(f"Bliss.sln is up to date ({sum(EXPECTED_COUNTS)} projects).")
        else:
            OUTPUT.write_bytes(expected)
            print(f"Generated Bliss.sln ({sum(EXPECTED_COUNTS)} projects).")
        return 0
    except (OSError, UnicodeError, GenerationError) as error:
        print(error, file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
