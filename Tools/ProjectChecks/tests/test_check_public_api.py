import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CHECKER = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "check_public_api.py"

CORE = "Unity/Assets/Scripts/Core/World/RootManager.cs"
MODEL = "Unity/Assets/Scripts/Model/Thing.cs"


def delete_patch(path, line, start=10):
    return (
        f"diff --git a/{path} b/{path}\n"
        "index 1111111..2222222 100644\n"
        f"--- a/{path}\n"
        f"+++ b/{path}\n"
        f"@@ -{start},1 +{start},0 @@\n"
        f"-{line}\n"
    )


def change_patch(path, old, new, start=10):
    return (
        f"diff --git a/{path} b/{path}\n"
        "index 1111111..2222222 100644\n"
        f"--- a/{path}\n"
        f"+++ b/{path}\n"
        f"@@ -{start},1 +{start},1 @@\n"
        f"-{old}\n"
        f"+{new}\n"
    )


def add_patch(path, line, start=11):
    return (
        f"diff --git a/{path} b/{path}\n"
        "index 1111111..2222222 100644\n"
        f"--- a/{path}\n"
        f"+++ b/{path}\n"
        f"@@ -{start},0 +{start},1 @@\n"
        f"+{line}\n"
    )


class CheckPublicApiTests(unittest.TestCase):
    def setUp(self):
        self.temporary_directory = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary_directory.name)

    def tearDown(self):
        self.temporary_directory.cleanup()

    def run_check(self, patch, *arguments):
        path = self.root / "change.patch"
        path.write_text(patch, encoding="utf-8")
        return subprocess.run(
            [sys.executable, str(CHECKER), "--diff", str(path), *arguments],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )

    def test_core_removal_fails(self):
        result = self.run_check(delete_patch(CORE, "        public void Removed() {}"))
        self.assertEqual(result.returncode, 1)
        self.assertIn("removed public API", result.stdout)
        self.assertIn("ERROR", result.stdout)

    def test_model_removal_warns(self):
        result = self.run_check(delete_patch(MODEL, "        public void Removed() {}"))
        self.assertEqual(result.returncode, 0)
        self.assertIn("WARN", result.stdout)
        strict = self.run_check(delete_patch(MODEL, "        public void Removed() {}"), "--strict")
        self.assertEqual(strict.returncode, 1)

    def test_move_is_ignored(self):
        patch = delete_patch(CORE, "        public void Moved() {}") + add_patch(CORE, "        public void Moved() {}")
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0)
        self.assertIn("0 breaking change(s)", result.stdout)

    def test_signature_change_fails(self):
        patch = change_patch(CORE, "        public void Foo(int value)", "        public void Foo(string value)")
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 1)
        self.assertIn("changed public signature", result.stdout)

    def test_added_overload_passes(self):
        result = self.run_check(add_patch(CORE, "        public void Foo(string value)"))
        self.assertEqual(result.returncode, 0)

    def test_override_removal_is_ignored(self):
        result = self.run_check(delete_patch(CORE, "        public override string ToString() => \"x\";"))
        self.assertEqual(result.returncode, 0)

    def test_generated_path_is_ignored(self):
        result = self.run_check(delete_patch("Unity/Assets/Scripts/Core/obj/Generated.g.cs", "        public void Removed() {}"))
        self.assertEqual(result.returncode, 0)

    def test_allowlist_entry_allows_removal(self):
        allowlist = self.root / "allow.txt"
        allowlist.write_text("Removed | #69 | 2099-01-01\n", encoding="utf-8")
        result = self.run_check(delete_patch(CORE, "        public void Removed() {}"), "--allowlist", str(allowlist))
        self.assertEqual(result.returncode, 0, result.stdout)

    def test_expired_allowlist_entry_fails(self):
        allowlist = self.root / "allow.txt"
        allowlist.write_text("Removed | #69 | 2000-01-01\n", encoding="utf-8")
        result = self.run_check(delete_patch(CORE, "        public void Removed() {}"), "--allowlist", str(allowlist))
        self.assertEqual(result.returncode, 1)
        self.assertIn("expired", result.stdout)

    def test_warn_only_exits_zero(self):
        result = self.run_check(delete_patch(CORE, "        public void Removed() {}"), "--warn-only")
        self.assertEqual(result.returncode, 0)

    def test_json_output(self):
        result = self.run_check(delete_patch(CORE, "        public void Removed() {}"), "--json")
        payload = json.loads(result.stdout)
        self.assertEqual(payload[0]["level"], "error")
        self.assertIn("removed public API", payload[0]["message"])


if __name__ == "__main__":
    unittest.main()
