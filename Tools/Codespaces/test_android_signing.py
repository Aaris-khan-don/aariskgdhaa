#!/usr/bin/env python3
"""Exercise real test certificates, immutable receipts and fail-closed modes."""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

import android_signing as signing


class AndroidSigningTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.keytool = shutil.which("keytool")
        if not cls.keytool:
            raise RuntimeError("Tests require the JDK keytool, as does the build")
        cls.fixture = tempfile.TemporaryDirectory()
        cls.keys = []
        for number in range(2):
            key = Path(cls.fixture.name) / (str(number) + ".keystore")
            subprocess.run([
                cls.keytool, "-genkeypair", "-keystore", str(key), "-storetype", "JKS",
                "-storepass", "android", "-keypass", "android", "-alias", "androiddebugkey",
                "-keyalg", "RSA", "-keysize", "2048", "-validity", "10000",
                "-dname", "CN=Signing Regression " + str(number),
            ], check=True, capture_output=True)
            key.chmod(0o600)
            cls.keys.append(key)
        cls.certs = [signing.key_certificate(key, cls.keytool) for key in cls.keys]

    @classmethod
    def tearDownClass(cls):
        cls.fixture.cleanup()

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.project = self.root / "project"
        self.project.mkdir()
        subprocess.run(["git", "init", "--quiet", str(self.project)], check=True)
        self.home = self.root / "home"
        self.home.mkdir()

    def prepare(self, mode="existing", expected=""):
        return signing.prepare(self.project, mode, expected, keytool=self.keytool, owner_home=self.home)

    def install_existing(self, number=0):
        folder = self.home / ".android"
        folder.mkdir(mode=0o700)
        key = folder / "debug.keystore"
        shutil.copyfile(self.keys[number], key)
        key.chmod(0o600)
        return key

    def initialized(self):
        # Real key creation is covered separately. Copy valid fixture bytes to
        # exercise failure/retry paths without regenerating RSA for each test.
        root = self.project / ".git/aaris-signing"
        root.mkdir(mode=0o700)
        folder = root / "isolated-test"
        folder.mkdir(mode=0o700)
        key = folder / "test.keystore"
        shutil.copyfile(self.keys[0], key)
        key.chmod(0o600)
        receipt = folder / "identity.json"
        signing.write_once(receipt, json.dumps(signing.identity("isolated-test", key, self.certs[0])).encode())
        return key, receipt

    def refused(self, code, function):
        with self.assertRaisesRegex(signing.Refusal, "^APK_SIGNING_" + code + "$"):
            function()

    def test_existing_requires_explicit_certificate(self):
        self.refused("EXPECTED_CERT_REQUIRED", lambda: self.prepare())
        self.assertFalse((self.home / ".android").exists())

    def test_existing_missing_key_never_generates_one(self):
        self.refused("EXISTING_KEY_REQUIRED", lambda: self.prepare(expected=self.certs[0]))
        self.assertFalse((self.home / ".android").exists())

    def test_existing_same_key_and_pin_are_preserved(self):
        key = self.install_existing()
        before = (key.read_bytes(), key.stat().st_mtime_ns)
        record = self.prepare(expected=self.certs[0])
        self.assertEqual(record["application_id"], "com.aaris.game")
        self.assertEqual(record["certificate_sha256"], self.certs[0])
        self.assertEqual((key.read_bytes(), key.stat().st_mtime_ns), before)

    def test_existing_wrong_pin_refuses_without_modification(self):
        key = self.install_existing()
        before = key.read_bytes()
        self.refused("CERTIFICATE_MISMATCH", lambda: self.prepare(expected=self.certs[1]))
        self.assertEqual(key.read_bytes(), before)

    def test_mode_and_certificate_validation_precedes_mutation(self):
        self.refused("MODE_INVALID", lambda: self.prepare("arbitrary"))
        for malformed in ("A" * 64, "a" * 63, "a" * 64 + "\n", "../key", "$(id)"):
            self.refused("EXPECTED_CERT_INVALID", lambda: self.prepare(expected=malformed))
        self.assertFalse((self.project / ".git/aaris-signing").exists())

    def test_full_certificate_determines_independent_identity(self):
        for certificate in self.certs:
            self.assertEqual(signing.application_id("isolated-test", certificate),
                             "com.aaris.game.test.k" + certificate)
        self.assertNotEqual(signing.application_id("isolated-test", self.certs[0]),
                            signing.application_id("isolated-test", self.certs[1]))

    def test_new_isolated_signer_is_created_once_and_reused(self):
        first = self.prepare("isolated-test")
        key = Path(first["keystore"])
        receipt = key.parent / "identity.json"
        before = (key.read_bytes(), receipt.read_bytes(), receipt.stat().st_mtime_ns)
        second = self.prepare("isolated-test")
        self.assertEqual(first, second)
        self.assertEqual(before, (key.read_bytes(), receipt.read_bytes(), receipt.stat().st_mtime_ns))
        self.assertEqual(key.stat().st_mode & 0o777, 0o600)
        self.assertEqual(receipt.stat().st_mode & 0o777, 0o600)
        self.assertEqual(key.parent.stat().st_mode & 0o777, 0o700)
        self.assertEqual(first["application_id"], "com.aaris.game.test.k" + first["certificate_sha256"])
        self.assertEqual(first["product_name"], "Aaris Test")

    def test_pin_on_new_isolated_host_does_not_create_a_replacement_key(self):
        self.refused("PINNED_KEY_REQUIRED", lambda: self.prepare("isolated-test", self.certs[0]))
        self.assertFalse((self.project / ".git/aaris-signing/isolated-test").exists())

    def test_missing_key_with_receipt_refuses_without_regeneration(self):
        key, receipt = self.initialized()
        before = receipt.read_bytes()
        key.unlink()
        self.refused("STATE_INCOMPLETE", lambda: self.prepare("isolated-test"))
        self.assertFalse(key.exists())
        self.assertEqual(receipt.read_bytes(), before)

    def test_missing_receipt_preserves_existing_key(self):
        key, receipt = self.initialized()
        before = key.read_bytes()
        receipt.unlink()
        self.refused("STATE_INCOMPLETE", lambda: self.prepare("isolated-test"))
        self.assertEqual(key.read_bytes(), before)
        self.assertFalse(receipt.exists())

    def test_empty_interrupted_initialization_does_not_generate(self):
        root = self.project / ".git/aaris-signing"
        root.mkdir(mode=0o700)
        (root / "isolated-test").mkdir(mode=0o700)
        self.refused("STATE_INCOMPLETE", lambda: self.prepare("isolated-test"))
        self.assertEqual(list((root / "isolated-test").iterdir()), [])

    def test_replaced_key_is_not_accepted_against_old_receipt(self):
        key, receipt = self.initialized()
        before = receipt.read_bytes()
        key.write_bytes(self.keys[1].read_bytes())
        self.refused("RECEIPT_MISMATCH", lambda: self.prepare("isolated-test"))
        self.assertEqual(receipt.read_bytes(), before)

    def test_receipt_cannot_assign_canonical_id_to_isolated_key(self):
        key, receipt = self.initialized()
        record = json.loads(receipt.read_text())
        record["application_id"] = "com.aaris.game"
        receipt.write_text(json.dumps(record))
        self.refused("RECEIPT_MISMATCH", lambda: self.prepare("isolated-test"))

    def test_existing_isolated_signer_must_match_optional_pin(self):
        self.initialized()
        self.assertEqual(self.prepare("isolated-test", self.certs[0])["certificate_sha256"], self.certs[0])
        self.refused("CERTIFICATE_MISMATCH", lambda: self.prepare("isolated-test", self.certs[1]))

    def test_symlinked_signing_directory_is_not_followed(self):
        outside = self.root / "outside"
        outside.mkdir()
        (self.project / ".git/aaris-signing").symlink_to(outside, target_is_directory=True)
        self.refused("PATH_REDIRECTED", lambda: self.prepare("isolated-test"))
        self.assertEqual(list(outside.iterdir()), [])

    def test_symlinked_existing_key_is_not_followed(self):
        folder = self.home / ".android"
        folder.mkdir(mode=0o700)
        (folder / "debug.keystore").symlink_to(self.keys[0])
        self.refused("PATH_REDIRECTED", lambda: self.prepare(expected=self.certs[0]))

    def test_symlinked_receipt_is_not_followed(self):
        key, receipt = self.initialized()
        copy = self.root / "receipt"
        receipt.rename(copy)
        receipt.symlink_to(copy)
        self.refused("PATH_REDIRECTED", lambda: self.prepare("isolated-test"))

    def test_world_readable_key_is_refused(self):
        key = self.install_existing()
        key.chmod(0o644)
        self.refused("PERMISSIONS_UNSAFE", lambda: self.prepare(expected=self.certs[0]))

    def test_hardlinked_key_is_refused(self):
        key = self.install_existing()
        os.link(key, self.root / "second-link")
        self.refused("FILE_UNSAFE", lambda: self.prepare(expected=self.certs[0]))

    def test_receipt_publication_never_overwrites(self):
        target = self.root / "existing"
        target.write_bytes(b"preserve")
        with self.assertRaises(FileExistsError):
            signing.write_once(target, b"replacement")
        self.assertEqual(target.read_bytes(), b"preserve")

    def test_concurrent_signer_operation_reports_busy(self):
        self.initialized()
        lock = self.project / ".git/aaris-signing/signing.lock"
        with lock.open("w") as stream:
            lock.chmod(0o600)
            fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.refused("BUSY", lambda: self.prepare("isolated-test"))

    def test_public_record_never_contains_local_path_or_key(self):
        record = signing.identity("isolated-test", Path("/private/secret.keystore"), self.certs[0])
        public = signing.public_record(record)
        self.assertEqual(set(public), {"schema", "mode", "application_id", "product_name", "certificate_sha256"})
        self.assertNotIn("private", json.dumps(public))


if __name__ == "__main__":
    unittest.main(verbosity=2)
