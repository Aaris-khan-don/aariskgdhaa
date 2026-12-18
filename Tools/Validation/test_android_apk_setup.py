"""Regression tests for Android provisioning on a minimal Linux Codespace."""
from pathlib import Path
import os
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = (ROOT / "Tools/Codespaces/android_apk.sh").read_text()
HOST = SCRIPT[SCRIPT.index("check_host_tools() {"):SCRIPT.index("find_android_editor() {")]


class SetupTests(unittest.TestCase):
    def test_reports_all_missing_tools_without_install_in_preflight(self):
        with tempfile.TemporaryDirectory() as temp:
            result = subprocess.run(["/bin/bash", "-c", HOST + "\ncheck_host_tools preflight"],
                                    env={"PATH": temp}, capture_output=True, text=True)
            self.assertEqual(result.returncode, 15)
            for tool in ("xvfb-run", "Xvfb", "xauth", "git-lfs", "unzip", "glxinfo"):
                self.assertIn("APK_MISSING_HOST_TOOL=" + tool + "\n", result.stdout)

    def test_setup_rechecks_executables_after_install(self):
        # Test the package selection and failure path without running apt on CI.
        with tempfile.TemporaryDirectory() as temp:
            script = HOST + r"""
timeout() {
    printf 'INSTALL_CALL %s\n' "$*" >&3
    return 0
}
check_host_tools setup
"""
            run = subprocess.run(["/bin/bash", "-c", "set -eu\nexec 3>&1\n" + script],
                                 env={"BASE": temp, "PATH": temp}, capture_output=True, text=True)
            self.assertEqual(run.returncode, 15, run.stderr)
            install = [s for s in run.stdout.splitlines() if " install -y " in s]
            self.assertEqual(len(install), 1)
            self.assertEqual(install[0].split().count("xvfb"), 1)
            self.assertIn("xauth", install[0].split())
            self.assertNotIn("APK_HOST_TOOLS_PRESENT", run.stdout)

    def test_restrict_only_owned_nonshared_git_directory(self):
        with tempfile.TemporaryDirectory() as temp:
            repo = Path(temp) / "project"
            subprocess.run(["git", "init", "-q", repo], check=True)
            git = repo / ".git"
            original = (git / "HEAD").read_bytes()
            run = ["bash", "-ec", HOST + "\nprepare_signing_parent"]
            env = dict(os.environ, SOURCE=str(repo), git_dir=str(git))
            git.chmod(0o775)
            subprocess.run(run, env=env, check=True)
            self.assertEqual(git.stat().st_mode & 0o777, 0o755)
            self.assertEqual((git / "HEAD").read_bytes(), original)
            git.chmod(0o775)
            subprocess.run(["git", "-C", repo, "config", "core.sharedRepository", "group"], check=True)
            self.assertEqual(subprocess.run(run, env=env).returncode, 28)
            self.assertEqual(git.stat().st_mode & 0o777, 0o775)

    def test_setup_finishes_before_snapshot_and_build(self):
        setup_done = SCRIPT.index('if test "$MODE" = setup; then exit 0; fi')
        for check in ('check_host_tools "$MODE"', 'check_display\n', 'APK_TEST_SIGNING_CERTIFICATE_PINNED',
                      'APK_JDK17_NDK_R27C_SDK33_SDK35_BUILD_TOOLS36_VERIFIED'):
            self.assertLess(SCRIPT.index(check), setup_done)
        self.assertLess(setup_done, SCRIPT.index("git clone --quiet"))
        self.assertLess(setup_done, SCRIPT.index("APK_NATIVE_UNITY_BUILD_STARTED"))


if __name__ == "__main__":
    unittest.main()
