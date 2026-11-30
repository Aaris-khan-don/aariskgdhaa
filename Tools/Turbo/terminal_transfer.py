#!/usr/bin/env python3
"""Private resumable file transfer over the existing bounded terminal queue.

Upload and finalize only stage data. Running Python is a separate, explicit job
which reads and hashes the finalized bytes again before compiling them.
"""
from __future__ import annotations

import argparse
import base64
import copy
import ctypes
import errno
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import stat
import subprocess
import sys

WORKSPACE_ROOT = Path("/workspaces")
CHUNK_BYTES = 8192
MAX_BYTES = 8 * 1024 * 1024
MAX_WRITER_PARTS = 4096
ARG_BYTES = 3072
HEX = re.compile(r"[a-f0-9]{64}\Z")
COMMIT = re.compile(r"[a-f0-9]{40}\Z")
KINDS = {"python": "payload.py", "patch": "payload.patch", "data": "payload.bin"}
DIR_FLAGS = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC
FILE_FLAGS = os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC

# Only this reviewed public runtime is executed during installation. User files
# remain data until the separately requested execute operation.
BOOTSTRAP_CODE = '''import hashlib,json,re,sys,urllib.request
try:
 project,commit,expected=sys.argv[1:]
 if not re.fullmatch(r"[a-f0-9]{40}",commit) or not re.fullmatch(r"[a-f0-9]{64}",expected):
  raise ValueError()
 class NoRedirect(urllib.request.HTTPRedirectHandler):
  def redirect_request(self,*args,**kwargs): return None
 url="https://raw.githubusercontent.com/sundamunda299-rok/Unity-Game-Aris/"+commit+"/Tools/Turbo/terminal_transfer.py"
 with urllib.request.build_opener(NoRedirect()).open(url,timeout=12) as response:
  if response.status!=200: raise ValueError()
  source=response.read(131073)
 if len(source)>131072 or hashlib.sha256(source).hexdigest()!=expected: raise ValueError()
 namespace={"__name__":"aaris_terminal_bootstrap","__file__":url}
 exec(compile(source,url,"exec"),namespace)
 result=namespace["install_runtime"](project,source,expected)
 result["source_commit"]=commit
 print(json.dumps(result,separators=(",",":")))
except Exception:
 print(json.dumps({"ok":False,"code":"TRANSFER_RUNTIME_INSTALL_UNCONFIRMED"}))
 sys.exit(2)
'''


class TransferError(Exception):
    def __init__(self, code):
        self.code = code
        super().__init__(code)


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":")).encode("utf-8")


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def checked_metadata(metadata, transfer_id=None):
    if (not isinstance(metadata, dict)
            or set(metadata) != {"schema", "size", "sha256", "chunk_bytes", "kind"}
            or type(metadata["schema"]) is not int or metadata["schema"] != 1
            or type(metadata["size"]) is not int or not 0 <= metadata["size"] <= MAX_BYTES
            or type(metadata["chunk_bytes"]) is not int or metadata["chunk_bytes"] != CHUNK_BYTES
            or not isinstance(metadata["sha256"], str) or not HEX.fullmatch(metadata["sha256"])
            or not isinstance(metadata["kind"], str) or metadata["kind"] not in KINDS):
        raise TransferError("TRANSFER_INVALID_METADATA")
    ident = sha256(canonical(metadata))
    if transfer_id is not None and (not isinstance(transfer_id, str) or transfer_id != ident):
        raise TransferError("TRANSFER_METADATA_CONFLICT")
    return ident


def plan_bytes(data, kind="python"):
    if not isinstance(data, bytes) or len(data) > MAX_BYTES:
        raise TransferError("TRANSFER_SIZE_LIMIT")
    metadata = {"schema": 1, "size": len(data), "sha256": sha256(data),
                "chunk_bytes": CHUNK_BYTES, "kind": kind}
    ident = checked_metadata(metadata)
    return {"transfer_id": ident, "metadata": metadata,
            "chunk_sha256": [sha256(data[i:i + CHUNK_BYTES]) for i in range(0, len(data), CHUNK_BYTES)]}


def checked_plan(plan):
    if not isinstance(plan, dict) or set(plan) != {"transfer_id", "metadata", "chunk_sha256"}:
        raise TransferError("TRANSFER_INVALID_METADATA")
    checked_metadata(plan["metadata"], plan["transfer_id"])
    hashes = plan["chunk_sha256"]
    count = (plan["metadata"]["size"] + CHUNK_BYTES - 1) // CHUNK_BYTES
    if not isinstance(hashes, list) or len(hashes) != count or any(
            not isinstance(value, str) or not HEX.fullmatch(value) for value in hashes):
        raise TransferError("TRANSFER_INVALID_METADATA")
    return plan


def valid_argv(argv):
    if (not 1 <= len(argv) <= 64 or any(not isinstance(arg, str) or not 0 < len(arg) <= 4096
                                      or "\0" in arg for arg in argv)
            or sum(map(len, argv)) > 16384):
        raise TransferError("TRANSFER_ARGV_LIMIT")
    return argv


