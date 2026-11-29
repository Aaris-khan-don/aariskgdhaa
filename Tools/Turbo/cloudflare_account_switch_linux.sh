#!/usr/bin/env bash
# Private Linux deployment runner, including the dedicated Termux PRoot guest.
# No Codespace, GitHub credential, Unity process, or project is required.
set -euo pipefail
umask 077
exec python3 - "$@" <<'AARIS_CF_LINUX_PY'
import argparse
import contextlib
import fcntl
import hashlib
import http.client
import http.server
import json
import os
from pathlib import Path
import re
import select
import shutil
import signal
import socket
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
import tomllib
import urllib.error
import urllib.parse
import urllib.request

NODE_VERSION = '22.16.0'
# Reviewed https://nodejs.org/dist/v22.16.0/SHASUMS256.txt, not runtime trust.
NODE_RELEASES = {
    'x86_64': ('x64', 'fb870226119d47378fa9c92c4535389c72dae14fcc7b47e6fdcc82c43de5a547'),
    'aarch64': ('arm64', '1725602e9fb150eb8b8220a899085190e1c04d1a5f3862b01c3dc1dfce0157f9'),
}
REPOSITORY = 'sundamunda299-rok/Unity-Game-Aris'
REPOSITORY_ID = '1476186335'
WORKER_NAME = 'aaris-turbo-unity-game-aris'
WRANGLER_VERSION = '4.119.0'
WORKER_FILES = ('worker.mjs', 'watch_page.mjs', 'wrangler.jsonc')
OP_RE = re.compile(r'[A-Za-z0-9][A-Za-z0-9_-]{7,79}\Z')
HEX40 = re.compile(r'[0-9a-f]{40}\Z')
HEX64 = re.compile(r'[0-9a-f]{64}\Z')
HEX32 = re.compile(r'[0-9a-f]{32}\Z')
ANSI = re.compile(r'\x1b\[[0-?]*[ -/]*[@-~]')
CALLBACK_ADDRESS = ('127.0.0.1', 8976)
CALLBACK_PATH = '/oauth/callback'
CONSENT_PAGES = {
    'https://welcome.developers.workers.dev/wrangler-oauth-consent-granted',
    'https://welcome.developers.workers.dev/wrangler-oauth-consent-denied',
}
LOGIN_PROMPT_SECONDS = 20
CALLBACK_WAIT_SECONDS = 90
CALLBACK_EXCHANGE_SECONDS = 22
DEVICE_CONFIRM_SECONDS = 120
API_READ_SECONDS = 8
DEPLOY_SECONDS = 45

class RunnerError(Exception):
    def __init__(self, category, code=1, *, http_status=0):
        super().__init__(category)
        self.category, self.code = category, code
        self.http_status = http_status

class Interrupted(RunnerError):
    pass

def event(name):
    if not re.fullmatch(r'[A-Z0-9_]+', name):
        raise ValueError('invalid internal event')
    print('AARIS_CF_' + name, flush=True)

def private_directory(path):
    path = Path(path)
    if path.is_symlink():
        raise RunnerError('UNSAFE_PRIVATE_DIRECTORY', 20)
    path.mkdir(parents=True, exist_ok=True, mode=0o700)
    if not path.is_dir():
        raise RunnerError('UNSAFE_PRIVATE_DIRECTORY', 20)
    path.chmod(0o700)
    return path

def atomic_json(path, data):
    path = Path(path)
    private_directory(path.parent)
    if path.is_symlink():
        raise RunnerError('UNSAFE_RECEIPT_FILE', 20)
    fd, tmp = tempfile.mkstemp(prefix='.' + path.name + '-', dir=path.parent)
    try:
        os.fchmod(fd, 0o600)
        with os.fdopen(fd, 'w', encoding='utf-8') as out:
            json.dump(data, out, sort_keys=True)
            out.write('\n')
            out.flush()
            os.fsync(out.fileno())
        os.replace(tmp, path)
        directory_fd = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(directory_fd)
        finally:
            os.close(directory_fd)
    finally:
        if os.path.exists(tmp):
            os.unlink(tmp)

def bind_repository_state(base):
    # This is the same receipt as the phone side, including when its private
    # repository directory is mounted at /aaris-cf-state inside PRoot.
    expected = {'repository': REPOSITORY, 'repository_id': REPOSITORY_ID,
                'worker_name': WORKER_NAME}
    receipt = base / 'repository.json'
    lock = base / 'repository.lock'
    fd = os.open(lock, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX)
        if receipt.is_symlink():
            raise RunnerError('RUNNER_REPOSITORY_MISMATCH', 24)
        if receipt.exists():
            try:
                actual = json.loads(receipt.read_text())
            except (OSError, ValueError):
                raise RunnerError('RUNNER_REPOSITORY_MISMATCH', 24) from None
            if actual != expected:
                raise RunnerError('RUNNER_REPOSITORY_MISMATCH', 24)
        else:
            if any(path != lock for path in base.iterdir()):
                raise RunnerError('RUNNER_REPOSITORY_UNBOUND', 24)
            atomic_json(receipt, expected)
    finally:
        os.close(fd)

def json_document(raw, expected_type):
    decoder = json.JSONDecoder()
    for index, char in enumerate(raw):
        if char not in '[{':
            continue
        try:
            value, end = decoder.raw_decode(raw[index:])
        except ValueError:
            continue
        if isinstance(value, expected_type) and not raw[index + end:].strip():
            return value
    raise RunnerError('INVALID_WRANGLER_RESPONSE', 21)

def device_authorization(raw):
    clean = ANSI.sub('', raw)
    prefilled = re.search(
        r'https://dash\.cloudflare\.com(/oauth2/device(?:/verify)?)\?user_code='
        r'([A-Za-z0-9_-]{4,40})(?=\s|$)', clean)
    if prefilled:
        path, code = prefilled.groups()
        return 'https://dash.cloudflare.com' + path + '?user_code=' + code, code
    split_prompt = re.search(
        r'^[ \t]*https://dash\.cloudflare\.com(/oauth2/device(?:/verify)?)[ \t]*\r?$'
        r'\s+and enter the code:\s+([A-Za-z0-9_-]{4,40})(?=[ \t]*\r?$)',
        clean, re.M | re.I)
    if split_prompt:
        path, code = split_prompt.groups()
        return 'https://dash.cloudflare.com' + path.lower() + '?user_code=' + code, code
    return None

