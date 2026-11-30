#!/usr/bin/env python3
"""Saved-session rejection diagnostics never expose private values."""
import contextlib
import hashlib
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import resume_agent as subject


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


if __name__ == "__main__":
    unittest.main()
