import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
COLLECTOR = REPOSITORY_ROOT / "Tools" / "Environment" / "collect_preflight.py"
REAL_GIT = shutil.which("git")


def editor_item(version, installed=True, location="/Applications/Unity/Unity.app"):
    return {"version": version, "installed": installed, "location": location}


def editors_payload(items):
    return json.dumps({"success": True, "data": {"items": items, "total": len(items)}})


def license_payload(active=True, include_active=True, success=True):
    data = {
        "signedIn": True,
        "licenses": [{"product": "Unity Personal", "type": "ULF", "expires": "2099-01-01T00:00:00Z"}],
        "machineId": "SECRET-MACHINE-ID",
        "user": {"email": "private@example.test"},
    }
    if include_active:
        data["active"] = active
    return json.dumps({"success": success, "data": data})


def snapshot_tree(root):
    return {
        str(path.relative_to(root)): hashlib.sha256(path.read_bytes()).hexdigest()
        for path in sorted(root.rglob("*"))
        if path.is_file()
    }


@unittest.skipUnless(REAL_GIT, "Git is required for preflight tests")
class PreflightCollectorTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)
        self.repo = self.root / "repo"
        self.repo.mkdir()
        self.fake_bin = self.root / "bin"
        self.fake_bin.mkdir()
        self.outside = self.root / "outside"
        self.outside.mkdir()
        self.git_calls = self.outside / "git-calls.txt"
        self.gh_calls = self.outside / "gh-calls.txt"
        self.dotnet_calls = self.outside / "dotnet-calls.txt"
        self.unity_calls = self.outside / "unity-calls.txt"
        self.unity_scenario = self.outside / "unity-scenario.json"

        self.git("init", "-q", "-b", "main")
        self.git("config", "user.email", "preflight@example.test")
        self.git("config", "user.name", "Preflight Test")
        source_directory = self.repo / "src"
        source_directory.mkdir()
        (source_directory / "app.txt").write_text("base\n", encoding="utf-8")
        self.git("add", "src/app.txt")
        self.git("commit", "-q", "-m", "base")
        self.head = self.git("rev-parse", "HEAD").strip()

        self.write_tool("python3", "print('Python 3.11.test')\n")
        self.write_tool("bash", "print('GNU bash, version test')\n")
        self.write_tool(
            "gh",
            "import sys\n"
            "from pathlib import Path\n"
            f"with Path({str(self.gh_calls)!r}).open('a', encoding='utf-8') as log:\n"
            "    log.write(' '.join(sys.argv[1:]) + '\\n')\n"
            "print('gh version 9.9.9')\n",
        )
        self.write_tool(
            "git",
            "import os, sys\n"
            "from pathlib import Path\n"
            f"with Path({str(self.git_calls)!r}).open('a', encoding='utf-8') as log:\n"
            "    log.write(' '.join(sys.argv[1:]) + '\\n')\n"
            "if sys.argv[1:] == ['--version']:\n"
            "    print('git version test')\n"
            "else:\n"
            f"    os.execv({REAL_GIT!r}, [{REAL_GIT!r}, *sys.argv[1:]])\n",
        )
        self.write_tool(
            "dotnet",
            "import os, sys\n"
            "from pathlib import Path\n"
            f"with Path({str(self.dotnet_calls)!r}).open('a', encoding='utf-8') as log:\n"
            "    log.write(' '.join(sys.argv[1:]) + '\\n')\n"
            "print('8.0.test')\n"
            "sys.exit(int(os.environ.get('FAKE_DOTNET_EXIT', '0')))\n",
        )
        self.write_tool(
            "unity",
            "import json, sys\n"
            "from pathlib import Path\n"
            f"with Path({str(self.unity_calls)!r}).open('a', encoding='utf-8') as log:\n"
            "    log.write(' '.join(sys.argv[1:]) + '\\n')\n"
            f"scenario = json.loads(Path({str(self.unity_scenario)!r}).read_text(encoding='utf-8'))\n"
            "arguments = sys.argv[1:]\n"
            "keys = {\n"
            "    ('--version',): 'version',\n"
            "    ('editors', '--installed', '--format', 'json', '--no-banner'): 'editors',\n"
            "    ('license', 'status', '--format', 'json', '--no-banner'): 'license',\n"
            "}\n"
            "entry = scenario.get(keys.get(tuple(arguments), ''), {})\n"
            "if entry.get('stdout'):\n"
            "    sys.stdout.write(entry['stdout'])\n"
            "if entry.get('stderr'):\n"
            "    sys.stderr.write(entry['stderr'])\n"
            "if not entry:\n"
            "    print('unexpected unity arguments: ' + ' '.join(arguments), file=sys.stderr)\n"
            "    sys.exit(64)\n"
            "sys.exit(int(entry.get('exit', 0)))\n",
        )
        self.set_unity_scenario()
        self.environment = os.environ.copy()
        self.environment["PATH"] = str(self.fake_bin)
        self.environment["PYTHONDONTWRITEBYTECODE"] = "1"

    def tearDown(self):
        self.temporary_directory.cleanup()

    def git(self, *arguments, cwd=None):
        result = subprocess.run(
            [REAL_GIT, *arguments],
            cwd=cwd or self.repo,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        return result.stdout

    def write_tool(self, name, source):
        path = self.fake_bin / name
        path.write_text(f"#!{sys.executable}\n" + source, encoding="utf-8")
        path.chmod(0o755)
        return path

    def set_unity_scenario(self, version=None, editors=None, license=None):
        scenario = {
            "version": version or {"stdout": "1.4.0\n", "exit": 0},
            "editors": editors
            or {
                "stdout": editors_payload(
                    [editor_item("6000.3.6f1"), editor_item("2023.1.17f1c1", location="/Old.app")]
                )
                + "\n",
                "exit": 0,
            },
            "license": license or {"stdout": license_payload() + "\n", "exit": 0},
        }
        self.unity_scenario.write_text(json.dumps(scenario), encoding="utf-8")

    def write_project_version(self, version="6000.3.6f1"):
        project_file = self.repo / "Unity" / "ProjectSettings" / "ProjectVersion.txt"
        project_file.parent.mkdir(parents=True, exist_ok=True)
        project_file.write_text(f"m_EditorVersion: {version}\n", encoding="utf-8")
        return project_file

    def run_collector(self, *arguments, cwd=None, extra_environment=None):
        environment = self.environment.copy()
        if extra_environment:
            environment.update(extra_environment)
        return subprocess.run(
            [sys.executable, str(COLLECTOR), "--issue", "191", *arguments],
            cwd=cwd or self.repo,
            env=environment,
            capture_output=True,
            text=True,
            check=False,
        )

    def test_ready_report_includes_template_fields_commands_and_versions(self):
        self.git("config", "core.hooksPath", ".githooks")
        result = self.run_collector(
            "--expect-worktree",
            str(self.repo),
            "--expect-branch",
            "main",
            "--expect-head",
            self.head[:7],
        )

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("## 环境预检 — ", result.stdout)
        self.assertIn("— #191", result.stdout)
        self.assertIn("- 结论：READY", result.stdout)
        self.assertIn("- 记录时间（时区）：", result.stdout)
        self.assertIn("- 物理机 / OS / arch：", result.stdout)
        self.assertIn(f"- worktree（绝对路径）：`{self.repo.resolve()}`", result.stdout)
        self.assertIn("- branch / HEAD：`main` /", result.stdout)
        self.assertIn("- Gate A headAtApproval / 用户同意的 Gate B base：", result.stdout)
        self.assertIn("- planHash：", result.stdout)
        self.assertIn("- Git hooks（`git config --get core.hooksPath`）：.githooks", result.stdout)
        self.assertIn("| worktree / branch / HEAD 一致 |", result.stdout)
        self.assertIn("| 通过 |", result.stdout)
        for version in ("Python 3.11.test", "git version test", "gh version 9.9.9", "GNU bash, version test"):
            self.assertIn(version, result.stdout)
        for tool in ("python3", "git", "gh", "bash"):
            self.assertIn(f"{tool} --version", result.stdout)
            self.assertIn(str(self.fake_bin / tool), result.stdout)
        self.assertIn("git rev-parse --show-toplevel", result.stdout)
        self.assertIn("branch --show-current", result.stdout)
        self.assertIn("rev-parse HEAD", result.stdout)

    def test_missing_expectations_are_marked_not_compared(self):
        result = self.run_collector()

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("未比较：worktree、branch、HEAD", result.stdout)
        self.assertIn("未提供期望值（未比较）", result.stdout)
        self.assertIn("| worktree / branch / HEAD 一致 |", result.stdout)

    def test_expectation_mismatches_report_expected_actual_and_block(self):
        cases = [
            (("--expect-worktree", str(self.root)), "worktree", str(self.root)),
            (("--expect-branch", "not-main"), "branch", "not-main"),
            (("--expect-head", "0" * 40), "HEAD", "0" * 40),
        ]
        for arguments, field, expected in cases:
            with self.subTest(field=field):
                result = self.run_collector(*arguments)
                self.assertEqual(result.returncode, 1)
                self.assertIn("BLOCKED", result.stdout)
                self.assertIn(f"不匹配：{field}", result.stdout)
                self.assertIn(expected, result.stdout)
                self.assertIn(self.head, result.stdout)
                self.assertIn("main", result.stdout)

    def test_empty_or_relative_expect_worktree_is_rejected(self):
        for value in ("", "relative/path"):
            with self.subTest(value=value):
                result = self.run_collector("--expect-worktree", value)
                self.assertNotEqual(result.returncode, 0)
                self.assertNotIn("READY", result.stdout)
                self.assertIn("--expect-worktree", result.stderr)

    def test_unset_hooks_are_recorded_not_passed(self):
        result = self.run_collector()

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("- Git hooks（`git config --get core.hooksPath`）：未设置", result.stdout)
        self.assertIn("记录（未设置）", result.stdout)

    def test_missing_core_tool_blocks(self):
        (self.fake_bin / "bash").unlink()
        result = self.run_collector()

        self.assertEqual(result.returncode, 1)
        self.assertIn("基础工具 bash 不可用", result.stdout)
        self.assertIn("| 基础工具 `bash` |", result.stdout)
        self.assertIn("BLOCKED", result.stdout)

    def test_non_repository_blocks(self):
        result = self.run_collector(cwd=self.outside)

        self.assertEqual(result.returncode, 1)
        self.assertIn("无法确定 Git worktree", result.stdout)
        self.assertIn("BLOCKED（无法确定 Git worktree）", result.stdout)

    def test_optional_probes_run_only_when_selected(self):
        result = self.run_collector()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertFalse(self.dotnet_calls.exists())
        self.assertFalse(self.unity_calls.exists())
        self.assertIn("未选择", result.stdout)

        dotnet_result = self.run_collector("--probe-dotnet")
        self.assertEqual(dotnet_result.returncode, 0, dotnet_result.stderr)
        self.assertEqual(self.dotnet_calls.read_text(encoding="utf-8").strip(), "--version")
        self.assertFalse(self.unity_calls.exists())
        self.assertIn("8.0.test", dotnet_result.stdout)

    def test_dotnet_probe_missing_or_failing_blocks(self):
        dotnet = self.fake_bin / "dotnet"
        original = dotnet.read_text(encoding="utf-8")
        dotnet.unlink()
        missing = self.run_collector("--probe-dotnet")
        self.assertEqual(missing.returncode, 1)
        self.assertIn(".NET SDK 不可用", missing.stdout)
        self.assertIn("未找到工具", missing.stdout)

        dotnet.write_text(original, encoding="utf-8")
        dotnet.chmod(0o755)
        failing = self.run_collector("--probe-dotnet", extra_environment={"FAKE_DOTNET_EXIT": "3"})
        self.assertEqual(failing.returncode, 1)
        self.assertIn(".NET SDK 不可用", failing.stdout)
        self.assertIn("退出码 3", failing.stdout)

    def test_unity_probe_success_reports_editor_and_license_without_private_fields(self):
        self.write_project_version()
        result = self.run_collector("--probe-unity")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("Unity 项目版本（可选探测）", result.stdout)
        self.assertIn("m_EditorVersion → 6000.3.6f1", result.stdout)
        self.assertIn("/Applications/Unity/Unity.app", result.stdout)
        self.assertIn("success=true；active=true；license 条目 1", result.stdout)
        self.assertIn("Unity PackageCache（可选探测）", result.stdout)
        self.assertNotIn("SECRET-MACHINE-ID", result.stdout)
        self.assertNotIn("private@example.test", result.stdout)

    def test_unity_probe_blocks_when_project_version_or_cli_missing(self):
        missing_version = self.run_collector("--probe-unity")
        self.assertEqual(missing_version.returncode, 1)
        self.assertIn("Unity 项目版本不可读", missing_version.stdout)

        (self.fake_bin / "unity").unlink()
        self.write_project_version()
        missing_cli = self.run_collector("--probe-unity")
        self.assertEqual(missing_cli.returncode, 1)
        self.assertIn("Unity CLI 不可用", missing_cli.stdout)
        self.assertIn("Unity license 命令不可用", missing_cli.stdout)

    def test_unity_license_invalid_or_unknown_blocks(self):
        self.write_project_version()
        cases = [
            (license_payload(active=False), 0, 1, "active=false"),
            (license_payload(include_active=False), 0, 1, "active 缺失或类型错误"),
            (license_payload(success=False), 0, 1, "success 不为 true"),
            ("not json", 0, 1, "不是合法 JSON"),
            ("", 0, 1, "空输出"),
            ("banner\n{not json", 0, 1, "banner 前缀后的输出不是合法 JSON"),
            ("boom", 7, 1, "Unity license 命令不可用"),
        ]
        for payload, exit_code, expected_code, evidence in cases:
            with self.subTest(evidence=evidence):
                self.set_unity_scenario(license={"stdout": payload + "\n", "exit": exit_code})
                result = self.run_collector("--probe-unity")
                self.assertEqual(result.returncode, expected_code)
                self.assertIn("Unity license", result.stdout)
                self.assertIn(evidence, result.stdout)
                if exit_code:
                    self.assertIn("退出码 7", result.stdout)

    def test_unity_license_banner_prefix_is_tolerated(self):
        self.write_project_version()
        self.set_unity_scenario(
            license={"stdout": "[unity] banner\n" + license_payload() + "\n", "exit": 0}
        )

        result = self.run_collector("--probe-unity")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("检测到 banner 前缀", result.stdout)

    def test_unity_license_failure_does_not_echo_private_fields(self):
        self.write_project_version()
        self.set_unity_scenario(license={"stdout": license_payload(active=False) + "\n", "exit": 7})

        result = self.run_collector("--probe-unity")

        self.assertEqual(result.returncode, 1)
        self.assertIn("退出码 7", result.stdout)
        self.assertNotIn("SECRET-MACHINE-ID", result.stdout)
        self.assertNotIn("private@example.test", result.stdout)

    def test_unity_editor_json_variants(self):
        self.write_project_version()
        cases = [
            ("empty", editors_payload([]), 0, 1, "items 为空"),
            ("empty stdout", "", 0, 1, "空输出"),
            ("invalid", "not json", 0, 1, "不是合法 JSON"),
            ("banner valid", "[unity] Unity CLI banner\n" + editors_payload([editor_item("6000.3.6f1")]), 0, 0, "检测到 banner 前缀"),
            ("banner invalid", "Unity CLI banner\n{not json", 0, 1, "banner 前缀后的输出不是合法 JSON"),
            (
                "success false",
                json.dumps({"success": False, "data": {"items": [editor_item("6000.3.6f1")]}}),
                0,
                1,
                "success 不为 true",
            ),
            ("no match", editors_payload([editor_item("2023.1.17f1c1")]), 0, 1, "无匹配 Editor"),
            (
                "missing location",
                editors_payload([{"version": "6000.3.6f1", "installed": True}]),
                0,
                1,
                "匹配项缺少 location",
            ),
            (
                "multiple",
                editors_payload([editor_item("6000.3.6f1"), editor_item("6000.3.6f1", location="/Other.app")]),
                0,
                1,
                "多个匹配 Editor",
            ),
            ("nonzero", "boom", 7, 1, "退出码 7"),
        ]
        for name, payload, exit_code, expected_code, evidence in cases:
            with self.subTest(case=name):
                self.set_unity_scenario(
                    editors={"stdout": payload + "\n", "exit": exit_code}
                )
                result = self.run_collector("--probe-unity")
                self.assertEqual(result.returncode, expected_code, result.stderr)
                self.assertIn(evidence, result.stdout)
                if name == "success false":
                    self.assertIn("success=false", result.stdout)
                if exit_code:
                    self.assertIn("Unity Editor 列表不可用", result.stdout)

    def test_collector_is_read_only(self):
        self.git("config", "core.hooksPath", ".githooks")
        self.write_project_version()
        before = snapshot_tree(self.repo)

        result = self.run_collector(
            "--expect-worktree",
            str(self.repo),
            "--expect-branch",
            "main",
            "--expect-head",
            self.head,
            "--probe-dotnet",
            "--probe-unity",
        )

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(snapshot_tree(self.repo), before)
        self.assertEqual(self.gh_calls.read_text(encoding="utf-8").splitlines(), ["--version"])
        git_calls = self.git_calls.read_text(encoding="utf-8").splitlines()
        self.assertFalse(any("status" in line for line in git_calls))
        self.assertFalse(any("config core.hooksPath" in line for line in git_calls))
        self.assertTrue(any("config --get core.hooksPath" in line for line in git_calls))


if __name__ == "__main__":
    unittest.main()