def callback_authorization(raw):
    match = re.search(
        r'Visit this link to authenticate:[ \t]+'
        r'(https://dash\.cloudflare\.com/oauth2/auth\?[A-Za-z0-9_=%&.+~-]{1,4096})(?=\s|$)',
        ANSI.sub('', raw))
    return match.group(1) if match else None

class CallbackRelay:
    """Forward the registered loopback callback to this run's Wrangler."""

    def __init__(self, address):
        self.address = address
        self.state = None
        self.received_at = None
        self.lock = threading.Lock()

    def handler(self):
        relay = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, format, *args):
                # The OAuth code and state are private.
                pass

            def setup(self):
                self.request.settimeout(5)
                super().setup()

            def do_GET(self):
                try:
                    target = urllib.parse.urlsplit(self.path)
                    if target.scheme or target.netloc or target.path != CALLBACK_PATH or len(self.path) > 8192:
                        return self.send_error(404)
                    params = urllib.parse.parse_qs(target.query, max_num_fields=12)
                except ValueError:
                    return self.send_error(400)
                if self.headers.get('Host', '').lower() != f'localhost:{self.server.server_port}':
                    return self.send_error(400)
                if (relay.state is None or params.get('state') != [relay.state]
                        or not (params.get('code') or params.get('error'))):
                    return self.send_error(400)
                with relay.lock:
                    if relay.received_at is not None:
                        return self.send_error(409)
                    relay.received_at = time.monotonic()
                event('CALLBACK_RECEIVED')
                # A browser may keep other connections open (e.g. favicon).
                # Keep those here. Close the one request sent to Wrangler so
                # its server.close() cannot wait for browser connections.
                try:
                    with contextlib.closing(http.client.HTTPConnection(
                            *relay.address, timeout=CALLBACK_EXCHANGE_SECONDS)) as upstream:
                        upstream.request('GET', self.path, headers={'Connection': 'close'})
                        with upstream.getresponse() as reply:
                            location = reply.getheader('Location')
                            if reply.status != 307 or location not in CONSENT_PAGES:
                                return self.send_error(400, 'Return to Termux to check Cloudflare login')
                except (OSError, http.client.HTTPException):
                    return self.send_error(504, 'Return to Termux to check Cloudflare login')
                self.send_response(307)
                self.send_header('Location', location)
                self.send_header('Cache-Control', 'no-store')
                self.send_header('Content-Length', '0')
                self.end_headers()

        return Handler

    @contextlib.contextmanager
    def serve(self):
        class IPv6Server(http.server.ThreadingHTTPServer):
            address_family = socket.AF_INET6

        with contextlib.ExitStack() as stack:
            handler = self.handler()
            server = stack.enter_context(http.server.ThreadingHTTPServer(CALLBACK_ADDRESS, handler))
            port = server.server_port
            servers = [server]
            try:
                servers.append(stack.enter_context(IPv6Server(('::1', port), handler)))
            except OSError:
                # IPv6 loopback may be unavailable on some Android builds.
                pass
            for server in servers:
                thread = threading.Thread(target=server.serve_forever, kwargs={'poll_interval': 0.05}, daemon=True)
                thread.start()
                stack.callback(server.shutdown)
            yield port

def login_http_status(raw):
    matches = re.findall(
        r'\b(?:HTTP[ :]+|status(?: code)?[ :=]+|Failed to fetch auth token:[ \t]+)([1-5][0-9]{2})\b',
        ANSI.sub('', raw), re.I)
    return int(matches[-1]) if matches else 0

def login_failure(raw, prompt_sent=False):
    text = ANSI.sub('', raw)
    if re.search(r'\b(?:access_denied|consent denied|authorization was denied|user denied)\b', text, re.I):
        return 'LOGIN_ACCESS_DENIED'
    if re.search(r'\b(?:expired_token|device code expired|device authorization timed out|'
                 r'timed out waiting for authorization code|authorization.*expired)\b', text, re.I):
        return 'LOGIN_CODE_EXPIRED'
    if re.search(r'\b(?:EADDRINUSE|callback server could not bind|port is already in use)\b', text, re.I):
        return 'LOGIN_CALLBACK_UNAVAILABLE'
    if re.search(r'\b(?:ERR_TLS_[A-Z_]+|CERT_HAS_EXPIRED|UNABLE_TO_VERIFY_LEAF_SIGNATURE|'
                 r'SELF_SIGNED_CERT_IN_CHAIN|self[- ]signed certificate|certificate verify failed)\b',
                 text, re.I):
        return 'LOGIN_TLS_FAILED'
    if re.search(r'\b(?:failed to exchange the authori[sz]ation code|missing authori[sz]ation code|'
                 r'no authori[sz]ation code|invalid returned state)\b', text, re.I):
        return 'LOGIN_TOKEN_EXCHANGE_FAILED'
    if re.search(r'\b(?:response that could not be interpreted|invalid JSON in response)\b', text, re.I):
        return 'LOGIN_INVALID_RESPONSE'
    http_status = login_http_status(text)
    if 400 <= http_status < 500 and http_status not in (408, 429):
        return 'LOGIN_HTTP_REJECTED'
    if prompt_sent or device_authorization(raw):
        return 'LOGIN_APPROVAL_UNCONFIRMED'
    if re.search(
            r'\b(?:ECONNRESET|ECONNREFUSED|ETIMEDOUT|EAI_AGAIN|ENOTFOUND|UND_ERR_CONNECT_TIMEOUT)\b|'
            r'\b(?:fetch failed|failed to fetch|could not resolve|socket hang up|'
            r'connection reset|unexpected eof|server_error|temporarily_unavailable)\b', text, re.I
    ) or http_status in (408, 429) or http_status >= 500:
        return 'LOGIN_CONNECTION_FAILED'
    return 'LOGIN_WRANGLER_FAILED'

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, fp, code, msg, headers, newurl):
        raise RunnerError('UNEXPECTED_HTTP_REDIRECT', 22)

