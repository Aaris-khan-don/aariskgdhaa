#!/usr/bin/env python3
"""Fixed read-only checkout proof, sent over SSH before a new agent grant.

Run through /usr/bin/python3 -I - so no workspace Python module is imported.
This observes the running checkout; it cannot attest what ran during START.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

WORKSPACE = "/workspaces/Unity-Game-Aris"
STARTUP_FILES = (".devcontainer/minimal-ubuntu/devcontainer.json", "Tools/Turbo/ensure_agent.sh")
FILE_LIMIT = 1024 * 1024
SOURCE_RE = re.compile(r"[0-9a-f]{40}\Z")


class ProbeFailure(Exception):
    def __init__(self, code="LOCAL_CHECKOUT_UNCONFIRMED"):
        self.code = code
        super().__init__(code)


def open_directory(path, *, parent=None):
    return os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC,
                   dir_fd=parent)


def open_root(root):
    """Reject symlinks in the root and every parent; retain an anchored fd."""
    if not root.startswith("/") or os.path.normpath(root) != root or root == "/":
        raise ProbeFailure()
    current = open_directory("/")
    try:
        for component in Path(root).parts[1:]:
            child = open_directory(component, parent=current)
            os.close(current)
            current = child
        return current
    except BaseException:
        os.close(current)
        raise


def git_snapshot(root, root_fd):
    # rev-parse reads refs/objects only. Do not inherit a redirected Git worktree,
    # replacement objects, an fsmonitor command or optional write/lock settings.
    env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
    env.update({"GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_SYSTEM": "/dev/null",
                "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_OPTIONAL_LOCKS": "0",
                "GIT_NO_LAZY_FETCH": "1", "GIT_TERMINAL_PROMPT": "0", "LC_ALL": "C",
                "PATH": "/usr/bin:/bin"})
    result = subprocess.run([
        "/usr/bin/git", "--no-optional-locks", "--no-replace-objects",
        "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null",
        "rev-parse", "--show-toplevel", "--verify", "HEAD^{commit}"],
        cwd="/proc/self/fd/" + str(root_fd), pass_fds=(root_fd,), env=env,
        stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        timeout=10, text=True)
    if result.returncode or len(result.stdout) > 8192:
        raise ProbeFailure()
    rows = result.stdout.splitlines()
    if len(rows) != 2 or rows[0] != root or not SOURCE_RE.fullmatch(rows[1]):
        raise ProbeFailure()
    return rows[1]


def startup_hashes(root_fd):
    result = {}
    for path in STARTUP_FILES:
        parent = os.dup(root_fd)
        descriptor = None
        try:
            parts = path.split("/")
            for component in parts[:-1]:
                child = open_directory(component, parent=parent)
                os.close(parent)
                parent = child
            descriptor = os.open(parts[-1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK
                                 | os.O_CLOEXEC, dir_fd=parent)
            before = os.fstat(descriptor)
            if not stat.S_ISREG(before.st_mode) or not 0 < before.st_size <= FILE_LIMIT:
                raise ProbeFailure("LOCAL_STARTUP_CONTENT_CHANGED")
            content = bytearray()
            while len(content) <= FILE_LIMIT:
                chunk = os.read(descriptor, min(65536, FILE_LIMIT + 1 - len(content)))
                if not chunk:
                    break
                content.extend(chunk)
            after = os.fstat(descriptor)
            fields = ("st_dev", "st_ino", "st_size", "st_mtime_ns", "st_ctime_ns")
            if (len(content) != before.st_size
                    or any(getattr(before, key) != getattr(after, key) for key in fields)):
                raise ProbeFailure("LOCAL_STARTUP_CONTENT_CHANGED")
            result[path] = {"sha256": hashlib.sha256(content).hexdigest(), "size": len(content)}
        except OSError:
            raise ProbeFailure("LOCAL_STARTUP_CONTENT_CHANGED") from None
        finally:
            if descriptor is not None:
                os.close(descriptor)
            os.close(parent)
    return result


def inspect_checkout(root):
    root = os.fspath(root)
    descriptor = None
    try:
        descriptor = open_root(root)
        # The selected ordinary Codespace checkout must not redirect its Git
        # metadata through a worktree pointer or a symlink outside this root.
        git_dir = open_directory(".git", parent=descriptor)
        os.close(git_dir)
        before = git_snapshot(root, descriptor)
        files = startup_hashes(descriptor)
        after = git_snapshot(root, descriptor)
        if before != after or files != startup_hashes(descriptor):
            raise ProbeFailure()
        checked = open_root(root)
        try:
            original, current = os.fstat(descriptor), os.fstat(checked)
            if (original.st_dev, original.st_ino) != (current.st_dev, current.st_ino):
                raise ProbeFailure()
        finally:
            os.close(checked)
        return {"version": 1, "root": root, "head": after, "files": files}
    except (OSError, ValueError, subprocess.SubprocessError):
        raise ProbeFailure() from None
    finally:
        if descriptor is not None:
            os.close(descriptor)


def main():
    try:
        result = inspect_checkout(WORKSPACE)
    except ProbeFailure as exc:
        print(json.dumps({"version": 1, "error": exc.code}, separators=(",", ":")))
        return 1
    print(json.dumps(result, separators=(",", ":")))
    return 0


if __name__ == "__main__":
    sys.exit(main())
