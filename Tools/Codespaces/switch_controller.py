#!/usr/bin/env python3
"""Termux CCF/CD controller. Fixed source, recoverable phases, private credentials.

Only structured allowlisted events enter the shareable error box. Provider logs,
OAuth links/codes and credentials never do. A process lock serializes mutations;
its inode is intentionally retained so unlink/open races cannot split the lock.
"""
import argparse
import base64
from collections import deque
import contextlib
import fcntl
import hashlib
import http.client
import json
import math
import os
from pathlib import Path
import re
import secrets
import shlex
import shutil
import signal
import socket
import ssl
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT.parent / "Turbo"))
import cd_handoff
from device_oauth_parse import safe_auth_url
from main_repository import DEFAULT_MAIN, LOGIN_RE, MainRepository, validate_ref

# GitHub Actions and the Worker trust the installed runtime. The project source
# selected by MAIN is independently pinned per Codespace operation.
CANONICAL = DEFAULT_MAIN.repository
REPOSITORY_ID = DEFAULT_MAIN.repository_id
OWNER_ID = DEFAULT_MAIN.owner_id
BRANCH = DEFAULT_MAIN.branch
HOST_REPO_NAME = CANONICAL.split("/")[1]
BROKER_RE = re.compile(r"https://aaris-turbo-unity-game-aris\.[a-z0-9-]+\.workers\.dev\Z")
MACHINE_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{2,119}\Z")
SHA_RE = re.compile(r"[0-9a-f]{40}\Z")
OP_RE = re.compile(r"[0-9a-f]{32}\Z")
HOST_SELECTION_COMMAND = "codespace_selection"
CODESPACE_OPEN_STATES = {
    "Available", "Created", "Provisioning", "Queued", "Starting", "Shutdown",
    "Stopped", "ShuttingDown", "Rebuilding", "Updating", "Awaiting",
}
MINIMAL_DEVCONTAINER = ".devcontainer/minimal-ubuntu/devcontainer.json"
MINIMAL_DEVCONTAINER_BLOB = "e2d51687c2dd7ac89f2561aeef25b941492c1023"
CONTAINER_WATCH_SECONDS = 480
CONTAINER_MESSAGES = {
    "CODESPACE_CONTAINER_PENDING": "GitHub के rebuild की पुष्टि बाकी है। CD --resume उसी request की स्थिति जाँचेगा।",
    "CODESPACE_CONTAINER_DECLINED": "Rebuild स्थगित है। तैयार होने पर CD --resume चलाएँ।",
    "CODESPACE_CONTAINER_BUILD_FAILED": "GitHub ने container दोबारा नहीं बनाया। इसका नवीनतम creation log देखें। नए recovery attempt की पुष्टि होने पर CD --resume फिर rebuild का विकल्प देगा।",
    "CODESPACE_CONTAINER_REVIEW": "इस Codespace की पहचान या startup files की जाँच ज़रूरी है। इसका creation log और devcontainer देखें।",
    "CODESPACE_CONTAINER_UNCONFIRMED": "GitHub पर इस rebuild का परिणाम अस्पष्ट है। इसी Codespace का creation log देखें। अगली जाँच कोई नया rebuild नहीं भेजेगी।",
    "CODESPACE_CONTAINER_REJECTED": "GitHub ने rebuild अस्वीकार किया। Hosting खाते की Codespaces अनुमति, quota और billing देखें।",
    "SUPPORTED_UBUNTU_2204_REQUIRED": "इस project के लिए Ubuntu 22.04 चाहिए। चुने हुए Codespace की devcontainer configuration और creation log देखें।",
}
GITHUB_DEVICE_URL = "https://github.com/login/device"
CF_PREPARATION_RELEASES = {
    "2c81c2853955ee47a6b26414c7ab0d277665a100",
    "69bdf4b44017dad0aa8944802f5b799a9ea3fb2a",
    "030f57edff82bed9f593e81fc337115885f98644",
    "ab7067b6bbcaba06e58e3f639cc5438b02d17dc6",
}
CF_CONFIG_READ_RELEASE = "afe39ddbc3397e8aab571944eab5a77077b21465"
CF_BROWSER_CALLBACK_RELEASES = {
    CF_CONFIG_READ_RELEASE,
    "8ff95725ed64672e0ddd7b65a7dba298f9c7ad06",
}
CF_EDGE_PROBE_CONTROLLER_BLOBS = {
    "4a04543caa3cc7d919afc1fe517640211da1e852",
}
CD_COMPATIBLE_RESUME_RELEASES = {
    "583c261603e2a658b0749b0588948687d7621887",
    "44cf1258c233efc6c170fe712d5f54edb2cb4e74",
    "bca452a808cc04260bea451f15d6ccf729e2dcec",
    "b2e343a03991dad73ebc6700906b8fe1999a2bfc",
    "ab57f7b3d4179176b56b3a51ff00f5e6837f8cc0",
    "2ae2d54f4b2de31c41c34ba37e060c69e00f0ab8",  # same bootstrap/install/provision contract
}
# The same reviewed runtime can occur at many game-only commit SHAs.
# These Git blob identities were reviewed against the unchanged transaction
# installer, bootstrap and project provisioner. Never execute an old release
# merely because its enclosing Unity commit was not enumerated.
CD_RUNTIME_CONTRACT = 1
CD_COMPATIBLE_CONTROLLER_BLOBS = {
    "c21bcfb61a15e5b999200e70f944342270066075",  # pre-selection CD
    "e8f2eb25430a2592d9e9d290b9d88bd72f6b0c53",
    "b7234cc1a9b437ee6612b917fc62e4f2895b5fd7",  # separate selection
    "11670654d40cda8b0456ce74ab182a25fe3d2bf6",
    "9a43d053021bbb959e4eee1a5e212778aa7549b1",  # interrupted-handover recovery
    "ac8fe5fac5708cbb73e7a827b12f2b70e430851b",  # reviewed 2ae2d54 legacy release
}
CD_SELECTION_CONTROLLER_BLOBS = CD_COMPATIBLE_CONTROLLER_BLOBS - {
    "c21bcfb61a15e5b999200e70f944342270066075",
    "e8f2eb25430a2592d9e9d290b9d88bd72f6b0c53",
}
HANDOVER_TERMINAL = {"READY", "FAILED", "ABORTED", "ROLLED_BACK", "ROLLBACK_FAILED",
                     "RECONCILE_REQUIRED", "NOT_FOUND"}
HANDOVER_PENDING = {"STAGED", "PREPARED", "DRAINING", "WAITING_FOR_NETWORK",
                    "CUTOVER_REQUESTED", "VERIFYING_AGENT", "ROLLBACK_REQUESTED", "ROLLBACK_DRAINING"}
# Cover the broker's 90 s heartbeat window even when STOP has just completed.
# This budget only limits observation. Eligibility always comes from the broker.
HANDOVER_RECHECK_SECONDS = 105
HANDOVER_RECHECK_INTERVAL = 10
# The owner may stop an idle predecessor while the phone is already watching.
HANDOVER_STOP_GRACE_SECONDS = 60
HANDOVER_ERRORS = {"ACTIVE_CONFIGURATION_CHANGED", "COMMITTED_GENERATION_POINTER_MISMATCH",
                   "JOB_COMPLETION_UNCONFIRMED", "LEGACY_BROKER_UPGRADE_REQUIRED",
                   "READY_AGENT_NOT_RUNNING", "ACTIVE_TARGET_CHANGED", "BACKEND_RECONCILIATION_REQUIRED",
                   "PREVIOUS_SESSION_EXPIRED", "TLS_CERTIFICATE_VERIFICATION_FAILED",
                   "COMMIT_NOT_REQUESTED", "PROTOCOLCONFLICT", "PERMISSIONERROR",
                   "OSERROR", "VALUEERROR", "RUNTIMEERROR", "ROLLBACK_OUTCOME_UNKNOWN",
                   "ROLLBACK_AGENT_OWNERSHIP_MISMATCH", "AGENT_PID_OWNERSHIP_MISMATCH"}
CF_EDGE_WAIT_SECONDS = 90
CF_PROBE_TIMEOUT_SECONDS = 12
CF_PROBE_RESPONSE_BYTES = 16 * 1024
CF_PROBE_INPUT_BYTES = 1024
CF_PROBE_OUTPUT_BYTES = CF_PROBE_RESPONSE_BYTES + 2048
CF_RETRYABLE_EDGE_STATUSES = (401, 404, 408, 429, 500, 502, 503, 504)
CF_RETRYABLE_PROBE_FAILURES = {"BROKER_DNS_FAILED", "BROKER_TIMEOUT", "BROKER_CONNECTION_FAILED"}
CF_PROBE_FAILURES = CF_RETRYABLE_PROBE_FAILURES | {
    "BROKER_HTTP_FAILED", "BROKER_TLS_FAILED", "BROKER_INVALID_JSON", "BROKER_INVALID_ENCODING",
    "BROKER_RESPONSE_TOO_LARGE", "BROKER_REDIRECT_REFUSED", "BROKER_PROOF_INPUT_INVALID",
    "BROKER_PROOF_RESPONSE_INVALID",
}
CF_FAILURES = {
    "AARIS_CF_LOGIN_ACCESS_DENIED": "CF_LOGIN_ACCESS_DENIED",
    "AARIS_CF_LOGIN_CODE_EXPIRED": "CF_LOGIN_CODE_EXPIRED",
    "AARIS_CF_LOGIN_CONNECTION_FAILED": "CF_LOGIN_CONNECTION_FAILED",
    "AARIS_CF_LOGIN_PROVIDER_REJECTED": "CF_LOGIN_PROVIDER_REJECTED",
    "AARIS_CF_LOGIN_APPROVAL_UNCONFIRMED": "CF_LOGIN_APPROVAL_UNCONFIRMED",
    "AARIS_CF_LOGIN_HTTP_REJECTED": "CF_LOGIN_HTTP_REJECTED",
    "AARIS_CF_LOGIN_TLS_FAILED": "CF_LOGIN_TLS_FAILED",
    "AARIS_CF_LOGIN_CALLBACK_UNAVAILABLE": "CF_LOGIN_CALLBACK_UNAVAILABLE",
    "AARIS_CF_LOGIN_INVALID_RESPONSE": "CF_LOGIN_INVALID_RESPONSE",
    "AARIS_CF_LOGIN_TOKEN_EXCHANGE_FAILED": "CF_LOGIN_TOKEN_EXCHANGE_FAILED",
    "AARIS_CF_LOGIN_WRANGLER_FAILED": "CF_LOGIN_WRANGLER_FAILED",
    "AARIS_CF_LOGIN_PROMPT_TIMEOUT": "CF_LOGIN_PROMPT_TIMEOUT",
    "AARIS_CF_LOGIN_CALLBACK_NOT_RECEIVED": "CF_LOGIN_CALLBACK_NOT_RECEIVED",
    "AARIS_CF_LOGIN_TOKEN_EXCHANGE_TIMEOUT": "CF_LOGIN_TOKEN_EXCHANGE_TIMEOUT",
    "AARIS_CF_LOGIN_DEVICE_CONFIRMATION_TIMEOUT": "CF_LOGIN_DEVICE_CONFIRMATION_TIMEOUT",
    "AARIS_CF_LOGIN_TOKEN_REJECTED": "CF_LOGIN_TOKEN_REJECTED",
    "AARIS_CF_IDENTITY_VERIFY_FAILED": "CF_IDENTITY_VERIFY_FAILED",
    "AARIS_CF_NO_AUTHORIZED_CLOUDFLARE_ACCOUNT": "CF_NO_AUTHORIZED_ACCOUNT",
    "AARIS_CF_ACCOUNT_NOT_AUTHORIZED": "CF_ACCOUNT_NOT_AUTHORIZED",
    "AARIS_CF_STAGED_OAUTH_CREDENTIAL_UNAVAILABLE": "CF_LOGIN_PROFILE_MISSING",
    "AARIS_CF_LINUX_GUEST_SHELL_UNAVAILABLE": "CF_LINUX_GUEST_SHELL_UNAVAILABLE",
    "AARIS_CF_LINUX_PACKAGE_DISK_FULL": "CF_LINUX_PACKAGE_DISK_FULL",
    "AARIS_CF_LINUX_PACKAGE_DPKG_INTERRUPTED": "CF_LINUX_PACKAGE_DPKG_INTERRUPTED",
    "AARIS_CF_LINUX_PACKAGE_LOCKED": "CF_LINUX_PACKAGE_LOCKED",
    "AARIS_CF_LINUX_PACKAGE_NETWORK_FAILED": "CF_LINUX_PACKAGE_NETWORK_FAILED",
    "AARIS_CF_NODE_ARCHIVE_FETCH_FAILED": "CF_NODE_DOWNLOAD_FAILED",
    "AARIS_CF_DOWNLOAD_NETWORK_FAILED": "CF_GITHUB_SOURCE_DOWNLOAD_FAILED",
    "AARIS_CF_TERMUX_REQUIRED": "RUN_IN_ANDROID_TERMUX",
    "AARIS_CF_DEPLOY_OUTCOME_UNKNOWN_RETRY_STATUS": "CF_DEPLOY_OUTCOME_UNCONFIRMED",
    "AARIS_CF_SECRET_NAMES_VERIFY_FAILED": "CF_SECRET_NAMES_UNCONFIRMED",
}
CF_EVENT_STAGES = {
    "LINUX_RUNNER_PACKAGE_INSTALL", "RUNNER_CAPABILITIES", "LINUX_RUNNER_INSTALL",
    "LINUX_PACKAGES", "LINUX_PACKAGES_RECOVER", "LINUX_RUNNER_VERIFY", "LINUX_DEPLOY",
    "NODE_VERIFY", "NODE_ARCHIVE_FETCH",
    "WRANGLER_PREPARE", "WRANGLER_VERIFY", "BROWSER_LOGIN", "CALLBACK_LOGIN", "IDENTITY_VERIFY", "DEPLOY_PREFLIGHT",
    "LINUX_GUEST_RECOVERY",
    "DEPLOY", "SECRET_NAMES_VERIFY", "WATCH_KEY_INSTALL", "PROBE_KEY_INSTALL",
}
CF_EVENTS = {"AARIS_CF_" + stage + "_" + outcome for stage in CF_EVENT_STAGES
             for outcome in ("STARTED", "PASSED", "FAILED")} | {
    "AARIS_CF_" + name for name in ("DOWNLOAD_RETRY", "GITHUB_CONTENTS_USED", "NODE_DOWNLOAD_STARTED", "NODE_DOWNLOAD_RESUMING",
    "NODE_SHA256_VERIFIED", "WRANGLER_CACHE_REUSED", "WORKER_PREFLIGHT_REUSED", "LINUX_PACKAGES_CACHE_REUSED",
    "HTTPS_PROPAGATION_PENDING", "API_READ_RETRY", "EXISTING_WATCH_KEY_PRESERVED",
    "LOGIN_CONNECTION_RETRY", "LOGIN_DEVICE_FALLBACK",
    "DEPLOYED_AUTHENTICATED_STORAGE_CHECK_REQUIRED", "OPEN_OFFICIAL_URL_MANUALLY",
    "PROFILE_SELECTED", "LOCAL_ABORT_RECEIPTS_PRESERVED")} | CF_FAILURES.keys()
CF_PROGRESS = {
    "AARIS_CF_LOGIN_WAITING_CALLBACK": "Cloudflare में Allow करें। फ़ोन पर ब्राउज़र का जवाब आने की प्रतीक्षा है",
    "AARIS_CF_CALLBACK_RECEIVED": "ब्राउज़र का जवाब मिला। Cloudflare token की पुष्टि हो रही है",
    "AARIS_CF_LOGIN_WAITING_DEVICE": "Cloudflare device approval की पुष्टि बाकी है",
    "AARIS_CF_IDENTITY_VERIFY_STARTED": "अभी अधिकृत Cloudflare खातों की जाँच हो रही है",
    "AARIS_CF_IDENTITY_VERIFY_PASSED": "Cloudflare खाते की अनुमति सत्यापित",
    "AARIS_CF_DEPLOY_STARTED": "चुने हुए Cloudflare खाते में Worker deploy हो रहा है",
    "AARIS_CF_DEPLOY_PASSED": "Cloudflare Worker deploy हो गया",
}
BOOTSTRAP_ERRORS = frozenset("""
TURBO_BROKER_UPGRADE_REQUIRED_RUN_CCF TURBO_CANDIDATE_CREDENTIAL_INVALID
TURBO_CANDIDATE_CREDENTIAL_MISSING TURBO_CANDIDATE_EXPIRY_INVALID
TURBO_CANDIDATE_GENERATION_INVALID TURBO_CANDIDATE_GRANT_MISMATCH
TURBO_CANONICAL_MAIN_UNCONFIRMED TURBO_CANONICAL_OWNER_REQUIRED
TURBO_CANONICAL_SOURCE_REQUIRED TURBO_CHECKOUT_SOURCE_MISMATCH
TURBO_CODESPACE_ACCOUNT_MISMATCH TURBO_CODESPACE_UNSAFE_OR_FAILED_STATE
TURBO_DUPLICATE_CREATION_REQUIRES_REVIEW TURBO_EXACT_MACHINE_NOT_FOUND
TURBO_EXACT_MACHINE_SELECTION_REQUIRED TURBO_EXISTING_STARTUP_REVIEW_REQUIRED
TURBO_EXPECTED_HOST_REQUIRED TURBO_HOST_CREDENTIAL_MISSING TURBO_HTTP_REQUEST_FAILED
TURBO_INSTALL_FAILED_BEFORE_STAGING TURBO_INVALID_BROKER
TURBO_INVALID_CANDIDATE_SECRET_NAME TURBO_INVALID_MACHINE
TURBO_INVALID_MACHINE_RESPONSE TURBO_INVALID_TRANSACTION
TURBO_MACHINE_LIST_REQUIRES_EXACT_REVIEW TURBO_MACHINE_NOT_CANONICAL_FORK
TURBO_MACHINE_REPOSITORY_REJECTED TURBO_MINIMAL_DEVCONTAINER_UNCONFIRMED
TURBO_NETWORK_OR_RESPONSE_UNCONFIRMED TURBO_OIDC_CLAIMS_REJECTED
TURBO_OIDC_INVALID TURBO_OIDC_SCOPE_OR_EXPIRY_REJECTED
TURBO_PROVIDER_COMMAND_FAILED TURBO_PROVIDER_OUTCOME_UNCONFIRMED
TURBO_PROVIDER_RATE_LIMITED TURBO_PROVIDER_REQUEST_REJECTED
TURBO_PROVIDER_RESPONSE_UNCONFIRMED TURBO_PROVIDER_WRITE_OUTCOME_UNCONFIRMED
TURBO_REMOTE_GENERATION_MISMATCH TURBO_REMOTE_INVOCATION_INVALID
TURBO_REMOTE_STATE_UNRECOGNIZED TURBO_REMOTE_STATUS_INVALID
TURBO_REMOTE_TRANSACTION_MISMATCH TURBO_REQUIRED_MACHINE_TYPE_UNAVAILABLE
TURBO_SOURCE_NOT_CANONICAL_MAIN_HISTORY TURBO_UNITY_FIRST_DEVCONTAINER_REQUIRED
TURBO_USE_SAFE_START_NOT_IMPLICIT_RESTART TURBO_TRANSACTION_RECONCILE_REQUIRED
TURBO_TRANSACTION_ROLLBACK_FAILED TURBO_TRANSACTION_ABORTED
TURBO_TRANSACTION_ROLLED_BACK TURBO_TRANSACTION_FAILED
""".split())
STARTUP_REVIEW_REASONS = {
    "MISSING_SELECTION_PROVENANCE", "SELECTION_IDENTITY_INVALID", "HOST_IDENTITY_CHANGED",
    "DEVCONTAINER_UNREVIEWED", "GIT_STATE_UNCONFIRMED", "LOCAL_CHANGES_PRESENT",
    "GIT_REF_UNREVIEWED", "STARTUP_SOURCE_UNCONFIRMED", "STARTUP_CONTENT_CHANGED",
    "STARTUP_HISTORY_UNCONFIRMED", "PROVIDER_METADATA_CHANGED",
    "LOCAL_CHECKOUT_UNCONFIRMED", "LOCAL_STARTUP_CONTENT_CHANGED",
}


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        # A provider must never redirect a bearer credential to a different host.
        return None


class SetupError(Exception):
    def __init__(self, code, *, rc=1, http=0, cause=None, startup_reason=None):
        self.code, self.rc, self.http = code, rc, http
        self.cause = cause if isinstance(cause, str) and cause in CF_PROBE_FAILURES else None
        self.startup_reason = (startup_reason if isinstance(startup_reason, str)
                               and startup_reason in STARTUP_REVIEW_REASONS else None)
        super().__init__(code)


class Cancelled(Exception):
    def __init__(self, signum=signal.SIGINT):
        self.signum = signum


def broker_proof_child_command():
    return [sys.executable, "-I", str(Path(__file__).resolve()), "--internal-broker-proof"]


def validate_broker_proof_input(url, bearer, data, timeout):
    if (not isinstance(url, str) or not url.endswith("/broker/check")
            or not BROKER_RE.fullmatch(url.removesuffix("/broker/check"))
            or not isinstance(bearer, str) or not re.fullmatch(r"[0-9a-f]{64}", bearer)
            or not isinstance(data, dict) or set(data) != {"nonce"}
            or not isinstance(data["nonce"], str) or not OP_RE.fullmatch(data["nonce"])
            or type(timeout) not in (int, float) or not math.isfinite(timeout)
            or not 0 < timeout <= CF_PROBE_TIMEOUT_SECONDS):
        raise SetupError("BROKER_PROOF_INPUT_INVALID")


def broker_proof_http_status(output):
    match = re.match(rb"AARIS_BROKER_HTTP_STATUS=([1-5][0-9]{2})\n", output)
    return int(match.group(1)) if match else 0


def private_dir(path):
    path = Path(path)
    if path.is_symlink():
        raise SetupError("UNSAFE_PRIVATE_DIRECTORY")
    path.mkdir(parents=True, exist_ok=True, mode=0o700)
    if path.stat().st_uid != os.getuid():
        raise SetupError("PRIVATE_DIRECTORY_OWNER_MISMATCH")
    path.chmod(0o700)
    return path


def atomic_json(path, value):
    path = Path(path)
    private_dir(path.parent)
    if path.is_symlink():
        raise SetupError("UNSAFE_STATE_SYMLINK")
    fd, name = tempfile.mkstemp(prefix=".state-", dir=path.parent)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as stream:
            os.fchmod(stream.fileno(), 0o600)
            json.dump(value, stream, ensure_ascii=True, sort_keys=True)
            stream.write("\n")
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(name, path)
        directory = os.open(path.parent, os.O_RDONLY)
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
    finally:
        with contextlib.suppress(FileNotFoundError):
            os.unlink(name)


def read_json(path, default=None):
    try:
        if Path(path).is_symlink():
            raise SetupError("UNSAFE_STATE_SYMLINK")
        return json.loads(Path(path).read_text())
    except FileNotFoundError:
        return {} if default is None else default
    except ValueError:
        raise SetupError("STATE_INVALID_PRESERVED_FOR_RECOVERY") from None