def request_json(url, *, token=None, method='GET', body=None, timeout=30):
    parsed = urllib.parse.urlsplit(url)
    if parsed.scheme != 'https' or parsed.username or parsed.password:
        raise RunnerError('UNSAFE_HTTPS_ENDPOINT', 22)
    headers = {'Accept': 'application/json',
               'User-Agent': 'aaris-cf-switch/1' if token else 'Mozilla/5.0 Aaris-Termux'}
    if token:
        if parsed.hostname != 'api.cloudflare.com':
            raise RunnerError('UNSAFE_CREDENTIAL_DESTINATION', 22)
        headers['Authorization'] = 'Bearer ' + token
    encoded = None
    if body is not None:
        encoded = json.dumps(body).encode()
        headers['Content-Type'] = 'application/json'
    req = urllib.request.Request(url, encoded, headers, method=method)
    try:
        with urllib.request.build_opener(NoRedirect()).open(req, timeout=timeout) as response:
            return json.load(response)
    except urllib.error.HTTPError as exc:
        try:
            value = json.loads(exc.read(65536))
        except ValueError:
            value = {}
        value['_http_status'] = exc.code
        return value
    except (OSError, ValueError, urllib.error.URLError):
        raise RunnerError('NETWORK_REQUEST_FAILED', 23) from None

