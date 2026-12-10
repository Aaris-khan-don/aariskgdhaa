#!/usr/bin/env python3
"""Pin a private Android test signer; never replace an established app's key.

This helper uses the standard Android test-key password, not production signing
credentials. Its JSON output contains a private local path and belongs in a
private build directory. Only public_record() may be published with an APK.
"""
from __future__ import annotations

import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import stat
import subprocess
import sys
import tempfile

MODES = ("existing", "isolated-test")
CERT_RE = re.compile(r"[0-9a-f]{64}\Z")
CANONICAL_ID = "com.aaris.game"
KEY_ALIAS = "androiddebugkey"


class Refusal(RuntimeError):
    pass


def refuse(code: str) -> None:
    raise Refusal("APK_SIGNING_" + code)


def validate_request(mode: str, expected: str) -> None:
    if mode not in MODES:
        refuse("MODE_INVALID")
    if expected and not CERT_RE.fullmatch(expected):
        refuse("EXPECTED_CERT_INVALID")
    if mode == "existing" and not expected:
        refuse("EXPECTED_CERT_REQUIRED")


def application_id(mode: str, certificate: str) -> str:
    if mode not in MODES or not CERT_RE.fullmatch(certificate):
        refuse("IDENTITY_INVALID")
    return CANONICAL_ID if mode == "existing" else CANONICAL_ID + ".test.k" + certificate


def unredirected(path: Path) -> None:
    if (not path.is_absolute() or ".." in path.parts or
            any(ord(character) < 32 for character in str(path))):
        refuse("PATH_INVALID")
    for component in (path, *path.parents):
        if component.is_symlink():
            refuse("PATH_REDIRECTED")


def owned(path: Path, *, directory: bool = False, private: bool = True) -> None:
    unredirected(path)
    try:
        info = path.lstat()
    except FileNotFoundError:
        refuse("STATE_MISSING")
    kind = stat.S_ISDIR if directory else stat.S_ISREG
    if not kind(info.st_mode) or info.st_uid != os.geteuid():
        refuse("STATE_UNSAFE")
    if info.st_mode & (0o077 if private else 0o022):
        refuse("PERMISSIONS_UNSAFE")
    if not directory and (info.st_nlink != 1 or info.st_size > 1024 * 1024):
        refuse("FILE_UNSAFE")


def private_directory(path: Path) -> None:
    unredirected(path)
    try:
        path.mkdir(mode=0o700)
    except FileExistsError:
        pass
    owned(path, directory=True)


def key_certificate(key: Path, keytool: str) -> str:
    owned(key)
    try:
        result = subprocess.run(
            [keytool, "-exportcert", "-alias", KEY_ALIAS, "-keystore", str(key),
             "-storepass", "android"], capture_output=True, timeout=30, check=False,
        )
    except (OSError, subprocess.TimeoutExpired):
        refuse("KEYTOOL_UNAVAILABLE")
    if result.returncode or not 128 <= len(result.stdout) <= 65536:
        refuse("KEY_UNUSABLE")
    return hashlib.sha256(result.stdout).hexdigest()


def identity(mode: str, key: Path, certificate: str) -> dict:
    return {
        "schema": 1,
        "mode": mode,
        "application_id": application_id(mode, certificate),
        "product_name": "Aaris Game" if mode == "existing" else "Aaris Test",
        "certificate_sha256": certificate,
        "keystore": str(key),
        "key_alias": KEY_ALIAS,
    }


def public_record(record: dict) -> dict:
    return {key: record[key] for key in
            ("schema", "mode", "application_id", "product_name", "certificate_sha256")}


def sync_directory(path: Path) -> None:
    descriptor = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def write_once(path: Path, content: bytes) -> None:
    """Publish a complete file atomically without replacing any existing entry."""
    descriptor, temporary = tempfile.mkstemp(prefix=".identity-", dir=path.parent)
    try:
        with os.fdopen(descriptor, "wb") as stream:
            stream.write(content)
            stream.flush()
            os.fsync(stream.fileno())
        os.link(temporary, path, follow_symlinks=False)
        os.unlink(temporary)
        sync_directory(path.parent)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


