#!/usr/bin/env python3
"""Exercise the fixed startup inspection against real, disposable Git repos."""
import hashlib
import importlib.util
import os
from pathlib import Path
import shlex
import stat
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parent
SPEC = importlib.util.spec_from_file_location("startup_probe", ROOT / "startup_probe.py")
probe = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(probe)
FILES = (".devcontainer/minimal-ubuntu/devcontainer.json", "Tools/Turbo/ensure_agent.sh")


class StartupProbeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="aaris-startup-probe-", dir="/tmp")
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.root = self.base / "Unity-Game-Aris"
        self.root.mkdir()
        self.git("init", "-q")
        self.sentinel = self.base / "unexpected-hook-execution"
        contents = {
            FILES[0]: b'{"postStartCommand":"bash Tools/Turbo/ensure_agent.sh"}\n',
            FILES[1]: ("#!/bin/sh\nprintf executed > " + shlex.quote(str(self.sentinel)) + "\n").encode(),
            "game-source.txt": b"original project source\n",
        }
        for filename, content in contents.items():
            path = self.root / filename
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
        self.git("add", "--", *contents)
        self.git("commit", "-q", "-m", "fixture creation")
        self.head = self.git("rev-parse", "HEAD").strip()

    def git(self, *args):
        result = subprocess.run(["git", "-c", "user.name=Startup probe fixture",
            "-c", "user.email=startup-probe@example.invalid", "-c", "commit.gpgSign=false",
            "-c", "core.hooksPath=/dev/null", *args], cwd=self.root,
            text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True)
        return result.stdout

    def snapshot(self):
        """Capture bytes and write timestamps, including Git index/config/refs."""
        result = {}
        for path in sorted(self.root.rglob("*")):
            info = path.lstat()
            key = str(path.relative_to(self.root))
            data = os.readlink(path) if stat.S_ISLNK(info.st_mode) else path.read_bytes() if path.is_file() else None
            result[key] = (info.st_mode, info.st_size, info.st_mtime_ns, data)
        return result

    def test_actual_full_head_and_exact_regular_file_hashes_are_reported(self):
        result = probe.inspect_checkout(self.root)
        self.assertEqual(result["version"], 1)
        self.assertEqual(result["root"], str(self.root))
        self.assertEqual(result["head"], self.head)
        self.assertEqual(set(result["files"]), set(FILES))
        for filename in FILES:
            content = (self.root / filename).read_bytes()
            self.assertEqual(result["files"][filename],
                {"sha256": hashlib.sha256(content).hexdigest(), "size": len(content)})

    def test_dirty_project_and_index_are_preserved_and_no_hooks_are_executed(self):
        (self.root / "game-source.txt").write_bytes(b"private unfinished project edit\n")
        (self.root / "untracked-user-file.txt").write_bytes(b"private untracked work\n")
        hooks = self.base / "hooks"
        hooks.mkdir()
        hook = hooks / "post-checkout"
        hook.write_text("#!/bin/sh\nprintf hook > " + shlex.quote(str(self.sentinel)) + "\n")
        hook.chmod(0o700)
        self.git("config", "core.hooksPath", str(hooks))
        self.git("config", "core.fsmonitor", str(hook))
        before = self.snapshot()
        result = probe.inspect_checkout(self.root)
        self.assertEqual(result["head"], self.head)
        self.assertEqual(self.snapshot(), before)
        self.assertFalse(self.sentinel.exists())

    def test_detached_checkout_reports_actual_commit_without_branch_alias(self):
        (self.root / "game-source.txt").write_bytes(b"second canonical fixture commit\n")
        self.git("add", "--", "game-source.txt")
        self.git("commit", "-q", "-m", "second fixture commit")
        newer = self.git("rev-parse", "HEAD").strip()
        self.git("checkout", "--quiet", "--detach", self.head)
        before = self.snapshot()
        result = probe.inspect_checkout(self.root)
        self.assertEqual(result["head"], self.head)
        self.assertNotEqual(result["head"], newer)
        self.assertEqual(self.snapshot(), before)
        self.assertFalse(self.sentinel.exists())

    def test_changed_startup_content_is_reported_without_repair(self):
        path = self.root / FILES[1]
        changed = path.read_bytes() + b"# local startup edit\n"
        path.write_bytes(changed)
        before = self.snapshot()
        result = probe.inspect_checkout(self.root)
        self.assertEqual(result["files"][FILES[1]]["sha256"], hashlib.sha256(changed).hexdigest())
        self.assertEqual(self.snapshot(), before)
        self.assertFalse(self.sentinel.exists())

    def test_symlinked_startup_file_is_refused_without_following_it(self):
        path = self.root / FILES[1]
        outside = self.base / "outside-startup.sh"
        path.rename(outside)
        path.symlink_to(outside)
        before = self.snapshot()
        with self.assertRaises(probe.ProbeFailure):
            probe.inspect_checkout(self.root)
        self.assertEqual(self.snapshot(), before)
        self.assertFalse(self.sentinel.exists())

    def test_symlinked_startup_parent_is_refused(self):
        parent = self.root / ".devcontainer" / "minimal-ubuntu"
        outside = self.base / "outside-devcontainer"
        parent.rename(outside)
        parent.symlink_to(outside, target_is_directory=True)
        with self.assertRaises(probe.ProbeFailure):
            probe.inspect_checkout(self.root)
        self.assertFalse(self.sentinel.exists())

    def test_symlinked_root_or_ancestor_is_refused(self):
        link = self.base / "checkout-link"
        link.symlink_to(self.root, target_is_directory=True)
        ancestor = self.base / "ancestor-link"
        ancestor.symlink_to(self.base, target_is_directory=True)
        for root in (link, ancestor / self.root.name):
            with self.subTest(root=root), self.assertRaises(probe.ProbeFailure):
                probe.inspect_checkout(root)

    def test_missing_startup_file_is_refused_without_creating_it(self):
        path = self.root / FILES[0]
        path.unlink()
        before = self.snapshot()
        with self.assertRaises(probe.ProbeFailure):
            probe.inspect_checkout(self.root)
        self.assertEqual(self.snapshot(), before)
        self.assertFalse(path.exists())


if __name__ == "__main__":
    unittest.main()
