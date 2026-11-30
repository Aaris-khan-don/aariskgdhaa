#!/usr/bin/env python3
"""Fixed SSH maintenance: resume one verified saved agent, never a handover.

This file is streamed from the reviewed Actions checkout. Credentials remain
on the Codespace. Its caller supplies only verified target names and source
digests; public requests contain the existing opaque power selectors.

After every saved-session/READY/idle check passes, the sole reviewed public
startup anchor may have its world-write bit cleared. Retained descriptors,
source hashes and namespace identities bind that correction to the same file;
all private permissions and all other source bytes remain unchanged.
"""
import contextlib
import errno
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import pwd
import re
import signal
import stat
import time
import types

PROJECT = Path("/workspaces/Unity-Game-Aris")
BROKER_RE = re.compile(r"https://aaris-turbo-unity-game-aris\.[a-z0-9-]+\.workers\.dev\Z")
MACHINE_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{2,119}\Z")
HASH_RE = re.compile(r"[a-f0-9]{64}\Z")
TX_RE = re.compile(r"[a-f0-9]{32}\Z")
SUCCESS = {"AGENT_PROCESS_STARTED", "AGENT_ALREADY_RUNNING"}
REFUSALS = {
    "AGENT_INVALID_REQUEST", "AGENT_SESSION_MISSING", "AGENT_SESSION_UNSAFE",
    "AGENT_SESSION_EXPIRED", "AGENT_SOURCE_MISMATCH", "AGENT_CONTEXT_MISMATCH",
    "AGENT_BUSY", "AGENT_RECONCILIATION_REQUIRED", "AGENT_BACKEND_UNCONFIRMED",
    "AGENT_SESSION_REJECTED", "AGENT_RESUME_OUTCOME_PENDING", "AGENT_UNCONFIRMED",
    "AGENT_STARTUP_SOURCE_CHANGED", "AGENT_STARTUP_REPAIR_REVIEW_REQUIRED",
}
UNSAFE_CONTEXTS = {
    "PRIVATE_LAYOUT", "INSTALL_LOCK", "GENERATION", "TRANSACTION_LOCK",
    "JOURNAL", "STARTUP_SOURCE", "INSTALLED_SOURCE", "SESSION_FILE",
    "AGENT_STATUS", "AGENT_LOG", "AGENT_LOCK",
}
UNSAFE_REASONS = {"SYMLINK_OR_TYPE", "OWNER", "PERMISSIONS", "TOO_LARGE", "OPEN_DENIED", "OUTSIDE_HOME"}
REFUSALS.update("AGENT_SESSION_UNSAFE_" + context + "_" + reason
                for context in UNSAFE_CONTEXTS for reason in UNSAFE_REASONS)


class ResumeRefusal(Exception):
    def __init__(self, code):
        self.code = code
        super().__init__(code)


def unsafe(context, reason):
    # Fixed enums only: no path, ownership ID, credential or exception text.
    if context not in UNSAFE_CONTEXTS or reason not in UNSAFE_REASONS:
        return ResumeRefusal("AGENT_UNCONFIRMED")
    return ResumeRefusal("AGENT_SESSION_UNSAFE_" + context + "_" + reason)


def validate_stat(info, context, forbidden, *, directory=False, limit=None):
    if not (stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode)):
        raise unsafe(context, "SYMLINK_OR_TYPE")
    if info.st_uid != os.geteuid():
        raise unsafe(context, "OWNER")
    if info.st_mode & forbidden:
        raise unsafe(context, "PERMISSIONS")
    if limit is not None and info.st_size > limit:
        raise unsafe(context, "TOO_LARGE")


def private_directory(path, home, context="PRIVATE_LAYOUT"):
    """Validate existing storage; never create it or change permissions."""
    try:
        info = path.lstat()
        validate_stat(info, context, 0o077, directory=True)
        if not path.resolve().is_relative_to(home):
            raise unsafe(context, "OUTSIDE_HOME")
    except FileNotFoundError:
        raise ResumeRefusal("AGENT_SESSION_MISSING") from None
    except OSError:
        raise unsafe(context, "OPEN_DENIED") from None
    return path


