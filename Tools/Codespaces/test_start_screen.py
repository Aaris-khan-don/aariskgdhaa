#!/usr/bin/env python3
"""Run the full startup hook offline; GUI failure cannot skip saved-agent recovery."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]


class StartupRecoveryTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="aaris-start-screen-", dir="/tmp")
        self.root = Path(self.temporary.name)
        self.start = self.root / ".devcontainer/start_screen.sh"
        self.recovery = self.root / "Tools/Turbo/ensure_agent.sh"
        self.bin = self.root / "bin"
        self.events = self.root / "events"
        for directory in (self.start.parent, self.recovery.parent, self.bin):
            directory.mkdir(parents=True)
        # Isolate only the fixed temporary log destination so running this
        # test on a Codespace cannot truncate its live desktop logs.
        source = (ROOT / ".devcontainer/start_screen.sh").read_text()
        self.start.write_text(source.replace("/tmp/aaris-codespaces", str(self.root / "logs")))
        self.recovery.write_text(
            '#!/usr/bin/env bash\n'
            'printf "RECOVERY\\n" >> "$AARIS_TEST_EVENTS"\n'
            'printf "%s\\n" "${AARIS_TEST_RECOVERY_MARKER:-TURBO_AGENT_ALREADY_RUNNING}"\n'
            'exit "${AARIS_TEST_RECOVERY_RC:-0}"\n'
        )
        self.stub("xdpyinfo", 'printf "GUI\\n" >> "$AARIS_TEST_EVENTS"\nexit "${AARIS_TEST_GUI_RC:-0}"\n')
        self.stub("pgrep", "exit 0\n")
        self.stub("Xvfb", "exit 0\n")
        self.stub("sleep", "exit 0\n")
        self.environment = {key: value for key, value in os.environ.items()
                            if not key.startswith(("AARIS_", "BASH_FUNC_"))
                            and key not in ("BASH_ENV", "ENV", "CDPATH")}
        self.environment.update(PATH=str(self.bin) + os.pathsep + os.environ.get("PATH", "/usr/bin:/bin"),
                                AARIS_TEST_EVENTS=str(self.events), AARIS_SKIP_EYE_AUTO_INSTALL="1")

    def tearDown(self):
        self.temporary.cleanup()

    def stub(self, name, script):
        path = self.bin / name
        path.write_text("#!/usr/bin/env bash\n" + script)
        path.chmod(0o700)

    def run_start(self, **environment):
        return subprocess.run(["bash", str(self.start)], cwd=self.root,
                              env={**self.environment, **environment},
                              text=True, capture_output=True, timeout=10)

    def test_saved_agent_recovery_runs_before_a_failed_display(self):
        result = self.run_start(AARIS_TEST_GUI_RC="1")
        self.assertEqual(result.returncode, 3, result.stdout + result.stderr)
        self.assertEqual(self.events.read_text().splitlines()[0], "RECOVERY")
        self.assertIn("TURBO_AGENT_ALREADY_RUNNING", result.stdout)
        self.assertIn("DISPLAY_ERROR", result.stdout)

    def test_recovery_failure_does_not_fail_desktop_startup(self):
        result = self.run_start(AARIS_TEST_RECOVERY_RC="75")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("AARIS_TURBO_AGENT_RESUME_DEFERRED", result.stdout)
        self.assertIn("DISPLAY_READY", result.stdout)
        self.assertEqual(self.events.read_text().splitlines()[0], "RECOVERY")

    def test_missing_or_redirected_recovery_is_not_executed(self):
        self.recovery.unlink()
        for redirected in (False, True):
            with self.subTest(redirected=redirected):
                if redirected:
                    target = self.root / "redirected.sh"
                    target.write_text('printf "UNEXPECTED_RECOVERY\\n"\n')
                    self.recovery.symlink_to(target)
                result = self.run_start()
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertIn("AARIS_TURBO_AGENT_RECOVERY_UNAVAILABLE", result.stdout)
                self.assertNotIn("UNEXPECTED_RECOVERY", result.stdout)
                self.assertIn("DISPLAY_READY", result.stdout)

    def test_fresh_session_is_not_reported_as_a_connected_terminal(self):
        result = self.run_start(AARIS_TEST_RECOVERY_MARKER="TURBO_NO_VALID_SAVED_SESSION")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("TURBO_NO_VALID_SAVED_SESSION", result.stdout)
        self.assertNotIn("TURBO_AGENT_AUTO_RESUMED", result.stdout)
        self.assertNotIn("AGENT_READY", result.stdout)


if __name__ == "__main__":
    unittest.main()