def bootstrap_argv(project, source_commit, helper_sha256):
    if (not isinstance(source_commit, str) or not COMMIT.fullmatch(source_commit)
            or not isinstance(helper_sha256, str) or not HEX.fullmatch(helper_sha256)):
        raise TransferError("TRANSFER_INVALID_RUNTIME")
    return valid_argv(["python3", "-I", "-c", BOOTSTRAP_CODE,
                       str(project), source_commit, helper_sha256])


def command_argv(helper_path, project, operation, plan, *extra):
    checked_plan(plan)
    return valid_argv(["python3", "-I", str(helper_path), "--project", str(project),
                       operation, plan["transfer_id"], *map(str, extra)])


def begin_argv(helper_path, project, plan):
    return command_argv(helper_path, project, "begin", plan, canonical(plan["metadata"]).decode())


def status_argv(helper_path, project, plan):
    return command_argv(helper_path, project, "status", plan)


def chunk_argv(helper_path, project, plan, index, raw_chunk):
    checked_plan(plan)
    count = len(plan["chunk_sha256"])
    if type(index) is not int or not 0 <= index < count or not isinstance(raw_chunk, bytes):
        raise TransferError("TRANSFER_INVALID_CHUNK")
    expected_size = min(CHUNK_BYTES, plan["metadata"]["size"] - index * CHUNK_BYTES)
    digest = plan["chunk_sha256"][index]
    if len(raw_chunk) != expected_size or sha256(raw_chunk) != digest:
        raise TransferError("TRANSFER_CHUNK_HASH_MISMATCH")
    encoded = base64.b64encode(raw_chunk).decode("ascii")
    pieces = [encoded[i:i + ARG_BYTES] for i in range(0, len(encoded), ARG_BYTES)]
    return command_argv(helper_path, project, "put", plan, index, digest, *pieces)


def finalize_argv(helper_path, project, plan):
    return command_argv(helper_path, project, "finalize", plan)


def execute_argv(helper_path, project, plan, ready_receipt):
    checked_plan(plan)
    if (plan["metadata"]["kind"] != "python" or not isinstance(ready_receipt, dict)
            or ready_receipt.get("state") != "READY"
            or ready_receipt.get("transfer_id") != plan["transfer_id"]
            or ready_receipt.get("metadata") != plan["metadata"]):
        raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON")
    return command_argv(helper_path, project, "execute-python", plan, plan["metadata"]["sha256"])


def writer_plan(kind="python", writer_id=None):
    plan = {"writer_id": writer_id or secrets.token_hex(32),
            "metadata": {"schema": 1, "kind": kind, "max_bytes": MAX_BYTES,
                         "chunk_bytes": CHUNK_BYTES, "max_parts": MAX_WRITER_PARTS}}
    return checked_writer(plan)


def checked_writer(plan):
    if (not isinstance(plan, dict) or set(plan) != {"writer_id", "metadata"}
            or not isinstance(plan["writer_id"], str) or not HEX.fullmatch(plan["writer_id"])
            or not isinstance(plan["metadata"], dict)):
        raise TransferError("WRITER_INVALID_METADATA")
    meta = plan["metadata"]
    if (set(meta) != {"schema", "kind", "max_bytes", "chunk_bytes", "max_parts"}
            or not isinstance(meta["kind"], str) or meta["kind"] not in KINDS
            or any(type(meta[key]) is not int or meta[key] != expected for key, expected in (
                ("schema", 1), ("max_bytes", MAX_BYTES), ("chunk_bytes", CHUNK_BYTES),
                ("max_parts", MAX_WRITER_PARTS)))):
        raise TransferError("WRITER_INVALID_METADATA")
    return plan


def writer_command_argv(helper_path, project, operation, plan, *extra):
    checked_writer(plan)
    return valid_argv(["python3", "-I", str(helper_path), "--project", str(project),
                       operation, plan["writer_id"], *map(str, extra)])


def writer_begin_argv(helper_path, project, plan):
    return writer_command_argv(helper_path, project, "writer-open", plan, canonical(plan["metadata"]).decode())


def writer_append_argv(helper_path, project, plan, sequence, raw_chunk):
    if (type(sequence) is not int or not 0 <= sequence < MAX_WRITER_PARTS
            or not isinstance(raw_chunk, bytes) or not 1 <= len(raw_chunk) <= CHUNK_BYTES):
        raise TransferError("WRITER_INVALID_APPEND")
    encoded = base64.b64encode(raw_chunk).decode("ascii")
    pieces = [encoded[i:i + ARG_BYTES] for i in range(0, len(encoded), ARG_BYTES)]
    return writer_command_argv(helper_path, project, "writer-append", plan, sequence, sha256(raw_chunk), *pieces)


def writer_status_argv(helper_path, project, plan):
    return writer_command_argv(helper_path, project, "writer-status", plan)


def writer_save_argv(helper_path, project, plan, expected_size, expected_sha256):
    if (type(expected_size) is not int or not 0 <= expected_size <= MAX_BYTES
            or not isinstance(expected_sha256, str) or not HEX.fullmatch(expected_sha256)):
        raise TransferError("WRITER_INVALID_SAVE")
    return writer_command_argv(helper_path, project, "writer-save", plan, expected_size, expected_sha256)