class Lock:
    def __init__(self, path):
        self.path, self.fd = Path(path), None

    def acquire(self):
        private_dir(self.path.parent)
        self.fd = os.open(self.path, os.O_RDWR | os.O_CREAT | os.O_CLOEXEC | os.O_NOFOLLOW, 0o600)
        try:
            fcntl.flock(self.fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            os.close(self.fd)
            self.fd = None
            return False
        return True

    def close(self):
        if self.fd is not None:
            fcntl.flock(self.fd, fcntl.LOCK_UN)
            os.close(self.fd)
            self.fd = None


class Reporter:
    def __init__(self, stream=None):
        self.stream = stream or sys.stdout
        self.events = deque(maxlen=15)
        self.step = "START"
        self.started = time.monotonic()

    def event(self, code, text, *, passed=False):
        if not re.fullmatch(r"[A-Z][A-Z0-9_]{1,95}", code):
            raise ValueError("Only fixed event codes may enter diagnostics")
        self.step = code
        elapsed = round(time.monotonic() - self.started, 1)
        self.events.append(f"{elapsed:.1f}s {code} {'PASS' if passed else 'RUNNING'}")
        print(f"{'✅' if passed else '⏳'} {text} ({elapsed:.1f}s)", file=self.stream, flush=True)

    def note(self, text):
        print(text, file=self.stream, flush=True)

    def error(self, failure, *, terminal_verified=False):
        # Never interpolate provider stderr, URLs, arbitrary exception text or env.
        code = failure.code if re.fullmatch(r"[A-Z][A-Z0-9_]{1,119}", failure.code) else "UNCLASSIFIED_SETUP_FAILURE"
        if code.startswith("CODESPACE_CONTAINER_") or code == "SUPPORTED_UBUNTU_2204_REQUIRED":
            print("\n⏸ Unity setup रुका है। " + CONTAINER_MESSAGES.get(code, "इस Codespace की devcontainer configuration और creation log देखें।"), file=self.stream)
        elif terminal_verified:
            print("\n❌ आगे का setup रुका। Cloudflare terminal का verified handover सेव है। CD --resume से आगे बढ़ें।", file=self.stream)
        else:
            print("\n❌ Setup रुका; पूरा setup दोबारा शुरू न करें। वही command resume करेगी.", file=self.stream)
        print("--- COPY FOR CHATGPT ---", file=self.stream)
        print("canonical=" + CANONICAL + " branch=" + BRANCH, file=self.stream)
        print("failed_step=" + self.step, file=self.stream)
        print("reason=" + code, file=self.stream)
        print("exit_code=" + str(int(failure.rc)) + " http_status=" + str(int(failure.http)), file=self.stream)
        if failure.cause:
            print("broker_failure=" + failure.cause, file=self.stream)
        if failure.startup_reason:
            print("startup_review=" + failure.startup_reason, file=self.stream)
        if terminal_verified:
            print("terminal_handover=VERIFIED", file=self.stream)
        for event in self.events:
            print(event, file=self.stream)
        print("--- END COPY ---", file=self.stream, flush=True)


class Runner:
    def __init__(self, folder, reporter):
        self.folder = private_dir(folder)
        self.reporter = reporter
        self.children = set()
        self.counter = 0

    def stop_owned(self):
        children = list(self.children)
        for child in children:
            if child.poll() is None:
                with contextlib.suppress(ProcessLookupError):
                    os.killpg(child.pid, signal.SIGTERM)
        # The nested Linux runner has its own 10-second cooperative shutdown.
        # Allow it to stop its owned process groups before escalating this group.
        limit = time.monotonic() + 25
        while any(p.poll() is None for p in children) and time.monotonic() < limit:
            time.sleep(0.05)
        for child in children:
            if child.poll() is None:
                with contextlib.suppress(ProcessLookupError):
                    os.killpg(child.pid, signal.SIGKILL)
            with contextlib.suppress(Exception):
                child.wait(timeout=2)
            self.children.discard(child)

    def run(self, argv, *, env=None, data=None, interactive=False, on_line=None, check=True, transport_limit=None):
        self.counter += 1
        raw_path = self.folder / f"private-{self.counter}.log"
        input_file = None
        if data is not None:
            input_file = tempfile.TemporaryFile()
            input_file.write(data.encode() if isinstance(data, str) else data)
            input_file.seek(0)
        with raw_path.open("wb") as raw:
            raw_path.chmod(0o600)
            child = subprocess.Popen(argv, env=env, stdin=input_file if input_file else (None if interactive else subprocess.DEVNULL),
                                     stdout=None if interactive else raw, stderr=None if interactive else subprocess.STDOUT,
                                     start_new_session=True, close_fds=True)
            self.children.add(child)
            offset, remainder, last_notice = 0, "", time.monotonic()
            launched = last_notice
            try:
                while child.poll() is None:
                    if transport_limit and time.monotonic() - launched > transport_limit:
                        self.stop_owned()
                        raise SetupError("TRANSPORT_OUTCOME_UNCONFIRMED", rc=75)
                    if on_line:
                        offset, remainder = self._events(raw_path, offset, remainder, on_line)
                    if not interactive and not on_line and time.monotonic() - last_notice > 30:
                        self.reporter.note("⏳ काम जारी है; दूसरी copy शुरू करने की जरूरत नहीं।")
                        last_notice = time.monotonic()
                    time.sleep(0.1)
                if on_line:
                    self._events(raw_path, offset, remainder, on_line, final=True)
                rc = child.wait()
            except BaseException:
                self.stop_owned()
                raise
            finally:
                self.children.discard(child)
                if input_file:
                    input_file.close()
        output = raw_path.read_bytes()[-2_000_000:].decode("utf-8", "replace") if not interactive else ""
        if rc and check:
            http = 0
            match = re.search(r"HTTP (\d{3})", output)
            if match:
                http = int(match.group(1))
            code = "PROVIDER_COMMAND_FAILED"
            for pattern, reason in ((r"no space left|disk.*full", "DISK_SPACE_REQUIRED"),
                                    (r"quota|billing|spending limit", "PROVIDER_QUOTA_OR_BILLING"),
                                    (r"401|authentication.*failed|bad credentials", "AUTHORIZATION_REQUIRED"),
                                    (r"403|permission denied", "ACCESS_DENIED"),
                                    (r"resolve|timed out|connection reset|network", "NETWORK_RETRY_REQUIRED")):
                if re.search(pattern, output, re.I):
                    code = reason
                    break
            raise SetupError(code, rc=rc if rc > 0 else 128 - rc, http=http)
        return rc, output

    @staticmethod
    def _events(path, offset, remainder, callback, final=False):
        with path.open("rb") as source:
            source.seek(offset)
            chunk = source.read()
            offset = source.tell()
        value = remainder + chunk.decode("utf-8", "replace")
        lines = value.split("\n")
        remainder = lines.pop()
        if final and remainder:
            lines.append(remainder)
            remainder = ""
        for line in lines:
            callback(line.rstrip("\r"))
        return offset, remainder


class Controller:
    def __init__(self, base=None, reporter=None):
        self.base = private_dir(base or Path.home() / ".config/aaris-ai/repos/1476186335")
        self.reporter = reporter or Reporter()
        self.verified_users = {}
        self.config_file = self.base / "control.json"
        self.config = read_json(self.config_file, {"schema": 1, "canonical": CANONICAL, "branch": BRANCH})
        if self.config.get("canonical") != CANONICAL or self.config.get("branch") != BRANCH:
            raise SetupError("CANONICAL_CENTER_MISMATCH")
        self.op = None
        self.container = {}
        # Saved-host resume and terminal-only control reuse saved authorization;
        # neither may open a GitHub or Cloudflare account-selection flow.
        self.terminal_only = False
        self.saved_handover = False
        self.detach_stale = False
        self.lock = Lock((self.base if base is not None else private_dir(Path.home() / ".config/aaris-ai")) / "switch.lock")
        self.scratch = Path(tempfile.mkdtemp(prefix="aaris-switch-", dir=os.environ.get("TMPDIR")))
        self.scratch.chmod(0o700)
        self.runner = Runner(self.scratch, self.reporter)

    def close(self):
        self.runner.stop_owned()
        self.lock.close()
        shutil.rmtree(self.scratch, ignore_errors=True)

    def save(self):
        if self.op and self.op.get("command") == HOST_SELECTION_COMMAND:
            atomic_json(self.selection_path(self.op["id"]), self.op)
            atomic_json(self.config_file, self.config)
            return
        if self.op:
            atomic_json(self.base / "operations" / self.op["id"] / "operation.json", self.op)
        atomic_json(self.config_file, self.config)

    def phase(self, name, text, passed=False):
        self.op["phase"] = name
        self.save()
        self.reporter.event(name, text, passed=passed)
        if self.op.get("command") == "codespace" and name in (
                "PROJECT_SETUP", "GIT_ACCESS_READY", "PROJECT_PROVISION", "PROJECT_READY"):
            self.record_project_checkpoint(name)

    def checkpoint_path(self, target):
        return self.base / "work" / cd_handoff.project_key(target) / "checkpoint.json"

    def record_project_checkpoint(self, phase):
        target = self.project_target()
        revision = self.op.get("project_sha")
        if not SHA_RE.fullmatch(str(revision)) or not re.fullmatch(r"[A-Z][A-Z0-9_]{0,79}", str(phase)):
            return
        record = {"target": target.receipt(), "project_sha": revision, "phase": phase,
                  "operation": self.op["id"], "observed_at": int(time.time())}
        atomic_json(self.checkpoint_path(target), record)
        # A private session log of observed milestones. Never copy process
        # output, tokens, agent generations or license state into the handoff.
        history = self.op.setdefault("checkpoint_history", [])
        if not history or history[-1]["phase"] != phase:
            history.append({"phase": phase, "observed_at": record["observed_at"]})
            self.save()

    def portable_project_checkpoint(self, target):
        record = read_json(self.checkpoint_path(target))
        if not record:
            # Upgrade an installation whose only external checkpoint was the
            # Termux project journal. Its path, grants and machine flags stay local.
            ident = self.config.get("project_operation")
            if not isinstance(ident, str) or not OP_RE.fullmatch(ident):
                return {}
            previous = read_json(self.base / "operations" / ident / "operation.json")
            if (not isinstance(previous, dict) or previous.get("id") != ident
                    or previous.get("command") != "codespace" or previous.get("committed") is not True
                    or previous.get("project_target", DEFAULT_MAIN.receipt()) != target.receipt()
                    or not SHA_RE.fullmatch(str(previous.get("project_sha", "")))):
                return {}
            record = {"target": target.receipt(), "project_sha": previous["project_sha"],
                      "phase": previous.get("phase", "PROJECT_SETUP"), "operation": ident}
            if isinstance(record["phase"], str) and re.fullmatch(r"[A-Z][A-Z0-9_]{0,79}", record["phase"]):
                atomic_json(self.checkpoint_path(target), record)
        if (not isinstance(record, dict) or record.get("target") != target.receipt()
                or not SHA_RE.fullmatch(str(record.get("project_sha", "")))
                or not OP_RE.fullmatch(str(record.get("operation", "")))
                or not re.fullmatch(r"[A-Z][A-Z0-9_]{0,79}", str(record.get("phase", "")))):
            raise SetupError("PORTABLE_CHECKPOINT_INVALID")
        return {key: record[key] for key in ("project_sha", "operation", "phase")}

    def restore_handoff(self):
        target = self.project_target()
        checkpoint = self.portable_project_checkpoint(target)
        try:
            files = cd_handoff.snapshot(self, target, checkpoint, SetupError)
        except (ValueError, TypeError, KeyError):
            raise SetupError("PORTABLE_HANDOFF_SOURCE_INVALID") from None
        data = json.dumps(files, ensure_ascii=False, sort_keys=True)
        if len(data.encode()) > 2 * 1024 * 1024:
            raise SetupError("PORTABLE_HANDOFF_TOO_LARGE")
        digest = hashlib.sha256(data.encode()).hexdigest()
        atomic_json(self.checkpoint_path(target).with_name("documents.json"), files)
        machine = self.op["machine"]
        rc, result = self.gh(["codespace", "ssh", "-c", machine, "--",
                              "/usr/bin/python3 -I -c " + shlex.quote(cd_handoff.RECEIVER)],
                             self.hosting_profile(), data=data, check=False, transport_limit=60)
        if rc or result.strip() != digest:
            raise SetupError("SELECTED_HOST_HANDOFF_DELIVERY_UNCONFIRMED", rc=rc or 1)
        if checkpoint and checkpoint["operation"] != self.op["id"]:
            self.op.setdefault("resumed_checkpoint", checkpoint)
            if not self.op.get("project_sha") and checkpoint["phase"] != "PROJECT_READY":
                self.op["project_sha"] = checkpoint["project_sha"]
        self.op["handoff_digest"] = digest
        self.save()
        self.reporter.note("चुनी हुई मशीन पर AGENTS.md, काम के नोट्स और बाहरी checkpoint मिल गए।")

    def profile_env(self, profile):
        env = {k: v for k, v in os.environ.items() if k not in ("GH_TOKEN", "GITHUB_TOKEN", "GH_CONFIG_DIR", "GH_HOST", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN")}
        env["GH_CONFIG_DIR"] = str(profile)
        env["GH_HOST"] = "github.com"
        env["GH_PROMPT_DISABLED"] = "1"
        env["GH_NO_UPDATE_NOTIFIER"] = "1"
        return env

    def gh(self, args, profile=None, **kwargs):
        if self.saved_handover or self.terminal_only:
            # Keep the transport pinned even on cancellation and reconciliation.
            # An interrupted CD selection may still inventory the newly logged-in account.
            if self.op and self.op.get("command") == "codespace":
                chosen = self.read_codespace_selection("codespace_selected") or self.config.get("active") or {}
                machine = chosen.get("machine")
                if args[:1] == ["codespace"]:
                    if (not machine or args[1:3] not in (["ssh", "-c"], ["rebuild", "-c"])
                            or len(args) < 4 or args[3] != machine):
                        raise SetupError("TERMINAL_SAVED_SELECTION_CHANGED")
                if args[:1] == ["api"] and any(arg.startswith("user/codespaces") and
                        arg != "user/codespaces/" + str(machine) for arg in args):
                    raise SetupError("TERMINAL_SAVED_SELECTION_CHANGED")
        return self.runner.run(["gh", *args], env=self.profile_env(profile or self.master()), **kwargs)

    def master(self):
        return self.config.get("master_profile", str(self.base / "master-gh"))

    def gh_json(self, args, profile=None, **kwargs):
        _, out = self.gh(args, profile, **kwargs)
        try:
            return json.loads(out)
        except ValueError:
            raise SetupError("GITHUB_RESPONSE_UNCONFIRMED") from None

    def github_user(self, profile):
        rc, out = self.gh(["api", "user"], profile, check=False)
        if rc:
            if re.search(r"no such host|could not resolve|timed out|timeout|network is unreachable|"
                         r"connection (?:refused|reset)|HTTP (?:429|50[0-4])", out, re.I):
                raise SetupError("GITHUB_LOGIN_NETWORK_RETRY", rc=rc)
            return {}
        try:
            user = json.loads(out)
            if not LOGIN_RE.fullmatch(user.get("login", "")) or type(user.get("id")) is not int:
                raise ValueError()
        except (ValueError, TypeError, AttributeError):
            raise SetupError("GITHUB_LOGIN_IDENTITY_INVALID") from None
        return user

    def auth(self, profile, *, owner=None, fresh=False, automatic_browser=False):
        profile = private_dir(profile)
        user = self.github_user(profile) if not fresh else {}
        if not user or (owner and user["login"].lower() != owner.lower()):
            if self.terminal_only or self.saved_handover:
                raise SetupError("SAVED_GITHUB_AUTHORIZATION_REQUIRED_NO_LOGIN")
            self.reporter.note("GitHub browser में " + (owner or "चुने हुए Codespace hosting account") + " से login करें।")
            env = self.profile_env(profile)
            env.pop("GH_PROMPT_DISABLED", None)
            # gh may configure its Git credential helper after saving the
            # login. Give that write a real private file, even after a prior
            # installer exported GIT_CONFIG_GLOBAL=/dev/null.
            git_config = profile / "gitconfig"
            if git_config.is_symlink() or (git_config.exists() and not git_config.is_file()):
                raise SetupError("UNSAFE_GITHUB_PROFILE_GIT_CONFIG")
            fd = os.open(git_config, os.O_WRONLY | os.O_CREAT | os.O_NOFOLLOW, 0o600)
            os.close(fd)
            env["GIT_CONFIG_GLOBAL"] = str(git_config)
            command = ["gh", "auth", "login", "-h", "github.com", "-p", "https", "-w",
                       "-s", "repo,workflow" if owner else "codespace,repo"]
            if automatic_browser:
                # In noninteractive mode the official CLI prints its code and
                # URL without prompting for Enter. Open only GitHub's device page.
                env.update(GH_PROMPT_DISABLED="1", NO_COLOR="1")
                env.pop("GH_DEBUG", None)
                env.pop("DEBUG", None)
                self.runner.run(command, env=env, on_line=self.open_github_device_login)
            else:
                self.runner.run(command, env=env, interactive=True)
            user = self.github_user(profile)
        if not user:
            raise SetupError("GITHUB_LOGIN_IDENTITY_INVALID")
        login = user["login"]
        if owner and login.lower() != owner.lower():
            raise SetupError("CANONICAL_OWNER_LOGIN_REQUIRED")
        self.verified_users[str(profile)] = user
        return login

    def open_github_device_login(self, line):
        code = re.fullmatch(r"!?[ \t]*First copy your one-time code: ([A-Z0-9]{4}-[A-Z0-9]{4})", line)
        if code:
            self.reporter.note("GitHub का one-time code " + code[1])
        if line != "Open this URL to continue in your web browser: " + GITHUB_DEVICE_URL:
            return
        self.reporter.note("GitHub login " + GITHUB_DEVICE_URL)
        opener = shutil.which("termux-open-url")
        if opener:
            try:
                subprocess.run([opener, GITHUB_DEVICE_URL], stdin=subprocess.DEVNULL,
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=4, check=False)
            except (OSError, subprocess.TimeoutExpired):
                pass

    def verify_main_access(self, repository, branch, profile, expected=None):
        repo = self.gh_json(["api", "repos/" + repository], profile)
        permissions = repo.get("permissions") or {}
        is_admin = permissions.get("admin")
        if is_admin is None:
            permission = self.gh_json(["repo", "view", repository, "--json", "viewerPermission"], profile)
            is_admin = permission.get("viewerPermission") == "ADMIN"
        if is_admin is not True:
            raise SetupError("CANONICAL_REPOSITORY_ADMIN_REQUIRED")
        user = self.verified_users.get(str(profile)) or self.github_user(profile)
        try:
            target = MainRepository(repo["full_name"], repo["id"], repo["owner"]["id"], branch)
            if (target.repository.lower() != repository.lower()
                    or (user.get("login") or "").lower() != target.owner.lower()
                    or user.get("id") != target.owner_id or (expected and target != expected)):
                raise ValueError()
        except (KeyError, TypeError, ValueError, AttributeError):
            raise SetupError("CANONICAL_NUMERIC_IDENTITY_MISMATCH") from None
        return target

    def ensure_master(self, *, allow_login=True):
        profile = self.master()
        if not allow_login and not Path(profile).is_dir():
            return False
        if not Path(profile).exists():
            legacy = Path.home() / ".config/gh"
            if legacy.exists():
                user = self.github_user(legacy)
                if user.get("login", "").lower() == DEFAULT_MAIN.owner:
                    profile = str(legacy)
        if allow_login:
            self.auth(profile, owner=DEFAULT_MAIN.owner)
        else:
            user = self.github_user(profile)
            if user.get("login", "").lower() != DEFAULT_MAIN.owner:
                return False
            self.verified_users[str(profile)] = user
        self.verify_main_access(CANONICAL, BRANCH, profile, DEFAULT_MAIN)
        self.config["master_profile"] = str(profile)
        self.save()
        return True

    def main_selection(self):
        value = self.config.get("main_selection")
        return MainRepository(**value) if value is not None else DEFAULT_MAIN

    def project_target(self):
        if self.op and self.op.get("command") == "codespace":
            value = self.op.get("project_target")
            return MainRepository(**value) if value is not None else DEFAULT_MAIN
        return self.main_selection()

    def main_profile(self, repository):
        if repository.lower() == CANONICAL.lower():
            return self.master()
        owner, name = repository.lower().split("/")
        return str(self.base / "main-gh" / owner / name)

    def latest_sha(self, target):
        _, out = self.gh(["api", f"repos/{target.repository}/git/ref/heads/{target.branch}",
                          "--jq", ".object.sha"], self.main_profile(target.repository))
        if not SHA_RE.fullmatch(out.strip()):
            raise SetupError("CANONICAL_MAIN_SHA_INVALID")
        return out.strip()

    def change_main(self, repository=None, branch=None):
        current = self.main_selection()
        repository = repository or current.repository
        branch = branch or (current.branch if current.repository.lower() == repository.lower() else BRANCH)
        try:
            validate_ref(repository, branch)
        except ValueError:
            raise SetupError("MAIN_INVALID_OWNER_REPOSITORY_OR_BRANCH", rc=2) from None
        changed = (repository.lower(), branch) != (current.repository.lower(), current.branch)

        if repository.lower() == CANONICAL.lower():
            self.ensure_master()
            target = MainRepository(CANONICAL, REPOSITORY_ID, OWNER_ID, branch)
        else:
            profile = self.main_profile(repository)
            self.auth(profile, owner=repository.split("/")[0])
            target = self.verify_main_access(repository, branch, profile, current if not changed else None)
        ref = urllib.parse.quote("refs/heads/" + target.branch, safe="")
        _, project_file_sha = self.gh(["api",
            f"repos/{target.repository}/contents/ProjectSettings/ProjectVersion.txt?ref={ref}",
            "--jq", ".sha"], self.main_profile(target.repository))
        if not SHA_RE.fullmatch(project_file_sha.strip()):
            raise SetupError("CANONICAL_PROJECT_VERSION_FILE_UNCONFIRMED")
        self.config["main_selection"] = target.receipt()
        self.save()
        self.reporter.event("MAIN_SELECTED", f"Main GitHub: {target.repository} / {target.branch}", passed=True)
        if changed:
            ident = self.config.get("project_operation", self.config.get("operation", ""))
            if OP_RE.fullmatch(ident):
                previous = read_json(self.base / "operations" / ident / "operation.json")
                if previous and previous.get("command") == "codespace" and previous.get("status") not in ("COMPLETE", "CANCELLED"):
                    self.reporter.note("अधूरा CD अपने तय Git revision से जारी रहेगा। नई selection अगले नए CD पर लगेगी।")

    def installed_sha(self):
        receipt = ROOT.parent.parent / "SOURCE_SHA"
        if receipt.is_file() and not receipt.is_symlink():
            value = receipt.read_text().strip()
            if SHA_RE.fullmatch(value):
                return value
        raise SetupError("IMMUTABLE_RELEASE_RECEIPT_MISSING_RUN_INSTALLER")

    def can_upgrade_cf_preparation(self, runtime):
        # These releases journal before every Cloudflare write. Keep the
        # operation, any pinned account and Worker SHA on a pre-deploy upgrade.
        last_error = str(self.op.get("last_error", ""))
        browser_release = runtime in CF_BROWSER_CALLBACK_RELEASES
        if (runtime not in CF_PREPARATION_RELEASES and not browser_release
                or self.op.get("command") != "cf" or self.op.get("phase") != "CF_PREPARE"
                or self.op.get("status") != "PAUSED"
                or not (last_error.startswith("CF_LOGIN_") or last_error in (
                    "CF_PREPARATION_FAILED", "CF_GITHUB_SOURCE_DOWNLOAD_FAILED", "CF_LINUX_PACKAGE_NETWORK_FAILED")
                        or (browser_release and not last_error))
                or not self.op.get("cf_preparation_started")
                or any(self.op.get(key) for key in ("candidate", "committed", "dispatch_sent", "commit_requested"))):
            return False
        state = Path(os.environ.get("AARIS_CF_RUNNER_STATE") or
                     Path.home() / ".local/share/aaris-cf-runner/repos/1476186335")
        directory = state / "operations" / self.op["id"]
        phone = self.base / "operations" / self.op["id"]
        if (os.path.lexists(phone / "cf-candidate.json")
                or any(os.path.lexists(directory / name) for name in ("phase.json", "result.json", "abort.json"))):
            return False
        try:
            account_path = directory / "account.json"
            if os.path.lexists(account_path):
                account = read_json(account_path).get("account_id", "")
                if not browser_release or not isinstance(account, str) or not OP_RE.fullmatch(account):
                    return False
            deploy_log = directory / "linux_deploy.private.log"
            if not os.path.lexists(deploy_log):
                return (not os.path.lexists(directory / "plan.json")
                        and (directory / "linux_packages.private.log").is_file())
            plan = read_json(directory / "plan.json")
            if (plan.get("source_sha") != self.op.get("source_sha")
                    or plan.get("operation_id") != self.op["id"]):
                return False
            events = set(deploy_log.read_text(errors="replace").splitlines())
        except (OSError, ValueError, TypeError, AttributeError, SetupError):
            return False
        local_failures = {"AARIS_CF_BROWSER_LOGIN_FAILED", "AARIS_CF_CALLBACK_LOGIN_FAILED",
                          "AARIS_CF_DOWNLOAD_NETWORK_FAILED"}
        if browser_release:
            local_failures.add("AARIS_CF_CALLBACK_LOGIN_STARTED")
        return bool(local_failures & events) and "AARIS_CF_DEPLOY_STARTED" not in events

    def can_upgrade_cf_config_read(self, runtime):
        # This release can stop after the broker proof and before handover.
        # Update the local reader while retaining the proven deployment identity.
        return (runtime == CF_CONFIG_READ_RELEASE
                and self.op.get("command") == "cf"
                and self.op.get("phase") == "CF_BROKER_VERIFIED"
                and self.op.get("status") == "PAUSED"
                and self.op.get("last_error") == "CANONICAL_CONFIG_READ_UNCONFIRMED"
                and not any(self.op.get(key) for key in
                            ("committed", "dispatch_sent", "remote_prepared", "commit_requested", "agent_ready"))
                and self.cf_candidate_matches(self.op.get("candidate")))

    def can_upgrade_cf_edge_probe(self, runtime):
        # Only the reviewed post-deploy journal may adopt the new local reader.
        # The Worker, account, original source and credential remain unchanged.
        if (self.op.get("command") != "cf" or self.op.get("phase") != "CF_PREPARE"
                or self.op.get("status") != "PAUSED"
                or self.op.get("last_error") != "CF_EDGE_VERIFICATION_PENDING"
                or not self.op.get("cf_preparation_started")
                or any(self.op.get(key) for key in (
                    "candidate", "committed", "dispatch_sent", "remote_prepared", "commit_requested",
                    "agent_ready", "credential_staged", "credential_secret", "run_id", "handover_state"))
                or self.saved_controller_blob(runtime) not in CF_EDGE_PROBE_CONTROLLER_BLOBS):
            return False
        try:
            receipt = read_json(self.base / "operations" / self.op["id"] / "cf-candidate.json")
            if not self.cf_candidate_matches(receipt):
                return False
            self.saved_probe_token()
        except (SetupError, OSError, ValueError, TypeError):
            return False
        return True

    def saved_controller_blob(self, source):
        if not SHA_RE.fullmatch(str(source)):
            return None
        releases = Path.home() / ".local/share/aaris-termux/repos/1476186335/releases"
        release = releases / source
        script = release / "Tools/Codespaces/switch_controller.py"
        receipt = release / "SOURCE_SHA"
        try:
            if (release.is_symlink() or script.is_symlink() or receipt.is_symlink()
                    or script.resolve() != release.resolve() / "Tools/Codespaces/switch_controller.py"
                    or receipt.read_text().strip() != source):
                return None
            data = script.read_bytes()
            return hashlib.sha1(b"blob " + str(len(data)).encode("ascii") + bytes([0]) + data).hexdigest()
        except (OSError, ValueError):
            return None

    def resume_pinned_runtime(self, command, resume):
        is_cd = command == "codespace" and (self.op.get("command") == HOST_SELECTION_COMMAND
                    or (resume and self.op.get("command") == "codespace"))
        if is_cd and "cd_runtime_contract" in self.op and (
                type(self.op["cd_runtime_contract"]) is not int
                or self.op["cd_runtime_contract"] != CD_RUNTIME_CONTRACT):
            # A known source/blob may identify a receipt with no contract, but
            # must never overwrite an explicitly different journal schema.
            raise SetupError("CD_SAVED_RUNTIME_MIGRATION_REVIEW_REQUIRED")
        source = self.op.get("runtime_sha") or self.op.get("source_sha")
        if not source:
            if command == "codespace" and self.op.get("command") == "codespace":
                self.op["cd_runtime_contract"] = CD_RUNTIME_CONTRACT
                self.save()
            return
        installed = self.installed_sha()
        if command == "cf":
            receipt = read_json(self.base / "operations" / self.op["id"] / "cf-candidate.json")
            if (self.op.get("cf_preparation_started") or self.op.get("candidate") or isinstance(receipt, dict)
                    and receipt.get("state") == "CF_DEPLOYED_DO_PROBE_PENDING"):
                # Do not re-exec an old implementation that might replace a
                # lost probe credential after a deployment already occurred.
                self.saved_probe_token()
        if source == installed:
            if is_cd and self.op.get("cd_runtime_contract") != CD_RUNTIME_CONTRACT:
                self.op["cd_runtime_contract"] = CD_RUNTIME_CONTRACT
                self.save()
            return
        if command == "cf" and (self.can_upgrade_cf_preparation(source)
                                or self.can_upgrade_cf_config_read(source)
                                or self.can_upgrade_cf_edge_probe(source)):
            self.op["runtime_sha"] = installed
            self.save()
            self.reporter.note("सहेजा हुआ Cloudflare switch नए updater से जारी है।")
            return
        if is_cd:
            allowed = (CD_SELECTION_CONTROLLER_BLOBS if self.op.get("command") == HOST_SELECTION_COMMAND
                       else CD_COMPATIBLE_CONTROLLER_BLOBS)
            # Newly written receipts explicitly identify the stable journal
            # contract; historical receipts need the reviewed code identity.
            compatible = (self.op.get("cd_runtime_contract") == CD_RUNTIME_CONTRACT
                          or source in CD_COMPATIBLE_RESUME_RELEASES
                          or self.saved_controller_blob(source) in allowed)
            if not compatible:
                self.reporter.note("Saved runtime SHA: " + source)
                raise SetupError("CD_SAVED_RUNTIME_MIGRATION_REVIEW_REQUIRED")
            self.op["runtime_sha"] = installed
            self.op["cd_runtime_contract"] = CD_RUNTIME_CONTRACT
            self.save()
            self.reporter.note("✅ Saved CD receipt नए compatible controller में जारी है; original source और project SHA सुरक्षित हैं।")
            return
        releases = Path.home() / ".local/share/aaris-termux/repos/1476186335/releases"
        release = releases / source
        script = release / "Tools/Codespaces/switch_controller.py"
        if (not script.is_file() or not script.resolve().is_relative_to(releases.resolve())
                or (release / "SOURCE_SHA").read_text().strip() != source):
            raise SetupError("SAVED_RUNTIME_RELEASE_MISSING")
        self.reporter.note("इस अधूरे operation की मूल verified script version से resume हो रहा है।")
        self.close()
        os.execv(sys.executable, [sys.executable, str(script), command] + (["--resume"] if resume else []))

    def selected_machine_differs(self, op, selection):
        return bool(selection and op.get("machine") and
                    (op["machine"] != selection["machine"] or
                     (op.get("hosting_login") and
                      op["hosting_login"].lower() != selection["hosting_login"].lower())))

    def active_terminal_operation(self, selection):
        """Read the committed terminal receipt independently of project progress."""
        active = self.config.get("active") or {}
        if not active:
            return {}
        if not isinstance(active, dict) or not MACHINE_RE.fullmatch(str(active.get("machine", ""))):
            raise SetupError("ACTIVE_TERMINAL_RECEIPT_INVALID")
        if self.selected_machine_differs(active, selection):
            return {}
        desired = self.config.get("desired_broker") or {}
        if desired.get("broker_url") and desired["broker_url"] != active.get("broker_url"):
            return {}  # A separately verified new broker is intentionally pending.
        ident = active.get("operation", "")
        if (not OP_RE.fullmatch(str(ident)) or not BROKER_RE.fullmatch(str(active.get("broker_url", "")))
                or not LOGIN_RE.fullmatch(str(active.get("hosting_login", "")))
                or not isinstance(active.get("hosting_profile"), str) or not active["hosting_profile"]):
            raise SetupError("ACTIVE_TERMINAL_RECEIPT_INVALID")
        receipt = read_json(self.base / "operations" / ident / "operation.json")
        if (not isinstance(receipt, dict) or receipt.get("id") != ident
                or receipt.get("command") != "codespace" or receipt.get("committed") is not True
                or receipt.get("agent_ready") is not True or receipt.get("status") == "CANCELLED"
                or receipt.get("machine") != active["machine"]
                or receipt.get("broker_url") != active["broker_url"]
                or str(receipt.get("hosting_login", "")).lower() != active["hosting_login"].lower()
                or receipt.get("hosting_profile") != active["hosting_profile"]
                or (selection and receipt.get("hosting_user_id") is not None
                    and receipt["hosting_user_id"] != selection.get("hosting_user_id"))):
            raise SetupError("ACTIVE_TERMINAL_RECEIPT_INVALID")
        before = self.op
        try:
            self.op = receipt
            self.validate_operation()
        finally:
            self.op = before
        return receipt

    def unfinished_project_operation(self, machine):
        ident = self.config.get("project_operation", "")
        if not ident or not MACHINE_RE.fullmatch(str(machine)):
            return {}
        if not OP_RE.fullmatch(str(ident)):
            raise SetupError("PROJECT_SETUP_RECEIPT_INVALID")
        project = read_json(self.base / "operations" / ident / "operation.json")
        if not isinstance(project, dict) or not project or project.get("id") != ident:
            raise SetupError("PROJECT_SETUP_RECEIPT_INVALID")
        if (project.get("command") != "codespace" or project.get("committed") is not True
                or project.get("status") in (None, "COMPLETE", "CANCELLED")
                or project.get("machine") != machine):
            return {}
        before = self.op
        try:
            self.op = project
            self.validate_operation()
        finally:
            self.op = before
        return project

    def saved_pre_agent_retry(self, previous, selection):
        """Carry provenance from a definitely failed attempt, never its writes."""
        if (not previous or not selection or previous.get("status") != "CANCELLED"
                or previous.get("command") != "codespace" or not previous.get("pre_agent_failure")
                or previous.get("codespace_selection_id") != selection.get("id")
                or previous.get("machine") != selection.get("machine")
                or previous.get("hosting_login") != selection.get("hosting_login")
                or previous.get("hosting_profile") != selection.get("hosting_profile")):
            return {}
        receipt = previous["pre_agent_failure"]
        source = previous.get("bootstrap_source_sha", previous.get("source_sha"))
        if (not isinstance(receipt, dict) or previous.get("pre_agent_failure_safe") is not True
                or not isinstance(source, str) or not SHA_RE.fullmatch(source)
                or previous.get("dispatch_sent") is not True
                or type(previous.get("run_id")) is not int or previous["run_id"] < 1
                or any(previous.get(key) for key in ("remote_prepared", "commit_requested", "agent_ready", "committed"))
                or type(receipt.get("version")) is not int or receipt["version"] != 1
                or receipt.get("canonical") != CANONICAL or receipt.get("repository_id") != REPOSITORY_ID
                or receipt.get("actor_id") != OWNER_ID or receipt.get("transaction_id") != previous.get("id")
                or receipt.get("source_sha") != source or receipt.get("hosting_login") != selection["hosting_login"]
                or receipt.get("machine") != selection["machine"] or receipt.get("agent_prepare_sent") is not False
                or receipt.get("retry_safe") is not True
                or receipt.get("create_outcome") not in ("NOT_REQUESTED", "REJECTED", "CONFIRMED")
                or receipt.get("start_outcome") not in ("NOT_REQUESTED", "REJECTED", "CONFIRMED")
                or receipt.get("error") not in BOOTSTRAP_ERRORS
                or previous.get("hosting_user_id", selection["hosting_user_id"]) != selection["hosting_user_id"]):
            raise SetupError("PRE_AGENT_FAILURE_RECONCILIATION_REQUIRED")
        current = self.op
        try:
            self.op = previous
            self.validate_operation()
        finally:
            self.op = current
        result = {key: previous[key] for key in ("source_sha", "project_sha", "project_target", "project_dir",
                                                     "prior_broker_transitions") if key in previous}
        result["bootstrap_retry"] = {"operation_id": previous["id"], "run_id": previous["run_id"],
                                     "source_sha": source, "error": receipt["error"]}
        return result

    def load_operation(self, command, resume=False):
        selection = self.read_codespace_selection("codespace_selected") if resume and command == "codespace" else {}
        pending = self.config.get("operation")
        prior_transitions = []
        old = read_json(self.base / "operations" / pending / "operation.json") if (
            isinstance(pending, str) and OP_RE.fullmatch(pending)) else {}
        saved_control = command == "codespace" and resume and (self.saved_handover or self.terminal_only)
        if saved_control:
            if pending and (not isinstance(pending, str) or not OP_RE.fullmatch(pending)
                            or not isinstance(old, dict) or not old):
                raise SetupError("PENDING_OPERATION_RECEIPT_INVALID")
            # Never replace an unresolved agent transaction with a historical
            # active receipt. Rebuild journals likewise retain their normal flow.
            unresolved = old and old.get("status") not in ("COMPLETE", "CANCELLED") and old.get("committed") is not True
            if not unresolved and not old.get("container_rebuild"):
                active_config = self.config.get("active") or {}
                if not isinstance(active_config, dict):
                    raise SetupError("ACTIVE_TERMINAL_RECEIPT_INVALID")
                machine = selection.get("machine") or active_config.get("machine")
                project = self.unfinished_project_operation(machine)
                if (project.get("container_rebuild") and active_config.get("operation")
                        != project["container_rebuild"].get("handover")):
                    self.op = project
                    self.config["operation"] = project["id"]
                    self.save()
                    return
                active = self.active_terminal_operation(selection)
                if active:
                    self.op = active
                    self.config["operation"] = active["id"]
                    self.save()
                    return
        if pending and OP_RE.fullmatch(pending):
            if old and old.get("status") not in ("COMPLETE", "CANCELLED"):
                if old.get("command") != command:
                    if old.get("committed") and old.get("command") == "codespace" and command == "cf":
                        # Provisioning has its own remote lock and journal. A
                        # completed connection must not trap the owner in an
                        # expired Unity login before they can rotate Cloudflare.
                        self.config["project_operation"] = old["id"]
                    else:
                        raise SetupError("OTHER_SWITCH_PENDING_USE_ITS_ORIGINAL_COMMAND")
                else:
                    self.op = old
                    self.validate_operation()
                    different = self.selected_machine_differs(old, selection)
                    if different and old.get("committed"):
                        # Old provisioning remains intact; new selection is
                        # intentional, so do not reopen its Unity monitor.
                        self.config["project_operation"] = old["id"]
                        self.save()
                    elif different and not self.agent_request_recorded(old):
                        prior_transitions = list(old.get("prior_broker_transitions", []))
                        # No remote request was sent. Retire only this journal.
                        self.op["status"] = "CANCELLED"
                        self.cleanup_secret()
                        self.save()
                    elif different and self.saved_handover:
                        # A different machine gets its own signed preparation immediately.
                        # A prepare-only workflow cannot commit itself. Reconcile an actual
                        # outstanding cutover from the broker only, before new publication.
                        prior_transitions = list(old.get("prior_broker_transitions", []))
                        if any(old.get(key, False) is not False for key in (
                                "commit_requested", "agent_ready", "terminal_detach_intent")):
                            prior_transitions.append(old["id"])
                        elif old.get("remote_prepared") is True:
                            # The saved workflow finished reading its one-use secret.
                            self.cleanup_secret()
                            self.save()
                    elif different and self.terminal_only:
                        # A newly selected host must not require SSH or login
                        # to an obsolete candidate that never became active.
                        # Only an authenticated pre-commit broker abort permits
                        # retirement; an active/unknown candidate still blocks.
                        self.retire_superseded_candidate()
                    else:
                        self.reporter.note("अधूरा operation resume हो रहा है; नया duplicate switch नहीं बनेगा।")
                        return
        if saved_control and not prior_transitions:
            active = self.active_terminal_operation(selection)
            if active:
                self.op = active
                self.config["operation"] = active["id"]
                self.save()
                return
        project_id = self.config.get("project_operation", "")
        if command == "codespace" and not saved_control and OP_RE.fullmatch(project_id):
            project = read_json(self.base / "operations" / project_id / "operation.json")
            if (project.get("status") not in (None, "COMPLETE", "CANCELLED") and project.get("committed")
                    and project.get("machine") == (self.config.get("active") or {}).get("machine")
                    and (not selection or project.get("machine") == selection.get("machine"))
                    and (self.config.get("desired_broker") or {}).get("state") == "CONNECTED"):
                self.op = project
                self.validate_operation()
                self.config["operation"] = project_id
                self.save()
                self.reporter.note("इसी Codespace का अधूरा Unity/LFS setup resume हो रहा है।")
                return
        reuse = (selection or self.config.get("active") or {}) if resume and command == "codespace" else {}
        if resume and not reuse:
            raise SetupError("NO_PENDING_OPERATION")
        prior_setup = read_json(self.selection_path(selection["id"]).with_name("operation.json")) if selection else {}
        if not isinstance(prior_setup, dict):
            raise SetupError("CODESPACE_SETUP_RECEIPT_INVALID")
        for previous in (old, prior_setup):
            if (previous.get("status") == "CANCELLED" and previous.get("phase") == "CLOUDFLARE_REQUIRED"
                    and self.agent_request_recorded(previous)):
                raise SetupError("SAVED_BROKER_IDENTITY_MISSING_RECONCILE_REQUIRED")
        retry = self.saved_pre_agent_retry(old, selection) if resume and command == "codespace" else {}
        if not retry and selection and prior_setup.get("id") != old.get("id"):
            retry = self.saved_pre_agent_retry(prior_setup, selection)
        first_setup = bool(selection) and (not prior_setup or (
            prior_setup.get("status") == "CANCELLED" and prior_setup.get("phase") == "CLOUDFLARE_REQUIRED"
            and not self.agent_request_recorded(prior_setup)))
        ident = selection["id"] if first_setup else secrets.token_hex(16)
        self.op = {"id": ident, "command": command, "canonical": CANONICAL, "created": int(time.time()), "phase": "START", "status": "RUNNING", "committed": False}
        if command == "codespace":
            # This controller authored the new journal, even when first setup
            # retains an older selection's immutable bootstrap source. Do not
            # mistake source provenance for an unknown local journal contract.
            self.op["cd_runtime_contract"] = CD_RUNTIME_CONTRACT
            self.op["project_target"] = self.main_selection().receipt()
        if reuse:
            self.op.update({key: reuse[key] for key in ("hosting_profile", "hosting_login", "machine") if key in reuse})
        if selection:
            self.op.update(codespace_selection_id=selection["id"], hosting_user_id=selection["hosting_user_id"])
        if first_setup:
            self.op["source_sha"] = selection["source_sha"]
        self.op.update(retry)
        if prior_transitions:
            self.op["prior_broker_transitions"] = prior_transitions
        self.config["operation"] = ident
        private_dir(self.base / "operations" / ident)
        self.save()

    def reconcile_prior_transition(self):
        current = self.op
        transitions = current.get("prior_broker_transitions", [])
        while transitions:
            self.reconcile_prior_receipt(transitions[0])
            transitions.pop(0)
            self.save()

    def reconcile_prior_receipt(self, ident):
        current = self.op
        prior = read_json(self.base / "operations" / ident / "operation.json")
        if (not isinstance(prior, dict) or prior.get("id") != ident
                or prior.get("command") != "codespace" or prior.get("canonical") != CANONICAL
                or not MACHINE_RE.fullmatch(str(prior.get("machine", "")))):
            raise SetupError("PENDING_OPERATION_RECEIPT_INVALID")
        if prior.get("status") != "CANCELLED":
            try:
                self.op = prior
                self.validate_operation()
                self.retire_superseded_candidate()
            finally:
                self.op = current

    def retire_superseded_candidate(self):
        if not (self.terminal_only or self.saved_handover) or self.op.get("committed"):
            raise SetupError("PENDING_HANDOVER_RECONCILIATION_REQUIRED")
        self.phase("PENDING_HANDOVER_RECONCILE", "नए चुने हुए Codespace से पहले पुराने candidate की सुरक्षित स्थिति जाँची जा रही है")
        backend = self.terminal_transaction("status")
        generation = backend["generation"]
        if (backend.get("state") == "ready" and backend.get("selected") is True
                and backend.get("active_generation") == generation and backend.get("retired") is not True
                and backend.get("detach_pending") is not True):
            # The broker already selected the predecessor. Leave its private
            # journal, credentials and unknown jobs intact. The new signed
            # transaction uses the registry revision to fence it at cutover.
            self.reporter.note("Cloudflare ने पिछला handover दर्ज किया था। अब नई मशीन पर अलग एजेंट तैयार होगा।")
            return
        if self.op.get("agent_ready"):
            raise SetupError("PENDING_HANDOVER_RECONCILIATION_REQUIRED")
        if (backend.get("detach_pending") is True
                and backend.get("state") in ("prepared", "draining")
                and backend.get("selected") is False
                and backend.get("active_generation") == generation - 1
                and self.op.get("terminal_detach_intent")):
            # A retirement may have succeeded before its acknowledgement was
            # lost. Complete that exact authorized snapshot before an abort;
            # never discard a pending registry reservation with its journal.
            self.detach_previous_terminal()
            backend = self.terminal_transaction("status")
        def inactive(result):
            return (result.get("selected") is False
                    and result.get("generation") == generation
                    and result.get("active_generation") == generation - 1
                    and result.get("detach_pending") is not True)
        if not inactive(backend):
            raise SetupError("PENDING_HANDOVER_ALREADY_ACTIVE_OR_UNKNOWN")
        if backend.get("state") in ("prepared", "draining"):
            self.op["supersede_abort_requested"] = True
            self.save()
            try:
                backend = self.terminal_transaction("abort")
            except SetupError:
                # A lost abort reply is reconciled through status, never by
                # deleting the journal or assuming that the request failed.
                backend = self.terminal_transaction("status")
        if backend.get("state") != "aborted" or not inactive(backend):
            raise SetupError("PENDING_HANDOVER_ABORT_UNCONFIRMED")
        self.op["status"] = "CANCELLED"
        self.op["retirement"] = "BROKER_PRECOMMIT_ABORT_VERIFIED"
        self.op["retired_at"] = int(time.time())
        self.cleanup_secret()
        self.save()
        self.reporter.note("पुराना candidate कभी active नहीं हुआ था; उसका abort सत्यापित है। रिकॉर्ड सुरक्षित रखकर नए चुने हुए host पर जारी है।")

    def validate_operation(self):
        transitions = self.op.get("prior_broker_transitions", [])
        if (not isinstance(transitions, list)
                or any(not isinstance(i, str) or not OP_RE.fullmatch(i) or i == self.op.get("id") for i in transitions)
                or len(set(transitions)) != len(transitions)):
            raise SetupError("PENDING_OPERATION_RECEIPT_INVALID")
        if not OP_RE.fullmatch(str(self.op.get("id", ""))) or self.op.get("canonical") != CANONICAL:
            raise SetupError("OPERATION_IDENTITY_INVALID")
        if "source_sha" in self.op and not SHA_RE.fullmatch(str(self.op["source_sha"])):
            raise SetupError("OPERATION_SOURCE_SHA_INVALID")
        if "runtime_sha" in self.op and not SHA_RE.fullmatch(str(self.op["runtime_sha"])):
            raise SetupError("OPERATION_RUNTIME_SHA_INVALID")
        if "bootstrap_source_sha" in self.op and (not isinstance(self.op["bootstrap_source_sha"], str)
                                                 or not SHA_RE.fullmatch(self.op["bootstrap_source_sha"])):
            raise SetupError("OPERATION_BOOTSTRAP_SOURCE_SHA_INVALID")
        if "provision_runtime_sha" in self.op and (not isinstance(self.op["provision_runtime_sha"], str)
                                                  or not SHA_RE.fullmatch(self.op["provision_runtime_sha"])):
            raise SetupError("OPERATION_PROVISION_RUNTIME_SHA_INVALID")
        if "project_target" in self.op:
            try:
                self.project_target()
            except (TypeError, ValueError):
                raise SetupError("OPERATION_PROJECT_IDENTITY_INVALID") from None
        if "project_sha" in self.op and not SHA_RE.fullmatch(str(self.op["project_sha"])):
            raise SetupError("OPERATION_PROJECT_SHA_INVALID")
        if self.op.get("machine") not in (None, "auto", "new") and not MACHINE_RE.fullmatch(str(self.op["machine"])):
            raise SetupError("OPERATION_MACHINE_INVALID")
        if self.op.get("credential_secret") not in (None, "AARIS_STAGE_" + self.op["id"].upper()):
            raise SetupError("OPERATION_SECRET_IDENTITY_INVALID")

    def selection_path(self, ident):
        return self.base / "operations" / ident / "codespace_selection.json"

    def read_codespace_selection(self, pointer):
        ident = self.config.get(pointer)
        if ident is None:
            return {}
        if not OP_RE.fullmatch(str(ident)):
            raise SetupError("CODESPACE_SELECTION_RECEIPT_INVALID")
        selection = read_json(self.selection_path(ident))
        if (not isinstance(selection, dict) or selection.get("id") != ident
                or selection.get("command") != HOST_SELECTION_COMMAND or selection.get("canonical") != CANONICAL):
            raise SetupError("CODESPACE_SELECTION_RECEIPT_INVALID")
        if pointer == "codespace_selected" and (
                selection.get("status") != "COMPLETE"
                or not isinstance(selection.get("machine"), str) or not MACHINE_RE.fullmatch(selection["machine"])
                or not SHA_RE.fullmatch(str(selection.get("source_sha", "")))
                or not isinstance(selection.get("hosting_login"), str) or not LOGIN_RE.fullmatch(selection["hosting_login"])
                or type(selection.get("hosting_user_id")) is not int
                or selection.get("hosting_profile") != str(self.selection_path(ident).parent / "github-staging")):
            raise SetupError("CODESPACE_SELECTION_RECEIPT_INVALID")
        return selection

    def secrets_file(self):
        return self.base / "operations" / self.op["id"] / "credentials.json"

    def credentials(self):
        data = read_json(self.secrets_file())
        changed = False
        for key in ("agent_token", "probe_token"):
            if key not in data:
                data[key] = secrets.token_hex(32)
                changed = True
        if changed:
            atomic_json(self.secrets_file(), data)
        return data

    def saved_probe_token(self):
        data = read_json(self.secrets_file())
        token = data.get("probe_token") if isinstance(data, dict) else None
        if not isinstance(token, str) or not re.fullmatch(r"[0-9a-f]{64}", token):
            raise SetupError("CF_SAVED_PROBE_CREDENTIAL_REQUIRED")
        return token

    def request_broker_proof(self, url, *, bearer, data, timeout):
        validate_broker_proof_input(url, bearer, data, timeout)
        payload = json.dumps({"url": url, "bearer": bearer, "data": data, "timeout": timeout},
                             separators=(",", ":")).encode()
        if len(payload) > CF_PROBE_INPUT_BYTES:
            raise SetupError("BROKER_PROOF_INPUT_INVALID")
        # The parent owns the deadline even if libc DNS in the child ignores
        # Python signals. Credentials travel only over this private stdin pipe.
        deadline = time.monotonic() + timeout
        child = None
        output = b""
        try:
            child = subprocess.Popen(broker_proof_child_command(), stdin=subprocess.PIPE,
                                     stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                     close_fds=True, start_new_session=True)
            try:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise subprocess.TimeoutExpired(child.args, timeout)
                output, _ = child.communicate(input=payload, timeout=remaining)
            except subprocess.TimeoutExpired:
                child.kill()
                output, _ = child.communicate()
                raise SetupError("BROKER_TIMEOUT", http=broker_proof_http_status(output)) from None
            if time.monotonic() >= deadline:
                raise SetupError("BROKER_TIMEOUT", http=broker_proof_http_status(output))
            if len(output) > CF_PROBE_OUTPUT_BYTES:
                raise SetupError("BROKER_RESPONSE_TOO_LARGE", http=broker_proof_http_status(output))
            status = broker_proof_http_status(output)
            body = output.split(b"\n", 1)[1] if status else output
            try:
                reply = json.loads(body)
            except (ValueError, UnicodeDecodeError, RecursionError):
                raise SetupError("BROKER_PROOF_RESPONSE_INVALID", http=status) from None
            if child.returncode != 0 or not isinstance(reply, dict):
                raise SetupError("BROKER_PROOF_RESPONSE_INVALID", http=status)
            if reply.get("ok") is True and set(reply) == {"ok", "value"} and 200 <= status < 300:
                return reply["value"]
            if (reply.get("ok") is False and set(reply) == {"ok", "code", "http"}
                    and isinstance(reply["code"], str) and reply["code"] in CF_PROBE_FAILURES
                    and type(reply["http"]) is int and reply["http"] == status):
                raise SetupError(reply["code"], http=status)
            raise SetupError("BROKER_PROOF_RESPONSE_INVALID", http=status)
        except OSError:
            raise SetupError("BROKER_CONNECTION_FAILED", http=broker_proof_http_status(output)) from None
        finally:
            # Also covers KeyboardInterrupt and the controller's Cancelled
            # exception. Never signal another command or a saved agent process.
            if child is not None:
                if child.poll() is None:
                    with contextlib.suppress(ProcessLookupError):
                        child.kill()
                child.wait()
                for stream in (child.stdin, child.stdout):
                    if stream is not None:
                        stream.close()

    def request_broker_proof_in_process(self, url, *, bearer, data, timeout, on_status=None):
        validate_broker_proof_input(url, bearer, data, timeout)
        headers = {"User-Agent": "Mozilla/5.0 Aaris-Termux", "Accept": "application/json",
                   "Authorization": "Bearer " + bearer, "Content-Type": "application/json"}
        request = urllib.request.Request(url, data=json.dumps(data).encode(), headers=headers)
        status = 0
        deadline = time.monotonic() + timeout
        try:
            with urllib.request.build_opener(NoRedirect).open(request, timeout=timeout) as response:
                status = response.status
                if on_status:
                    on_status(status)
                body = response.read(CF_PROBE_RESPONSE_BYTES + 1)
                if len(body) > CF_PROBE_RESPONSE_BYTES:
                    raise SetupError("BROKER_RESPONSE_TOO_LARGE", http=status)
                result = json.loads(body.decode("utf-8"))
                if time.monotonic() >= deadline:
                    raise TimeoutError()
                return result
        except urllib.error.HTTPError as error:
            if on_status:
                on_status(error.code)
            code = "BROKER_REDIRECT_REFUSED" if 300 <= error.code < 400 else "BROKER_HTTP_FAILED"
            raise SetupError(code, http=error.code) from None
        except UnicodeDecodeError:
            raise SetupError("BROKER_INVALID_ENCODING", http=status) from None
        except (ValueError, RecursionError):
            raise SetupError("BROKER_INVALID_JSON", http=status) from None
        except TimeoutError:
            raise SetupError("BROKER_TIMEOUT", http=status) from None
        except (OSError, http.client.HTTPException) as error:
            reason = error.reason if isinstance(error, urllib.error.URLError) else error
            if isinstance(reason, ssl.SSLError):
                code = "BROKER_TLS_FAILED"
            elif isinstance(reason, socket.gaierror):
                code = "BROKER_DNS_FAILED"
            elif isinstance(reason, TimeoutError):
                code = "BROKER_TIMEOUT"
            else:
                code = "BROKER_CONNECTION_FAILED"
            raise SetupError(code, http=status) from None

    def request_json(self, url, *, bearer=None, data=None, timeout=90, attempts=3, proof=False):
        if proof:
            return self.request_broker_proof(url, bearer=bearer, data=data, timeout=timeout)
        headers = {"User-Agent": "Mozilla/5.0 Aaris-Termux", "Accept": "application/json"}
        if bearer:
            headers["Authorization"] = "Bearer " + bearer
        if data is not None:
            headers["Content-Type"] = "application/json"
        for attempt in range(attempts):
            try:
                req = urllib.request.Request(url, data=json.dumps(data).encode() if data is not None else None, headers=headers)
                with urllib.request.build_opener(NoRedirect).open(req, timeout=timeout) as response:
                    return json.load(response)
            except urllib.error.HTTPError as exc:
                if exc.code not in (408, 429, 500, 502, 503, 504) or attempt == attempts - 1:
                    raise SetupError("BROKER_HTTP_FAILED", http=exc.code) from None
            except (OSError, ValueError):
                if attempt == attempts - 1:
                    raise SetupError("BROKER_NETWORK_OR_RESPONSE_UNCONFIRMED") from None
            time.sleep(2 ** (attempt + 1))

    def runner_event(self, line):
        # These two values are for the owner's phone ONLY, never Reporter.events.
        if line.startswith("AARIS_CF_AUTH_URL="):
            url = safe_auth_url(line.split("=", 1)[1])
            if url:
                self.reporter.note("Cloudflare की official login link (इसे error box में न भेजें):\n" + url)
        elif line.startswith("AARIS_CF_AUTH_CODE="):
            code = line.split("=", 1)[1]
            if re.fullmatch(r"[A-Za-z0-9_-]{4,40}", code):
                self.reporter.note("Cloudflare device code: " + code)
        elif line in CF_EVENTS or line in CF_PROGRESS:
            if line == "AARIS_CF_OPEN_OFFICIAL_URL_MANUALLY":
                self.reporter.note("ऊपर दी गई Cloudflare लिंक Chrome में खोलें।")
            else:
                self.reporter.event(line, CF_PROGRESS.get(line, line), passed=line.endswith(("_PASSED", "_REUSED")))

    def cf_prepare(self):
        if self.op.get("cf_preparation_started"):
            self.saved_probe_token()
        if "candidate" in self.op:
            candidate = self.op["candidate"]
            if not self.cf_candidate_matches(candidate):
                raise SetupError("CF_PREPARATION_RECEIPT_MISMATCH")
            self.verify_broker_candidate(candidate)
            self.reporter.event("CF_BROKER_VERIFIED", "सहेजा हुआ Cloudflare Worker और Durable Object सत्यापित", passed=True)
            return
        self.phase("CF_PREPARE", "Cloudflare की तैयारी और सहेजी गई deployment स्थिति जाँची जा रही है")
        result_path = self.base / "operations" / self.op["id"] / "cf-candidate.json"
        saved = read_json(result_path)
        if saved.get("state") == "CF_DEPLOYED_DO_PROBE_PENDING":
            self.accept_cf_candidate(saved)
            return
        key_path = self.base / "cloudflare-watch.key"
        if not key_path.exists():
            fd = os.open(key_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
            with os.fdopen(fd, "w") as out:
                out.write(secrets.token_hex(32) + "\n")
        if key_path.is_symlink() or key_path.stat().st_mode & 0o077:
            raise SetupError("UNSAFE_WATCH_KEY_FILE")
        key = key_path.read_text().strip()
        if not re.fullmatch(r"[0-9a-f]{64}", key):
            raise SetupError("INVALID_WATCH_KEY_FILE")
        probe_token = self.saved_probe_token() if self.op.get("cf_preparation_started") else self.credentials()["probe_token"]
        args = ["bash", str(ROOT / "termux_cf_runner.sh"), "--operation", self.op["id"], "--source-sha", self.op["source_sha"],
                "--watch-hash", hashlib.sha256(key.encode()).hexdigest(), "--probe-hash", hashlib.sha256(probe_token.encode()).hexdigest(), "--output", str(result_path)]
        if self.op.get("cf_account"):
            args += ["--account", self.op["cf_account"]]
        if self.op.get("cf_preparation_started"):
            args += ["--resume"]
        self.op["cf_preparation_started"] = True
        self.save()
        rc, output = self.runner.run(args, check=False, on_line=self.runner_event)
        result = read_json(result_path)
        if rc == 42 and result.get("state") == "CF_ACCOUNT_SELECTION_REQUIRED":
            options = result.get("account_options", [])
            for i, option in enumerate(options, 1):
                self.reporter.note(f"{i}. " + re.sub(r"[^A-Za-z0-9 ._-]", "", str(option.get("name", "")))[:80])
            answer = input("Cloudflare account का नंबर: ").strip()
            if not answer.isdigit() or not 1 <= int(answer) <= len(options):
                raise SetupError("CF_ACCOUNT_SELECTION_REQUIRED")
            chosen = options[int(answer) - 1].get("id", "")
            if not re.fullmatch(r"[0-9a-f]{32}", chosen):
                raise SetupError("CF_ACCOUNT_RESPONSE_INVALID")
            self.op["cf_account"] = chosen
            self.save()
            return self.cf_prepare()
        if rc:
            http_status = 0
            for line in reversed(output.splitlines()):
                status_match = re.fullmatch(r"AARIS_CF_(?:LOGIN_)?HTTP_STATUS=([1-5][0-9]{2})", line)
                if status_match and not http_status:
                    http_status = int(status_match.group(1))
                if line in CF_FAILURES:
                    self.reporter.step = line
                    if line == "AARIS_CF_LOGIN_CALLBACK_NOT_RECEIVED":
                        self.reporter.note("ब्राउज़र callback की समय-सीमा पूरी हुई। CF फिर चलाने पर Cloudflare device code मिलेगा।")
                    raise SetupError(CF_FAILURES[line], rc=rc, http=http_status)
            raise SetupError("CF_PREPARATION_FAILED", rc=rc)
        self.accept_cf_candidate(result)

    def cf_candidate_matches(self, result):
        if not isinstance(result, dict):
            return False
        account = result.get("account_id")
        broker = result.get("broker_url")
        return (result.get("state") == "CF_DEPLOYED_DO_PROBE_PENDING"
                and result.get("operation_id") == self.op["id"]
                and result.get("source_sha") == self.op["source_sha"]
                and isinstance(broker, str) and BROKER_RE.fullmatch(broker) is not None
                and isinstance(account, str) and OP_RE.fullmatch(account) is not None
                and self.op.get("cf_account", account) == account)

    def accept_cf_candidate(self, result):
        if not self.cf_candidate_matches(result):
            raise SetupError("CF_PREPARATION_RECEIPT_MISMATCH")
        self.verify_broker_candidate(result)
        self.op["candidate"] = result
        self.save()
        self.phase("CF_BROKER_VERIFIED", "Cloudflare Worker और authenticated Durable Object सत्यापित", passed=True)

    def verify_broker_candidate(self, result):
        self.reporter.event("AARIS_CF_BROKER_PROOF_STARTED", "सहेजे हुए Cloudflare Worker और storage की पुष्टि हो रही है")
        awaiting_edge = "candidate" not in self.op
        token = self.saved_probe_token()
        deadline = time.monotonic() + CF_EDGE_WAIT_SECONDS
        delay = 1
        while True:
            nonce = secrets.token_hex(16)
            probe_timeout = min(CF_PROBE_TIMEOUT_SECONDS, deadline - time.monotonic())
            if probe_timeout <= 0:
                raise SetupError("CF_EDGE_VERIFICATION_PENDING", rc=75, cause="BROKER_TIMEOUT")
            try:
                probe = self.request_json(result["broker_url"] + "/broker/check", bearer=token,
                                          data={"nonce": nonce}, timeout=probe_timeout, attempts=1, proof=True)
            except SetupError as error:
                remaining = deadline - time.monotonic()
                retry_http = (error.code == "BROKER_HTTP_FAILED" and error.http in CF_RETRYABLE_EDGE_STATUSES
                              and (awaiting_edge or error.http not in (401, 404)))
                if not retry_http and error.code not in CF_RETRYABLE_PROBE_FAILURES:
                    raise
                if remaining <= delay:
                    raise SetupError("CF_EDGE_VERIFICATION_PENDING", rc=75, http=error.http, cause=error.code) from None
                self.reporter.event("AARIS_CF_HTTPS_PROPAGATION_PENDING", "Cloudflare HTTPS और broker की पुष्टि बाकी है")
                time.sleep(delay)
                delay = min(delay * 2, 5)
                continue
            if (not isinstance(probe, dict) or probe.get("nonce") != nonce or probe.get("storage_ready") is not True
                    or probe.get("transaction_protocol") != 1 or probe.get("service") != "aaris-turbo"
                    or probe.get("source_sha") != self.op["source_sha"]
                    or probe.get("deployment_operation") != self.op["id"]):
                raise SetupError("CF_DURABLE_OBJECT_PROBE_FAILED")
            return

    def hosting_profile(self):
        return self.op.get("hosting_profile") or (self.config.get("active") or {}).get("hosting_profile") or str(self.base / "codespace-gh")

    def load_codespace_selection(self, latest):
        if latest and latest.get("status") not in ("COMPLETE", "CANCELLED"):
            self.op = latest
            self.validate_operation()
            self.reporter.note("अधूरा Codespaces चयन इसी GitHub खाते के लिए जारी है।")
            return
        if latest.get("status") == "COMPLETE" and self.config.get("codespace_selected") != latest["id"]:
            # Recover a completed receipt if the phone stopped before saving
            # the pointer. A new login can start after reporting this result.
            self.op = latest
            self.validate_operation()
            self.config["codespace_selected"] = latest["id"]
            self.save()
            return
        ident = secrets.token_hex(16)
        self.op = {
            "id": ident, "command": HOST_SELECTION_COMMAND, "canonical": CANONICAL,
            "created": int(time.time()), "phase": "START", "status": "RUNNING",
            "source_sha": self.installed_sha(),
        }
        self.config["codespace_selection_operation"] = ident
        self.save()

    def host_codespaces(self, profile):
        # gh versions without --slurp emit a JSON document per page. Keep only
        # the fields needed to verify and display the hosting selection.
        fields = ("[.codespaces[] | {id,name,state,display_name,last_used_at,"
                  "owner:{id:.owner.id,login:.owner.login},"
                  "repository:{id:.repository.id,full_name:.repository.full_name}}]")
        _, output = self.gh(["api", "--paginate", "user/codespaces?per_page=100", "--jq", fields],
                           profile, transport_limit=35)
        remaining = output.lstrip()
        decoder = json.JSONDecoder()
        records = []
        try:
            if not remaining:
                raise ValueError()
            while remaining:
                page, end = decoder.raw_decode(remaining)
                if not isinstance(page, list):
                    raise ValueError()
                records.extend(page)
                remaining = remaining[end:].lstrip()
        except ValueError:
            raise SetupError("CODESPACE_LIST_UNCONFIRMED") from None
        for item in records:
            self.verify_codespace_owner(item)
        if len({item["name"] for item in records}) != len(records):
            raise SetupError("CODESPACE_LIST_UNCONFIRMED")
        return records

    def verify_codespace_owner(self, item):
        owner = item.get("owner") if isinstance(item, dict) else None
        repo = item.get("repository") if isinstance(item, dict) else None
        if (not isinstance(owner, dict) or not isinstance(repo, dict)
                or owner.get("id") != self.op["hosting_user_id"]
                or str(owner.get("login", "")).lower() != self.op["hosting_login"].lower()
                or type(repo.get("id")) is not int or not isinstance(repo.get("full_name"), str)
                or type(item.get("id")) is not int or not isinstance(item.get("name"), str)
                or not MACHINE_RE.fullmatch(item["name"]) or not isinstance(item.get("state"), str)
                or not re.fullmatch(r"[A-Za-z][A-Za-z0-9]{0,39}", item["state"])):
            raise SetupError("CODESPACE_OWNER_OR_IDENTITY_UNCONFIRMED")
        return item

    def existing_codespace(self, records, profile):
        eligible = [item for item in records if item["repository"]["id"] == REPOSITORY_ID
                    and item["repository"]["full_name"].lower() == CANONICAL.lower()]
        fork = f'{self.op["hosting_login"]}/{HOST_REPO_NAME}'
        fork_items = [item for item in records if item["repository"]["full_name"].lower() == fork.lower()
                      and item["repository"]["id"] != REPOSITORY_ID]
        if fork_items:
            repo = self.gh_json(["api", "repos/" + fork], profile, transport_limit=20)
            origins = [(repo.get(key) or {}).get("id") for key in ("parent", "source")]
            if (repo.get("fork") is True and REPOSITORY_ID in origins
                    and (repo.get("owner") or {}).get("id") == self.op["hosting_user_id"]):
                eligible.extend(item for item in fork_items if item["repository"]["id"] == repo.get("id"))
        usable = [item for item in eligible if item["state"] in CODESPACE_OPEN_STATES]
        if eligible and not usable:
            raise SetupError("CODESPACE_EXISTING_STATE_REQUIRES_REVIEW")
        return max(usable, key=lambda item: (item["state"] == "Available",
                                             str(item.get("last_used_at") or ""), item["name"]), default=None)

    def confirmed_codespace_creation(self, records):
        display = self.op["create_display_name"]
        matches = [item for item in records if item.get("display_name") == display
                   and item["repository"]["id"] == REPOSITORY_ID
                   and item["repository"]["full_name"].lower() == CANONICAL.lower()]
        if len(matches) > 1:
            raise SetupError("CODESPACE_CREATION_RECEIPT_AMBIGUOUS")
        return matches[0] if matches else None

    def create_host_codespace(self, profile):
        source = self.op["source_sha"]
        _, blob = self.gh(["api", f"repos/{CANONICAL}/contents/{MINIMAL_DEVCONTAINER}?ref={source}",
                           "--jq", ".sha"], profile, transport_limit=20)
        if blob.strip() != MINIMAL_DEVCONTAINER_BLOB:
            raise SetupError("CODESPACE_MINIMAL_DEVCONTAINER_UNCONFIRMED")
        display = "aaris-setup-" + self.op["id"][:16]
        body = {"repository_id": REPOSITORY_ID, "ref": source, "machine": "standardLinux32gb",
                "devcontainer_path": MINIMAL_DEVCONTAINER, "display_name": display, "idle_timeout_minutes": 240}
        self.op["create_display_name"] = display
        self.phase("CODESPACE_CREATE_REQUESTED", f"GitHub में नया Codespace {display} बन रहा है")
        http = 0
        try:
            rc, output = self.gh(["api", "--method", "POST", "--include", "user/codespaces", "--input", "-"],
                                 profile, data=json.dumps(body), check=False, transport_limit=35)
        except SetupError as error:
            if error.code != "TRANSPORT_OUTCOME_UNCONFIRMED":
                raise
        else:
            headers, _, payload = output.replace("\r\n", "\n").partition("\n\n")
            status = re.match(r"HTTP/\S+ ([1-5][0-9]{2})(?:\s|$)", headers)
            http = int(status[1]) if status else 0
            if http in (400, 401, 403, 404, 422, 429):
                self.op["create_rejected"] = True
                self.op["status"] = "CANCELLED"
                self.save()
                raise SetupError("CODESPACE_CREATE_REJECTED", rc=rc or 1, http=http)
            if not rc and http == 201:
                try:
                    created = self.verify_codespace_owner(json.loads(payload))
                except (ValueError, SetupError):
                    pass
                else:
                    repo = created["repository"]
                    if (repo["id"] == REPOSITORY_ID and repo["full_name"].lower() == CANONICAL.lower()
                            and created.get("display_name") in (None, "", display)):
                        return created
        # A 202, timeout or lost reply concerns this exact request. Reconcile
        # from GitHub's list before reporting success, and never repeat its POST.
        created = self.confirmed_codespace_creation(self.host_codespaces(profile))
        if created is None:
            raise SetupError("CODESPACE_CREATE_CONFIRMATION_PENDING", rc=75, http=http)
        return created

    def codespace_selection_ready(self):
        action = "नया Codespace बना" if self.op["created_codespace"] else "मौजूदा Codespace चुना"
        self.phase("CODESPACE_ACCOUNT_CONNECTED",
                   f'Codespaces account connected। GitHub {self.op["hosting_login"]}। '
                   f'{action} {self.op["machine"]} ({self.op["machine_state"]})', passed=True)

    def do_codespace_selection(self):
        if self.op["status"] == "COMPLETE":
            self.codespace_selection_ready()
            return
        profile = self.selection_path(self.op["id"]).parent / "github-staging"
        self.phase("CODESPACE_HOST_LOGIN", "Codespaces के लिए GitHub login तैयार हो रहा है")
        fresh = (not (profile / "hosts.yml").is_file()
                 or self.op.get("last_error") == "CODESPACE_HOST_ACCOUNT_CHANGED")
        login = self.auth(profile, fresh=fresh, automatic_browser=True)
        user_id = self.verified_users[str(profile)]["id"]
        if (self.op.get("hosting_user_id", user_id) != user_id
                or self.op.get("hosting_login", login).lower() != login.lower()):
            raise SetupError("CODESPACE_HOST_ACCOUNT_CHANGED")
        self.op.update(hosting_login=login, hosting_user_id=user_id, hosting_profile=str(profile))
        self.phase("CODESPACE_HOST_VERIFIED", f"GitHub hosting account सत्यापित {login}", passed=True)
        listing = self.host_codespaces(profile)
        if self.op.get("create_display_name"):
            selected = self.confirmed_codespace_creation(listing)
            if selected is None:
                raise SetupError("CODESPACE_CREATE_CONFIRMATION_PENDING", rc=75)
        else:
            selected = self.existing_codespace(listing, profile) or self.create_host_codespace(profile)
        self.op.update(machine=selected["name"], machine_id=selected["id"], machine_state=selected["state"],
                       machine_repository=selected["repository"]["full_name"],
                       created_codespace=bool(self.op.get("create_display_name")), status="COMPLETE")
        self.config["codespace_selected"] = self.op["id"]
        self.codespace_selection_ready()

    def machines(self, profile, login=None):
        result = self.gh_json(["codespace", "list", "--limit", "100", "--json", "name,state,repository,displayName"], profile)
        if not isinstance(result, list) or len(result) >= 100:
            raise SetupError("CODESPACE_LIST_REQUIRES_REVIEW")
        allowed = {CANONICAL, f"{login}/{HOST_REPO_NAME}"}
        return [m for m in result if m.get("repository") in allowed and MACHINE_RE.fullmatch(str(m.get("name", "")))]

    def select_host(self, fresh=True):
        if self.op.get("hosting_profile") and self.op.get("hosting_login"):
            return
        if self.terminal_only or self.saved_handover:
            raise SetupError("SAVED_CODESPACE_SELECTION_REQUIRED_NO_LOGIN")
        profile = self.base / "operations" / self.op["id"] / "github-staging"
        # A new operation has an empty profile. If approval finished before
        # interruption or a failed list, reuse that operation's own login.
        login = self.auth(profile, fresh=fresh and not (profile / "hosts.yml").is_file())
        choices = self.machines(profile, login)
        machine = "new"
        if len(choices) == 1 and choices[0].get("state") == "Available":
            machine = choices[0]["name"]
        elif choices:
            self.reporter.note("0. नया minimal Codespace बनाएँ; पुराने Codespaces सुरक्षित रहेंगे।")
            for i, item in enumerate(choices, 1):
                self.reporter.note(f"{i}. {item['name']} ({item.get('state', '')})")
            self.reporter.note("पुराने stopped Codespace की startup scripts सुरक्षित साबित न हों तो automatic start रुकेगा।")
            selection = input("Codespace का नंबर [0 = नया]: ").strip() or "0"
            if not selection.isdigit() or not 0 <= int(selection) <= len(choices):
                raise SetupError("EXACT_CODESPACE_SELECTION_REQUIRED")
            if int(selection):
                machine = choices[int(selection) - 1]["name"]
        self.op.update(hosting_profile=str(profile), hosting_login=login, machine=machine)
        self.save()

    @staticmethod
    def agent_request_recorded(operation):
        # A saved run is evidence even when older journals lack dispatch_sent.
        # Malformed or empty present values must not imply a safe fresh start.
        return "run_id" in operation or any(operation.get(key, False) is not False for key in (
            "dispatch_sent", "remote_prepared", "commit_requested", "agent_ready", "committed"))

    def bootstrap_runtime(self):
        # Workflow inputs are immutable once sent. An older dispatched journal
        # used source_sha directly, even if this phone now runs newer code.
        if "bootstrap_source_sha" not in self.op:
            started = self.agent_request_recorded(self.op)
            source = self.op.get("source_sha") if started else self.installed_sha()
            if not isinstance(source, str) or not SHA_RE.fullmatch(source):
                raise SetupError("OPERATION_BOOTSTRAP_SOURCE_SHA_INVALID")
            self.op["bootstrap_source_sha"] = source
            self.save()
        source = self.op["bootstrap_source_sha"]
        if not isinstance(source, str) or not SHA_RE.fullmatch(source):
            raise SetupError("OPERATION_BOOTSTRAP_SOURCE_SHA_INVALID")
        return source

    def selected_host_startup_evidence(self):
        ident = self.op.get("codespace_selection_id")
        if ident is None:
            return None
        if not isinstance(ident, str) or not OP_RE.fullmatch(ident):
            raise SetupError("CODESPACE_SELECTION_RECEIPT_INVALID")
        selection = read_json(self.selection_path(ident))
        if (not isinstance(selection, dict) or selection.get("id") != ident
                or selection.get("command") != HOST_SELECTION_COMMAND or selection.get("canonical") != CANONICAL
                or selection.get("status") != "COMPLETE" or selection.get("machine") != self.op.get("machine")
                or selection.get("hosting_login") != self.op.get("hosting_login")
                or selection.get("hosting_profile") != self.hosting_profile()
                or selection.get("hosting_profile") != str(self.selection_path(ident).parent / "github-staging")
                or type(selection.get("hosting_user_id")) is not int or selection["hosting_user_id"] < 1
                or self.op.get("hosting_user_id", selection["hosting_user_id"]) != selection["hosting_user_id"]):
            raise SetupError("CODESPACE_SELECTION_RECEIPT_INVALID")
        if (selection.get("machine_repository") != CANONICAL
                or type(selection.get("machine_id")) is not int or selection["machine_id"] < 1):
            return None
        if selection.get("created_codespace") is True:
            return self.creation_evidence(selection, self.selection_path(ident), selection)
        if selection.get("created_codespace") is not False:
            return None
        # A new CD login creates a new selection even when it selects the same
        # machine. Recover only its creation facts, never an archived credential.
        original = None
        for path in (self.base / "operations").glob("*/codespace_selection.json"):
            if path.parent.is_symlink() or path.is_symlink() or not OP_RE.fullmatch(path.parent.name):
                continue
            try:
                candidate = read_json(path)
            except (SetupError, OSError):
                continue  # An unreadable receipt supplies no creation evidence.
            proof = self.creation_evidence(candidate, path, selection)
            if proof is not None:
                if original is not None:
                    raise SetupError("CODESPACE_CREATION_RECEIPT_AMBIGUOUS")
                original = proof
        return original

    @staticmethod
    def creation_evidence(candidate, path, selection):
        ident = path.parent.name
        if (not isinstance(candidate, dict) or candidate.get("id") != ident
                or candidate.get("command") != HOST_SELECTION_COMMAND or candidate.get("canonical") != CANONICAL
                or candidate.get("status") != "COMPLETE" or candidate.get("created_codespace") is not True
                or candidate.get("hosting_profile") != str(path.parent / "github-staging")
                or type(candidate.get("machine_id")) is not int or type(candidate.get("hosting_user_id")) is not int
                or any(candidate.get(key) != selection[key] for key in (
                    "machine", "machine_id", "machine_repository", "hosting_user_id"))
                or not isinstance(candidate.get("hosting_login"), str)
                or candidate["hosting_login"].lower() != selection["hosting_login"].lower()
                or not isinstance(candidate.get("source_sha"), str) or not SHA_RE.fullmatch(candidate["source_sha"])
                or candidate.get("create_display_name") != "aaris-setup-" + ident[:16]):
            return None
        return {"version": 1, "selection_id": ident, "machine": selection["machine"],
                "machine_id": selection["machine_id"], "repository": CANONICAL,
                "hosting_login": selection["hosting_login"], "hosting_user_id": selection["hosting_user_id"],
                "source_sha": candidate["source_sha"], "created_codespace": True,
                "create_display_name": candidate["create_display_name"]}

    def stage_credential(self):
        source = self.bootstrap_runtime()
        if self.agent_request_recorded(self.op):
            return
        if self.op.get("credential_staged") and self.op.get("credential_bootstrap_source_sha") == source:
            return
        evidence = self.selected_host_startup_evidence()
        _, token = self.gh(["auth", "token", "-h", "github.com"], self.hosting_profile())
        credential = {"hosting_token": token.strip(), "agent_token": self.credentials()["agent_token"]}
        if evidence is not None:
            credential["selected_host"] = evidence
        name = "AARIS_STAGE_" + self.op["id"].upper()
        self.gh(["secret", "set", name, "-R", CANONICAL], data=json.dumps(credential))
        self.op.update(credential_staged=True, credential_secret=name, credential_bootstrap_source_sha=source)
        self.save()

    def find_run(self):
        runs = self.gh_json(["run", "list", "-R", CANONICAL, "--workflow", "aaris-turbo-bootstrap.yml", "--event", "workflow_dispatch", "--limit", "100", "--json", "databaseId,displayTitle,status,conclusion"])
        matched = [r for r in runs if r.get("displayTitle") == "Aaris switch " + self.op["id"]]
        if len(matched) > 1:
            raise SetupError("DUPLICATE_WORKFLOW_TRANSACTION")
        return matched[0] if matched else None

    @staticmethod
    def workflow_failure(logs):
        codes = [m for m in re.findall(r"(?:^|\s)(TURBO_[A-Z0-9_]+)(?=\s|$)", logs) if m in BOOTSTRAP_ERRORS]
        statuses = re.findall(r"(?:^|\s)TURBO_HTTP_STATUS=(\d{3})(?=\s|$)", logs)
        reasons = re.findall(r"(?:^|\s)TURBO_STARTUP_REVIEW_REASON=([A-Z0-9_]{1,80})(?=\s|$)", logs)
        reason = reasons[0] if len(reasons) == 1 and codes and codes[-1] == "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED" else None
        return SetupError(codes[-1], http=int(statuses[-1]) if statuses else 0, startup_reason=reason) if codes else None

    def prepare_agent(self, broker):
        if self.op.get("remote_prepared"):
            return True
        source = self.bootstrap_runtime()
        self.stage_credential()
        self.phase("AGENT_PREPARE", "पहले चुना हुआ Codespace online होगा; फिर GitHub से उसका Cloudflare agent तैयार होगा")
        run_info = self.find_run()
        if run_info is None and not self.agent_request_recorded(self.op):
            self.op["dispatch_sent"] = True
            self.save()  # Receipt precedes side effect; unknown dispatch is not repeated.
            rc, _ = self.gh(["workflow", "run", "aaris-turbo-bootstrap.yml", "-R", CANONICAL, "--ref", BRANCH,
                "-f", "machine=" + self.op["machine"], "-f", "hosting_login=" + self.op["hosting_login"],
                "-f", "transaction_id=" + self.op["id"], "-f", "candidate_broker=" + broker,
                "-f", "credential_secret=" + self.op["credential_secret"], "-f", "source_sha=" + source], check=False)
            self.op["dispatch_exit"] = rc
            self.save()
        for delay in (1, 2, 4, 5, 5, 5, 5):
            if run_info is not None:
                break
            self.reporter.note("⏳ उसी operation का GitHub run खोज रहे हैं।")
            time.sleep(delay)
            run_info = self.find_run()
            if self.op.get("dispatch_exit", 0):
                break
        if run_info is None:
            raise SetupError("WORKFLOW_DISPATCH_OUTCOME_UNCONFIRMED", rc=self.op.get("dispatch_exit") or 75)
        self.op["run_id"] = run_info["databaseId"]
        self.save()
        delay = 2
        while run_info.get("status") != "completed":
            time.sleep(delay)
            delay = min(10, delay * 2)
            run_info = self.gh_json(["run", "view", str(self.op["run_id"]), "-R", CANONICAL, "--json", "status,conclusion"])
            self.reporter.note("⏳ चुने हुए Codespace के online होने और GitHub agent तैयार होने की प्रतीक्षा है।")
        _, logs = self.gh(["run", "view", str(self.op["run_id"]), "-R", CANONICAL, "--log"], check=False)
        failure = self.workflow_failure(logs)
        if run_info.get("conclusion") != "success" and failure:
            if failure.startup_reason:
                self.op["startup_review_reason"] = failure.startup_reason
                self.save()
            # A completed, exactly correlated trusted workflow may explicitly
            # prove it failed before its first agent-grant write. Missing logs,
            # a timeout/cancellation, or silence never provide that proof.
            encoded = re.findall(r"(?:^|\s)TURBO_PRE_AGENT_FAILURE=([A-Za-z0-9_-]{1,4096})(?=\s|$)", logs)
            receipt = None
            if run_info.get("conclusion") == "failure" and len(encoded) == 1:
                try:
                    value = json.loads(base64.b64decode(encoded[0] + "=" * (-len(encoded[0]) % 4), altchars=b"-_", validate=True))
                    outcomes = {"NOT_REQUESTED", "REJECTED", "CONFIRMED", "REQUESTED", "UNKNOWN"}
                    create, start = value.get("create_outcome"), value.get("start_outcome")
                    machine = value.get("machine")
                    safe = create not in {"REQUESTED", "UNKNOWN"} and start not in {"REQUESTED", "UNKNOWN"}
                    if (value.get("version") != 1 or value.get("canonical") != CANONICAL
                            or value.get("repository_id") != REPOSITORY_ID or value.get("actor_id") != OWNER_ID
                            or value.get("transaction_id") != self.op["id"] or value.get("source_sha") != source
                            or value.get("hosting_login") != self.op["hosting_login"]
                            or value.get("agent_prepare_sent") is not False or value.get("retry_safe") is not safe
                            or create not in outcomes or start not in outcomes
                            or value.get("error") != failure.code or value.get("http_status") != failure.http
                            or (machine is not None and (not isinstance(machine, str) or not MACHINE_RE.fullmatch(machine)))
                            or (create == "CONFIRMED" and not machine)
                            or (machine and self.op["machine"] not in ("auto", "new", machine))):
                        raise ValueError()
                    metadata = self.gh_json(["api", "repos/" + CANONICAL + "/actions/runs/" + str(self.op["run_id"])])
                    if (metadata.get("id") != self.op["run_id"] or metadata.get("event") != "workflow_dispatch"
                            or metadata.get("head_branch") != BRANCH
                            or metadata.get("path") != ".github/workflows/aaris-turbo-bootstrap.yml"
                            or metadata.get("repository", {}).get("id") != REPOSITORY_ID
                            or metadata.get("actor", {}).get("id") != OWNER_ID):
                        raise ValueError()
                    receipt = value
                except (ValueError, TypeError, AttributeError, KeyError):
                    pass
            if receipt:
                self.op["pre_agent_failure"] = receipt
                self.op["pre_agent_failure_safe"] = receipt["retry_safe"]
                if receipt.get("machine"):
                    self.op["machine"] = receipt["machine"]
                self.save()
                if not receipt["retry_safe"]:
                    self.op["status"] = "RECONCILE_REQUIRED"
                    self.save()
                    self.reporter.note("Codespace create/start का परिणाम अस्पष्ट है। उसी receipt को रखा है; दूसरा create या account switch अपने आप नहीं होगा।")
                elif self.op["command"] == "cf":
                    self.op["codespace_pending_reason"] = failure.code
                    self.save()
                    self.cleanup_secret()
                    self.reporter.note("Cloudflare तैयार है। Agent grant अभी नहीं बदला; Codespace account के लिए CD चलाएँ। कारण: " + failure.code)
                    return False
                else:
                    # Retire only this safely failed pre-agent attempt. Any
                    # confirmed Codespace remains intact for the next selection.
                    self.cancel()
                    if failure.code == "TURBO_EXISTING_STARTUP_REVIEW_REQUIRED":
                        reason = failure.startup_reason or failure.code
                        self.reporter.note("चुना हुआ Codespace और उसका saved login सुरक्षित हैं। Startup जाँच का कारण: " + reason
                                           + "। इस जाँच के सुधार के बाद उसी host पर CD --resume चलाएँ।")
                    else:
                        self.reporter.note("Agent grant बदले बिना यह attempt समाप्त है। कारण ठीक होने पर उसी saved host के लिए CD --resume चलाएँ।")
            raise failure
        names = set(re.findall(r"TURBO_MACHINE=([A-Za-z0-9][A-Za-z0-9-]{2,119})(?:\s|$)", logs))
        if self.op["machine"] in ("auto", "new"):
            if len(names) != 1:
                raise SetupError("BOOTSTRAP_MACHINE_RECEIPT_MISSING")
            self.op["machine"] = names.pop()
            self.save()
        elif names and names != {self.op["machine"]}:
            raise SetupError("BOOTSTRAP_MACHINE_MISMATCH")
        # Workflow success is insufficient; ask the exact machine's journal.
        status = self.remote_transaction("status")
        phase = status.get("state", status.get("phase"))
        if phase not in ("PREPARED", "READY"):
            error = status.get("error", "")
            if re.fullmatch(r"[A-Z0-9_]{1,100}", str(error)) and error:
                raise SetupError(str(error))
            raise SetupError("CANDIDATE_AGENT_NOT_PREPARED")
        self.op["remote_prepared"] = True
        self.save()
        self.phase("AGENT_PROBE_VERIFIED", "नए connection पर वास्तविक restricted command probe सफल", passed=True)
        return True

    def previous_host_login_needed(self, profile, owner):
        # gh may emit a CLI diagnostic instead of HTTP headers (no local login),
        # or write stderr before the status line. Never expose the raw response.
        rc, raw = self.gh(["api", "--include", "user"], profile, check=False, transport_limit=20)
        status_line = re.search(r"^HTTP/\S+ (\d{3})\b", raw, re.M)
        marker = status_line or re.search(r"\(HTTP (\d{3})\)", raw)
        status = int(marker[1]) if marker else 0
        if not rc and status == 200 and status_line:
            _, _, body = raw[status_line.start():].replace("\r\n", "\n").partition("\n\n")
            try:
                user = json.loads(body)
            except ValueError:
                user = None
            if not isinstance(user, dict) or type(user.get("id")) is not int:
                raise SetupError("PREVIOUS_HOST_IDENTITY_UNCONFIRMED", http=status)
            return user["id"] != owner

        if status == 429 or (status == 403 and re.search(
                r"rate limit|secondary rate|^retry-after:|^x-ratelimit-remaining:\s*0\s*$", raw, re.I | re.M)):
            raise SetupError("PREVIOUS_HOST_GITHUB_RATE_LIMITED", http=status)
        if status == 403 and re.search(r"account (?:has been |is |was )?(?:suspended|blocked|flagged)", raw, re.I):
            raise SetupError("PREVIOUS_HOST_ACCOUNT_RESTRICTED", http=status)
        if rc and status in (401, 403):
            return True
        if not status and (rc == 4 or re.search(
                r"gh auth login|not logged in|no (?:authentication )?token (?:found|available)", raw, re.I)):
            return True
        raise SetupError("PREVIOUS_HOST_GITHUB_READ_UNCONFIRMED", rc=rc or 1, http=status)

    def previous_host_profile(self, previous):
        if self.saved_handover or self.terminal_only:
            raise SetupError("PREVIOUS_HOST_ACCESS_DISABLED")
        """Find a verified owner login without changing the selected account."""
        owner = previous.get("hosting_user_id")
        if type(owner) is not int:
            raise SetupError("PREVIOUS_HOST_OWNER_UNCONFIRMED")
        recovery_profile = self.base / "operations" / self.op["id"] / "previous-host-gh"
        profiles = [previous.get("hosting_profile")]
        if (recovery_profile / "hosts.yml").is_file():
            profiles.insert(0, recovery_profile)
        if self.op.get("hosting_user_id") == owner:
            profiles.insert(0, self.hosting_profile())
        for profile in dict.fromkeys(p for p in profiles if p):
            if self.github_user(profile).get("id") == owner:
                return profile
        # An earlier selection for this same GitHub user may still have
        # a working login. Derive its private profile from the receipt path.
        seen = {str(p) for p in profiles if p}
        for receipt in (self.base / "operations").glob("*/codespace_selection.json"):
            candidate = receipt.parent / "github-staging"
            if (str(candidate) in seen or not OP_RE.fullmatch(receipt.parent.name)
                    or not (candidate / "hosts.yml").is_file()):
                continue
            saved = read_json(receipt)
            if (saved.get("id") == receipt.parent.name and saved.get("canonical") == CANONICAL
                    and saved.get("hosting_user_id") == owner and self.github_user(candidate).get("id") == owner):
                return candidate
        old_profile = previous.get("hosting_profile")
        login = previous.get("hosting_login", "")
        if not LOGIN_RE.fullmatch(login):
            raise SetupError("PREVIOUS_HOST_OWNER_UNCONFIRMED")
        if old_profile and not self.previous_host_login_needed(old_profile, owner):
            return old_profile
        if self.terminal_only or self.saved_handover:
            raise SetupError("PREVIOUS_HOST_AUTHORIZATION_UNAVAILABLE_NO_LOGIN")
        self.reporter.note(f"पुराने Codespace की स्थिति जाँचने के लिए GitHub पर {login} से login करें।")
        profile = recovery_profile
        self.auth(profile, fresh=True, automatic_browser=True)
        if self.verified_users[str(profile)]["id"] != owner:
            raise SetupError("PREVIOUS_HOST_OWNER_UNCONFIRMED")
        return profile

    def offline_host_state(self, machine, previous):
        profile = self.previous_host_profile(previous)
        owner = previous["hosting_user_id"]
        rc, raw = self.gh(["api", "--include", "user/codespaces/" + machine], profile,
                          check=False, transport_limit=30)
        headers, _, body = raw.replace("\r\n", "\n").partition("\n\n")
        status = re.match(r"HTTP/\S+ (\d{3})\b", headers)
        if status and status[1] == "200" and not rc:
            info = json.loads(body)
            if info.get("name") == machine and (info.get("owner") or {}).get("id") == owner:
                if info.get("state") == "Shutdown":
                    return "Shutdown"
                raise SetupError("PREVIOUS_HOST_STILL_ACTIVE_OR_TRANSITIONING")
        # A lone 404 can also mean hidden by permissions. Require the original
        # repo, full codespace OAuth scope and a complete same-owner inventory.
        if not rc or not status or status[1] != "404":
            raise SetupError("PREVIOUS_HOST_STATE_UNCONFIRMED")
        _, account = self.gh(["api", "--include", "user"], profile, transport_limit=30)
        account_headers = account.replace("\r\n", "\n").partition("\n\n")[0]
        scopes = re.search(r"^x-oauth-scopes:[ \t]*(.*)$", account_headers, re.I | re.M)
        if not scopes or not {"codespace", "repo"}.issubset({v.strip() for v in scopes[1].split(",")}):
            raise SetupError("PREVIOUS_HOST_SCOPE_UNCONFIRMED")
        selection_id = previous.get("codespace_selection_id", previous["id"])
        if not OP_RE.fullmatch(selection_id):
            raise SetupError("PREVIOUS_HOST_RECEIPT_UNCONFIRMED")
        selection = read_json(self.selection_path(selection_id))
        repository = selection.get("machine_repository", "")
        if (selection.get("machine") != machine or selection.get("hosting_user_id") != owner
                or not re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", repository)):
            raise SetupError("PREVIOUS_HOST_REPOSITORY_UNCONFIRMED")
        origin = self.gh_json(["api", "repos/" + repository], profile)
        if origin.get("full_name", "").lower() != repository.lower():
            raise SetupError("PREVIOUS_HOST_REPOSITORY_UNCONFIRMED")
        pages = self.gh_json(["api", "--paginate", "--slurp", "user/codespaces?per_page=100"], profile)
        if not isinstance(pages, list) or not pages:
            raise SetupError("PREVIOUS_HOST_INVENTORY_UNCONFIRMED")
        machines = [m for page in pages for m in page["codespaces"]]
        names = {m["name"] for m in machines if (m.get("owner") or {}).get("id") == owner}
        if (len(names) != len(machines) or machine in names
                or any(page.get("total_count") != len(names) for page in pages)):
            raise SetupError("PREVIOUS_HOST_INVENTORY_UNCONFIRMED")
        return "Deleted"

    def recover_expired_drain(self):
        broker = self.op.get("broker_url", "")
        machine, tx = self.op["machine"], self.op["id"]
        if not BROKER_RE.fullmatch(broker) or not MACHINE_RE.fullmatch(machine) or not OP_RE.fullmatch(tx):
            raise SetupError("HANDOVER_IDENTITY_UNCONFIRMED")

        if self.terminal_only or self.saved_handover:
            if self.op.get("terminal_detach_intent"):
                # Retirement can have succeeded before its response or later
                # registry acknowledgement was lost. Finish the exact saved
                # intent before interpreting an empty old queue as a drain.
                self.detach_previous_terminal()
            # The backend's exact fenced empty-queue proof needs neither a
            # previous phone receipt nor access to the previous hosting account.
            proof = self.remote_transaction("recheck-drain")
            if proof.get("state") == "DRAINING" and proof.get("drain_verified") is True:
                return self.remote_transaction("resume")

        def post(ident, target, route, payload):
            grant = read_json(self.base / "operations" / ident / "credentials.json").get("agent_token", "")
            if not re.fullmatch(r"[a-f0-9]{64}", grant):
                raise SetupError("SAVED_AGENT_CREDENTIAL_MISSING")
            return self.request_json(f"{broker}/agent/{target}/{route}", bearer=grant,
                                     data=payload, attempts=1, timeout=20)

        backend = post(tx, machine, "transaction", {"operation": "status", "transaction_id": tx})
        if (backend.get("transaction_id") != tx or backend.get("machine") != machine
                or backend.get("state") != "draining" or backend.get("selected") is not False):
            return None
        if backend.get("expired_running_jobs") or backend.get("detach_pending"):
            if (self.terminal_only or self.saved_handover) and (
                    self.detach_stale or self.saved_handover or self.op.get("terminal_detach_intent")):
                self.detach_previous_terminal()
                proof = self.remote_transaction("recheck-drain")
                if proof.get("state") == "DRAINING" and proof.get("drain_verified") is True:
                    return self.remote_transaction("resume")
                return None
            source = backend.get("drain_source") or {}
            old_id = source.get("transaction_id", "")
            old_machine = source.get("machine", "")
            if (not OP_RE.fullmatch(old_id) or not MACHINE_RE.fullmatch(old_machine)
                    or old_machine == machine or type(source.get("generation")) is not int):
                raise SetupError("PREVIOUS_DRAIN_SOURCE_UNCONFIRMED")
            previous = read_json(self.base / "operations" / old_id / "operation.json")
            if (previous.get("id") != old_id or previous.get("machine") != old_machine
                    or previous.get("broker_url") != broker or not previous.get("committed")):
                raise SetupError("PREVIOUS_HOST_RECEIPT_UNCONFIRMED")
            fence = {"transaction_id": tx, "generation": source["generation"]}
            inspection = post(old_id, old_machine, "control", dict(fence, operation="inspect-offline-drain"))
            if not (inspection.get("ok") is True and inspection.get("transaction_id") == tx
                    and inspection.get("generation") == source["generation"] and inspection.get("claims")):
                return None
            provider = self.offline_host_state(old_machine, previous)
            post(old_id, old_machine, "control", dict(fence, operation="settle-offline-drain",
                 claims=inspection["claims"], provider_state=provider))
        # The exact VM independently verifies the journal, generation, drain
        # counts and pointer under its install lock before allowing a resume.
        proof = self.remote_transaction("recheck-drain")
        if proof.get("state") == "DRAINING" and proof.get("drain_verified") is True:
            return self.remote_transaction("resume")
        return None

    def terminal_transaction(self, operation, **payload):
        """Use the candidate's existing scoped grant, never mint a replacement."""
        broker, machine, tx = (self.op.get("broker_url", ""),
                               self.op.get("machine", ""), self.op.get("id", ""))
        if not BROKER_RE.fullmatch(broker) or not MACHINE_RE.fullmatch(machine) or not OP_RE.fullmatch(tx):
            raise SetupError("HANDOVER_IDENTITY_UNCONFIRMED")
        saved = read_json(self.secrets_file())
        grant = saved.get("agent_token", "") if isinstance(saved, dict) else ""
        if not isinstance(grant, str) or not re.fullmatch(r"[a-f0-9]{64}", grant):
            raise SetupError("SAVED_AGENT_CREDENTIAL_MISSING")
        result = self.request_json(f"{broker}/agent/{machine}/transaction", bearer=grant,
                                   data=dict(payload, operation=operation, transaction_id=tx),
                                   attempts=1, timeout=20)
        if (not isinstance(result, dict) or result.get("ok") is not True
                or result.get("transaction_id") != tx or result.get("machine") != machine
                or type(result.get("generation")) is not int or result["generation"] < 1):
            raise SetupError("TERMINAL_TRANSACTION_IDENTITY_UNCONFIRMED")
        return result

    def ensure_terminal_broker(self, broker):
        health = self.request_json(broker + "/health", attempts=1, timeout=20)
        if (health.get("terminal_control_protocol") == 1
                and (not (self.detach_stale or self.saved_handover) or health.get("detach_protocol") == 1)):
            return
        # This helper consumes only the already selected Cloudflare profile.
        # It preserves the live namespace, grants and original probe binding.
        # CF's account-selection command is intentionally never invoked here.
        script = ROOT / "terminal_broker_upgrade.py"
        if not script.is_file():
            raise SetupError("TERMINAL_BROKER_UPGRADE_HELPER_MISSING")
        args = [sys.executable, str(script), "--source-sha", self.installed_sha(),
                "--broker", broker, "--state-dir", str(self.base / "operations" / self.op["id"] / "terminal-broker-upgrade")]
        desired = self.config.get("desired_broker") or {}
        if desired.get("broker_url") == broker and desired.get("account_id"):
            args += ["--account", desired["account_id"]]
        self.reporter.note("सेव किए हुए Cloudflare connection पर terminal runtime update हो रहा है; नया login नहीं खुलेगा।")
        rc, output = self.runner.run(args, check=False)
        if rc:
            code = re.search(r"^(TERMINAL_BROKER_[A-Z_]{1,100})$", output, re.M)
            raise SetupError(code[1] if code else "TERMINAL_BROKER_UPGRADE_UNCONFIRMED", rc=rc)
        health = self.request_json(broker + "/health", attempts=1, timeout=20)
        if health.get("terminal_control_protocol") != 1 or ((self.detach_stale or self.saved_handover) and health.get("detach_protocol") != 1):
            raise SetupError("TERMINAL_BROKER_UPGRADE_UNCONFIRMED")

    def inspect_previous_terminal(self):
        """Wait for a late report or a broker-verified change of eligibility."""
        deadline = time.monotonic() + HANDOVER_RECHECK_SECONDS
        waiting_for = None
        heartbeat = last_change = None
        while True:
            check = self.terminal_transaction("inspect-detach")
            if check.get("detach_protocol") != 1:
                raise SetupError("TERMINAL_DETACH_NOT_ELIGIBLE")
            if check.get("eligible") is True or check.get("detached") is True:
                return check
            reason = check.get("reason")
            if reason == "CANDIDATE_NOT_DRAINING":
                raise SetupError("TERMINAL_DETACH_CANDIDATE_NOT_DRAINING", rc=75)
            if reason not in ("PREVIOUS_AGENT_NOT_STALE", "RUNNING_JOB_NOT_EXPIRED", "DRAIN_ALREADY_EMPTY"):
                raise SetupError("TERMINAL_DETACH_NOT_ELIGIBLE")
            snapshot = check.get("snapshot")
            candidate = snapshot.get("candidate") if isinstance(snapshot, dict) else None
            if (not isinstance(candidate, dict) or candidate.get("machine") != self.op["machine"]
                    or candidate.get("transaction_id") != self.op["id"]
                    or candidate.get("generation") != check.get("generation")
                    or not isinstance(snapshot.get("claims"), list)):
                raise SetupError("TERMINAL_DETACH_SNAPSHOT_INVALID")
            # A completion can race the first status read. Even an empty
            # snapshot must pass the selected host's independent locked recheck.
            if not snapshot["claims"]:
                return None
            if reason == "DRAIN_ALREADY_EMPTY":
                raise SetupError("TERMINAL_DETACH_SNAPSHOT_INVALID")
            now = time.monotonic()
            remaining = deadline - now
            if reason == "PREVIOUS_AGENT_NOT_STALE":
                previous = snapshot.get("previous")
                machine = previous.get("machine") if isinstance(previous, dict) else None
                if (not isinstance(machine, str) or not MACHINE_RE.fullmatch(machine)
                        or machine.lower() in ("auto", "new", self.op["machine"].lower())):
                    raise SetupError("TERMINAL_DETACH_SNAPSHOT_INVALID")
                stamp = snapshot.get("heartbeat_at")
                if type(stamp) is not int or stamp <= 0:
                    raise SetupError("TERMINAL_PREVIOUS_HEARTBEAT_UNCONFIRMED", rc=75)
                if stamp != heartbeat:
                    heartbeat, last_change = stamp, now
                # The agent normally pings every 25 s. If its timestamp stopped
                # advancing, finish observing that last pulse within a hard cap.
                # Phone time never establishes eligibility or changes a claim.
                if remaining <= 0 and now - last_change >= 35:
                    remaining = min(deadline + HANDOVER_STOP_GRACE_SECONDS,
                                    last_change + HANDOVER_RECHECK_SECONDS) - now
            if remaining <= 0:
                if reason == "PREVIOUS_AGENT_NOT_STALE":
                    self.reporter.note("पुरानी कमांड का नतीजा या एजेंट के रुकने की पुष्टि अभी बाकी है। "
                                       "पुष्टि के बाद इसी फ़ोन पर cd --resume चलाएँ।")
                    raise SetupError("TERMINAL_PREVIOUS_AGENT_ONLINE", rc=75)
                raise SetupError("TERMINAL_PREVIOUS_JOB_PENDING", rc=75)
            if waiting_for != reason:
                waiting_for = reason
                if reason == "PREVIOUS_AGENT_NOT_STALE":
                    self.reporter.note(f"नया Codespace चालू रखें — {self.op['machine']}\n"
                                       f"पुराना Codespace — {machine}\n"
                                       "पुराने काम का नतीजा बाकी है। अगर काम सेव है और कुछ चल नहीं रहा है, "
                                       "तो https://github.com/codespaces पर सिर्फ़ पुराने वाले को Stop करें। "
                                       "यह कमांड अपने आप दोबारा जाँच करेगी।")
                else:
                    self.reporter.note("पुरानी कमांड का समय बाकी है। उसके पूरा होने का इंतज़ार है।")
            time.sleep(min(HANDOVER_RECHECK_INTERVAL, remaining))

    def detach_previous_terminal(self):
        """Authorized independent takeover; retain unknown results, never replay."""
        if not (self.terminal_only or self.saved_handover) or not (
                self.saved_handover or self.detach_stale or self.op.get("terminal_detach_intent")):
            raise SetupError("TERMINAL_DETACH_EXPLICIT_OPTION_REQUIRED")
        intent = self.op.get("terminal_detach_intent")
        if intent is None:
            inspection = self.inspect_previous_terminal()
            if inspection is None:
                return  # recover_expired_drain rechecks the journal before resuming.
            snapshot = inspection.get("snapshot")
            candidate = snapshot.get("candidate", {}) if isinstance(snapshot, dict) else {}
            if (not isinstance(candidate, dict) or candidate.get("transaction_id") != self.op["id"]
                    or candidate.get("machine") != self.op["machine"]
                    or candidate.get("generation") != inspection["generation"]
                    or not re.fullmatch(r"[a-f0-9]{64}", str(snapshot.get("snapshot_sha256", "")))):
                raise SetupError("TERMINAL_DETACH_SNAPSHOT_INVALID")
            intent = {"confirmation": "retain_outcome_unknown", "snapshot": snapshot}
            self.op["terminal_detach_intent"] = intent
            self.save()  # A lost response must retry this exact snapshot.
        if (not isinstance(intent, dict) or intent.get("confirmation") != "retain_outcome_unknown"
                or not isinstance(intent.get("snapshot"), dict)
                or intent["snapshot"].get("candidate", {}).get("transaction_id") != self.op["id"]
                or intent["snapshot"].get("candidate", {}).get("machine") != self.op["machine"]):
            raise SetupError("TERMINAL_DETACH_SNAPSHOT_INVALID")
        self.reporter.note("पुराने expired jobs के परिणाम अज्ञात रखे जाएँगे; उनका रिकॉर्ड बचेगा और वे दोबारा नहीं चलेंगे।")
        result = self.terminal_transaction("detach-stale", **intent)
        if result.get("detached") is not True or not isinstance(result.get("receipt"), dict):
            raise SetupError("TERMINAL_DETACH_OUTCOME_UNCONFIRMED")
        self.op["terminal_detach_receipt"] = result["receipt"]
        self.save()
        self.reporter.note("पुराने agent को नए commands मिलना बंद है। पुराने processes का अंतिम परिणाम अभी भी अज्ञात है।")

    def verify_terminal_command(self):
        """A fixed, authenticated pwd proves execution, not a historical READY."""
        intent = self.op.get("terminal_probe_pending")
        if intent is None:
            intent = {"id": "terminal_probe_" + secrets.token_hex(16), "requested_at": int(time.time())}
            self.op["terminal_probe_pending"] = intent
            self.save()
        if not isinstance(intent, dict) or not re.fullmatch(r"terminal_probe_[a-f0-9]{32}", str(intent.get("id", ""))):
            raise SetupError("TERMINAL_PROBE_RECEIPT_INVALID")
        deadline = time.monotonic() + 90
        self.reporter.note("Cloudflare से वास्तविक pwd command की पुष्टि हो रही है।")
        while True:
            result = self.terminal_transaction("terminal-probe", probe_id=intent["id"])
            probe = result.get("probe") or {}
            if probe.get("id") != intent["id"]:
                raise SetupError("TERMINAL_PROBE_IDENTITY_UNCONFIRMED")
            if probe.get("status") == "completed":
                if type(probe.get("exit_code")) is not int or probe["exit_code"] != 0 or probe.get("output") != "/workspaces\n":
                    raise SetupError("TERMINAL_PROBE_FAILED")
                self.op["terminal_probe_receipt"] = dict(probe, verified_at=int(time.time()),
                                                        generation=result["generation"])
                self.op.pop("terminal_probe_pending", None)
                self.op["terminal_verified_at"] = int(time.time())
                self.save()
                self.reporter.event("TERMINAL_COMMAND_VERIFIED", "Cloudflare terminal: pwd पूरा हुआ, exit 0", passed=True)
                return
            if (probe.get("status") == "expired" and probe.get("started_at") is None
                    and type(probe.get("expires_at")) is int and probe["expires_at"] <= time.time()):
                # Only an unclaimed expired read-only probe may get a new ID on
                # the next invocation. A running/uncertain command never does.
                self.op["terminal_probe_receipt"] = dict(probe, generation=result["generation"])
                self.op.pop("terminal_probe_pending", None)
                self.save()
                raise SetupError("TERMINAL_AGENT_OFFLINE_PROBE_NOT_EXECUTED", rc=75)
            if probe.get("status") not in ("queued", "running"):
                raise SetupError("TERMINAL_PROBE_OUTCOME_UNCONFIRMED")
            if time.monotonic() >= deadline:
                raise SetupError("TERMINAL_PROBE_STILL_PENDING", rc=75)
            time.sleep(3)

    def remote_transaction(self, action):
        # A long SSH wait can lose its reply after the detached supervisor
        # accepted the request. Only read the exact journal on that retry.
        if not (self.saved_handover or self.terminal_only) or action not in ("commit", "resume", "status"):
            return self._remote_transaction_once(action)
        try:
            return self._remote_transaction_once(action, bounded=True)
        except SetupError as failure:
            if failure.code not in ("REMOTE_TRANSACTION_OUTCOME_UNCONFIRMED", "TRANSPORT_OUTCOME_UNCONFIRMED"):
                raise
        self.reporter.note("SSH का जवाब नहीं मिला। उसी अनुरोध की स्थिति दोबारा जाँच रहे हैं।")
        return self._remote_transaction_once("status", bounded=True)

    def _remote_transaction_once(self, action, *, bounded=False):
        if action not in ("status", "commit", "abort", "resume", "rollback", "inspect-abort", "recheck-drain"):
            raise ValueError(action)
        machine = self.op.get("machine", "")
        if not MACHINE_RE.fullmatch(machine):
            raise SetupError("EXACT_MACHINE_REQUIRED")
        arguments = ["--" + action, self.op["id"]]
        if action not in ("status", "inspect-abort", "recheck-drain"):
            arguments += ["--wait", "10" if action == "abort" or bounded else "180"]
            # Mutations print safe markers. Only the subsequent authoritative
            # status JSON is a receipt, including after a lost/mixed SSH reply.
        program = ("import os,pathlib,pwd,subprocess,sys\n"
                   "home=pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)\n"
                   "script=str(home/'.local/share/aaris-turbo/transaction_install.py')\n")
        if action in ("inspect-abort", "recheck-drain"):
            # A legacy supervisor cannot resume a terminal receipt. Reopen only
            # the original pre-cutover journal after independently confirming
            # an empty drain. Abort inspection remains read-only.
            program += (
                "import json,runpy\n"
                "tx=" + repr(self.op["id"]) + "\n"
                "machine=" + repr(machine) + "\n"
                "result={'transaction_id':tx,'state':'RECONCILE_REQUIRED','abort_verified':False}\n"
                "try:\n"
                " m=runpy.run_path(script); layout=m['Layout']()\n"
                " with m['lock'](layout.install_lock):\n"
                "  directory=layout.transaction(tx); local=m['load_json'](directory/'state.json')\n"
                "  candidate=layout.generations/tx; supervisor=directory/'supervisor.json'\n"
                "  if (local.get('transaction_id')==tx and local.get('machine')==machine\n"
                "      and local.get('state') in ('RECONCILE_REQUIRED','FAILED','ABORTED')\n"
                "      and pathlib.Path(local.get('candidate',''))==candidate\n"
                "      and layout.current()!=candidate and layout.fingerprint()==local.get('previous_fingerprint')\n"
                "      and not (supervisor.exists() and m['same_process'](m['load_json'](supervisor)))):\n"
                "   active=layout.active_agent()\n"
                "   if not active or str(candidate/'agent.py') not in active['argv']:\n"
                "    backend=m['bridge_for'](candidate,m['agent_module'](candidate)).transaction(tx,'status')\n"
                "    if (backend.get('transaction_id')==tx and backend.get('machine')==machine\n"
                "        and backend.get('state')=='aborted' and backend.get('generation')==local.get('generation')\n"
                "        and backend.get('active_generation')==local.get('generation',0)-1\n"
                "        and backend.get('selected') is False):\n"
                "     result.update(state='ABORTED',abort_verified=True)\n"
                + ("    if (local.get('state')=='RECONCILE_REQUIRED' and local.get('error')=='JOB_COMPLETION_UNCONFIRMED'\n"
                   "        and (directory/'commit.request').exists() and not (directory/'rollback.request').exists()\n"
                   "        and not (directory/'abort.request').exists() and backend.get('transaction_id')==tx\n"
                   "        and backend.get('machine')==machine and backend.get('state')=='draining'\n"
                   "        and backend.get('generation')==local.get('generation') and backend.get('selected') is False\n"
                   "        and backend.get('active_generation')==local.get('generation',0)-1\n"
                   "        and backend.get('probe_verified') is True and backend.get('running_jobs')==0\n"
                   "        and backend.get('detach_pending') is not True\n"
                   "        and backend.get('expired_running_jobs')==0):\n"
                   "     m['update'](layout,tx,'DRAINING',error=None,backend_state='draining',running_jobs=0)\n"
                   "     result.update(state='DRAINING',drain_verified=True)\n" if action=="recheck-drain" else "")
                + "except Exception:\n"
                " pass\n"
                "print(json.dumps(result,sort_keys=True))\n"
            )
        else:
            if action != "status":
                program += "subprocess.run([sys.executable,script]+" + repr(arguments) + ",check=False)\n"
            program += "os.execv(sys.executable,[sys.executable,script,'--status'," + repr(self.op["id"]) + "])\n"
        cmd = "python3 -c " + shlex.quote(program)
        rc, output = self.gh(["codespace", "ssh", "-c", machine, "--", cmd], self.hosting_profile(), check=False,
                             **({"transport_limit": 45} if action == "abort" or bounded else {}))
        for line in reversed(output.splitlines()):
            try:
                result = json.loads(line)
                if isinstance(result, dict) and result.get("transaction_id") == self.op["id"]:
                    if bounded and result.get("state") != "NOT_FOUND" and result.get("machine") != machine:
                        raise SetupError("TERMINAL_TRANSACTION_IDENTITY_UNCONFIRMED")
                    return result
            except ValueError:
                continue
        raise SetupError("REMOTE_TRANSACTION_OUTCOME_UNCONFIRMED", rc=rc or 1)

    def commit_agent(self):
        if self.op.get("agent_ready"):
            return
        self.phase("AGENT_COMMIT_RECONCILE", "सहेजे हुए agent handover की पुष्टि हो रही है")
        if self.op.get("commit_requested"):
            # Lost SSH responses must be reconciled before another mutation.
            status = self.remote_transaction("status")
            state = status.get("state", status.get("phase"))
            if state in ("PREPARED", "STAGED"):
                # The prior phone receipt may precede the remote request.
                status = self.remote_transaction("commit")
            elif state in HANDOVER_PENDING - {"ROLLBACK_REQUESTED", "ROLLBACK_DRAINING"}:
                status = self.remote_transaction("resume")
        else:
            self.op["commit_requested"] = True
            self.save()
            status = self.remote_transaction("commit")
        # Short SSH calls keep the phone responsive while the same remote
        # supervisor drains. Retain the previous total observation window.
        deadline = time.monotonic() + (350 if self.saved_handover or self.terminal_only else 180)
        previous_state = None
        recovery_attempted = False
        while True:
            if (not recovery_attempted and self.op.get("command") == "codespace"
                    and status.get("state") == "RECONCILE_REQUIRED"
                    and status.get("error") == "JOB_COMPLETION_UNCONFIRMED"):
                recovery_attempted = True
                retired = self.remote_transaction("inspect-abort")
                if retired.get("state") == "ABORTED" and retired.get("abort_verified") is True:
                    status = retired
                else:
                    try:
                        status = self.recover_expired_drain() or status
                    except SetupError as exc:
                        if exc.code != "TERMINAL_DETACH_CANDIDATE_NOT_DRAINING":
                            raise
                        # Preparation may have expired mid-watch. Only the same
                        # selected host's locked abort proof permits a retry.
                        retired = self.remote_transaction("inspect-abort")
                        if retired.get("state") != "ABORTED" or retired.get("abort_verified") is not True:
                            raise
                        status = retired
            if status.get("state", status.get("phase")) not in HANDOVER_PENDING:
                break
            if time.monotonic() >= deadline:
                raise SetupError("AGENT_HANDOVER_STILL_PENDING", rc=75)
            if previous_state != status.get("state"):
                previous_state = status.get("state")
                self.reporter.note("⏳ पिछली कमांड पूरी होने का इंतज़ार है।"
                                   if previous_state == "DRAINING" else "⏳ उसी एजेंट का कनेक्शन जाँच रहे हैं।")
            time.sleep(5)
            status = self.remote_transaction("status")
        state = status.get("state", status.get("phase"))
        if state != "READY":
            error = status.get("error")
            self.op["handover_state"] = state if state in HANDOVER_TERMINAL else "UNKNOWN"
            self.op["handover_error"] = error if error in HANDOVER_ERRORS else None
            if state in ("RECONCILE_REQUIRED", "FAILED") and self.op.get("command") == "codespace":
                proof = self.remote_transaction("inspect-abort")
                if proof.get("state") == "ABORTED" and proof.get("abort_verified") is True:
                    state = "ABORTED"
                    self.op["handover_state"] = state
            if state in ("ROLLED_BACK", "ABORTED"):
                self.op["status"] = "CANCELLED"
                self.cleanup_secret()
                self.save()
                raise SetupError("AGENT_HANDOVER_ABORTED_RETRY_SAFE")
            self.op["status"] = "RECONCILE_REQUIRED"
            self.save()
            raise SetupError("AGENT_HANDOVER_NOT_COMMITTED_" + self.op["handover_state"]
                             + ("_" + self.op["handover_error"] if self.op["handover_error"] else ""))
        self.op["agent_ready"] = True
        self.op["handover_state"] = "READY"
        self.op.pop("handover_error", None)
        self.op["agent_verified_at"] = int(time.time())
        self.phase("AGENT_READY", "Cloudflare terminal तैयार है। इसी Codespace पर commands चल सकती हैं", passed=True)

    def remember_broker_variables(self):
        for key, variable in (("original_broker", "AARIS_BROKER_URL"),
                              ("original_next_broker", "AARIS_NEXT_BROKER_URL")):
            if key not in self.op:
                self.op[key] = self.read_broker_variable(variable)
                self.save()

    def set_broker_variable(self, broker, *, desired=False):
        variable = "AARIS_NEXT_BROKER_URL" if desired else "AARIS_BROKER_URL"
        original_key = "original_next_broker" if desired else "original_broker"
        before = self.read_broker_variable(variable)
        if original_key not in self.op:
            self.op[original_key] = before if BROKER_RE.fullmatch(before) else ""
            self.save()
        elif before and before not in (self.op[original_key], broker):
            raise SetupError("BROKER_CHANGED_BY_ANOTHER_OPERATION")
        if before == broker:
            return
        rc, _ = self.gh(["variable", "set", variable, "-R", CANONICAL, "--body", broker], check=False)
        if rc:
            if self.read_broker_variable(variable) != broker:
                raise SetupError("BROKER_SAVE_OUTCOME_UNCONFIRMED", rc=rc)

    def read_broker_variable(self, name):
        if name not in ("AARIS_BROKER_URL", "AARIS_NEXT_BROKER_URL"):
            raise ValueError(name)
        self.reporter.step = "CANONICAL_CONFIG_READ"
        rc, found = self.gh(["api", "--include", f"repos/{CANONICAL}/actions/variables/{name}"],
                            check=False, transport_limit=25)
        headers, _, body = found.replace("\r\n", "\n").partition("\n\n")
        status = re.match(r"HTTP/\S+ ([1-5][0-9]{2})(?:\s|$)", headers)
        http = int(status[1]) if status else 0
        if rc and http == 404:
            return ""
        if rc or http != 200:
            raise SetupError("CANONICAL_CONFIG_READ_UNCONFIRMED", rc=rc or 1, http=http)
        try:
            variable = json.loads(body)
        except ValueError:
            raise SetupError("CANONICAL_CONFIG_READ_UNCONFIRMED", http=http) from None
        if not isinstance(variable, dict) or variable.get("name") != name or not isinstance(variable.get("value"), str):
            raise SetupError("CANONICAL_CONFIG_READ_UNCONFIRMED", http=http)
        value = variable["value"].strip()
        if value and not BROKER_RE.fullmatch(value):
            raise SetupError("CANONICAL_BROKER_VARIABLE_INVALID")
        return value

    def publish_connection(self, broker, pending=False, *, publish_remote=True):
        if self.op.get("committed"):
            return
        project_id = self.op["id"]
        if (self.op.get("command") == "codespace" and (self.terminal_only or self.saved_handover)
                and not self.op.get("recovery_parent")):
            project = self.unfinished_project_operation(self.op.get("machine"))
            if project:
                project_id = project["id"]
        if self.op.get("command") == "codespace" and self.saved_handover:
            self.portable_project_checkpoint(self.project_target())  # import legacy pin before switching project_operation
        self.phase("SAVE_CONNECTION", "सत्यापित configuration सेव हो रही है")
        # A verified broker with no reachable agent is desired state. Keep the
        # actually active broker untouched, including from other clients.
        if publish_remote:
            self.set_broker_variable(broker, desired=True)
        if not pending:
            _, token = self.gh(["auth", "token", "-h", "github.com"], self.hosting_profile())
            self.gh(["secret", "set", "CODESPACE_PAT", "-R", CANONICAL], data=token.strip())
            self.set_broker_variable(broker)
            old_active = self.config.get("active") or {}
            old_broker = old_active.get("broker_url") or self.op.get("original_broker")
            if old_broker and old_broker != broker:
                self.config["previous_connection"] = {
                    "broker_url": old_broker, "machine": old_active.get("machine"),
                    "selected": False,
                    "retirement": "AGENT_HANDOVER_VERIFIED" if old_active.get("machine") == self.op.get("machine") else "PENDING",
                }
            self.config["active"] = {"broker_url": broker, "machine": self.op["machine"], "hosting_login": self.op["hosting_login"], "hosting_profile": self.hosting_profile(), "operation": self.op["id"]}
        previous_desired = self.config.get("desired_broker") or {}
        account_id = self.op.get("candidate", {}).get("account_id")
        if account_id is None and previous_desired.get("broker_url") == broker:
            account_id = previous_desired.get("account_id")
        self.config["desired_broker"] = {"broker_url": broker, "account_id": account_id, "operation": self.op["id"], "state": "CF_READY_CODESPACE_PENDING" if pending else "CONNECTED"}
        self.op["committed"] = True
        self.op["status"] = "COMPLETE" if self.op["command"] == "cf" else "PROVISIONING"
        if self.op["command"] == "codespace":
            self.config["project_operation"] = project_id
        self.save()  # Actual commit receipt precedes optional cleanup.
        if self.op["command"] == "cf":
            self.config.setdefault("cleanup", []).append({"kind": "cf_receipt", "operation": self.op["id"]})
            self.save()
        self.cleanup_secret()
        self.retry_cleanup(cloudflare_only=self.op["command"] == "cf")

    def cleanup_secret(self):
        name = self.op.get("credential_secret")
        if name and self.op.get("credential_staged"):
            entry = {"kind": "secret", "name": name}
            queue = self.config.setdefault("cleanup", [])
            if entry not in queue:
                queue.append(entry)
            self.op["credential_staged"] = False
            self.save()

    def retry_cleanup(self, *, cloudflare_only=False):
        pending = []
        for item in self.config.get("cleanup", []):
            if cloudflare_only and item.get("kind") != "cf_receipt":
                pending.append(item)
                continue
            try:
                if item.get("kind") == "secret" and re.fullmatch(r"AARIS_STAGE_[0-9A-F]{32}", str(item.get("name", ""))):
                    rc, output = self.gh(["secret", "delete", item["name"], "-R", CANONICAL], check=False, transport_limit=30)
                    if rc and "HTTP 404" not in output:
                        pending.append(item)
                elif item.get("kind") == "cf_receipt" and OP_RE.fullmatch(str(item.get("operation", ""))):
                    rc, _ = self.runner.run(["bash", str(ROOT / "termux_cf_runner.sh"), "--mode", "commit", "--operation", item["operation"]], check=False, transport_limit=30)
                    if rc:
                        pending.append(item)
            except (SetupError, OSError):
                pending.append(item)
        self.config["cleanup"] = pending
        self.save()
        if pending and not cloudflare_only:
            self.reporter.note("ℹ️ Connection की स्थिति नहीं बदली। बाकी temporary cleanup अगली command पर फिर चलेगा।")

    def do_cf(self):
        self.cf_prepare()
        broker = self.op["candidate"]["broker_url"]
        if self.op.get("committed"):
            self.retry_cleanup(cloudflare_only=True)
            return
        # The GitHub publication and any machine handover belong to CD.
        self.publish_connection(broker, pending=True, publish_remote=False)
        self.phase("CF_READY_CODESPACE_PENDING", "Cloudflare खाता सत्यापित और सेव है", passed=True)

    def source_bundle(self):
        required = ["auto_provision_codespace.sh", "provision_codespace.py", "main_repository.py", "install_unity.sh", "verify_lfs.py", "unity_gui_deps.sh"]
        archive = self.scratch / "provision.tar"
        with tarfile.open(archive, "w") as tar:
            for name in required:
                source = ROOT / name
                if not source.is_file():
                    raise SetupError("LOCAL_INSTALLATION_INCOMPLETE_RUN_INSTALLER")
                tar.add(source, arcname=name, recursive=False)
        return archive.read_bytes()

    def install_provision(self):
        op = self.op["id"]
        runtime = self.installed_sha()
        if (not isinstance(op, str) or not OP_RE.fullmatch(op)
                or not isinstance(runtime, str) or not SHA_RE.fullmatch(runtime)
                or ("provision_runtime_sha" in self.op
                    and (not isinstance(self.op["provision_runtime_sha"], str)
                         or not SHA_RE.fullmatch(self.op["provision_runtime_sha"])))):
            raise SetupError("OPERATION_PROVISION_RUNTIME_SHA_INVALID")
        # The bundle is our own named public scripts, no auth material or project files.
        # Each reviewed runtime gets its own immutable helper. Keep the legacy
        # bundle and the independent project/op journal when upgrading readers.
        parts = [".local", "share", "aaris-provision", op, "releases", runtime]
        program = r'''import os,pathlib,pwd,sys,tarfile,tempfile
base=pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)
for part in PARTS:
 base=base/part
 if base.is_symlink() or (base.exists() and not base.is_dir()): raise SystemExit('UNSAFE_PROVISION_HELPER_PATH')
 base.mkdir(exist_ok=True,mode=0o700)
base.chmod(0o700)
allowed={'auto_provision_codespace.sh','provision_codespace.py','main_repository.py','install_unity.sh','verify_lfs.py','unity_gui_deps.sh'}
seen=set()
with tarfile.open(fileobj=sys.stdin.buffer,mode='r|') as archive:
 for entry in archive:
  if entry.name not in allowed or not entry.isfile() or entry.name in seen: raise SystemExit('INVALID_HELPER_BUNDLE')
  seen.add(entry.name); data=archive.extractfile(entry).read(); target=base/entry.name
  if target.is_symlink() or (target.exists() and not target.is_file()): raise SystemExit('UNSAFE_PROVISION_HELPER_PATH')
  if target.exists():
   if target.read_bytes()!=data: raise SystemExit('PROVISION_HELPER_SOURCE_CHANGED')
  else:
   fd,name=tempfile.mkstemp(prefix='.helper-',dir=base)
   try:
    os.fchmod(fd,0o700)
    with os.fdopen(fd,'wb') as out: out.write(data);out.flush();os.fsync(out.fileno())
    os.replace(name,target)
   finally:
    if os.path.exists(name): os.unlink(name)
if seen!=allowed: raise SystemExit('INCOMPLETE_HELPER_BUNDLE')
print('AARIS_PROVISION_HELPER_VERIFIED')
'''.replace("PARTS", repr(parts))
        remote = "python3 -c " + shlex.quote(program)
        _, out = self.gh(["codespace", "ssh", "-c", self.op["machine"], "--", remote], self.hosting_profile(), data=self.source_bundle())
        if "AARIS_PROVISION_HELPER_VERIFIED" not in out.splitlines():
            raise SetupError("PROVISION_HELPER_INSTALL_UNCONFIRMED")
        self.op["provision_runtime_sha"] = runtime
        self.op["provision_installed"] = True
        self.save()

    def rebuild_target(self, selection, timeout=10):
        machine = self.op["machine"]
        active = self.config.get("active") or {}
        if (not selection or self.selected_machine_differs(self.op, selection)
                or active.get("machine") != machine or active.get("broker_url") != self.op.get("broker_url")
                or type(selection.get("machine_id")) is not int):
            raise SetupError("CODESPACE_CONTAINER_REVIEW")
        info = self.gh_json(["api", "user/codespaces/" + machine], selection["hosting_profile"],
                            transport_limit=timeout)
        if "hosting_user_id" not in self.op:
            # Legacy committed journals predate numeric hosting IDs. Bind to the
            # verified selection only after matching the actual owner and name.
            if (not isinstance(info, dict) or (info.get("owner") or {}).get("id") != selection.get("hosting_user_id")
                    or info.get("name") != machine):
                raise SetupError("CODESPACE_CONTAINER_REVIEW")
            self.op["hosting_user_id"] = selection["hosting_user_id"]
        self.verify_codespace_owner(info)
        if (info["id"] != selection["machine_id"] or info["name"] != machine
                or info["owner"]["id"] != selection["hosting_user_id"]
                or info["repository"]["full_name"].lower() != selection["machine_repository"].lower()
                or info.get("devcontainer_path") != MINIMAL_DEVCONTAINER):
            raise SetupError("CODESPACE_CONTAINER_REVIEW")
        self.op["hosting_profile"] = selection["hosting_profile"]
        return info

    def rebuilt_handover(self, selection):
        # A replaced home may no longer contain the old grant, SSH key or helpers.
        # Preserve the old journal; publish exactly one new signed handover for
        # this same machine and pinned game SHA, even if the phone disconnects.
        parent = self.op
        receipt = parent["container_rebuild"]
        if "handover" not in receipt:
            receipt["handover"] = secrets.token_hex(16)
            self.save()
        ident = receipt["handover"]
        if not OP_RE.fullmatch(str(ident)):
            raise SetupError("OPERATION_IDENTITY_INVALID")
        directory = private_dir(self.base / "operations" / ident)
        path = directory / "operation.json"
        child = read_json(path)
        expected = {k: parent[k] for k in ("machine", "hosting_login", "source_sha",
                                            "project_sha", "broker_url")}
        expected.update(hosting_user_id=selection["hosting_user_id"], recovery_parent=parent["id"])
        if child:
            if child.get("id") != ident or any(child.get(k) != v for k, v in expected.items()):
                raise SetupError("CODESPACE_CONTAINER_REVIEW")
        else:
            child = {**expected, "id": ident, "canonical": CANONICAL, "command": "codespace",
                     "created": int(time.time()), "phase": "START", "status": "RUNNING",
                     "hosting_profile": selection["hosting_profile"], "codespace_selection_id": selection["id"],
                     "project_target": self.project_target().receipt(), "project_dir": parent["project_dir"],
                     "committed": False, "cd_runtime_contract": CD_RUNTIME_CONTRACT}
            atomic_json(path, child)
        self.config["operation"] = ident
        self.op = child
        self.save()
        self.reporter.note("Ubuntu 22.04 तैयार है। इसी Codespace का Cloudflare और Git connection फिर से जोड़ा जा रहा है।")
        return "REBUILT_CONTAINER"

    @staticmethod
    def rebuild_read_retryable(exc):
        # Retry observations only. Identity, permissions and other hard failures
        # must surface even when another read would fit in the watch window.
        return (exc.code in ("TRANSPORT_OUTCOME_UNCONFIRMED", "NETWORK_RETRY_REQUIRED") and not exc.http
                or exc.code == "PROVIDER_COMMAND_FAILED" and (exc.http in (408, 429) or 500 <= exc.http < 600))

    def observe_rebuild(self, selection, receipt, deadline):
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise SetupError("CODESPACE_CONTAINER_PENDING", rc=75)
        try:
            info = self.rebuild_target(selection, min(15, remaining))
        except SetupError as exc:
            if self.rebuild_read_retryable(exc):
                return "GitHub से स्थिति की पुष्टि बाकी है"
            raise
        state = info["state"]
        if state in ("Rebuilding", "Updating", "Starting", "Provisioning", "Queued", "Awaiting"):
            return "GitHub की स्थिति " + state
        if state != "Available":
            raise SetupError("CODESPACE_CONTAINER_BUILD_FAILED")
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise SetupError("CODESPACE_CONTAINER_PENDING", rc=75)
        try:
            self.discover_project(timeout=min(60, remaining))
        except SetupError as exc:
            if (self.rebuild_read_retryable(exc) or
                    (exc.code == "PROVIDER_COMMAND_FAILED" and exc.http == 0 and exc.rc in (1, 255))):
                return "GitHub पर Available है। SSH से Ubuntu 22.04 की पुष्टि बाकी है"
            raise
        if self.container["kind"] == "ubuntu":
            return self.rebuilt_handover(selection)
        if self.container["kind"] != "recovery":
            raise SetupError("CODESPACE_CONTAINER_BUILD_FAILED")
        if self.container["episode"] != receipt["episode"]:
            self.op["previous_container_rebuild"] = self.op.pop("container_rebuild")
            self.save()
            raise SetupError("CODESPACE_CONTAINER_BUILD_FAILED")
        if time.time() - receipt["requested_at"] > 180:
            raise SetupError("CODESPACE_CONTAINER_UNCONFIRMED")
        return "SSH पर अभी वही Alpine recovery container दिख रहा है"

    def watch_container_rebuild(self, selection):
        receipt = self.op["container_rebuild"]
        if not selection or receipt.get("machine_id") != selection.get("machine_id"):
            raise SetupError("CODESPACE_CONTAINER_REVIEW")
        began = time.monotonic()
        deadline = began + CONTAINER_WATCH_SECONDS
        last_notice = None
        next_notice = began
        self.reporter.event("CONTAINER_REBUILD", "सेव किए हुए rebuild की जाँच जारी है। Ctrl+C के बाद भी CD --resume यहीं से चलेगा")
        while time.monotonic() < deadline:
            observation = self.observe_rebuild(selection, receipt, deadline)
            if observation == "REBUILT_CONTAINER":
                return observation
            now = time.monotonic()
            if observation != last_notice or now >= next_notice:
                self.reporter.note(f"⏳ {observation} ({int(now - began)}s)")
                last_notice = observation
                next_notice = now + 30
            if now < deadline:
                time.sleep(min(8, deadline - now))
        raise SetupError("CODESPACE_CONTAINER_PENDING", rc=75)

    def repair_container(self, selection):
        info = self.rebuild_target(selection)
        if (info["state"] != "Available" or self.container.get("config") != MINIMAL_DEVCONTAINER_BLOB
                or not re.fullmatch(r"[0-9a-f]{64}", str(self.container.get("episode", "")))):
            raise SetupError("CODESPACE_CONTAINER_REVIEW")
        _, hook = self.gh(["api", f"repos/{CANONICAL}/contents/Tools/Turbo/ensure_agent.sh?ref=" + self.op["source_sha"],
                           "--jq", ".sha"], self.master(), transport_limit=10)
        if not SHA_RE.fullmatch(hook.strip()) or self.container.get("startup") != hook.strip():
            raise SetupError("CODESPACE_CONTAINER_REVIEW")
        self.reporter.note("GitHub ने Alpine recovery container खोला है। Ubuntu 22.04 के लिए इसी Codespace का सामान्य rebuild चाहिए।")
        self.reporter.note("गेम और /workspaces की फ़ाइलें रहेंगी। चल रहे काम रुकेंगे और container के home व /tmp में किए बदलाव हटेंगे।")
        if not sys.stdin.isatty() or input("इसी Codespace को rebuild करें? [y/N]: ").strip().lower() not in ("y", "yes"):
            raise SetupError("CODESPACE_CONTAINER_DECLINED")
        previous_handover = self.op.get("agent_ready") is True
        self.op["container_rebuild"] = {"machine_id": info["id"], "episode": self.container["episode"],
                                        "requested_at": int(time.time())}
        self.op["agent_ready"] = False
        self.phase("CONTAINER_REBUILD", "इसी Codespace का Ubuntu container फिर बनाया जा रहा है")
        try:
            rc, output = self.gh(["codespace", "rebuild", "-c", info["name"]], self.hosting_profile(),
                                 check=False, transport_limit=20)
        except SetupError as exc:
            if exc.code != "TRANSPORT_OUTCOME_UNCONFIRMED":
                raise
        else:
            if rc and re.search(r"\bHTTP (?:400|401|402|403|404|422)\b", output, re.I):
                self.op.pop("container_rebuild")
                self.op["agent_ready"] = previous_handover
                self.save()
                raise SetupError("CODESPACE_CONTAINER_REJECTED")
        return self.watch_container_rebuild(selection)

    def discover_project(self, timeout=18):
        # Codespaces names its checkout after the repository. A retained machine
        # may use another folder; verify remotes and Unity markers over exact SSH.
        target = self.project_target()
        allowed = [CANONICAL.lower(), target.repository.lower(), f"{self.op['hosting_login']}/{HOST_REPO_NAME}".lower()]
        program = r'''import json,os,pathlib,pwd,re,subprocess
allowed=ALLOWED
projects=[]
for path in pathlib.Path('/workspaces').iterdir():
 if path.is_symlink() or not path.is_dir() or not (path/'.git').exists(): continue
 if not (path/'Assets').is_dir() or not (path/'ProjectSettings/ProjectVersion.txt').is_file(): continue
 result=subprocess.run(['git','-C',str(path),'rev-parse','--show-toplevel'],capture_output=True,text=True)
 if result.returncode or pathlib.Path(result.stdout.strip()).resolve()!=path.resolve(): continue
 result=subprocess.run(['git','-C',str(path),'config','--get-regexp',r'^remote\..*\.url$'],capture_output=True,text=True)
 matched=False
 for line in result.stdout.splitlines():
  url=line.split(' ',1)[-1].strip()
  match=re.fullmatch(r'(?:https://github\.com/|git@github(?:\.com|-aaris-master-[0-9]+):)([^/]+/[^/]+?)(?:\.git)?',url,re.I)
  if match and match.group(1).lower() in allowed: matched=True
 if matched: projects.append(str(path.resolve()))
facts=container_facts(pathlib.Path(projects[0])) if len(projects)==1 else {}
installed=pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)/'.local/share/aaris-turbo/transaction_install.py'
print(json.dumps({'canonical':CANONICAL_VALUE,'projects':projects,'container':facts,'supervisor_present':installed.is_file()}))
'''.replace("ALLOWED", repr(allowed)).replace("CANONICAL_VALUE", repr(CANONICAL))
        program = (ROOT / "container_probe.py").read_text() + "\n" + program
        _, out = self.gh(["codespace", "ssh", "-c", self.op["machine"], "--",
                          "python3 -I -c " + shlex.quote(program)], self.hosting_profile(), transport_limit=timeout)
        try:
            result = json.loads(out.strip())
            projects = result["projects"]
            if result.get("canonical") != CANONICAL or not isinstance(projects, list) or len(projects) != 1:
                raise ValueError()
            self.container = result["container"]
            if not isinstance(self.container, dict) or self.container.get("kind") not in ("ubuntu", "unsupported", "recovery"):
                raise ValueError()
            self.supervisor_present = result.get("supervisor_present")
            value = projects[0]
            path = Path(value)
            if (not isinstance(value, str) or not path.is_absolute() or path.parent != Path("/workspaces")
                    or path.name in ("", ".", "..") or "\n" in value or "\r" in value):
                raise ValueError()
        except (ValueError, KeyError, TypeError):
            raise SetupError("CANONICAL_PROJECT_SELECTION_UNCONFIRMED") from None
        if self.op.get("project_dir") and self.op["project_dir"] != value:
            raise SetupError("CANONICAL_PROJECT_PATH_CHANGED")
        self.op["project_dir"] = value
        self.save()
        return value

    def provision(self, mode):
        project = self.op.get("project_dir")
        if not project:
            raise SetupError("CANONICAL_PROJECT_SELECTION_REQUIRED")
        if not isinstance(self.op.get("id"), str) or not OP_RE.fullmatch(self.op["id"]):
            raise SetupError("OPERATION_IDENTITY_INVALID")
        parts = [".local", "share", "aaris-provision", self.op["id"]]
        if "provision_runtime_sha" in self.op:
            runtime = self.op["provision_runtime_sha"]
            if not isinstance(runtime, str) or not SHA_RE.fullmatch(runtime):
                raise SetupError("OPERATION_PROVISION_RUNTIME_SHA_INVALID")
            parts += ["releases", runtime]
        arguments = [mode, "--operation", self.op["id"], "--source-sha", self.op["project_sha"], "--project", project]
        if "project_target" in self.op:
            arguments += ["--main-repository", json.dumps(self.project_target().receipt())]
        program = ("import os,pathlib,pwd,subprocess,sys\n"
                   "base=pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)\n"
                   "for part in " + repr(parts) + ":\n"
                   " base=base/part\n"
                   " if base.is_symlink() or not base.is_dir(): raise SystemExit('UNSAFE_PROVISION_HELPER_PATH')\n"
                   "script=base/'auto_provision_codespace.sh'\n"
                   "if script.is_symlink() or not script.is_file(): raise SystemExit('UNSAFE_PROVISION_HELPER_PATH')\n"
                   "sys.exit(subprocess.call(['bash',str(script)]+" + repr(arguments) + "))\n")
        cmd = "python3 -c " + shlex.quote(program)
        rc, out = self.gh(["codespace", "ssh", "-c", self.op["machine"], "--", cmd], self.hosting_profile(), check=False)
        for line in reversed(out.splitlines()):
            try:
                result = json.loads(line)
                if (isinstance(result, dict) and result.get("operation") == self.op["id"]
                        and result.get("source_sha") == self.op["project_sha"]):
                    return result
            except ValueError:
                pass
        raise SetupError("PROVISION_STATUS_UNCONFIRMED", rc=rc or 1)

    def license(self):
        env = self.profile_env(self.hosting_profile())
        env.update(AARIS_CODESPACE_NAME=self.op["machine"], AARIS_CODESPACE_AUTH_DIR=self.hosting_profile(), AARIS_SOURCE_SHA=self.op["source_sha"])
        approved = self.config.get("unity_storage_consent", {}).get(self.op["machine"]) is True
        if approved:
            env["AARIS_UNITY_INSECURE_STORAGE"] = "1"
        else:
            env.pop("AARIS_UNITY_INSECURE_STORAGE", None)
        rc, _ = self.runner.run(["bash", str(ROOT / "termux_unity_login_recover.sh")], env=env, interactive=True, check=False)
        if rc == 26 and not approved:
            self.reporter.note("इस Codespace में secure keyring उपलब्ध नहीं है। AGENTS.md के अनुसार file-based Unity credential storage के लिए तुम्हारी अनुमति चाहिए।")
            answer = input("इसी private Codespace में owner-only, बिना encryption वाले credential storage की अनुमति? [y/N]: ").strip().lower()
            if answer in ("y", "yes"):
                self.config.setdefault("unity_storage_consent", {})[self.op["machine"]] = True
                self.save()
                env["AARIS_UNITY_INSECURE_STORAGE"] = "1"
                rc, _ = self.runner.run(["bash", str(ROOT / "termux_unity_login_recover.sh")], env=env, interactive=True, check=False)
        if rc:
            raise SetupError("UNITY_LOGIN_OR_LICENSE_PENDING", rc=rc)

    def provision_watch(self):
        self.install_provision()
        state = self.provision("start")
        previous = None
        delay = 2
        license_tried = False
        while True:
            phase = state.get("phase", "UNKNOWN")
            if phase != previous:
                self.record_project_checkpoint(phase)
                self.reporter.note("⏳ Codespace setup: " + re.sub(r"[^A-Z0-9_]", "", str(phase))[:80])
                previous = phase
                delay = 2
            if state.get("phase") == "COMPLETE" and state.get("source_ready") and state.get("license_ready") and state.get("editor_ready"):
                self.op["status"] = "COMPLETE"
                self.op["provision_result"] = {k: state.get(k) for k in ("phase", "editor_ready", "source_ready", "license_ready", "ready_to_open", "project_opened")}
                self.save()
                self.phase("PROJECT_READY", "Unity, canonical source/LFS और license सत्यापित — project तैयार", passed=True)
                return
            if state.get("editor_ready") and not state.get("license_ready") and not license_tried:
                license_tried = True
                self.reporter.note("Unity install पूरा है। LFS चलता रहेगा; अब उसी Codespace के चार login steps चलेंगे।")
                try:
                    self.license()
                except SetupError:
                    self.op["status"] = "WAITING_FOR_UNITY_LOGIN"
                    self.save()
                    self.reporter.note("ℹ️ Remote setup सुरक्षित है। Unity approval बाकी है। CD --resume चलाएँ।")
                    return
                state = self.provision("start")
                continue
            if phase in ("PAUSED", "FAILED"):
                reason = state.get("error", "PROVISION_PAUSED")
                if not isinstance(reason, str) or not re.fullmatch(r"[A-Z0-9_]{1,110}", reason):
                    reason = "PROVISION_PAUSED"
                self.op["status"] = "PAUSED"
                self.save()
                raise SetupError(reason)
            time.sleep(delay)
            delay = min(10, delay * 2)
            state = self.provision("status")

    def renew_terminal_if_needed(self):
        """Prepare one same-host renewal from authenticated stale-session evidence."""
        if not (self.terminal_only or self.saved_handover) or not self.op.get("committed") or not self.op.get("agent_ready"):
            # An interrupted renewal stays in its existing uncommitted journal.
            return False
        self.validate_operation()
        previous = self.op
        selection = self.read_codespace_selection("codespace_selected")
        if self.selected_machine_differs(previous, selection):
            raise SetupError("TERMINAL_SAVED_SELECTION_CHANGED")
        try:
            status = self.terminal_transaction("status")
        except SetupError as exc:
            if exc.http in (401, 403):
                raise SetupError("TERMINAL_SAVED_GRANT_REVOKED_RECONCILE_REQUIRED", http=exc.http) from None
            raise
        generation = status.get("generation")
        if (status.get("state") != "ready" or status.get("selected") is not True
                or status.get("retired") is True or status.get("detach_pending") is True
                or type(generation) is not int or generation < 1
                or status.get("active_generation") != generation):
            raise SetupError("TERMINAL_SAVED_GENERATION_RECONCILE_REQUIRED")
        now = int(time.time())
        heartbeat, expiry = status.get("last_seen"), status.get("expires_at")
        if (type(heartbeat) is not int or heartbeat <= 0 or heartbeat > now + 60
                or type(expiry) is not int or expiry <= 0):
            raise SetupError("TERMINAL_SESSION_TIMESTAMPS_UNCONFIRMED")
        profile = selection.get("hosting_profile") or previous.get("hosting_profile")
        if profile != previous.get("hosting_profile"):
            reason = "HOST_LOGIN_CHANGED"
        elif expiry <= now + 60:
            reason = "SESSION_EXPIRED"
        elif now - heartbeat > 90:
            reason = "AGENT_STALE"
        else:
            return False

        # Current selection can provide a newer saved profile for the same
        # verified account. It never authorizes changing the host or identity.
        login = selection.get("hosting_login") or previous.get("hosting_login", "")
        owner = previous.get("hosting_user_id", selection.get("hosting_user_id"))
        if (not isinstance(profile, str) or not profile
                or not LOGIN_RE.fullmatch(login) or type(owner) is not int or owner < 1
                or (selection and selection.get("hosting_user_id") != owner)):
            raise SetupError("TERMINAL_SAVED_HOST_IDENTITY_REQUIRED")
        user = self.github_user(profile)
        if not user:
            raise SetupError("SAVED_HOST_AUTHORIZATION_REQUIRED_NO_LOGIN")
        if user.get("id") != owner or user.get("login", "").lower() != login.lower():
            raise SetupError("CODESPACE_HOST_ACCOUNT_CHANGED")
        source = self.installed_sha()
        if not SHA_RE.fullmatch(str(source)):
            raise SetupError("IMMUTABLE_RELEASE_RECEIPT_MISSING_RUN_INSTALLER")
        ident = secrets.token_hex(16)
        directory = self.base / "operations" / ident
        if os.path.lexists(directory):
            raise SetupError("TERMINAL_RENEWAL_ID_CONFLICT")
        renewed = {
            "id": ident, "command": "codespace", "canonical": CANONICAL,
            "created": now, "phase": "START", "status": "RUNNING", "committed": False,
            "source_sha": source, "cd_runtime_contract": CD_RUNTIME_CONTRACT,
            "renewal_of": previous["id"], "renewal_generation": generation,
            "renewal_reason": reason,
            "renewal_observed_at": now, "broker_url": previous["broker_url"],
            "machine": previous["machine"], "hosting_profile": profile,
            "hosting_login": login, "hosting_user_id": owner,
        }
        selection_id = selection.get("id") or previous.get("codespace_selection_id")
        if selection_id:
            renewed["codespace_selection_id"] = selection_id
        if "project_target" in previous:
            renewed["project_target"] = dict(previous["project_target"])
        # Save the new journal before pointing to it. No remote write has been
        # sent yet; normal bootstrap will retain this ID across all retries.
        private_dir(directory)
        atomic_json(directory / "operation.json", renewed)
        self.op = renewed
        self.config["operation"] = ident
        self.save()
        self.reporter.note("इसी चुने हुए Codespace का agent नए signed bootstrap से फिर जुड़ेगा; पुराना काम और उसके receipts सुरक्षित हैं।")
        return True

    def restore_project_operation(self):
        """Resume pinned project work only after probing the current live agent."""
        if self.terminal_only or not self.saved_handover:
            return False
        current = self.op
        project = self.unfinished_project_operation(current.get("machine"))
        if not project or project["id"] == current["id"]:
            return False
        if current.get("recovery_parent") == project["id"]:
            # A rebuild child already carries the parent's pinned project, but
            # needs its own restored Git bridge and remote helper installation.
            self.config["project_operation"] = current["id"]
            self.save()
            return False
        if (project.get("hosting_login") and current.get("hosting_login")
                and project["hosting_login"].lower() != current["hosting_login"].lower()):
            raise SetupError("PROJECT_HOST_IDENTITY_CHANGED")
        if (project.get("hosting_user_id") is not None and current.get("hosting_user_id") is not None
                and project["hosting_user_id"] != current["hosting_user_id"]):
            raise SetupError("PROJECT_HOST_IDENTITY_CHANGED")
        connection = {key: current[key] for key in (
            "broker_url", "hosting_profile", "hosting_login", "hosting_user_id") if key in current}
        if any(project.get(key) != value for key, value in connection.items()):
            history = project.setdefault("project_connection_history", [])
            if not isinstance(history, list):
                raise SetupError("PROJECT_CONNECTION_HISTORY_INVALID")
            history.append({"verified_terminal_operation": current["id"], "verified_at": int(time.time()),
                            "previous": {key: project.get(key) for key in connection},
                            "current": dict(connection)})
            # Project helpers retain their original operation and pinned source,
            # while future Git access or rebuild uses the verified current host
            # authorization and broker. Old credentials/job evidence stay intact.
            project.update(connection)
        self.op = project
        self.config["operation"] = project["id"]
        self.save()
        self.reporter.note("वर्तमान Cloudflare terminal सत्यापित है; अब उसी Codespace का सहेजा हुआ project setup जारी है।")
        return True

    def do_codespace(self):
        if self.saved_handover or self.terminal_only:
            selected = self.read_codespace_selection("codespace_selected")
            if self.selected_machine_differs(self.op, selected):
                raise SetupError("TERMINAL_SAVED_SELECTION_CHANGED")
        broker = self.op.get("broker_url") or (self.config.get("desired_broker") or {}).get("broker_url")
        if not broker and self.ensure_master(allow_login=False):
            broker = self.read_broker_variable("AARIS_NEXT_BROKER_URL") or self.read_broker_variable("AARIS_BROKER_URL")
        if not broker or not BROKER_RE.fullmatch(broker):
            # No hosting login, VM creation, or handover has started. Finish this
            # prerequisite-only attempt so the instructed CCF command is usable.
            # A real remote transaction must still retain its recovery receipt.
            remote_started = self.agent_request_recorded(self.op)
            if not remote_started and (self.op.get("codespace_selection_id") or not any(
                    self.op.get(key) for key in ("machine", "hosting_profile"))):
                self.op["status"] = "CANCELLED"
                self.op["phase"] = "CLOUDFLARE_REQUIRED"
                self.save()
                self.reporter.note("Cloudflare सेव करने के लिए CF चलाएँ। फिर CD --resume से setup जारी रखें।")
                raise SetupError("RUN_CCF_ONCE_TO_SAVE_CLOUDFLARE")
            self.op["status"] = "RECONCILE_REQUIRED"
            self.save()
            raise SetupError("SAVED_BROKER_IDENTITY_MISSING_RECONCILE_REQUIRED")
        self.op["broker_url"] = broker
        self.save()
        if self.op.get("container_rebuild"):
            if self.terminal_only:
                raise SetupError("CODESPACE_REBUILD_PENDING_TERMINAL_UNAVAILABLE")
            selection = self.read_codespace_selection("codespace_selected")
            if self.selected_machine_differs(self.op, selection):
                return "NEXT_SELECTION"
            return self.watch_container_rebuild(selection)
        if self.op.get("agent_ready"):
            self.reporter.note("ℹ️ इसी Codespace का Cloudflare terminal handover सत्यापित और सेव है।")
        if not self.op.get("committed"):
            if not self.op.get("agent_ready"):
                health = self.request_json(broker + "/health")
                if health.get("transaction_protocol") != 1:
                    raise SetupError("BROKER_UPGRADE_REQUIRED_RUN_CCF")
            self.select_host()
            if self.op.get("hosting_user_id"):
                user = self.github_user(self.hosting_profile())
                if (user.get("id") != self.op["hosting_user_id"]
                        or user.get("login", "").lower() != self.op["hosting_login"].lower()):
                    raise SetupError("CODESPACE_HOST_ACCOUNT_CHANGED")
        if self.terminal_only or self.saved_handover:
            if not self.ensure_master(allow_login=False):
                raise SetupError("SAVED_OWNER_AUTHORIZATION_REQUIRED_NO_LOGIN")
            self.ensure_terminal_broker(broker)
            self.renew_terminal_if_needed()
        else:
            self.ensure_master()
        if not self.op.get("committed") and not self.op.get("agent_ready"):
            self.prepare_agent(broker)
            self.reconcile_prior_transition()
            self.commit_agent()
        selection = self.read_codespace_selection("codespace_selected")
        different = self.selected_machine_differs(self.op, selection)
        if (self.terminal_only or self.saved_handover) and not different:
            self.verify_terminal_command()
        if not self.op.get("committed"):
            self.remember_broker_variables()
            self.publish_connection(broker)
        else:
            self.retry_cleanup()
        if different:
            # A completed predecessor must be published before changing
            # machines, but its Unity setup must not block the new selection.
            self.reporter.note("पिछला handover सुरक्षित है; अब चुने हुए Codespace पर जारी रहेगा।")
            return "NEXT_SELECTION"
        if self.saved_handover or self.terminal_only:
            self.restore_handoff()
        if self.terminal_only:
            if not self.op.get("provision_installed"):
                self.op["status"] = "TERMINAL_READY"
                self.phase("TERMINAL_READY", "GitHub से agent तैयार है; Cloudflare terminal जुड़ा है", passed=True)
            self.reporter.note("अगली बार इसी चुने हुए Codespace का terminal जोड़ने के लिए CD --terminal चलाएँ।")
            return
        self.restore_project_operation()
        self.phase("PROJECT_SETUP", "Project repository और Git access तैयार हो रहे हैं")
        target = self.project_target()
        if target.repository != CANONICAL:
            profile = self.main_profile(target.repository)
            self.auth(profile, owner=target.owner)
            self.verify_main_access(target.repository, target.branch, profile, target)
        if "project_sha" not in self.op:
            self.op["project_sha"] = self.latest_sha(target)
            self.save()
        self.discover_project()
        if self.container.get("kind") == "recovery":
            return self.repair_container(selection)
        if (self.container.get("kind") == "ubuntu" and self.supervisor_present is False
                and self.op.get("last_error") in ("SUPPORTED_UBUNTU_2204_REQUIRED", "CODESPACE_CONTAINER_DECLINED",
                                                      "CODESPACE_CONTAINER_BUILD_FAILED")):
            # The owner may already have rebuilt this exact host from GitHub.
            info = self.rebuild_target(selection)
            self.op["container_rebuild"] = {"machine_id": info["id"], "episode": "external",
                                            "requested_at": int(time.time())}
            self.op["agent_ready"] = False
            self.save()
            return self.rebuilt_handover(selection)
        if self.container.get("kind") == "unsupported":
            raise SetupError("SUPPORTED_UBUNTU_2204_REQUIRED")
        if self.op.get("git_bridge_ready"):
            probe = "import os,pathlib,pwd,sys; p=pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)/'.config/aaris-ai'/" + repr(target.key_name) + "; sys.exit(0 if p.is_file() and not p.is_symlink() and p.stat().st_size else 1)"
            rc, _ = self.gh(["codespace", "ssh", "-c", self.op["machine"], "--",
                             "python3 -c " + shlex.quote(probe)], self.hosting_profile(), check=False)
            if rc:
                self.op["git_bridge_ready"] = False
                self.save()
        if not self.op.get("git_bridge_ready"):
            env = self.profile_env(self.hosting_profile())
            env.update(AARIS_MASTER_AUTH_DIR=self.main_profile(target.repository),
                       AARIS_CODESPACE_AUTH_DIR=self.hosting_profile(), AARIS_CODESPACE_NAME=self.op["machine"],
                       AARIS_SOURCE_SHA=self.op["source_sha"], AARIS_PROJECT_DIR=self.op["project_dir"],
                       AARIS_MAIN_REPOSITORY=target.repository, AARIS_MAIN_REPOSITORY_ID=str(target.repository_id),
                       AARIS_MAIN_OWNER_ID=str(target.owner_id), AARIS_MAIN_BRANCH=target.branch)
            self.runner.run(["bash", str(ROOT / "termux_git_bridge.sh")], env=env)
            self.op["git_bridge_ready"] = True
            self.save()
            self.phase("GIT_ACCESS_READY", "Canonical repository की इसी Codespace के लिए Git access तैयार", passed=True)
        self.phase("PROJECT_PROVISION", "Unity project setup जारी है")
        self.provision_watch()

    def status(self, remote=True):
        ident = self.config.get("operation")
        op = read_json(self.base / "operations" / ident / "operation.json") if ident and OP_RE.fullmatch(ident) else {}
        self.op = op or None
        target = self.main_selection()
        result = {"canonical": target.repository, "branch": target.branch, "repository_id": target.repository_id,
                  "operation": ident,
                  "phase": op.get("phase", "NOT_CONFIGURED"), "status": op.get("status"),
                  "committed": bool(op.get("committed")), "cloudflare": (self.config.get("desired_broker") or {}).get("state"),
                  "machine": op.get("machine")}
        selected = self.read_codespace_selection("codespace_selected")
        if selected:
            result["codespace_selected"] = {key: selected.get(key) for key in (
                "phase", "status", "hosting_login", "machine", "machine_state", "machine_repository", "created_codespace")}
        attempt = self.read_codespace_selection("codespace_selection_operation")
        if attempt and attempt["id"] != selected.get("id"):
            result["codespace_selection_attempt"] = {key: attempt.get(key) for key in (
                "hosting_login", "phase", "status", "last_error", "create_display_name")}
        if op.get("command") == "codespace":
            applied = self.project_target()
            result["operation_project"] = {"repository": applied.repository, "branch": applied.branch,
                                           "commit": op.get("project_sha")}
        if self.config.get("previous_connection"):
            result["previous_connection"] = self.config["previous_connection"]
        project_id = self.config.get("project_operation", "")
        project = read_json(self.base / "operations" / project_id / "operation.json") if (
            project_id != ident and OP_RE.fullmatch(project_id)) else {}
        terminal_op = op if op.get("command") == "codespace" else project
        if selected and terminal_op.get("machine") != selected["machine"]:
            terminal_op = selected
        machine = terminal_op.get("machine")
        if machine and machine not in ("auto", "new"):
            result["terminal"] = {
                "machine": machine,
                "handover_verified": terminal_op.get("agent_ready") is True,
                "verified_at": terminal_op.get("agent_verified_at"),
            }
        if op.get("command") == "codespace" and not op.get("agent_ready"):
            result["pending_handover"] = {k: op.get(k) for k in (
                "machine", "phase", "status", "last_error", "handover_state", "handover_error")}
            result["pending_handover"]["matches_selected"] = bool(selected and op.get("machine") == selected["machine"])
        if op.get("container_rebuild"):
            result["container_rebuild"] = {"machine": machine, "requested_at": op["container_rebuild"].get("requested_at")}
        elif remote and op.get("provision_installed"):
            try:
                result["provision"] = self.provision("status")
            except SetupError as exc:
                result["remote_status"] = exc.code
        elif project:
            result["project_setup"] = {k: project.get(k) for k in ("machine", "status", "phase")}
            if remote and project.get("provision_installed"):
                try:
                    self.op = project
                    self.validate_operation()
                    result["project_setup"]["provision"] = self.provision("status")
                except SetupError as exc:
                    result["project_setup"]["remote_status"] = exc.code
                finally:
                    self.op = op or None
        self.reporter.note(json.dumps(result, ensure_ascii=False, indent=2))
        return result

    def pause(self):
        self.runner.stop_owned()
        if self.lock.fd is None or not self.op or self.op.get("status") in ("COMPLETE", "CANCELLED"):
            return
        self.validate_operation()
        if not self.op.get("committed") and self.op.get("status") not in (
                "RECONCILE_REQUIRED", "CANCEL_PENDING_RECONCILIATION"):
            self.op["status"] = "PAUSED"
            self.save()
        command = {"cf": "CF", "codespace": "CD --resume", HOST_SELECTION_COMMAND: "CD"}[self.op["command"]]
        self.reporter.note(f"⏸️ प्रगति सेव है। इसी operation को जारी रखने के लिए {command} चलाएँ।")

    def cancel(self):
        if not self.op:
            return
        self.runner.stop_owned()
        if self.op.get("agent_ready") or self.op.get("committed"):
            self.reporter.note("ℹ️ Connection पहले ही सुरक्षित सेव है। केवल phone monitor रुका; remote setup की स्थिति CD --status में मिलेगी।")
            return
        if self.op.get("commit_requested"):
            self.op["status"] = "RECONCILE_REQUIRED"
            self.save()
            self.reporter.note("ℹ️ Handover का परिणाम दोबारा जाँचना है। वही command चलाएँ; configuration अनुमान से वापस नहीं बदली जाएगी।")
            return
        receipt = self.op.get("pre_agent_failure") or {}
        proven_pre_agent = (receipt.get("transaction_id") == self.op["id"]
                            and receipt.get("source_sha") == self.op.get("bootstrap_source_sha", self.op.get("source_sha"))
                            and receipt.get("canonical") == CANONICAL
                            and receipt.get("agent_prepare_sent") is False)
        if proven_pre_agent and not self.op.get("pre_agent_failure_safe"):
            self.op["status"] = "RECONCILE_REQUIRED"
            self.save()
            self.reporter.note("Codespace create/start का परिणाम अभी स्पष्ट नहीं है; receipt और login सुरक्षित रखे हैं, कोई request दोबारा नहीं भेजी गई।")
            return
        if self.op.get("command") == "cf" and self.op.get("cf_preparation_started"):
            rc, _ = self.runner.run(["bash", str(ROOT / "termux_cf_runner.sh"), "--mode", "abort", "--operation", self.op["id"]], check=False)
            if rc:
                # Keep the private probe key: it may be the only proof that a
                # request completed just before the response was interrupted.
                self.op["status"] = "RECONCILE_REQUIRED"
                self.save()
                self.reporter.note("ℹ️ Cloudflare request का परिणाम अस्पष्ट है। पुराना active profile सुरक्षित है; CCF उसी operation को जाँचकर आगे बढ़ाएगा।")
                return
        remote_started = self.agent_request_recorded(self.op)
        safe_to_remove = (proven_pre_agent and self.op.get("pre_agent_failure_safe") is True) or not remote_started
        if self.op.get("run_id") and not proven_pre_agent:
            with contextlib.suppress(SetupError):
                self.gh(["run", "cancel", str(self.op["run_id"]), "-R", CANONICAL], check=False, transport_limit=15)
        if remote_started and not proven_pre_agent and self.op.get("machine") not in (None, "auto", "new"):
            try:
                state = self.remote_transaction("abort")
                safe_to_remove = state.get("state", state.get("phase")) in ("ABORTED", "ROLLED_BACK")
            except SetupError:
                pass
        if safe_to_remove:
            self.cleanup_secret()
            self.retry_cleanup()
            staging = self.base / "operations" / self.op["id"] / "github-staging"
            if (self.op.get("codespace_selection_id") != self.op["id"]
                    and staging.exists() and not staging.is_symlink()):
                shutil.rmtree(staging)
            with contextlib.suppress(FileNotFoundError):
                self.secrets_file().unlink()
            self.op["status"] = "CANCELLED"
            self.save()
            self.reporter.note("रद्द किया। इस command के local processes रुके और active profile सुरक्षित रही।")
        else:
            self.op["status"] = "CANCEL_PENDING_RECONCILIATION"
            self.save()
            self.reporter.note("ℹ️ Remote cancellation की पुष्टि बाकी है; सुरक्षित receipt रखी है। वही command दोबारा चलाएँ।")

    def execute(self, command, *, resume=False, repository=None, branch=None,
                terminal_only=False, detach_stale=False):
        if (terminal_only and command != "codespace") or (detach_stale and not terminal_only):
            raise SetupError("INVALID_TERMINAL_MODE")
        self.terminal_only, self.detach_stale = terminal_only, detach_stale
        self.saved_handover = command == "codespace" and resume
        resume = resume or terminal_only
        if command == "status":
            return self.status()
        if not self.lock.acquire():
            self.reporter.note("⏳ पहले से एक switch चल रहा है। दूसरा switch शुरू नहीं किया गया।")
            return self.status(remote=False)
        self.config = read_json(self.config_file, self.config)
        if command == "main":
            return self.change_main(repository, branch)
        if command == "codespace":
            latest = self.read_codespace_selection("codespace_selection_operation")
            pending = latest and (latest.get("status") not in ("COMPLETE", "CANCELLED")
                                  or (latest["status"] == "COMPLETE" and
                                      latest["id"] != self.config.get("codespace_selected")))
            if terminal_only:
                selected = self.read_codespace_selection("codespace_selected")
                if pending:
                    raise SetupError("CODESPACE_SELECTION_STILL_PENDING_NO_LOGIN")
                if not selected and not (self.config.get("active") or {}).get("machine"):
                    raise SetupError("SAVED_CODESPACE_SELECTION_REQUIRED_NO_LOGIN")
            elif not resume or pending:
                self.load_codespace_selection(latest)
                self.resume_pinned_runtime("codespace", False)
                self.do_codespace_selection()
                if not resume:
                    return
                # CD --resume is one command even when phone selection was
                # interrupted. The selection receipt is committed first.
                if self.op.get("status") != "COMPLETE":
                    raise SetupError("CODESPACE_SELECTION_STILL_PENDING", rc=75)
        self.load_operation(command, resume=resume)
        self.resume_pinned_runtime(command, resume)
        if "source_sha" not in self.op:
            self.op["source_sha"] = self.installed_sha()
            self.save()
        if self.op.get("status") == "CANCEL_PENDING_RECONCILIATION":
            self.cancel()
            if self.op.get("status") != "CANCELLED":
                raise SetupError("REMOTE_CANCEL_CONFIRMATION_PENDING")
            self.reporter.note("पिछला cancellation confirm है। नया switch शुरू करने के लिए command फिर चलाएँ।")
            return
        if command == "cf":
            self.do_cf()
        else:
            for attempt in range(2):
                try:
                    result = self.do_codespace()
                    if result == "REBUILT_CONTAINER":
                        result = self.do_codespace()
                    if result != "NEXT_SELECTION":
                        return
                    if not resume or attempt:
                        raise SetupError("CD_SELECTED_MACHINE_RECONCILIATION_REQUIRED")
                except SetupError as exc:
                    # At most one new transaction, never a new Codespace.
                    if (attempt or not resume or exc.code != "AGENT_HANDOVER_ABORTED_RETRY_SAFE"
                            or self.op.get("status") != "CANCELLED"
                            or not self.read_codespace_selection("codespace_selected")):
                        raise
                    self.reporter.note("पुराना handover सुरक्षित रूप से समाप्त है। सेव किए हुए Codespace पर एक नया handover प्रयास होगा।")
                self.load_operation(command, resume=True)
                self.resume_pinned_runtime(command, True)
                if "source_sha" not in self.op:
                    self.op["source_sha"] = self.installed_sha()
                    self.save()


def broker_proof_child_main():
    """Fixed private transport mode; it does not open journals or credentials."""
    status = 0
    def received_status(value):
        nonlocal status
        if type(value) is not int or not 100 <= value <= 599 or status:
            raise SetupError("BROKER_PROOF_RESPONSE_INVALID", http=status)
        status = value
        sys.stdout.buffer.write(f"AARIS_BROKER_HTTP_STATUS={value}\n".encode("ascii"))
        sys.stdout.buffer.flush()
    try:
        raw = sys.stdin.buffer.read(CF_PROBE_INPUT_BYTES + 1)
        if len(raw) > CF_PROBE_INPUT_BYTES:
            raise SetupError("BROKER_PROOF_INPUT_INVALID")
        try:
            payload = json.loads(raw)
        except (ValueError, UnicodeDecodeError, RecursionError):
            raise SetupError("BROKER_PROOF_INPUT_INVALID") from None
        if not isinstance(payload, dict) or set(payload) != {"url", "bearer", "data", "timeout"}:
            raise SetupError("BROKER_PROOF_INPUT_INVALID")
        result = Controller.__new__(Controller).request_broker_proof_in_process(
            **payload, on_status=received_status)
        reply = {"ok": True, "value": result}
    except SetupError as error:
        code = error.code if error.code in CF_PROBE_FAILURES else "BROKER_PROOF_RESPONSE_INVALID"
        reply = {"ok": False, "code": code, "http": status}
    except Exception:
        reply = {"ok": False, "code": "BROKER_PROOF_RESPONSE_INVALID", "http": status}
    encoded = json.dumps(reply, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if len(encoded) > CF_PROBE_OUTPUT_BYTES - 64:
        encoded = json.dumps({"ok": False, "code": "BROKER_RESPONSE_TOO_LARGE", "http": status}).encode()
    sys.stdout.buffer.write(encoded + b"\n")
    sys.stdout.buffer.flush()
    return 0


def main(argv=None):
    parser = argparse.ArgumentParser(description="Aaris CF / MAIN / CD account and Codespace setup")
    parser.add_argument("command", choices=("cf", "main", "codespace", "status"))
    parser.add_argument("repository", nargs="?")
    parser.add_argument("branch", nargs="?")
    parser.add_argument("--status", action="store_true")
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--terminal", action="store_true", help="Connect the saved terminal only; never open a login flow")
    parser.add_argument("--detach-stale", action="store_true", help="Explicitly retain stale predecessor outcomes as unknown and fence its dispatch")
    args = parser.parse_args(argv)
    if args.repository and args.command != "main":
        parser.error("repository and branch are supported only by MAIN")
    if args.command == "main" and args.resume:
        parser.error("MAIN does not use --resume")
    if args.terminal and (args.command != "codespace" or args.status):
        parser.error("--terminal is supported only by CD without --status")
    if args.detach_stale and not args.terminal:
        parser.error("--detach-stale requires --terminal")
    os.umask(0o077)
    controller = Controller()
    previous = {}
    def interrupted(signum, _frame):
        raise Cancelled(signum)
    for sig in (signal.SIGINT, signal.SIGTERM):
        previous[sig] = signal.signal(sig, interrupted)
    try:
        if args.command == "main" and args.status:
            controller.status(remote=False)
        else:
            controller.execute("status" if args.status else args.command, resume=args.resume,
                               repository=args.repository, branch=args.branch,
                               terminal_only=args.terminal, detach_stale=args.detach_stale)
        return 0
    except Cancelled as exc:
        for sig in previous:
            signal.signal(sig, signal.SIG_IGN)
        with contextlib.suppress(SetupError, OSError):
            controller.pause()
        return 128 + exc.signum
    except (SetupError, OSError, ValueError, KeyError, EOFError) as exc:
        terminal_verified = (controller.op or {}).get("agent_ready") is True
        if isinstance(exc, SetupError) and controller.op:
            if controller.op.get("committed") and not terminal_verified:
                controller.reporter.note("ℹ️ Connection सेव है; नीचे वाला कारण अगले setup चरण का है।")
            controller.op["last_error"] = exc.code
            if controller.op.get("status") not in ("CANCELLED", "CANCEL_PENDING_RECONCILIATION", "RECONCILE_REQUIRED"):
                controller.op["status"] = "PAUSED"
            controller.save()
        failure = exc if isinstance(exc, SetupError) else SetupError("LOCAL_STATE_OR_PROVIDER_RESPONSE_REQUIRES_REVIEW")
        controller.reporter.error(failure, terminal_verified=terminal_verified)
        return failure.rc
    finally:
        controller.close()
        for sig, handler in previous.items():
            signal.signal(sig, handler)


if __name__ == "__main__":
    raise SystemExit(broker_proof_child_main() if sys.argv[1:] == ["--internal-broker-proof"] else main())