class LinuxRunner:
    def __init__(self, env):
        self.operation = env.get('AARIS_CF_OPERATION_ID', env.get('AARIS_CF_SESSION_ID', ''))
        self.source = env.get('AARIS_SOURCE_SHA', '')
        self.watch_hash = env.get('AARIS_WATCH_HASH', '')
        self.probe_hash = env.get('AARIS_PROBE_HASH', '')
        self.account = env.get('AARIS_CF_ACCOUNT_ID', '')
        if not (OP_RE.fullmatch(self.operation) and HEX40.fullmatch(self.source)
                and HEX64.fullmatch(self.watch_hash) and HEX64.fullmatch(self.probe_hash)):
            raise RunnerError('INVALID_RUNNER_INPUT', 2)
        if self.account and not HEX32.fullmatch(self.account):
            raise RunnerError('INVALID_ACCOUNT_ID', 2)
        self.base = private_directory(env.get('AARIS_CF_RUNNER_STATE', str(Path.home() / '.local/share/aaris-cf-runner/repos' / REPOSITORY_ID)))
        bind_repository_state(self.base)
        self.op = private_directory(self.base / 'operations' / self.operation)
        self.profile = private_directory(self.op / 'profile')
        self.logs = private_directory(self.op / 'private-logs')
        self.result, self.receipt = self.op / 'result.json', self.op / 'phase.json'
        self.plan = {'operation_id': self.operation, 'source_sha': self.source,
                     'watch_hash': self.watch_hash, 'probe_hash': self.probe_hash}
        plan_path = self.op / 'plan.json'
        if plan_path.is_symlink():
            raise RunnerError('UNSAFE_RECEIPT_FILE', 20)
        if plan_path.exists():
            if json.loads(plan_path.read_text()) != self.plan:
                raise RunnerError('OPERATION_INPUT_CHANGED', 24)
        else:
            atomic_json(plan_path, self.plan)
        self.child, self.tmp, self.broker_url = None, None, None
        self.resume = env.get('AARIS_CF_RESUME', '0') == '1'
        self.local_browser = env.get('AARIS_CF_LOCAL_BROWSER') == '1'
        self.login_prompt_sent = False
        self.prefer_github_contents = False
        self.environment = dict(env)
        # 4.119.0 has no WRANGLER_HOME override. Legacy ~/.wrangler wins over
        # XDG, so refuse it instead of touching an unrelated current login.
        if (Path.home() / '.wrangler').exists():
            raise RunnerError('LEGACY_WRANGLER_PROFILE_REQUIRES_PRIVATE_RUNNER', 25)
        for name in list(self.environment):
            if (name.startswith(('GH_', 'GITHUB_', 'UNITY_', 'CLOUDFLARE_', 'CF_', 'WRANGLER_'))
                    or name == 'NODE_OPTIONS'):
                self.environment.pop(name, None)
        self.environment.update({'XDG_CONFIG_HOME': str(self.profile),
                                 'XDG_CACHE_HOME': str(private_directory(self.base / 'cache')),
                                 'WRANGLER_LOG_PATH': str(self.logs / 'wrangler.log'),
                                 'WRANGLER_SEND_METRICS': 'false', 'NO_COLOR': '1',
                                 'CI': 'true', 'npm_config_update_notifier': 'false'})

    def phase(self, state, **fields):
        atomic_json(self.receipt, {**self.plan, 'state': state, 'account_id': self.account,
                                  'broker_url': self.broker_url, **fields})

    def stop_child(self):
        child = self.child
        if child is None or child.returncode is not None:
            return
        # Keep the group leader unreaped until all owned group members stop.
        # poll() here could reap an exited leader and miss a live descendant.
        def group_running():
            for entry in Path('/proc').iterdir():
                if not entry.name.isdecimal():
                    continue
                try:
                    fields = (entry / 'stat').read_text().rsplit(')', 1)[1].split()
                    if fields[0] != 'Z' and int(fields[2]) == child.pid and int(fields[3]) == child.pid:
                        return True
                except (OSError, ValueError, IndexError):
                    continue
            return False
        try:
            os.killpg(child.pid, signal.SIGTERM)
        except ProcessLookupError:
            child.wait()
            return
        deadline = time.monotonic() + 10
        while group_running() and time.monotonic() < deadline:
            time.sleep(0.05)
        if group_running():
            try:
                os.killpg(child.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        child.wait()

    def run(self, stage, argv, *, stdin=None, oauth=False, callback=None, timeout=None):
        event(stage + '_STARTED')
        logfile = self.logs / (stage.lower() + '.log')
        fd = os.open(logfile, os.O_WRONLY | os.O_CREAT | os.O_TRUNC | os.O_NOFOLLOW, 0o600)
        seen_auth, captured = set(), bytearray()
        process = None
        started, prompt_at = time.monotonic(), None

        def remaining():
            deadline = started + timeout if timeout else None
            reason = stage + '_WAIT_TIMEOUT'
            if oauth:
                if callback and callback.received_at is not None:
                    deadline = callback.received_at + CALLBACK_EXCHANGE_SECONDS
                    reason = 'LOGIN_TOKEN_EXCHANGE_TIMEOUT'
                elif prompt_at is None:
                    deadline = started + LOGIN_PROMPT_SECONDS
                    reason = 'LOGIN_PROMPT_TIMEOUT'
                elif callback:
                    deadline = prompt_at + CALLBACK_WAIT_SECONDS
                    reason = 'LOGIN_CALLBACK_NOT_RECEIVED'
                else:
                    deadline = prompt_at + DEVICE_CONFIRM_SECONDS
                    reason = 'LOGIN_DEVICE_CONFIRMATION_TIMEOUT'
            if deadline is None:
                return None
            available = deadline - time.monotonic()
            if available <= 0:
                raise RunnerError(reason, 75)
            return available

        try:
            with os.fdopen(fd, 'wb', buffering=0) as log:
                self.child = subprocess.Popen(argv, cwd=self.tmp, env=self.environment,
                                              stdin=subprocess.PIPE if stdin is not None else subprocess.DEVNULL,
                                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                              start_new_session=True)
                process = self.child
                if stdin is not None:
                    self.child.stdin.write(stdin)
                    self.child.stdin.close()
                while True:
                    if oauth or timeout:
                        wait = min(0.2, remaining())
                        if not select.select([self.child.stdout], [], [], wait)[0]:
                            continue
                    chunk = os.read(self.child.stdout.fileno(), 8192)
                    if not chunk:
                        break
                    log.write(chunk)
                    captured.extend(chunk)
                    if len(captured) > 2 * 1024 * 1024:
                        del captured[:-1024 * 1024]
                    if oauth and b'\n' in chunk:
                        # Do not publish a partial code if the pipe splits it.
                        complete = captured[:captured.rfind(b'\n') + 1]
                        output = complete.decode('utf-8', 'replace')
                        if callback:
                            url = callback_authorization(output)
                            code = None
                        else:
                            url, code = device_authorization(output) or (None, None)
                        if url and url not in seen_auth:
                            if callback:
                                self.await_callback_listener(callback.address)
                                states = urllib.parse.parse_qs(urllib.parse.urlsplit(url).query).get('state', [])
                                if len(states) != 1:
                                    raise RunnerError('LOGIN_INVALID_RESPONSE')
                                callback.state = states[0]
                            self.login_prompt_sent = True
                            prompt_at = time.monotonic()
                            seen_auth.add(url)
                            # Phone-only, never included in shareable event tails.
                            print('AARIS_CF_AUTH_URL=' + url, flush=True)
                            if code:
                                print('AARIS_CF_AUTH_CODE=' + code, flush=True)
                            event('LOGIN_WAITING_CALLBACK' if callback else 'LOGIN_WAITING_DEVICE')
                while True:
                    wait = min(0.2, remaining()) if oauth or timeout else None
                    try:
                        status = self.child.wait(timeout=wait)
                        break
                    except subprocess.TimeoutExpired:
                        pass
                self.child = None
        except BaseException:
            self.stop_child()
            raise
        finally:
            if process is not None:
                if process.stdout is not None:
                    process.stdout.close()
                if process.stdin is not None:
                    process.stdin.close()
        if status:
            event(stage + '_FAILED')
            raise RunnerError(stage + '_FAILED', status if 0 < status < 256 else (128 - status if -127 < status < 0 else 1))
        event(stage + '_PASSED')
        return captured.decode('utf-8', 'replace')

    def download(self, url, target):
        prefix = f'https://raw.githubusercontent.com/{REPOSITORY}/{self.source}/Tools/Turbo/'
        name = url.removeprefix(prefix)
        if name not in WORKER_FILES:
            raise RunnerError('INVALID_WORKER_SOURCE_URL', 26)
        contents = f'https://api.github.com/repos/{REPOSITORY}/contents/Tools/Turbo/{name}?ref={self.source}'
        endpoints = [(url, {}), (contents, {'Accept': 'application/vnd.github.raw+json'})]
        if self.prefer_github_contents:
            endpoints.reverse()
        size_limit = 2 * 1024 * 1024
        for attempt in range(2):
            for endpoint, headers in endpoints:
                req = urllib.request.Request(endpoint, headers={'User-Agent': 'aaris-cf-switch/1', **headers})
                try:
                    with urllib.request.urlopen(req, timeout=15) as response:
                        final = urllib.parse.urlsplit(response.url)
                        if final.scheme != 'https' or final.hostname not in ('raw.githubusercontent.com', 'api.github.com'):
                            raise RunnerError('INSECURE_DOWNLOAD_REDIRECT', 26)
                        data = response.read(size_limit + 1)
                        length = response.headers.get('Content-Length')
                        if not data or len(data) > size_limit or (length is not None and length != str(len(data))):
                            raise OSError('Incomplete Worker source response')
                except (OSError, http.client.HTTPException):
                    continue
                target.write_bytes(data)
                self.prefer_github_contents = endpoint == contents
                if self.prefer_github_contents:
                    event('GITHUB_CONTENTS_USED')
                return
            if attempt == 0:
                event('DOWNLOAD_RETRY')
                time.sleep(1)
        raise RunnerError('DOWNLOAD_NETWORK_FAILED', 23)

    def node_archive(self, name, checksum):
        archive = self.base / (name + '.tar.gz.partial')
        if archive.is_symlink() or (archive.exists() and not archive.is_file()):
            raise RunnerError('UNSAFE_NODE_ARCHIVE', 26)
        url = 'https://nodejs.org/dist/v' + NODE_VERSION + '/' + name + '.tar.gz'
        for attempt in range(2):
            if archive.is_file():
                with archive.open('rb') as source:
                    if hashlib.file_digest(source, 'sha256').hexdigest() == checksum:
                        return archive
                event('NODE_DOWNLOAD_RESUMING')
            try:
                self.run('NODE_ARCHIVE_FETCH', [
                    'curl', '--fail', '--silent', '--show-error', '--location',
                    '--proto', '=https', '--proto-redir', '=https',
                    '--connect-timeout', '15', '--speed-limit', '128', '--speed-time', '30',
                    '--retry', '2', '--continue-at', '-', '-o', str(archive), url,
                ])
            except Interrupted:
                raise
            except RunnerError as error:
                # A server can reject a resume range. Retry once from zero
                # using only our own partial archive.
                if not (error.code in (33, 36) and archive.is_file() and not attempt):
                    raise
            else:
                with archive.open('rb') as source:
                    if hashlib.file_digest(source, 'sha256').hexdigest() == checksum:
                        return archive
            archive.unlink(missing_ok=True)
        raise RunnerError('DOWNLOAD_CHECKSUM_FAILED', 26)

    def node(self):
        architecture = os.uname().machine
        if architecture not in NODE_RELEASES:
            raise RunnerError('LINUX_ARCHITECTURE_UNSUPPORTED', 27)
        arch, checksum = NODE_RELEASES[architecture]
        root = self.base / ('node-' + NODE_VERSION + '-' + arch)
        if not (root / 'bin/node').is_file():
            event('NODE_DOWNLOAD_STARTED')
            name = 'node-v' + NODE_VERSION + '-linux-' + arch
            archive = self.node_archive(name, checksum)
            with tarfile.open(archive) as package:
                package.extractall(self.tmp / 'unpack', filter='data')
            staging = self.base / ('.node-' + self.operation)
            if staging.exists():
                shutil.rmtree(staging)
            shutil.move(str(self.tmp / 'unpack' / name), staging)
            os.replace(staging, root)
            archive.unlink()
            event('NODE_SHA256_VERIFIED')
        self.environment['PATH'] = str(root / 'bin') + ':' + self.environment.get('PATH', '/usr/bin:/bin')
        node = str(root / 'bin/node')
        version = self.run('NODE_VERIFY', [node, '--version']).strip()
        if version != 'v' + NODE_VERSION:
            raise RunnerError('NODE_VERSION_MISMATCH', 27)
        self.use_wrangler(root, node)

    @staticmethod
    def cached_wrangler(path, cache):
        try:
            entry = Path(path).resolve(strict=True)
            if (not entry.is_file() or not entry.is_relative_to(cache.resolve())
                    or entry.parts[-4:] != ('node_modules', 'wrangler', 'bin', 'wrangler.js')):
                return None
            package = json.loads((entry.parent.parent / 'package.json').read_text())
            if package.get('name') == 'wrangler' and package.get('version') == WRANGLER_VERSION:
                return entry
        except (OSError, ValueError, RuntimeError, TypeError, AttributeError):
            pass
        return None

    def use_wrangler(self, root, node):
        # The dedicated Ubuntu guest already holds npm's package cache.
        # Resolve its pinned entry point once, then invoke it directly.
        cache = Path.home() / '.npm'
        receipt = self.base / f'wrangler-{WRANGLER_VERSION}-{root.name}.json'
        entry = None
        if receipt.is_file() and not receipt.is_symlink():
            try:
                entry = self.cached_wrangler(json.loads(receipt.read_text()).get('entry', ''), cache)
            except (ValueError, OSError, AttributeError):
                pass
        if entry:
            self.wrangler = [node, str(entry)]
            event('WRANGLER_CACHE_REUSED')
            return
        # Earlier releases populated npm's cache without an entry receipt.
        for candidate in sorted(cache.glob('_npx/*/node_modules/wrangler/bin/wrangler.js')):
            entry = self.cached_wrangler(candidate, cache)
            if entry:
                break
        if entry is None:
            result = self.run('WRANGLER_PREPARE', [
                str(root / 'bin/npx'), '--yes', '--prefer-offline', '--cache', str(cache),
                '--package=wrangler@' + WRANGLER_VERSION, '--call', 'command -v wrangler',
            ])
            for line in reversed(result.splitlines()):
                if line.startswith('/'):
                    entry = self.cached_wrangler(line.strip(), cache)
                    if entry:
                        break
            if entry is None:
                raise RunnerError('WRANGLER_PINNED_ENTRY_UNAVAILABLE', 27)
        self.wrangler = [node, str(entry)]
        self.run('WRANGLER_VERIFY', self.wrangler + ['--version'])
        atomic_json(receipt, {'entry': str(entry)})

    def stage_worker_config(self):
        cache = private_directory(private_directory(self.base / 'worker-sources') / self.source)
        receipt = cache / f'preflight-{NODE_VERSION}-{WRANGLER_VERSION}.json'
        expected = {}
        if receipt.is_file() and not receipt.is_symlink():
            try:
                value = json.loads(receipt.read_text())
                if isinstance(value, dict):
                    expected = value
            except (OSError, ValueError):
                pass
        name = 'wrangler.jsonc'
        config_path = self.tmp / name
        candidate = cache / name
        if (candidate.is_file() and not candidate.is_symlink()
                and hashlib.sha256(candidate.read_bytes()).hexdigest() == expected.get(name)):
            shutil.copyfile(candidate, config_path)
        else:
            self.download(f'https://raw.githubusercontent.com/{REPOSITORY}/{self.source}/Tools/Turbo/{name}', config_path)
        config = json.loads(config_path.read_text())
        if (not isinstance(config, dict) or config.get('name') != WORKER_NAME
                or config.get('main') != './worker.mjs'):
            raise RunnerError('CANONICAL_WORKER_CONFIG_MISMATCH', 31)
        return cache, receipt, expected

    def stage_worker(self, cache, receipt, expected):
        config_path = self.tmp / 'wrangler.jsonc'
        hashes = {config_path.name: hashlib.sha256(config_path.read_bytes()).hexdigest()}
        scripts = ('worker.mjs', 'watch_page.mjs')
        for name in scripts:
            candidate = cache / name
            if candidate.is_file() and not candidate.is_symlink():
                hashes[name] = hashlib.sha256(candidate.read_bytes()).hexdigest()
        if len(hashes) == len(WORKER_FILES) and hashes == expected:
            for name in scripts:
                shutil.copyfile(cache / name, self.tmp / name)
            event('WORKER_PREFLIGHT_REUSED')
            return
        for name in scripts:
            self.download(f'https://raw.githubusercontent.com/{REPOSITORY}/{self.source}/Tools/Turbo/{name}', self.tmp / name)
        self.run('DEPLOY_PREFLIGHT', self.wrangler + ['deploy', '--dry-run', '--config', str(config_path)])
        with tempfile.TemporaryDirectory(prefix='.source-', dir=cache) as stage:
            for name in WORKER_FILES:
                target = Path(stage) / name
                shutil.copyfile(self.tmp / name, target)
                hashes[name] = hashlib.sha256(target.read_bytes()).hexdigest()
                os.replace(target, cache / name)
        atomic_json(receipt, hashes)

    def await_callback_listener(self, address):
        for attempt in range(10):
            try:
                with socket.create_connection(address, timeout=0.1):
                    return
            except OSError:
                if attempt < 9:
                    time.sleep(0.05)
        raise RunnerError('LOGIN_CALLBACK_UNAVAILABLE')

    def login_attempt(self, stage, args, *, callback=None):
        self.login_prompt_sent = False
        fd, diagnostic = tempfile.mkstemp(prefix='login-', suffix='.log', dir=self.logs)
        os.close(fd)
        names = ('WRANGLER_LOG_PATH', 'WRANGLER_WRITE_LOGS')
        saved = {name: self.environment.get(name) for name in names}
        self.environment.update(WRANGLER_LOG_PATH=diagnostic, WRANGLER_WRITE_LOGS='true')
        try:
            options = {'oauth': True}
            if callback is not None:
                options['callback'] = callback
            self.run(stage, self.wrangler + args, **options)
        except RunnerError as error:
            output = self.logs / (stage.lower() + '.log')
            if error.category == 'LOGIN_CALLBACK_NOT_RECEIVED':
                fd = os.open(output, os.O_WRONLY | os.O_APPEND | os.O_NOFOLLOW)
                with os.fdopen(fd, 'a') as log:
                    log.write('\nAARIS_CF_LOGIN_CALLBACK_NOT_RECEIVED\n')
            if error.category != stage + '_FAILED' or error.code in (130, 143):
                raise
            raw = output.read_text(errors='replace') if output.is_file() else ''
            debug_log = Path(diagnostic)
            if debug_log.is_file():
                raw += '\n' + debug_log.read_text(errors='replace')
            raise RunnerError(login_failure(raw, self.login_prompt_sent), error.code,
                              http_status=login_http_status(raw)) from None
        finally:
            for name, value in saved.items():
                if value is None:
                    self.environment.pop(name, None)
                else:
                    self.environment[name] = value
            Path(diagnostic).unlink(missing_ok=True)

    def login_device(self):
        for attempt in range(2):
            try:
                self.login_attempt('BROWSER_LOGIN', ['login', '--device', '--browser=false'])
                return
            except Interrupted:
                raise
            except RunnerError as error:
                if error.category != 'LOGIN_CONNECTION_FAILED' or self.login_prompt_sent or attempt:
                    raise
                event('LOGIN_CONNECTION_RETRY')
                time.sleep(1)

    def login_callback(self):
        self.login_prompt_sent = False
        try:
            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
                probe.bind(('127.0.0.1', 0))
                address = probe.getsockname()
            callback = CallbackRelay(address)
            with callback.serve():
                self.login_attempt('CALLBACK_LOGIN', [
                    'login', '--browser=false', '--callback-host=127.0.0.1',
                    '--callback-port=' + str(address[1]),
                ], callback=callback)
        except OSError:
            raise RunnerError('LOGIN_CALLBACK_UNAVAILABLE') from None

    def login(self):
        if not self.local_browser:
            self.login_device()
            return
        previous = self.logs / 'callback_login.log'
        device_log = self.logs / 'browser_login.log'
        if self.resume and previous.is_file():
            try:
                callback_was_last = not device_log.is_file() or previous.stat().st_mtime_ns > device_log.stat().st_mtime_ns
                raw = previous.read_text(errors='replace').lower()
                browser_timed_out = ('timed out waiting for authorization code' in raw
                                     or 'aaris_cf_login_callback_not_received' in raw)
            except OSError:
                callback_was_last = browser_timed_out = False
            if callback_was_last and browser_timed_out:
                event('LOGIN_DEVICE_FALLBACK')
                self.login_device()
                return
        try:
            self.login_callback()
        except Interrupted:
            raise
        except RunnerError as error:
            if self.login_prompt_sent or error.category not in (
                    'LOGIN_CALLBACK_UNAVAILABLE', 'LOGIN_PROMPT_TIMEOUT', 'LOGIN_WRANGLER_FAILED'):
                raise
            event('LOGIN_DEVICE_FALLBACK')
            self.login_device()

    def staged_oauth_token(self, auth_path):
        if auth_path.is_symlink():
            raise RunnerError('UNSAFE_AUTH_PROFILE', 29)
        try:
            auth_path.chmod(0o600)
            token = tomllib.loads(auth_path.read_text()).get('oauth_token')
        except (OSError, ValueError):
            token = None
        if not isinstance(token, str) or not token:
            raise RunnerError('STAGED_OAUTH_CREDENTIAL_UNAVAILABLE', 29)
        return token

    def list_authorized_accounts(self):
        accounts = []
        page = 1
        while True:
            try:
                reply = self.provider_request(f'/accounts?per_page=50&page={page}')
            except Interrupted:
                raise
            except RunnerError as error:
                raise RunnerError('IDENTITY_VERIFY_FAILED', error.code, http_status=error.http_status) from None
            http = reply.get('_http_status', 0)
            errors = {item.get('code') for item in reply.get('errors', []) if isinstance(item, dict)}
            if http == 401 or (http == 403 and 10000 in errors):
                raise RunnerError('LOGIN_TOKEN_REJECTED', 28, http_status=http)
            entries = reply.get('result')
            if reply.get('success') is not True or not isinstance(entries, list):
                raise RunnerError('IDENTITY_VERIFY_FAILED', 28, http_status=http)
            accounts.extend(item for item in entries if isinstance(item, dict) and HEX32.fullmatch(str(item.get('id', ''))))
            pages = (reply.get('result_info') or {}).get('total_pages')
            if not isinstance(pages, int) or page >= pages:
                return accounts
            page += 1

    def auth(self):
        auth_path = self.profile / '.wrangler/config/default.toml'
        if auth_path.is_symlink():
            raise RunnerError('UNSAFE_AUTH_PROFILE', 29)
        resumed_profile = self.resume and auth_path.is_file()
        if not resumed_profile:
            self.login()
        event('IDENTITY_VERIFY_STARTED')
        self.oauth_token = self.staged_oauth_token(auth_path)
        try:
            accounts = self.list_authorized_accounts()
        except RunnerError as error:
            if not resumed_profile or error.category != 'LOGIN_TOKEN_REJECTED':
                raise
            self.login()
            self.oauth_token = self.staged_oauth_token(auth_path)
            accounts = self.list_authorized_accounts()
        if not accounts:
            raise RunnerError('NO_AUTHORIZED_CLOUDFLARE_ACCOUNT', 28)
        event('IDENTITY_VERIFY_PASSED')
        if self.account:
            if self.account not in {a['id'] for a in accounts}:
                raise RunnerError('ACCOUNT_NOT_AUTHORIZED', 28)
        elif len(accounts) == 1:
            self.account = accounts[0]['id']
        else:
            options = [{'id': a['id'], 'name': re.sub(r'[^A-Za-z0-9 ._@+-]', '?', str(a.get('name', '')))[:60]} for a in accounts]
            atomic_json(self.result, {**self.plan, 'state': 'CF_ACCOUNT_SELECTION_REQUIRED', 'account_options': options})
            raise RunnerError('ACCOUNT_SELECTION_REQUIRED', 42)
        account_path = self.op / 'account.json'
        if account_path.exists() and json.loads(account_path.read_text()).get('account_id') != self.account:
            raise RunnerError('OPERATION_ACCOUNT_CHANGED', 24)
        atomic_json(account_path, {'account_id': self.account})
        self.environment['CLOUDFLARE_ACCOUNT_ID'] = self.account

    def api(self, suffix, **kwargs):
        return self.provider_request('/accounts/' + self.account + suffix, **kwargs)

    def provider_request(self, endpoint, **kwargs):
        url = 'https://api.cloudflare.com/client/v4' + endpoint
        delays = (1, 2, 0) if kwargs.get('method', 'GET') == 'GET' else (0,)
        for delay in delays:
            try:
                result = request_json(url, token=self.oauth_token, timeout=API_READ_SECONDS, **kwargs)
            except RunnerError as error:
                if not delay or error.category != 'NETWORK_REQUEST_FAILED':
                    raise
            else:
                if not delay or result.get('_http_status') not in (408, 429, 500, 502, 503, 504):
                    return result
            event('API_READ_RETRY')
            time.sleep(delay)

    def resolve_broker(self):
        data = self.api('/workers/subdomain')
        errors = {e.get('code') for e in data.get('errors', []) if isinstance(e, dict)}
        if not data.get('success') and 10007 in errors:
            self.phase('SUBDOMAIN_REGISTER_REQUESTED')
            self.api('/workers/subdomain', method='PUT', body={'subdomain': 'aaris-' + self.account[:12]})
            data = self.api('/workers/subdomain')
        subdomain = (data.get('result') or {}).get('subdomain')
        if not data.get('success') or not isinstance(subdomain, str) or not re.fullmatch(r'[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?', subdomain):
            raise RunnerError('WORKERS_SUBDOMAIN_NOT_READY', 30)
        self.broker_url = 'https://' + WORKER_NAME + '.' + subdomain + '.workers.dev'

    def health_matches(self):
        try:
            data = request_json(self.broker_url + '/health', timeout=6)
        except Interrupted:
            raise
        except RunnerError:
            return False
        return (data.get('service') == 'aaris-turbo' and data.get('status') == 'ready'
                and data.get('transaction_protocol') == 1
                and data.get('deployment_operation') == self.operation
                and data.get('source_sha') == self.source)

    def reconcile_deployment(self):
        for delay in (1, 2, 4, 0):
            if self.health_matches():
                return
            if delay:
                event('HTTPS_PROPAGATION_PENDING')
                time.sleep(delay)
        raise RunnerError('DEPLOY_OUTCOME_UNKNOWN_RETRY_STATUS', 76)

    def deployment_keys(self):
        event('SECRET_NAMES_VERIFY_STARTED')
        try:
            reply = self.api('/workers/scripts/' + WORKER_NAME + '/secrets')
        except Interrupted:
            raise
        except RunnerError as error:
            raise RunnerError('SECRET_NAMES_VERIFY_FAILED', error.code, http_status=error.http_status) from None
        http = reply.get('_http_status', 0)
        entries = reply.get('result')
        if reply.get('success') is True and isinstance(entries, list) and all(
                isinstance(entry, dict) and isinstance(entry.get('name'), str) for entry in entries):
            names = {entry['name'] for entry in entries}
        elif http == 404 and any(entry.get('code') == 10007 for entry in reply.get('errors', [])
                                 if isinstance(entry, dict)):
            names = set()
        else:
            raise RunnerError('SECRET_NAMES_VERIFY_FAILED', 31, http_status=http)
        event('SECRET_NAMES_VERIFY_PASSED')
        keys = {'BROKER_PROBE_HASH': self.probe_hash}
        if 'WATCH_TOKEN_HASH' in names:
            event('EXISTING_WATCH_KEY_PRESERVED')
        else:
            keys['WATCH_TOKEN_HASH'] = self.watch_hash
        return keys

    def deploy_with_keys(self, config):
        keys = self.deployment_keys()
        keys_file = self.tmp / 'deploy-secrets.json'
        atomic_json(keys_file, keys)
        fields = {'secrets_with_deploy': True, 'watch_key_installed': 'WATCH_TOKEN_HASH' in keys}
        self.phase('DEPLOY_REQUESTED', **fields)
        try:
            # Upload code and its keys in one deployment. The phone checks the
            # deployed version through the authenticated storage probe.
            self.run('DEPLOY', self.wrangler + ['deploy', '--config', config, '--keep-vars',
                     '--secrets-file', str(keys_file), '--var', 'AARIS_DEPLOY_OPERATION:' + self.operation,
                     '--var', 'AARIS_SOURCE_SHA:' + self.source], timeout=DEPLOY_SECONDS)
        except Interrupted:
            raise
        except RunnerError:
            self.reconcile_deployment()
        self.phase('DEPLOY_CONFIRMED', **fields)
        return fields['watch_key_installed']

    def stage_legacy_keys(self, config, previous):
        self.phase('DEPLOY_CONFIRMED')
        entries = json_document(self.run('SECRET_NAMES_VERIFY', self.wrangler +
                                ['secret', 'list', '--format', 'json', '--config', config]), list)
        names = {item.get('name') for item in entries if isinstance(item, dict)}
        watch_installed = bool(previous.get('watch_key_installed')) and 'WATCH_TOKEN_HASH' in names
        if 'WATCH_TOKEN_HASH' not in names:
            self.phase('WATCH_SECRET_REQUESTED')
            self.run('WATCH_KEY_INSTALL', self.wrangler + ['secret', 'put', 'WATCH_TOKEN_HASH', '--config', config],
                     stdin=self.watch_hash.encode())
            watch_installed = True
        else:
            event('EXISTING_WATCH_KEY_PRESERVED')
        self.phase('PROBE_SECRET_REQUESTED', watch_key_installed=watch_installed)
        self.run('PROBE_KEY_INSTALL', self.wrangler + ['secret', 'put', 'BROKER_PROBE_HASH', '--config', config],
                 stdin=self.probe_hash.encode())
        return watch_installed

    def prepare(self):
        self.lock_fd = os.open(self.base / 'linux-runner.lock', os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
        try:
            fcntl.flock(self.lock_fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            os.close(self.lock_fd)
            raise RunnerError('ANOTHER_RUNNER_IS_ACTIVE', 75)
        self.tmp = Path(tempfile.mkdtemp(prefix='aaris-cf-' + self.operation + '-', dir='/tmp'))
        try:
            self.node()
            worker_inputs = self.stage_worker_config()
            self.auth()
            self.stage_worker(*worker_inputs)
            self.resolve_broker()
            config = str(self.tmp / 'wrangler.jsonc')
            previous = json.loads(self.receipt.read_text()) if self.receipt.exists() else {}
            state = previous.get('state')
            secrets_with_deploy = previous.get('secrets_with_deploy') is True
            if state in {
                'DEPLOY_REQUESTED', 'DEPLOY_CONFIRMED', 'WATCH_SECRET_REQUESTED',
                'PROBE_SECRET_REQUESTED', 'CF_DEPLOYED_DO_PROBE_PENDING',
            }:
                # Reconcile a lost upload response without issuing another write.
                if state == 'DEPLOY_REQUESTED' or not secrets_with_deploy:
                    self.reconcile_deployment()
                watch_installed = (previous.get('watch_key_installed') is True if secrets_with_deploy
                                   else self.stage_legacy_keys(config, previous))
            elif self.resume and self.health_matches():
                watch_installed = self.stage_legacy_keys(config, previous)
            else:
                watch_installed = self.deploy_with_keys(config)
                secrets_with_deploy = True
            result = {'operation_id': self.operation, 'source_sha': self.source, 'account_id': self.account,
                      'broker_url': self.broker_url, 'state': 'CF_DEPLOYED_DO_PROBE_PENDING',
                      'watch_key_installed': watch_installed, 'runner': 'termux-proot', 'transaction_protocol': 1}
            atomic_json(self.result, result)
            self.phase('CF_DEPLOYED_DO_PROBE_PENDING', watch_key_installed=watch_installed,
                       secrets_with_deploy=secrets_with_deploy)
            event('DEPLOYED_AUTHENTICATED_STORAGE_CHECK_REQUIRED')
            return result
        finally:
            self.stop_child()
            if self.tmp:
                shutil.rmtree(self.tmp, ignore_errors=True)
            os.close(self.lock_fd)

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--node-info', choices=list(NODE_RELEASES))
    args = parser.parse_args()
    if args.node_info:
        arch, checksum = NODE_RELEASES[args.node_info]
        print(json.dumps({'version': NODE_VERSION, 'architecture': arch, 'sha256': checksum}))
        return 0
    def interrupted(signum, frame):
        raise Interrupted('CANCELLED' if signum == signal.SIGINT else 'TERMINATED', 128 + signum)
    signal.signal(signal.SIGINT, interrupted)
    signal.signal(signal.SIGTERM, interrupted)
    try:
        LinuxRunner(os.environ).prepare()
        return 0
    except RunnerError as exc:
        event(exc.category)
        if exc.http_status:
            print('AARIS_CF_HTTP_STATUS=' + str(exc.http_status), flush=True)
        return exc.code
    except Exception:
        event('PRIVATE_RUNNER_FAILED')
        return 1

if __name__ == '__main__':
    sys.exit(main())
AARIS_CF_LINUX_PY