def read_file(path, *, private=True, limit=512 * 1024, context="SESSION_FILE"):
    """Private storage stays owner-only; public hash anchors may be shared."""
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except FileNotFoundError:
        raise ResumeRefusal("AGENT_SESSION_MISSING") from None
    except OSError as exc:
        raise unsafe(context, "SYMLINK_OR_TYPE" if exc.errno == errno.ELOOP else "OPEN_DENIED") from None
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(stream.fileno())
        # The sole public caller reads the checkout's startup hook only as an
        # exact-SHA anchor; it never executes these bytes. Shared checkouts can
        # legitimately be group-writable. Installed code and credentials keep
        # the original owner-only mask; world-writable anchors still fail.
        forbidden = 0o077 if private else 0o002
        validate_stat(info, context, forbidden, limit=limit)
        content = stream.read(limit + 1)
        if len(content) > limit:
            raise unsafe(context, "TOO_LARGE")
        return content


def verified_source(path, expected, *, private=True):
    source = read_file(path, private=private,
                       context="INSTALLED_SOURCE" if private else "STARTUP_SOURCE")
    if hashlib.sha256(source).hexdigest() != expected:
        raise ResumeRefusal("AGENT_SOURCE_MISMATCH")
    return source


class StartupAnchor:
    """One retained, reviewed public file; this is not a generic chmod path."""
    LIMIT = 512 * 1024

    def __init__(self, path, descriptor, parents, expected):
        self.path, self.descriptor, self.parents = path, descriptor, parents
        self.expected = expected
        self.identity = None
        self.write_attempted = False

    @staticmethod
    def identity_of(info):
        return info.st_dev, info.st_ino, info.st_uid

    def check_namespace(self):
        try:
            for path, expected in self.parents:
                current = path.lstat()
                if not stat.S_ISDIR(current.st_mode) or self.identity_of(current) != expected:
                    raise ResumeRefusal("AGENT_STARTUP_SOURCE_CHANGED")
            current = self.path.lstat()
            if not stat.S_ISREG(current.st_mode) or self.identity_of(current) != self.identity:
                raise ResumeRefusal("AGENT_STARTUP_SOURCE_CHANGED")
        except OSError:
            raise ResumeRefusal("AGENT_STARTUP_SOURCE_CHANGED") from None

    def inspect(self):
        info = os.fstat(self.descriptor)
        # World-write admission exists only for this fixed hash anchor so that
        # it can be removed after authorization checks. read_file() keeps its
        # original world-write and owner-private rejection masks.
        validate_stat(info, "STARTUP_SOURCE", 0, limit=self.LIMIT)
        if self.identity is None:
            self.identity = self.identity_of(info)
        elif self.identity_of(info) != self.identity:
            raise ResumeRefusal("AGENT_STARTUP_SOURCE_CHANGED")
        self.check_namespace()
        source = os.pread(self.descriptor, self.LIMIT + 1, 0)
        latest = os.fstat(self.descriptor)
        validate_stat(latest, "STARTUP_SOURCE", 0, limit=self.LIMIT)
        if (self.identity_of(latest) != self.identity or len(source) != latest.st_size
                or hashlib.sha256(source).hexdigest() != self.expected):
            raise ResumeRefusal("AGENT_SOURCE_MISMATCH")
        if latest.st_mode & 0o002 and latest.st_nlink != 1:
            # A chmod on a hardlink would change permissions of other aliases.
            raise ResumeRefusal("AGENT_STARTUP_REPAIR_REVIEW_REQUIRED")
        self.check_namespace()
        return latest

    def secure(self):
        # Use fresh bits after the backend reads, not the preflight mode. A
        # concurrent removal of world-write requires no write from us.
        latest = self.inspect()
        if not latest.st_mode & 0o002:
            return False
        corrected = stat.S_IMODE(latest.st_mode) & ~0o002
        self.write_attempted = True
        try:
            os.fchmod(self.descriptor, corrected)
            checked = self.inspect()
            if stat.S_IMODE(checked.st_mode) != corrected or checked.st_nlink != 1:
                raise ResumeRefusal("AGENT_RESUME_OUTCOME_PENDING")
        except Exception:
            # The permission write may already have happened. Never report a
            # preflight/no-write refusal or proceed with an uncertain launch.
            raise ResumeRefusal("AGENT_RESUME_OUTCOME_PENDING") from None
        return True