def writer_execute_argv(helper_path, project, plan, ready_receipt):
    checked_writer(plan)
    if (plan["metadata"]["kind"] != "python" or not isinstance(ready_receipt, dict)
            or ready_receipt.get("state") != "READY"
            or ready_receipt.get("writer_id") != plan["writer_id"]
            or ready_receipt.get("writer_metadata") != plan["metadata"]):
        raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON")
    metadata = ready_receipt.get("metadata")
    checked_metadata(metadata)
    if metadata["kind"] != "python":
        raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON")
    return writer_command_argv(helper_path, project, "writer-run", plan, metadata["sha256"])


def writer_session(plan, opened_status):
    """Start a local receipt; persist it before sending any APPEND job.

    Existing writers resume from their saved receipt, never a newly guessed
    sequence. The full local byte mirror is kept separately for SAVE's hash.
    """
    checked_writer(plan)
    if (not isinstance(opened_status, dict) or opened_status.get("state") != "OPEN"
            or opened_status.get("writer_id") != plan["writer_id"]
            or opened_status.get("writer_metadata") != plan["metadata"]
            or opened_status.get("next_sequence") != 0 or opened_status.get("bytes") != 0
            or opened_status.get("sha256") != sha256(b"")):
        raise TransferError("WRITER_SESSION_REQUIRES_SAVED_RECEIPT")
    return {"schema": 1, "writer": copy.deepcopy(plan), "next_sequence": 0,
            "bytes": 0, "sha256": sha256(b""), "pending": None}


def _checked_session(session):
    if (not isinstance(session, dict)
            or set(session) != {"schema", "writer", "next_sequence", "bytes", "sha256", "pending"}
            or type(session["schema"]) is not int or session["schema"] != 1
            or type(session["next_sequence"]) is not int or not 0 <= session["next_sequence"] <= MAX_WRITER_PARTS
            or type(session["bytes"]) is not int or not 0 <= session["bytes"] <= MAX_BYTES
            or not isinstance(session["sha256"], str) or not HEX.fullmatch(session["sha256"])):
        raise TransferError("WRITER_INVALID_SESSION")
    checked_writer(session["writer"])
    pending = session["pending"]
    if pending is not None:
        if (not isinstance(pending, dict) or set(pending) != {"sequence", "sha256", "bytes", "job"}
                or type(pending["sequence"]) is not int or pending["sequence"] != session["next_sequence"]
                or type(pending["bytes"]) is not int or not 1 <= pending["bytes"] <= CHUNK_BYTES
                or not isinstance(pending["sha256"], str) or not HEX.fullmatch(pending["sha256"])):
            raise TransferError("WRITER_INVALID_SESSION")
        from terminal_client import validate_job
        validate_job(pending["job"])
    return session


def writer_append_job(session, helper_path, project, raw_chunk, *, now=None, job_id=None):
    """Return a copied receipt containing one exact pending terminal job.

    Save the returned receipt before enqueueing its pending.job. Repeating this
    call with the same bytes returns that saved job and its original expiry;
    it never treats an uncertain response as permission to append a new piece.
    """
    _checked_session(session)
    argv = writer_append_argv(helper_path, project, session["writer"], session["next_sequence"], raw_chunk)
    if session["bytes"] + len(raw_chunk) > MAX_BYTES:
        raise TransferError("TRANSFER_SIZE_LIMIT")
    pending = session["pending"]
    if pending is not None:
        if (pending["sha256"] != sha256(raw_chunk) or pending["bytes"] != len(raw_chunk)
                or pending["job"]["cwd"] != str(project)
                or json.loads(pending["job"]["argv_json"]) != argv):
            raise TransferError("WRITER_PENDING_APPEND")
        return copy.deepcopy(session)
    from terminal_client import prepare
    result = copy.deepcopy(session)
    result["pending"] = {"sequence": session["next_sequence"], "sha256": sha256(raw_chunk),
                         "bytes": len(raw_chunk),
                         "job": prepare(argv, cwd=str(project), now=now, job_id=job_id)}
    return result


def writer_acknowledge(session, receipt):
    """Reconcile the exact append result or a status with its last part proof."""
    _checked_session(session)
    if (not isinstance(receipt, dict) or receipt.get("ok") is not True
            or receipt.get("state") != "OPEN"
            or receipt.get("writer_id") != session["writer"]["writer_id"]
            or not isinstance(receipt.get("sha256"), str) or not HEX.fullmatch(receipt["sha256"])):
        raise TransferError("WRITER_RECEIPT_MISMATCH")
    result = copy.deepcopy(session)
    pending = session["pending"]
    if (receipt.get("next_sequence"), receipt.get("bytes"), receipt["sha256"]) == (
            session["next_sequence"], session["bytes"], session["sha256"]):
        return result  # No append was confirmed; retain its exact pending job.
    if pending is None:
        raise TransferError("WRITER_RECEIPT_MISMATCH")
    last = receipt.get("last_append")
    if last is None:
        last = {"sequence": receipt.get("sequence"), "sha256": receipt.get("chunk_sha256"),
                "bytes": pending["bytes"]}
    if (last != {"sequence": pending["sequence"], "sha256": pending["sha256"], "bytes": pending["bytes"]}
            or receipt.get("next_sequence") != pending["sequence"] + 1
            or receipt.get("bytes") != session["bytes"] + pending["bytes"]):
        raise TransferError("WRITER_RECEIPT_MISMATCH")
    result.update(next_sequence=receipt["next_sequence"], bytes=receipt["bytes"],
                  sha256=receipt["sha256"], pending=None)
    return result