def prepare(project: Path, mode: str, expected: str = "", *,
            keytool: str = "keytool", owner_home: Path | None = None) -> dict:
    validate_request(mode, expected)
    if mode == "existing":
        home = owner_home or Path(pwd.getpwuid(os.geteuid()).pw_dir)
        directory = home / ".android"
        key = directory / "debug.keystore"
        unredirected(key)
        if not key.exists():
            refuse("EXISTING_KEY_REQUIRED")
        owned(directory, directory=True, private=False)
        certificate = key_certificate(key, keytool)
        if certificate != expected:
            refuse("CERTIFICATE_MISMATCH")
        return identity(mode, key, certificate)

    unredirected(project)
    try:
        result = subprocess.run(
            ["git", "-C", str(project), "rev-parse", "--absolute-git-dir"],
            capture_output=True, text=True, timeout=15, check=False,
        )
    except (OSError, subprocess.TimeoutExpired):
        refuse("PROJECT_UNAVAILABLE")
    if result.returncode:
        refuse("PROJECT_UNAVAILABLE")
    git_directory = Path(result.stdout.strip())
    owned(git_directory, directory=True, private=False)
    root = git_directory / "aaris-signing"
    private_directory(root)
    lock_path = root / "signing.lock"
    unredirected(lock_path)
    lock = os.open(lock_path, os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
    try:
        owned(lock_path)
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            refuse("BUSY")
        folder = root / "isolated-test"
        key = folder / "test.keystore"
        receipt = folder / "identity.json"
        unredirected(folder)
        if not folder.exists():
            if expected:
                refuse("PINNED_KEY_REQUIRED")
            # The directory is an exclusive reservation. Interrupted initialization
            # is retained and refused, never treated as permission to replace a key.
            folder.mkdir(mode=0o700)
            sync_directory(root)
            stage = folder / ".initializing.keystore"
            try:
                generated = subprocess.run(
                    [keytool, "-genkeypair", "-keystore", str(stage), "-storetype", "JKS",
                     "-storepass", "android", "-keypass", "android", "-alias", KEY_ALIAS,
                     "-keyalg", "RSA", "-keysize", "2048", "-validity", "10000",
                     "-dname", "CN=Aaris Isolated Test,O=Aaris,C=US"],
                    capture_output=True, timeout=60, check=False,
                )
            except (OSError, subprocess.TimeoutExpired):
                refuse("KEY_CREATION_FAILED")
            if generated.returncode or not stage.is_file() or stage.is_symlink():
                refuse("KEY_CREATION_FAILED")
            stage.chmod(0o600)
            certificate = key_certificate(stage, keytool)
            if expected and certificate != expected:
                refuse("CERTIFICATE_MISMATCH")
            with stage.open("rb") as stream:
                os.fsync(stream.fileno())
            os.link(stage, key, follow_symlinks=False)
            stage.unlink()
            sync_directory(folder)
            record = identity(mode, key, certificate)
            write_once(receipt, (json.dumps(record, sort_keys=True) + "\n").encode())
        owned(folder, directory=True)
        if not key.exists() or not receipt.exists():
            refuse("STATE_INCOMPLETE")
        owned(receipt)
        try:
            record = json.loads(receipt.read_text())
        except (OSError, UnicodeError, ValueError):
            refuse("RECEIPT_INVALID")
        certificate = key_certificate(key, keytool)
        if record != identity(mode, key, certificate):
            refuse("RECEIPT_MISMATCH")
        if expected and certificate != expected:
            refuse("CERTIFICATE_MISMATCH")
        return record
    finally:
        os.close(lock)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--mode", default="existing")
    parser.add_argument("--expected-cert", default="")
    parser.add_argument("--keytool", default="keytool")
    args = parser.parse_args()
    try:
        record = prepare(args.project, args.mode, args.expected_cert, keytool=args.keytool)
    except Refusal as error:
        print(str(error), file=sys.stderr)
        return 28
    except (OSError, ValueError):
        print("APK_SIGNING_STATE_IO_FAILED", file=sys.stderr)
        return 28
    print(json.dumps(record, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