@contextlib.contextmanager
def reviewed_startup_anchor(project, expected):
    path = project / "Tools/Turbo/ensure_agent.sh"
    if not path.is_absolute() or ".." in path.parts:
        raise ResumeRefusal("AGENT_INVALID_REQUEST")
    with contextlib.ExitStack() as descriptors:
        parents = []
        directory = None
        current_path = Path("/")
        # Walk from the filesystem root with directory descriptors. O_NOFOLLOW
        # on the final file alone would not reject a redirected Tools/Turbo.
        for component in ("/",) + path.parent.parts[1:]:
            try:
                opened = os.open(component, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_NONBLOCK,
                                 dir_fd=directory)
            except OSError as exc:
                raise unsafe("STARTUP_SOURCE", "SYMLINK_OR_TYPE" if exc.errno in (errno.ELOOP, errno.ENOTDIR)
                             else "OPEN_DENIED") from None
            descriptors.callback(os.close, opened)
            directory = opened
            if component != "/":
                current_path = current_path / component
            parents.append((current_path, StartupAnchor.identity_of(os.fstat(opened))))
        try:
            descriptor = os.open("ensure_agent.sh", os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
        except FileNotFoundError:
            raise ResumeRefusal("AGENT_SESSION_MISSING") from None
        except OSError as exc:
            raise unsafe("STARTUP_SOURCE", "SYMLINK_OR_TYPE" if exc.errno == errno.ELOOP else "OPEN_DENIED") from None
        descriptors.callback(os.close, descriptor)
        anchor = StartupAnchor(path, descriptor, parents, expected)
        anchor.inspect()
        yield anchor


def check_log(path):
    if not path.exists() and not path.is_symlink():
        return
    try:
        descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except OSError as exc:
        raise unsafe("AGENT_LOG", "SYMLINK_OR_TYPE" if exc.errno == errno.ELOOP else "OPEN_DENIED") from None
    with os.fdopen(descriptor, "rb") as log:
        info = os.fstat(log.fileno())
        validate_stat(info, "AGENT_LOG", 0o077)


def load_module(name, path, source):
    # Execute exactly the bytes just verified, without import-time pycache or
    # reopening a mutable source path. These modules have no top-level actions.
    module = types.ModuleType(name)
    module.__file__ = str(path)
    exec(compile(source, str(path), "exec"), module.__dict__)
    return module


def read_json(path):
    result = json.loads(read_file(path, limit=128 * 1024, context="JOURNAL"))
    if not isinstance(result, dict):
        raise ResumeRefusal("AGENT_RECONCILIATION_REQUIRED")
    return result


@contextlib.contextmanager
def retained_lock(path, context="INSTALL_LOCK"):
    try:
        descriptor = os.open(path, os.O_RDWR | os.O_NOFOLLOW | os.O_NONBLOCK)
    except FileNotFoundError:
        raise ResumeRefusal("AGENT_SESSION_MISSING") from None
    except OSError as exc:
        raise unsafe(context, "SYMLINK_OR_TYPE" if exc.errno == errno.ELOOP else "OPEN_DENIED") from None
    with os.fdopen(descriptor, "r+b") as held:
        info = os.fstat(held.fileno())
        validate_stat(info, context, 0o077)
        try:
            fcntl.flock(held.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise ResumeRefusal("AGENT_BUSY") from None
        yield


def check_idle_backend(result):
    if not isinstance(result, dict) or result.get("ok") is not True:
        raise ResumeRefusal("AGENT_BACKEND_UNCONFIRMED")
    if any(type(result.get(key)) is not int for key in ("running_jobs", "expired_running_jobs")):
        raise ResumeRefusal("AGENT_BACKEND_UNCONFIRMED")
    if result["running_jobs"] != 0 or result["expired_running_jobs"] != 0:
        raise ResumeRefusal("AGENT_BUSY")


def check_control(result):
    check_idle_backend(result)
    if result.get("paused") is not False:
        raise ResumeRefusal("AGENT_BUSY")


def resume(request, *, home=None, project=PROJECT, clock=time.time):
    expected_keys = {"broker", "machine", "ensure_sha256", "installer_sha256", "agent_sha256"}
    if (not isinstance(request, dict) or set(request) != expected_keys
            or not all(isinstance(value, str) for value in request.values())
            or not BROKER_RE.fullmatch(request["broker"])
            or not MACHINE_RE.fullmatch(request["machine"])
            or not all(HASH_RE.fullmatch(request[key]) for key in expected_keys if key.endswith("_sha256"))):
        raise ResumeRefusal("AGENT_INVALID_REQUEST")
    home = Path(home or pwd.getpwuid(os.geteuid()).pw_dir).resolve()
    config = private_directory(home / ".config/aaris-turbo", home)
    binary = private_directory(home / ".local/share/aaris-turbo", home)
    generations = private_directory(binary / "generations", home)
    transactions = private_directory(config / "transactions", home)

    # Open the retained inode, without O_CREAT. Hold this lock through all
    # journal checks, backend checks and the single launch, so --ensure cannot
    # turn a newly pending transaction into an implicit handover.
    with retained_lock(config / "install.lock"), contextlib.ExitStack() as requests:
        pointer = config / "current"
        if not pointer.is_symlink() or pointer.lstat().st_uid != os.geteuid():
            raise ResumeRefusal("AGENT_CONTEXT_MISMATCH")
        current = pointer.resolve(strict=True)
        if current.parent != generations.resolve() or not TX_RE.fullmatch(current.name):
            raise ResumeRefusal("AGENT_CONTEXT_MISMATCH")
        private_directory(current, home, context="GENERATION")
        txn = current.name
        recorded = None
        for directory in sorted(transactions.iterdir()):
            if not TX_RE.fullmatch(directory.name):
                continue
            private_directory(directory, home)
            # --rollback records intent under request.lock before waiting for
            # install.lock. Retain both locks through launch to close that race.
            request_lock = directory / "request.lock"
            if request_lock.exists() or request_lock.is_symlink() or (directory / "commit.request").exists() or directory.name == txn:
                requests.enter_context(retained_lock(request_lock, context="TRANSACTION_LOCK"))
            journal = read_json(directory / "state.json")
            if journal.get("transaction_id") != directory.name:
                raise ResumeRefusal("AGENT_CONTEXT_MISMATCH")
            if journal.get("state") not in {"READY", "ABORTED", "ROLLED_BACK"}:
                raise ResumeRefusal("AGENT_RECONCILIATION_REQUIRED")
            if journal["state"] != "ABORTED" and not request_lock.exists():
                raise ResumeRefusal("AGENT_RECONCILIATION_REQUIRED")
            if journal["state"] == "READY" and (directory / "rollback.request").exists():
                raise ResumeRefusal("AGENT_RECONCILIATION_REQUIRED")
            if directory.name == txn:
                recorded = journal
        if (recorded is None or recorded.get("state") != "READY"
                or recorded.get("machine") != request["machine"]
                or type(recorded.get("generation")) is not int or recorded["generation"] < 1
                or recorded.get("candidate") != str(current)):
            raise ResumeRefusal("AGENT_CONTEXT_MISMATCH")

        anchor = requests.enter_context(reviewed_startup_anchor(project, request["ensure_sha256"]))
        installer_path = binary / "transaction_install.py"
        installer_source = verified_source(installer_path, request["installer_sha256"])
        verified_source(current / "transaction_install.py", request["installer_sha256"])
        agent_path = current / "agent.py"
        agent_source = verified_source(agent_path, request["agent_sha256"])
        endpoint = read_file(current / "endpoint", limit=512).decode().strip()
        token = read_file(current / "token", limit=128).decode().strip()
        expiry_text = read_file(current / "expires_at", limit=32).decode().strip()
        if endpoint != request["broker"] + "/agent/" + request["machine"] or not HASH_RE.fullmatch(token):
            raise ResumeRefusal("AGENT_CONTEXT_MISMATCH")
        if not re.fullmatch(r"[0-9]{10,12}", expiry_text):
            raise ResumeRefusal("AGENT_SESSION_UNSAFE")
        expiry = int(expiry_text)
        if expiry <= clock() + 60:
            raise ResumeRefusal("AGENT_SESSION_EXPIRED")

        installer = load_module("aaris_saved_installer", installer_path, installer_source)
        agent = load_module("aaris_saved_agent", agent_path, agent_source)
        # Layout.__init__ creates directories/chmods; use its reviewed methods
        # on the existing validated layout without those provisioning effects.
        layout = object.__new__(installer.Layout)
        layout.home, layout.bin, layout.config = home, binary, config
        layout.generations, layout.transactions = generations, transactions
        layout.install_lock = config / "install.lock"
        for status_file in (config / "agent.pid", current / "agent-status.json"):
            if status_file.exists() or status_file.is_symlink():
                read_file(status_file, limit=16384, context="AGENT_STATUS")
        check_log(config / "agent.log")
        try:
            identity = layout.active_agent()
        except installer.InstallError:
            raise ResumeRefusal("AGENT_RECONCILIATION_REQUIRED") from None
        if identity and str(agent_path) not in identity["argv"]:
            raise ResumeRefusal("AGENT_BUSY")
        # A live agent can retain its singleton while PID/status files are
        # absent. Refuse that case before launch_agent can write PID/log files.
        singleton = contextlib.ExitStack()
        requests.callback(singleton.close)
        if not identity:
            singleton.enter_context(retained_lock(config / "agent.lock", context="AGENT_LOCK"))

        bridge = agent.Bridge(endpoint, token)
        try:
            # No ping/next/probe/commit/drain/resume/rollback requests here.
            check_control(bridge.post("control", {"operation": "status", "transaction_id": txn}))
            backend = bridge.transaction(txn, "status")
            check_idle_backend(backend)
            if (backend.get("transaction_protocol") != 1 or backend.get("state") != "ready"
                    or backend.get("selected") is not True or backend.get("machine") != request["machine"]
                    or backend.get("transaction_id") != txn
                    or type(backend.get("generation")) is not int
                    or backend["generation"] != recorded["generation"]
                    or type(backend.get("active_generation")) is not int
                    or backend["active_generation"] != recorded["generation"]
                    or type(backend.get("expires_at")) is not int or backend["expires_at"] != expiry):
                raise ResumeRefusal("AGENT_CONTEXT_MISMATCH")
            check_control(bridge.post("control", {"operation": "status", "transaction_id": txn}))
        except PermissionError:
            raise ResumeRefusal("AGENT_SESSION_REJECTED") from None
        except ResumeRefusal:
            raise
        except Exception:
            raise ResumeRefusal("AGENT_BACKEND_UNCONFIRMED") from None

        if expiry <= clock() + 60:
            raise ResumeRefusal("AGENT_SESSION_EXPIRED")
        already_running = bool(identity and installer.same_process(identity))
        if identity and not already_running:
            singleton.enter_context(retained_lock(config / "agent.lock", context="AGENT_LOCK"))
        # Recheck executable bytes after the network reads. The installer and
        # startup hook share our held lock, so no generation switch can race it.
        verified_source(agent_path, request["agent_sha256"])
        # Every local/private/backend/expiry/lock check has now passed. Secure
        # only the retained public anchor; never execute it or rewrite bytes.
        anchor.secure()
        if already_running:
            return "AGENT_ALREADY_RUNNING"
        try:
            singleton.close()  # The child must acquire this lock itself.
            launched = installer.launch_agent(layout, current)
            if not launched or str(agent_path) not in launched["argv"] or not installer.same_process(launched):
                raise ResumeRefusal("AGENT_RESUME_OUTCOME_PENDING")
        except Exception:
            raise ResumeRefusal("AGENT_RESUME_OUTCOME_PENDING") from None
        return "AGENT_PROCESS_STARTED"


def main(request):
    def deadline(_signum, _frame):
        raise ResumeRefusal("AGENT_RESUME_OUTCOME_PENDING")

    previous = signal.signal(signal.SIGALRM, deadline)
    signal.alarm(55)
    result = "AGENT_UNCONFIRMED"
    try:
        # Even exceptions or unexpected imported-module output stay private.
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            result = resume(request)
    except ResumeRefusal as exc:
        result = exc.code if exc.code in REFUSALS else "AGENT_UNCONFIRMED"
    except Exception:
        result = "AGENT_UNCONFIRMED"
    finally:
        signal.alarm(0)
        signal.signal(signal.SIGALRM, previous)
    if result not in SUCCESS | REFUSALS:
        result = "AGENT_UNCONFIRMED"
    print("AARIS_POWER_" + result, flush=True)
    return 0 if result in SUCCESS else 1