def _safe_file(info):
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid()
            or stat.S_IMODE(info.st_mode) != 0o600 or info.st_nlink != 1):
        raise TransferError("TRANSFER_UNSAFE_FILE")


def _directory(parent, name, *, create=False, private=False):
    if not name or name in (".", "..") or "/" in name or "\0" in name:
        raise TransferError("TRANSFER_UNSAFE_PATH")
    if create:
        try:
            os.mkdir(name, 0o700, dir_fd=parent)
        except FileExistsError:
            pass
    try:
        fd = os.open(name, DIR_FLAGS, dir_fd=parent)
    except OSError as error:
        if error.errno in (errno.ELOOP, errno.ENOTDIR):
            raise TransferError("TRANSFER_UNSAFE_PATH") from None
        raise
    info = os.fstat(fd)
    if private and (info.st_uid != os.geteuid() or stat.S_IMODE(info.st_mode) != 0o700):
        os.close(fd)
        raise TransferError("TRANSFER_UNSAFE_PATH")
    return fd


def _absolute_directory(path):
    fd = os.open("/", DIR_FLAGS)
    try:
        for name in path.parts[1:]:
            child = _directory(fd, name)
            os.close(fd)
            fd = child
        return fd
    except BaseException:
        os.close(fd)
        raise


def _read(directory, name, limit):
    try:
        fd = os.open(name, FILE_FLAGS, dir_fd=directory)
    except OSError as error:
        if error.errno in (errno.ELOOP, errno.ENOTDIR):
            raise TransferError("TRANSFER_UNSAFE_FILE") from None
        raise
    try:
        before = os.fstat(fd)
        _safe_file(before)
        if before.st_size > limit:
            raise TransferError("TRANSFER_FILE_TOO_LARGE")
        chunks, total = [], 0
        while True:
            chunk = os.read(fd, min(65536, limit + 1 - total))
            if not chunk:
                break
            total += len(chunk)
            if total > limit:
                raise TransferError("TRANSFER_FILE_TOO_LARGE")
            chunks.append(chunk)
        after = os.fstat(fd)
        _safe_file(after)
        if (before.st_size, before.st_mtime_ns, before.st_ctime_ns) != (
                after.st_size, after.st_mtime_ns, after.st_ctime_ns):
            raise TransferError("TRANSFER_FILE_CHANGED")
        return b"".join(chunks)
    finally:
        os.close(fd)


def _rename_new(directory, source, destination):
    """Linux no-replace rename: never replace a file introduced by another writer."""
    libc = ctypes.CDLL(None, use_errno=True)
    rename = getattr(libc, "renameat2", None)
    if rename is None:
        raise TransferError("TRANSFER_ATOMIC_PUBLISH_UNAVAILABLE")
    rename.argtypes = (ctypes.c_int, ctypes.c_char_p, ctypes.c_int, ctypes.c_char_p, ctypes.c_uint)
    rename.restype = ctypes.c_int
    if rename(directory, os.fsencode(source), directory, os.fsencode(destination), 1):
        code = ctypes.get_errno()
        if code == errno.EEXIST:
            raise TransferError("TRANSFER_DESTINATION_EXISTS")
        raise TransferError("TRANSFER_ATOMIC_PUBLISH_UNAVAILABLE")
    os.fsync(directory)


def _publish(directory, name, writer):
    temporary = ".tmp-" + secrets.token_hex(16)
    fd = os.open(temporary, os.O_RDWR | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW | os.O_CLOEXEC,
                 0o600, dir_fd=directory)
    identity = os.fstat(fd)
    try:
        with os.fdopen(os.dup(fd), "wb") as stream:
            writer(stream)
            stream.flush()
            os.fsync(stream.fileno())
        _safe_file(os.fstat(fd))
        _rename_new(directory, temporary, name)
        current = os.stat(name, dir_fd=directory, follow_symlinks=False)
        if (current.st_dev, current.st_ino) != (identity.st_dev, identity.st_ino):
            raise TransferError("TRANSFER_FILE_CHANGED")
    finally:
        try:
            current = os.stat(temporary, dir_fd=directory, follow_symlinks=False)
            if (current.st_dev, current.st_ino) == (identity.st_dev, identity.st_ino):
                os.unlink(temporary, dir_fd=directory)
        except FileNotFoundError:
            pass
        os.close(fd)


def _immutable(directory, name, data):
    try:
        previous = _read(directory, name, max(len(data), 1024))
    except FileNotFoundError:
        _publish(directory, name, lambda stream: stream.write(data))
    else:
        if previous != data:
            raise TransferError("TRANSFER_METADATA_CONFLICT")


def _publish_artifact(directory, metadata, assemble):
    name = KINDS[metadata["kind"]]
    try:
        existing = _read(directory, name, MAX_BYTES)
    except FileNotFoundError:
        _publish(directory, name, assemble)
    else:
        if len(existing) != metadata["size"] or sha256(existing) != metadata["sha256"]:
            raise TransferError("TRANSFER_PAYLOAD_CONFLICT")
        # Resume a completed write whose marker/response was interrupted.
        with open(os.devnull, "wb") as sink:
            assemble(sink)
    _immutable(directory, "complete.json", canonical({"schema": 1, "sha256": metadata["sha256"],
                                                      "size": metadata["size"], "kind": metadata["kind"]}))


