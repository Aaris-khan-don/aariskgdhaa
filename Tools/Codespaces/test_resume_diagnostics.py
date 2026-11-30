#!/usr/bin/env python3
"""Saved-session rejection diagnostics never expose private values."""
import contextlib
import hashlib
import io
import os
from pathlib import Path
import stat
import tempfile
import unittest
from unittest.mock import patch

import resume_agent as subject
import test_power_control as fixtures


@contextlib.contextmanager
def saved_session():
    """Reuse the isolated, fully mocked session without executing an agent."""
    case = fixtures.TestSavedAgentResume("test_valid_resume_holds_install_and_request_locks")
    case.setUp()
    try:
        yield case, case.project / "Tools/Turbo/ensure_agent.sh"
    finally:
        case.doCleanups()


class TestResumeDiagnostics(unittest.TestCase):
    def test_hash_anchor_and_private_file_keep_permission_guards(self):
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "private-name-not-for-output"
            path.write_bytes(b"reviewed source\n")
            digest = hashlib.sha256(path.read_bytes()).hexdigest()
            path.chmod(0o644)
            self.assertEqual(subject.verified_source(path, digest, private=False), b"reviewed source\n")
            path.chmod(0o664)
            self.assertEqual(subject.verified_source(path, digest, private=False), b"reviewed source\n")
            path.chmod(0o666)
            with self.assertRaises(subject.ResumeRefusal) as caught:
                subject.verified_source(path, digest, private=False)
            self.assertEqual(caught.exception.code, "AGENT_SESSION_UNSAFE_STARTUP_SOURCE_PERMISSIONS")
            path.chmod(0o660)
            with self.assertRaises(subject.ResumeRefusal) as caught:
                subject.read_file(path)
            self.assertEqual(caught.exception.code, "AGENT_SESSION_UNSAFE_SESSION_FILE_PERMISSIONS")
            path.chmod(0o600)
            with self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_SOURCE_MISMATCH"):
                subject.verified_source(path, "0" * 64)

    def test_public_output_is_one_fixed_marker(self):
        code = "AGENT_SESSION_UNSAFE_STARTUP_SOURCE_PERMISSIONS"
        output = io.StringIO()
        with patch.object(subject, "resume", side_effect=subject.ResumeRefusal(code)), \
                contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            self.assertEqual(subject.main({}), 1)
        self.assertEqual(output.getvalue(), "AARIS_POWER_" + code + "\n")
        self.assertNotIn("private-name", output.getvalue())

    def test_unrecognized_context_or_reason_is_not_echoed(self):
        self.assertEqual(subject.unsafe("private-token", "PERMISSIONS").code, "AGENT_UNCONFIRMED")
        self.assertEqual(subject.unsafe("SESSION_FILE", "private-token").code, "AGENT_UNCONFIRMED")

    def test_verified_public_mode_is_corrected_after_checks_without_private_changes(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            before = case.snapshot()
            original = anchor.read_bytes()
            inode = anchor.stat().st_ino
            observed_modes = []
            case.callback = lambda: observed_modes.append(stat.S_IMODE(anchor.stat().st_mode))
            self.assertEqual(case.invoke(), "AGENT_PROCESS_STARTED")
            after = case.snapshot()
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o664)
            self.assertEqual(anchor.stat().st_ino, inode)
            self.assertEqual(anchor.read_bytes(), original)
            self.assertEqual(hashlib.sha256(original).hexdigest(), case.request["ensure_sha256"])
            self.assertEqual(observed_modes[:3], [0o666] * 3)  # All backend checks precede chmod.
            self.assertEqual(observed_modes[-1], 0o664)  # The mocked launch comes afterward.
            before.pop(str(anchor))
            after.pop(str(anchor))
            self.assertEqual(before, after)

    def test_already_running_can_secure_the_same_public_anchor(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            case.identity = {"pid": 12, "argv": ["python3", str(case.current / "agent.py")]}
            self.assertEqual(case.invoke(), "AGENT_ALREADY_RUNNING")
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o664)
            self.assertFalse(case.launches)

    def test_rejected_preconditions_leave_public_mode_unchanged(self):
        for failure in ("hash", "expired", "pending", "paused", "private_permissions"):
            with self.subTest(failure=failure), saved_session() as (case, anchor):
                anchor.chmod(0o666)
                if failure == "hash":
                    case.request["ensure_sha256"] = "0" * 64
                    code = "AGENT_SOURCE_MISMATCH"
                elif failure == "expired":
                    case.write(case.current / "expires_at", "1699999999\n")
                    code = "AGENT_SESSION_EXPIRED"
                elif failure == "pending":
                    case.journal["state"] = "PREPARED"
                    case.save_journal()
                    code = "AGENT_RECONCILIATION_REQUIRED"
                elif failure == "paused":
                    case.control["paused"] = True
                    code = "AGENT_BUSY"
                else:
                    (case.current / "token").chmod(0o660)
                    code = "AGENT_SESSION_UNSAFE_SESSION_FILE_PERMISSIONS"
                case.refuses_without_writes(code)
                self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o666)

    def test_intervening_mode_change_preserves_fresh_other_bits(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            changed = []
            def change():
                if not changed:
                    anchor.chmod(0o777)
                    changed.append(True)
            case.callback = change
            self.assertEqual(case.invoke(), "AGENT_PROCESS_STARTED")
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o775)

    def test_existing_safe_mode_does_not_get_chmodded(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o664)
            with patch.object(subject.os, "fchmod", side_effect=AssertionError("unexpected chmod")):
                self.assertEqual(case.invoke(), "AGENT_PROCESS_STARTED")

    def test_replacement_inode_is_never_modified(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            previous = anchor.with_name("retained-original")
            original = anchor.read_bytes()
            changed = []
            def replace():
                if not changed:
                    anchor.rename(previous)
                    anchor.write_bytes(original)
                    anchor.chmod(0o666)
                    changed.append(True)
            case.callback = replace
            with self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_STARTUP_SOURCE_CHANGED"):
                case.invoke()
            self.assertEqual(stat.S_IMODE(previous.stat().st_mode), 0o666)
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o666)
            self.assertEqual(previous.read_bytes(), original)
            self.assertEqual(anchor.read_bytes(), original)
            self.assertNotEqual(previous.stat().st_ino, anchor.stat().st_ino)
            self.assertFalse(case.launches)

    def test_parent_directory_redirection_cannot_modify_replacement(self):
        for redirect in ("symlink", "directory"):
            with self.subTest(redirect=redirect), saved_session() as (case, anchor):
                anchor.chmod(0o666)
                parent = anchor.parent
                retired = parent.with_name("retained-Turbo")
                outside = Path(case.temp.name) / "outside"
                original = anchor.read_bytes()
                changed = []
                def replace():
                    if not changed:
                        parent.rename(retired)
                        if redirect == "symlink":
                            outside.mkdir()
                            parent.symlink_to(outside, target_is_directory=True)
                        else:
                            parent.mkdir()
                        anchor.write_bytes(original)
                        anchor.chmod(0o666)
                        changed.append(True)
                case.callback = replace
                with self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_STARTUP_SOURCE_CHANGED"):
                    case.invoke()
                self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o666)
                self.assertEqual(stat.S_IMODE((retired / anchor.name).stat().st_mode), 0o666)
                self.assertEqual(anchor.read_bytes(), original)
                self.assertFalse(case.launches)

    def test_initial_parent_symlink_and_hardlink_repair_are_refused(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            alias = anchor.with_name("other-alias")
            os.link(anchor, alias)
            case.refuses_without_writes("AGENT_STARTUP_REPAIR_REVIEW_REQUIRED")
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            parent = anchor.parent
            retired = parent.with_name("outside-Turbo")
            parent.rename(retired)
            parent.symlink_to(retired, target_is_directory=True)
            case.refuses_without_writes("AGENT_SESSION_UNSAFE_STARTUP_SOURCE_SYMLINK_OR_TYPE")

    def test_content_change_after_backend_reads_refuses_without_chmod(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            changed = []
            def edit():
                if not changed:
                    anchor.write_bytes(b"unreviewed replacement content\n")
                    changed.append(True)
            case.callback = edit
            with self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_SOURCE_MISMATCH"):
                case.invoke()
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o666)
            self.assertFalse(case.launches)

    def test_replacement_during_fchmod_leaves_replacement_untouched_and_reports_pending(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            previous = anchor.with_name("retained-original")
            original = anchor.read_bytes()
            fchmod = os.fchmod
            def replace_then_chmod(descriptor, mode):
                anchor.rename(previous)
                anchor.write_bytes(original)
                anchor.chmod(0o666)
                fchmod(descriptor, mode)
            with patch.object(subject.os, "fchmod", side_effect=replace_then_chmod), \
                    self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_RESUME_OUTCOME_PENDING"):
                case.invoke()
            self.assertEqual(stat.S_IMODE(previous.stat().st_mode), 0o664)
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o666)
            self.assertEqual(anchor.read_bytes(), original)
            self.assertFalse(case.launches)

    def test_hardlink_added_after_capture_prevents_repair(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            alias = anchor.with_name("late-alias")
            linked = []
            def link():
                if not linked:
                    os.link(anchor, alias)
                    linked.append(True)
            case.callback = link
            with self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_STARTUP_REPAIR_REVIEW_REQUIRED"):
                case.invoke()
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o666)
            self.assertEqual(stat.S_IMODE(alias.stat().st_mode), 0o666)
            self.assertFalse(case.launches)

    def test_unknown_launch_after_mode_write_reports_pending(self):
        with saved_session() as (case, anchor):
            anchor.chmod(0o666)
            def unknown(*_args):
                raise OSError("private launch diagnostic")
            case.installer.launch_agent = unknown
            with self.assertRaisesRegex(subject.ResumeRefusal, "AGENT_RESUME_OUTCOME_PENDING"):
                case.invoke()
            self.assertEqual(stat.S_IMODE(anchor.stat().st_mode), 0o664)


if __name__ == "__main__":
    unittest.main()
