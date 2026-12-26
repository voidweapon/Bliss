import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
CHECKER = REPOSITORY_ROOT / "Tools" / "ProjectChecks" / "check_commit.py"


class CheckCommitTests(unittest.TestCase):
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
            capture_output=True,
            text=True,
            check=False,
        )

    def run_git(self, *arguments):
        result = subprocess.run(
            ["git", *arguments],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return result

    def test_clean_modified_file_passes(self):
        patch = (
            "diff --git a/src/App.cs b/src/App.cs\n"
            "index 1111111..2222222 100644\n"
            "--- a/src/App.cs\n"
            "+++ b/src/App.cs\n"
            "@@ -1 +1,2 @@\n"
            " class App {}\n"
            "+class More {}\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_trailing_whitespace_fails(self):
        patch = (
            "diff --git a/src/App.cs b/src/App.cs\n"
            "index 1111111..2222222 100644\n"
            "--- a/src/App.cs\n"
            "+++ b/src/App.cs\n"
            "@@ -1 +1,2 @@\n"
            " class App {}\n"
            "+int value;   \n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 1)
        self.assertIn("trailing whitespace", result.stdout)

    def test_unity_asset_meta_trailing_whitespace_passes(self):
        patch = (
            "diff --git a/Unity/Assets/Foo.cs.meta b/Unity/Assets/Foo.cs.meta\n"
            "index 1111111..2222222 100644\n"
            "--- a/Unity/Assets/Foo.cs.meta\n"
            "+++ b/Unity/Assets/Foo.cs.meta\n"
            "@@ -1 +1,2 @@\n"
            " fileFormatVersion: 2\n"
            "+  assetBundleName: \n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_non_asset_meta_trailing_whitespace_still_fails(self):
        patch = (
            "diff --git a/docs/Foo.meta b/docs/Foo.meta\n"
            "index 1111111..2222222 100644\n"
            "--- a/docs/Foo.meta\n"
            "+++ b/docs/Foo.meta\n"
            "@@ -1 +1,2 @@\n"
            " fileFormatVersion: 2\n"
            "+  assetBundleName: \n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 1)
        self.assertIn("trailing whitespace", result.stdout)

    def test_unity_package_meta_trailing_whitespace_passes(self):
        patch = (
            "diff --git a/Unity/Packages/Pkg/Editor/Foo.cs.meta b/Unity/Packages/Pkg/Editor/Foo.cs.meta\n"
            "index 1111111..2222222 100644\n"
            "--- a/Unity/Packages/Pkg/Editor/Foo.cs.meta\n"
            "+++ b/Unity/Packages/Pkg/Editor/Foo.cs.meta\n"
            "@@ -1 +1,2 @@\n"
            " fileFormatVersion: 2\n"
            "+  assetBundleName: \n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_conflict_marker_fails(self):
        patch = (
            "diff --git a/src/App.cs b/src/App.cs\n"
            "index 1111111..2222222 100644\n"
            "--- a/src/App.cs\n"
            "+++ b/src/App.cs\n"
            "@@ -1 +1,2 @@\n"
            " class App {}\n"
            "+<<<<<<< HEAD\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 1)

    def test_deleted_meta_without_asset_fails(self):
        patch = (
            "diff --git a/Unity/Assets/Foo.cs.meta b/Unity/Assets/Foo.cs.meta\n"
            "deleted file mode 100644\n"
            "index 1111111..0000000\n"
            "--- a/Unity/Assets/Foo.cs.meta\n"
            "+++ /dev/null\n"
            "@@ -1 +0,0 @@\n"
            "-fileFormatVersion: 2\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 1)
        self.assertIn("meta deleted but asset remains", result.stdout)

    def test_deleted_asset_and_meta_passes(self):
        patch = (
            "diff --git a/Unity/Assets/Foo.cs b/Unity/Assets/Foo.cs\n"
            "deleted file mode 100644\n"
            "index 1111111..0000000\n"
            "--- a/Unity/Assets/Foo.cs\n"
            "+++ /dev/null\n"
            "@@ -1 +0,0 @@\n"
            "-class Foo {}\n"
            "diff --git a/Unity/Assets/Foo.cs.meta b/Unity/Assets/Foo.cs.meta\n"
            "deleted file mode 100644\n"
            "index 1111111..0000000\n"
            "--- a/Unity/Assets/Foo.cs.meta\n"
            "+++ /dev/null\n"
            "@@ -1 +0,0 @@\n"
            "-fileFormatVersion: 2\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_added_asset_without_meta_warns(self):
        patch = (
            "diff --git a/Unity/Assets/Bar.cs b/Unity/Assets/Bar.cs\n"
            "new file mode 100644\n"
            "index 0000000..1111111\n"
            "--- /dev/null\n"
            "+++ b/Unity/Assets/Bar.cs\n"
            "@@ -0,0 +1 @@\n"
            "+class Bar {}\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0)
        self.assertIn("new file has no .meta", result.stdout)
        strict = self.run_check(patch, "--strict")
        self.assertEqual(strict.returncode, 1)

    def test_added_asset_with_meta_passes(self):
        patch = (
            "diff --git a/Unity/Assets/Bar.cs b/Unity/Assets/Bar.cs\n"
            "new file mode 100644\n"
            "index 0000000..1111111\n"
            "--- /dev/null\n"
            "+++ b/Unity/Assets/Bar.cs\n"
            "@@ -0,0 +1 @@\n"
            "+class Bar {}\n"
            "diff --git a/Unity/Assets/Bar.cs.meta b/Unity/Assets/Bar.cs.meta\n"
            "new file mode 100644\n"
            "index 0000000..1111111\n"
            "--- /dev/null\n"
            "+++ b/Unity/Assets/Bar.cs.meta\n"
            "@@ -0,0 +1 @@\n"
            "+fileFormatVersion: 2\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertNotIn("WARN", result.stdout)

    def test_asset_rename_without_meta_warns(self):
        patch = (
            "diff --git a/Unity/Assets/Old.cs b/Unity/Assets/New.cs\n"
            "similarity index 100%\n"
            "rename from Unity/Assets/Old.cs\n"
            "rename to Unity/Assets/New.cs\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 0)
        self.assertIn("asset renamed without renaming its .meta", result.stdout)

    def test_rename_crossing_meta_boundary_fails(self):
        patch = (
            "diff --git a/Unity/Assets/Foo.cs b/Unity/Assets/Foo.cs.meta\n"
            "similarity index 100%\n"
            "rename from Unity/Assets/Foo.cs\n"
            "rename to Unity/Assets/Foo.cs.meta\n"
        )
        result = self.run_check(patch)
        self.assertEqual(result.returncode, 1)

    def test_staged_orphan_meta_deletion_passes(self):
        self.run_git("init", "-q")
        meta = self.root / "Unity" / "Assets" / "Orphan.meta"
        meta.parent.mkdir(parents=True, exist_ok=True)
        meta.write_text("fileFormatVersion: 2\n", encoding="utf-8")
        self.run_git("add", "Unity/Assets/Orphan.meta")
        self.run_git("-c", "user.name=test", "-c", "user.email=test@example.com",
                     "commit", "-q", "-m", "add orphan meta")
        meta.unlink()
        self.run_git("add", "-A")
        result = subprocess.run(
            [sys.executable, str(CHECKER), "--staged"],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_staged_meta_deletion_with_existing_asset_fails(self):
        self.run_git("init", "-q")
        asset = self.root / "Unity" / "Assets" / "Foo.cs"
        asset.parent.mkdir(parents=True, exist_ok=True)
        asset.write_text("class Foo {}\n", encoding="utf-8")
        meta = self.root / "Unity" / "Assets" / "Foo.cs.meta"
        meta.write_text("fileFormatVersion: 2\n", encoding="utf-8")
        self.run_git("add", "-A")
        self.run_git("-c", "user.name=test", "-c", "user.email=test@example.com",
                     "commit", "-q", "-m", "add asset")
        meta.unlink()
        self.run_git("add", "-A")
        result = subprocess.run(
            [sys.executable, str(CHECKER), "--staged"],
            cwd=self.root,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("meta deleted but asset remains", result.stdout)

    def test_json_output(self):
        patch = (
            "diff --git a/src/App.cs b/src/App.cs\n"
            "index 1111111..2222222 100644\n"
            "--- a/src/App.cs\n"
            "+++ b/src/App.cs\n"
            "@@ -1 +1,2 @@\n"
            " class App {}\n"
            "+int value;   \n"
        )
        result = self.run_check(patch, "--json")
        payload = json.loads(result.stdout)
        self.assertEqual(payload[0]["message"], "trailing whitespace")


if __name__ == "__main__":
    unittest.main()