class Store:
    def __init__(self, project):
        self.fds = []
        self.lock_fd = None
        candidate = Path(project)
        workspace = WORKSPACE_ROOT.resolve()
        if not candidate.is_absolute() or not candidate.is_relative_to(workspace):
            raise TransferError("TRANSFER_PROJECT_SCOPE")
        project_fd = _absolute_directory(candidate)
        os.close(project_fd)
        self.project = candidate.resolve(strict=True)
        if self.project != candidate or not self.project.is_relative_to(workspace):
            raise TransferError("TRANSFER_UNSAFE_PATH")
        env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
        env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL="/dev/null", GIT_TERMINAL_PROMPT="0")
        def git(option):
            result = subprocess.run(["git", "-C", str(self.project), "rev-parse", option],
                                    capture_output=True, text=True, env=env, timeout=10)
            if result.returncode:
                raise TransferError("TRANSFER_PROJECT_NOT_GIT")
            return Path(result.stdout.strip())
        if git("--show-toplevel") != self.project:
            raise TransferError("TRANSFER_PROJECT_NOT_ROOT")
        self.gitdir = git("--absolute-git-dir")
        if not self.gitdir.is_absolute() or not self.gitdir.is_relative_to(workspace):
            raise TransferError("TRANSFER_GITDIR_SCOPE")
        try:
            gitfd = _absolute_directory(self.gitdir)
            self.fds.append(gitfd)
            self.root = _directory(gitfd, "aaris-terminal", create=True, private=True)
            self.fds.append(self.root)
            self.transfers = _directory(self.root, "transfers", create=True, private=True)
            self.fds.append(self.transfers)
            self.writers = _directory(self.root, "writers", create=True, private=True)
            self.fds.append(self.writers)
            self.lock_fd = os.open("transfer.lock", os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_CLOEXEC,
                                   0o600, dir_fd=self.root)
            _safe_file(os.fstat(self.lock_fd))
            try:
                fcntl.flock(self.lock_fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise TransferError("TRANSFER_BUSY") from None
        except BaseException:
            self.close()
            raise

    def close(self):
        if self.lock_fd is not None:
            os.close(self.lock_fd)
            self.lock_fd = None
        for fd in reversed(self.fds):
            os.close(fd)
        self.fds = []

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()

    def _transfer(self, ident, create=False):
        if not isinstance(ident, str) or not HEX.fullmatch(ident):
            raise TransferError("TRANSFER_INVALID_ID")
        return _directory(self.transfers, ident, create=create, private=True)

    def _writer(self, ident, create=False):
        if not isinstance(ident, str) or not HEX.fullmatch(ident):
            raise TransferError("TRANSFER_INVALID_ID")
        return _directory(self.writers, ident, create=create, private=True)

    def _metadata(self, directory, ident):
        try:
            value = json.loads(_read(directory, "metadata.json", 1024))
        except ValueError:
            raise TransferError("TRANSFER_INVALID_METADATA") from None
        checked_metadata(value, ident)
        return value

    def begin(self, metadata, transfer_id):
        checked_metadata(metadata, transfer_id)
        directory = self._transfer(transfer_id, create=True)
        try:
            expected = canonical(metadata)
            try:
                previous = _read(directory, "metadata.json", 1024)
            except FileNotFoundError:
                _publish(directory, "metadata.json", lambda stream: stream.write(expected))
            else:
                if previous != expected:
                    raise TransferError("TRANSFER_METADATA_CONFLICT")
            parts = _directory(directory, "parts", create=True, private=True)
            os.close(parts)
        finally:
            os.close(directory)
        return self.status(transfer_id)

    def _part(self, parts, metadata, index):
        raw = _read(parts, f"{index:06d}.part", CHUNK_BYTES + 65)
        digest, separator, data = raw.partition(b"\n")
        expected = min(CHUNK_BYTES, metadata["size"] - index * CHUNK_BYTES)
        if (len(digest) != 64 or separator != b"\n" or len(data) != expected
                or sha256(data).encode("ascii") != digest):
            raise TransferError("TRANSFER_CHUNK_CORRUPT")
        return digest.decode("ascii"), data

    def put(self, transfer_id, index, chunk_sha256, chunk):
        directory = self._transfer(transfer_id)
        try:
            metadata = self._metadata(directory, transfer_id)
            count = (metadata["size"] + CHUNK_BYTES - 1) // CHUNK_BYTES
            if (type(index) is not int or not 0 <= index < count or not isinstance(chunk, bytes)
                    or len(chunk) != min(CHUNK_BYTES, metadata["size"] - index * CHUNK_BYTES)
                    or not isinstance(chunk_sha256, str) or not HEX.fullmatch(chunk_sha256)
                    or sha256(chunk) != chunk_sha256):
                raise TransferError("TRANSFER_CHUNK_HASH_MISMATCH")
            parts = _directory(directory, "parts", private=True)
            try:
                try:
                    previous_digest, previous = self._part(parts, metadata, index)
                except FileNotFoundError:
                    payload = chunk_sha256.encode("ascii") + b"\n" + chunk
                    _publish(parts, f"{index:06d}.part", lambda stream: stream.write(payload))
                    replayed = False
                else:
                    if previous_digest != chunk_sha256 or previous != chunk:
                        raise TransferError("TRANSFER_CHUNK_CONFLICT")
                    replayed = True
            finally:
                os.close(parts)
        finally:
            os.close(directory)
        return {"ok": True, "transfer_id": transfer_id, "index": index,
                "sha256": chunk_sha256, "replayed": replayed}

    def _complete(self, directory, metadata):
        expected = {"schema": 1, "sha256": metadata["sha256"], "size": metadata["size"],
                    "kind": metadata["kind"]}
        marker = _read(directory, "complete.json", 1024)
        if marker != canonical(expected):
            raise TransferError("TRANSFER_COMPLETION_CONFLICT")
        data = _read(directory, KINDS[metadata["kind"]], MAX_BYTES)
        if len(data) != metadata["size"] or sha256(data) != metadata["sha256"]:
            raise TransferError("TRANSFER_PAYLOAD_CONFLICT")
        return data

    def status(self, transfer_id):
        directory = self._transfer(transfer_id)
        try:
            metadata = self._metadata(directory, transfer_id)
            missing, corrupt = [], []
            parts = _directory(directory, "parts", private=True)
            try:
                for index in range((metadata["size"] + CHUNK_BYTES - 1) // CHUNK_BYTES):
                    try:
                        self._part(parts, metadata, index)
                    except FileNotFoundError:
                        missing.append(index)
                    except TransferError as error:
                        if error.code not in {"TRANSFER_CHUNK_CORRUPT", "TRANSFER_FILE_TOO_LARGE"}:
                            raise
                        corrupt.append(index)
            finally:
                os.close(parts)
            state = "CORRUPT" if corrupt else "STAGED"
            try:
                self._complete(directory, metadata)
            except FileNotFoundError:
                pass
            else:
                state = "READY" if not corrupt and not missing else "CORRUPT"
            result = {"ok": True, "state": state, "transfer_id": transfer_id, "metadata": metadata,
                      "sha256": metadata["sha256"], "size": metadata["size"],
                      "missing": missing, "corrupt": corrupt}
            if state == "READY":
                result["artifact"] = str(self.gitdir / "aaris-terminal/transfers" / transfer_id / KINDS[metadata["kind"]])
            return result
        finally:
            os.close(directory)

    def finalize(self, transfer_id):
        directory = self._transfer(transfer_id)
        try:
            metadata = self._metadata(directory, transfer_id)
            parts = _directory(directory, "parts", private=True)
            def assemble(stream):
                digest, total = hashlib.sha256(), 0
                for index in range((metadata["size"] + CHUNK_BYTES - 1) // CHUNK_BYTES):
                    try:
                        _, data = self._part(parts, metadata, index)
                    except FileNotFoundError:
                        raise TransferError("TRANSFER_MISSING_CHUNKS") from None
                    stream.write(data)
                    digest.update(data)
                    total += len(data)
                if total != metadata["size"] or digest.hexdigest() != metadata["sha256"]:
                    raise TransferError("TRANSFER_HASH_MISMATCH")
            try:
                _publish_artifact(directory, metadata, assemble)
            finally:
                os.close(parts)
        finally:
            os.close(directory)
        return self.status(transfer_id)

    def verified_python(self, transfer_id, expected_sha256):
        directory = self._transfer(transfer_id)
        try:
            metadata = self._metadata(directory, transfer_id)
            if metadata["kind"] != "python" or expected_sha256 != metadata["sha256"]:
                raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON")
            try:
                data = self._complete(directory, metadata)
            except FileNotFoundError:
                raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON") from None
            artifact = self.gitdir / "aaris-terminal/transfers" / transfer_id / KINDS["python"]
            return artifact, data
        finally:
            os.close(directory)

    def _writer_metadata(self, directory, writer_id):
        try:
            metadata = json.loads(_read(directory, "metadata.json", 1024))
        except ValueError:
            raise TransferError("WRITER_INVALID_METADATA") from None
        checked_writer({"writer_id": writer_id, "metadata": metadata})
        return metadata

    def _writer_seal(self, directory, metadata):
        try:
            seal = json.loads(_read(directory, "seal.json", 1024))
        except ValueError:
            raise TransferError("WRITER_INVALID_SEAL") from None
        if not isinstance(seal, dict) or set(seal) != {"metadata", "parts"}:
            raise TransferError("WRITER_INVALID_SEAL")
        checked_metadata(seal["metadata"])
        if (type(seal["parts"]) is not int or not 0 <= seal["parts"] <= MAX_WRITER_PARTS
                or seal["metadata"]["kind"] != metadata["kind"]):
            raise TransferError("WRITER_INVALID_SEAL")
        return seal

    def _writer_part(self, parts, sequence):
        raw = _read(parts, f"{sequence:06d}.part", CHUNK_BYTES + 65)
        digest, separator, data = raw.partition(b"\n")
        if (len(digest) != 64 or separator != b"\n" or not 1 <= len(data) <= CHUNK_BYTES
                or sha256(data).encode("ascii") != digest):
            raise TransferError("TRANSFER_CHUNK_CORRUPT")
        return digest.decode("ascii"), data

    def _writer_scan(self, parts, stream=None):
        # Atomic part publication is the append receipt. No mutable cursor can
        # get ahead of, or lag behind, an acknowledged file after interruption.
        names = []
        for name in os.listdir(parts):
            if re.fullmatch(r"\.tmp-[a-f0-9]{32}", name):
                continue  # An interrupted unpublished write never counts.
            if not re.fullmatch(r"[0-9]{6}\.part", name):
                raise TransferError("WRITER_UNEXPECTED_PART")
            names.append(name)
        names.sort()
        if len(names) > MAX_WRITER_PARTS or names != [f"{i:06d}.part" for i in range(len(names))]:
            raise TransferError("WRITER_SEQUENCE_GAP")
        digest, total = hashlib.sha256(), 0
        for sequence in range(len(names)):
            _, data = self._writer_part(parts, sequence)
            total += len(data)
            if total > MAX_BYTES:
                raise TransferError("TRANSFER_SIZE_LIMIT")
            digest.update(data)
            if stream is not None:
                stream.write(data)
        return len(names), total, digest

    def writer_begin(self, writer_id, metadata):
        checked_writer({"writer_id": writer_id, "metadata": metadata})
        directory = self._writer(writer_id, create=True)
        try:
            _immutable(directory, "metadata.json", canonical(metadata))
            parts = _directory(directory, "parts", create=True, private=True)
            os.close(parts)
        finally:
            os.close(directory)
        return self.writer_status(writer_id)

    def writer_append(self, writer_id, sequence, chunk_sha256, chunk):
        if (type(sequence) is not int or not 0 <= sequence < MAX_WRITER_PARTS
                or not isinstance(chunk, bytes) or not 1 <= len(chunk) <= CHUNK_BYTES
                or not isinstance(chunk_sha256, str) or not HEX.fullmatch(chunk_sha256)
                or sha256(chunk) != chunk_sha256):
            raise TransferError("WRITER_INVALID_APPEND")
        directory = self._writer(writer_id)
        try:
            metadata = self._writer_metadata(directory, writer_id)
            try:
                self._writer_seal(directory, metadata)
            except FileNotFoundError:
                pass
            else:
                raise TransferError("WRITER_SEALED")
            parts = _directory(directory, "parts", private=True)
            try:
                count, total, digest = self._writer_scan(parts)
                if sequence > count:
                    raise TransferError("WRITER_OUT_OF_ORDER")
                if sequence < count:
                    previous_hash, previous = self._writer_part(parts, sequence)
                    if previous_hash != chunk_sha256 or previous != chunk:
                        raise TransferError("TRANSFER_CHUNK_CONFLICT")
                    replayed = True
                else:
                    if total + len(chunk) > MAX_BYTES:
                        raise TransferError("TRANSFER_SIZE_LIMIT")
                    payload = chunk_sha256.encode("ascii") + b"\n" + chunk
                    _publish(parts, f"{sequence:06d}.part", lambda stream: stream.write(payload))
                    count += 1
                    total += len(chunk)
                    digest.update(chunk)
                    replayed = False
            finally:
                os.close(parts)
            return {"ok": True, "state": "OPEN", "writer_id": writer_id, "sequence": sequence,
                    "chunk_sha256": chunk_sha256, "replayed": replayed, "next_sequence": count,
                    "bytes": total, "sha256": digest.hexdigest()}
        finally:
            os.close(directory)

    def writer_status(self, writer_id):
        directory = self._writer(writer_id)
        try:
            metadata = self._writer_metadata(directory, writer_id)
            parts = _directory(directory, "parts", private=True)
            try:
                count, total, digest = self._writer_scan(parts)
                last = None
                if count:
                    last_hash, last_data = self._writer_part(parts, count - 1)
                    last = {"sequence": count - 1, "sha256": last_hash, "bytes": len(last_data)}
            finally:
                os.close(parts)
            result = {"ok": True, "state": "OPEN", "writer_id": writer_id,
                      "writer_metadata": metadata, "next_sequence": count,
                      "bytes": total, "sha256": digest.hexdigest(), "last_append": last}
            try:
                seal = self._writer_seal(directory, metadata)
            except FileNotFoundError:
                return result
            if (seal["parts"] != count or seal["metadata"]["size"] != total
                    or seal["metadata"]["sha256"] != digest.hexdigest()):
                raise TransferError("WRITER_SEAL_CONFLICT")
            result.update(state="SEALED", metadata=seal["metadata"])
            try:
                self._complete(directory, seal["metadata"])
            except FileNotFoundError:
                return result
            result.update(state="READY", artifact=str(self.gitdir / "aaris-terminal/writers" / writer_id / KINDS[metadata["kind"]]))
            return result
        finally:
            os.close(directory)

    def writer_save(self, writer_id, expected_size, expected_sha256):
        metadata = {"schema": 1, "size": expected_size, "sha256": expected_sha256,
                    "chunk_bytes": CHUNK_BYTES, "kind": "data"}
        checked_metadata(metadata)
        directory = self._writer(writer_id)
        try:
            writer_metadata = self._writer_metadata(directory, writer_id)
            metadata["kind"] = writer_metadata["kind"]
            parts = _directory(directory, "parts", private=True)
            try:
                count, total, digest = self._writer_scan(parts)
                if total != expected_size or digest.hexdigest() != expected_sha256:
                    raise TransferError("TRANSFER_HASH_MISMATCH")
                # Wrong SAVE requests leave the draft OPEN. Only a matching
                # complete local mirror can create the immutable seal.
                _immutable(directory, "seal.json", canonical({"metadata": metadata, "parts": count}))
                def assemble(stream):
                    written_count, written_size, written_hash = self._writer_scan(parts, stream)
                    if (written_count != count or written_size != total
                            or written_hash.hexdigest() != expected_sha256):
                        raise TransferError("TRANSFER_HASH_MISMATCH")
                _publish_artifact(directory, metadata, assemble)
            finally:
                os.close(parts)
        finally:
            os.close(directory)
        return self.writer_status(writer_id)

    def writer_verified_python(self, writer_id, expected_sha256):
        directory = self._writer(writer_id)
        try:
            writer_metadata = self._writer_metadata(directory, writer_id)
            try:
                metadata = self._writer_seal(directory, writer_metadata)["metadata"]
                if metadata["kind"] != "python" or expected_sha256 != metadata["sha256"]:
                    raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON")
                data = self._complete(directory, metadata)
            except FileNotFoundError:
                raise TransferError("TRANSFER_NOT_FINALIZED_PYTHON") from None
            return self.gitdir / "aaris-terminal/writers" / writer_id / KINDS["python"], data
        finally:
            os.close(directory)


def install_runtime(project, source, expected_sha256):
    if (not isinstance(source, bytes) or len(source) > 131072
            or not isinstance(expected_sha256, str) or not HEX.fullmatch(expected_sha256)
            or sha256(source) != expected_sha256):
        raise TransferError("TRANSFER_INVALID_RUNTIME")
    with Store(project) as store:
        runtime = _directory(store.root, "runtime", create=True, private=True)
        try:
            version = _directory(runtime, expected_sha256, create=True, private=True)
            try:
                _immutable(version, "terminal_transfer.py", source)
            finally:
                os.close(version)
        finally:
            os.close(runtime)
        return {"ok": True, "state": "RUNTIME_READY", "sha256": expected_sha256,
                "helper_path": str(store.gitdir / "aaris-terminal/runtime" / expected_sha256 / "terminal_transfer.py")}


class Parser(argparse.ArgumentParser):
    def error(self, _message):
        raise TransferError("TRANSFER_INVALID_REQUEST")


def main(argv=None):
    os.umask(0o077)
    parser = Parser(description=__doc__)
    parser.add_argument("--project", required=True)
    parser.add_argument("operation", choices=("begin", "put", "status", "finalize", "execute-python",
                                             "writer-open", "writer-append", "writer-status", "writer-save", "writer-run"))
    parser.add_argument("transfer_id")
    parser.add_argument("values", nargs="*")
    executable = None
    try:
        args = parser.parse_args(argv)
        with Store(args.project) as store:
            if args.operation in ("begin", "writer-open") and len(args.values) == 1:
                if len(args.values[0]) > 1024:
                    raise TransferError("TRANSFER_INVALID_METADATA")
                metadata = json.loads(args.values[0])
                result = (store.begin(metadata, args.transfer_id) if args.operation == "begin"
                          else store.writer_begin(args.transfer_id, metadata))
            elif args.operation in ("put", "writer-append") and 3 <= len(args.values) <= 6:
                index = int(args.values[0])
                pieces = args.values[2:]
                if any(len(piece) > ARG_BYTES for piece in pieces):
                    raise TransferError("TRANSFER_ARGV_LIMIT")
                chunk = base64.b64decode("".join(pieces), validate=True)
                result = (store.put(args.transfer_id, index, args.values[1], chunk) if args.operation == "put"
                          else store.writer_append(args.transfer_id, index, args.values[1], chunk))
            elif args.operation == "status" and not args.values:
                result = store.status(args.transfer_id)
            elif args.operation == "finalize" and not args.values:
                result = store.finalize(args.transfer_id)
            elif args.operation == "execute-python" and len(args.values) == 1:
                executable = store.verified_python(args.transfer_id, args.values[0])
                result = None
            elif args.operation == "writer-status" and not args.values:
                result = store.writer_status(args.transfer_id)
            elif args.operation == "writer-save" and len(args.values) == 2:
                result = store.writer_save(args.transfer_id, int(args.values[0]), args.values[1])
            elif args.operation == "writer-run" and len(args.values) == 1:
                executable = store.writer_verified_python(args.transfer_id, args.values[0])
                result = None
            else:
                raise TransferError("TRANSFER_INVALID_REQUEST")
    except TransferError as error:
        print(json.dumps({"ok": False, "code": error.code}))
        return 2
    except (OSError, ValueError, subprocess.SubprocessError):
        print(json.dumps({"ok": False, "code": "TRANSFER_LOCAL_STATE_UNCONFIRMED"}))
        return 2
    if executable is not None:
        path, data = executable
        # Compile the bytes just verified above, never reopen a mutable path.
        code = compile(data, str(path), "exec")
        sys.argv = [str(path)]
        exec(code, {"__name__": "__main__", "__file__": str(path), "__package__": None})
    else:
        print(json.dumps(result, sort_keys=True, separators=(",", ":")))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
