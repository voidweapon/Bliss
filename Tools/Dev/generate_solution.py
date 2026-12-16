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
EXPECTED_COUNTS = (15, 30)
CSHARP_PROJECT_TYPE = "{9A19103F-16F7-4668-BE54-9A1E7A4F7556}"
PROJECT_LINE = re.compile(
    r'^Project\("([^"]+)"\)\s*=\s*"([^"]+)",\s*"([^"]+)",\s*"([^"]+)"$'
)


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


def _render_solution(projects):
    lines = [
        "Microsoft Visual Studio Solution File, Format Version 12.00",
        "# Visual Studio Version 17",
        "VisualStudioVersion = 17.0.31903.59",
        "MinimumVisualStudioVersion = 10.0.40219.1",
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
        "EndGlobal",
        "",
    ]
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
    return _render_solution(projects)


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
