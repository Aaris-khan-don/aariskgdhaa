#!/usr/bin/env python3
"""Owner-requested power control, independent of the live Codespace agent.

Uses the existing Termux-published CODESPACE_PAT and AARIS_BROKER_URL.
Public issue bodies carry only SHA-256 selectors, never names or credentials.
Only exact verified GitHub account/repo/machine identities can be mutated.
"""
import contextlib
from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import re
import resource
import shlex
import signal
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

OWNER_ID = 362433507
REPO_ID = 1476186335
REPO = "sundamunda299-rok/Unity-Game-Aris"
BROKER_RE = re.compile(r"https://aaris-turbo-unity-game-aris\.[a-z0-9-]+\.workers\.dev\Z")
MACHINE_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{2,119}\Z")
SELECTOR_RE = re.compile(r"v1 ([a-f0-9]{64}) ([a-f0-9]{64})\Z")
STOPPED = {"Shutdown", "Stopped"}
STARTING = {"Starting", "Queued", "Provisioning", "Created", "Awaiting", "Updating", "Rebuilding"}
STATES = STOPPED | STARTING | {"Available", "ShuttingDown"}
MINIMAL = ".devcontainer/minimal-ubuntu/devcontainer.json"
COMMANDS = {"AARIS POWER STATUS": "status", "AARIS POWER START": "start", "AARIS POWER STOP": "stop",
            "AARIS POWER RESUME": "resume", "AARIS POWER RESTART": "restart"}
LIFECYCLE_SECONDS = 180
SETUP_SECONDS = 75
MAX_START_ATTEMPTS = 6  # Initial POST plus at most five definite-409 retries.


def digest(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


class Refusal(Exception):
    def __init__(self, code, state="Unknown"):
        super().__init__(code)
        self.code = code
        self.state = state


class APIError(Exception):
    def __init__(self, status=0):
        self.status = status


class DeadlineExpired(Exception):
    pass


class Budget:
    def __init__(self, seconds, clock=time.monotonic, sleep=time.sleep):
        self.clock, self.sleep = clock, sleep
        self.end = clock() + seconds

    def timeout(self, maximum):
        remaining = self.end - self.clock()
        if remaining <= 0:
            raise DeadlineExpired()
        return min(maximum, remaining)

    def wait(self, seconds):
        self.sleep(self.timeout(seconds))
        self.timeout(seconds)

    @contextlib.contextmanager
    def wall_limit(self):
        # Socket timeouts alone are inactivity limits. Bound the whole phase
        # even if a provider slowly drips a response or an SSH child stalls.
        def expire(_signal, _frame):
            raise DeadlineExpired()
        duration = self.timeout(float("inf"))
        previous_handler = signal.signal(signal.SIGALRM, expire)
        previous_timer = signal.setitimer(signal.ITIMER_REAL, duration)
        try:
            yield
        finally:
            signal.setitimer(signal.ITIMER_REAL, 0)
            signal.signal(signal.SIGALRM, previous_handler)
            if previous_timer[0]:
                signal.setitimer(signal.ITIMER_REAL, *previous_timer)


class BoundedAPI:
    def __init__(self, api, budget):
        self.api, self.budget = api, budget

    def __call__(self, path, method="GET"):
        result = self.api(path, method, timeout=self.budget.timeout(10))
        self.budget.timeout(10)
        return result


@dataclass(frozen=True)
class Outcome:
    provider: str
    state: str
    agent: str = "NOT_REQUESTED"
    agent_state: str = "Unknown"
    phase: str = "COMPLETE"


class Progress:
    def __init__(self, callback):
        self.callback = callback
        self.phase, self.state = "RESOLVING", "Unknown"
        self.write_attempted = False

    def mark(self, phase, state=None):
        state = self.state if state is None else state
        changed = (phase, state) != (self.phase, self.state)
        self.phase, self.state = phase, state
        if self.callback and changed:
            self.callback(phase, state)


def hard_failure(error, state="Unknown", *, write=False):
    if error.status == 402:
        raise Refusal("QUOTA_OR_BILLING_BLOCKED", state) from None
    if error.status in (401, 403):
        raise Refusal("HOST_AUTHORIZATION_REQUIRED", state) from None
    if error.status == 404:
        raise Refusal("EXACT_MACHINE_NOT_FOUND", state) from None
    if 400 <= error.status < 500 and error.status not in (408, 409, 429):
        raise Refusal("LIFECYCLE_REJECTED" if write else "GITHUB_READ_REJECTED", state) from None


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class GitHub:
    def __init__(self, token):
        self.token = token
        self.opener = urllib.request.build_opener(NoRedirect())

    def __call__(self, path, method="GET", *, timeout=10):
        if not path.startswith("/") or path.startswith("//"):
            raise Refusal("INVALID_API_PATH")
        request = urllib.request.Request(
            "https://api.github.com" + path,
            method=method,
            headers={
                "Authorization": "Bearer " + self.token,
                "Accept": "application/vnd.github+json",
                "X-GitHub-Api-Version": "2022-11-28",
                "User-Agent": "Aaris-Power-Control",
            },
            data=b"" if method == "POST" else None,
        )
        try:
            with self.opener.open(request, timeout=min(10, timeout)) as response:
                if method == "POST":
                    return {}
                payload = response.read(2 * 1024 * 1024 + 1)
                if len(payload) > 2 * 1024 * 1024:
                    raise APIError()
                return json.loads(payload)
        except urllib.error.HTTPError as exc:
            raise APIError(exc.code) from None
        except (OSError, ValueError, urllib.error.URLError):
            raise APIError() from None


def parse_event(event, broker):
    issue = event.get("issue") or {}
    repository = event.get("repository") or {}
    if (event.get("action") != "opened" or repository.get("id") != REPO_ID
            or repository.get("full_name") != REPO
            or (event.get("sender") or {}).get("id") != OWNER_ID
            or (issue.get("user") or {}).get("id") != OWNER_ID
            or issue.get("pull_request")):
        raise Refusal("OWNER_REQUIRED")
    action = COMMANDS.get(issue.get("title"))
    selector = SELECTOR_RE.fullmatch((issue.get("body") or "").strip())
    if not action or not selector:
        raise Refusal("INVALID_REQUEST")
    if not BROKER_RE.fullmatch(broker or ""):
        raise Refusal("BROKER_NOT_PUBLISHED")
    if digest(broker) != selector[1]:
        raise Refusal("BROKER_CHANGED")
    return action, selector[2]


def state_of(info):
    state = info.get("state")
    if state not in STATES:
        raise Refusal("UNSAFE_STATE")
    return state


def verify_machine(info, user, name, machine_id, repo_id):
    owner = info.get("owner") or {}
    repository = info.get("repository") or {}
    if (info.get("name") != name or type(info.get("id")) is not int
            or info["id"] != machine_id or owner.get("id") != user["id"]
            or str(owner.get("login", "")).lower() != user["login"].lower()
            or repository.get("id") != repo_id):
        raise Refusal("MACHINE_IDENTITY_CHANGED")
    return info


def resolve(api, selector):
    user = api("/user")
    if type(user.get("id")) is not int or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9-]{0,38}", str(user.get("login", ""))):
        raise Refusal("HOST_IDENTITY_UNCONFIRMED")
    matches = []
    for page in range(1, 11):
        listing = api("/user/codespaces?per_page=100&page=" + str(page)).get("codespaces")
        if not isinstance(listing, list):
            raise Refusal("LIST_UNCONFIRMED")
        for item in listing:
            name = item.get("name") if isinstance(item, dict) else None
            if isinstance(name, str) and MACHINE_RE.fullmatch(name) and digest(name) == selector:
                matches.append(item)
        if len(listing) < 100:
            break
    else:
        raise Refusal("LIST_REQUIRES_REVIEW")
    if len(matches) != 1:
        raise Refusal("EXACT_MACHINE_NOT_FOUND")
    item = matches[0]
    name = item["name"]
    repository = item.get("repository") or {}
    repo_id = repository.get("id")
    if type(repo_id) is not int:
        raise Refusal("REPOSITORY_UNCONFIRMED")
    if repo_id == REPO_ID:
        if str(repository.get("full_name", "")).lower() != REPO.lower():
            raise Refusal("REPOSITORY_UNCONFIRMED")
    else:
        fork = user["login"] + "/Unity-Game-Aris"
        if str(repository.get("full_name", "")).lower() != fork.lower():
            raise Refusal("REPOSITORY_REJECTED")
        details = api("/repos/" + fork)
        origins = {(details.get(key) or {}).get("id") for key in ("parent", "source")}
        if (details.get("id") != repo_id or details.get("fork") is not True
                or (details.get("owner") or {}).get("id") != user["id"] or REPO_ID not in origins):
            raise Refusal("REPOSITORY_REJECTED")
    machine_id = item.get("id")
    if type(machine_id) is not int:
        raise Refusal("MACHINE_IDENTITY_CHANGED")
    path = "/user/codespaces/" + name
    def read():
        return verify_machine(api(path), user, name, machine_id, repo_id)
    return path, name, read


# Never stop an open Editor, known provisioning/build process, or agent child.
# This is a conservative supplemental preflight, not a proof that every
# application saved all its memory. The caller must check the broker queue,
# save work and obtain explicit stop authorization before submitting an issue.
IDLE_PROBE = r"""
import os, pathlib, sys
proc = pathlib.Path('/proc')
parents = {}
commands = {}
for p in proc.iterdir():
    if not p.name.isdigit():
        continue
    try:
        if p.stat().st_uid != os.getuid():
            continue
        pid = int(p.name)
        stat = (p / 'stat').read_text().rsplit(')', 1)[1].split()
        parents[pid] = int(stat[1])
        commands[pid] = (p / 'cmdline').read_bytes().split(b'\0')
    except (FileNotFoundError, ProcessLookupError):
        continue
    except (OSError, ValueError, IndexError):
        sys.exit(3)
ancestors = set()
pid = os.getpid()
while pid and pid not in ancestors:
    ancestors.add(pid)
    pid = parents.get(pid, 0)
agents = set()
for pid, args in commands.items():
    if pid in ancestors or not args or not args[0]:
        continue
    names = [os.path.basename(a).lower() for a in args if a]
    if any(a == b'agent.py' for a in names) and any(b'aaris-turbo' in a for a in args):
        agents.add(pid)
    if any(a in {b'unity', b'unityhub', b'unity hub', b'git-lfs', b'provision_codespace.py',
                 b'auto_provision_codespace.sh', b'install_unity.sh', b'scene_probe.sh',
                 b'transaction_install.py', b'bootstrap_transaction.py', b'gradle', b'gradlew'}
           for a in names):
        sys.exit(2)
    if len(names) > 1 and names[0] == b'git' and names[1] == b'lfs':
        sys.exit(2)
for pid in commands:
    if pid in ancestors or pid in agents:
        continue
    visited = set()
    while pid and pid not in visited:
        if pid in agents:
            sys.exit(2)
        visited.add(pid)
        pid = parents.get(pid, 0)
print('AARIS_POWER_IDLE')
"""


def idle(name, *, timeout=45):
    try:
        result = subprocess.run(
            ["gh", "codespace", "ssh", "-c", name, "--",
             "python3 -I -c " + shlex.quote(IDLE_PROBE)],
            capture_output=True, text=True, timeout=min(45, timeout), check=False,
            env={**os.environ, "GH_PROMPT_DISABLED": "1"},
        )
        return result.returncode == 0 and "AARIS_POWER_IDLE" in result.stdout.splitlines()
    except (OSError, subprocess.TimeoutExpired):
        return False


def resume_agent(name, broker, *, timeout=65):
    """One fixed, bounded SSH call; no hosting credential leaves Actions."""
    from resume_agent import REFUSALS, SUCCESS
    root = Path(__file__).resolve().parent
    turbo = root.parent / "Turbo"
    if not MACHINE_RE.fullmatch(name) or not BROKER_RE.fullmatch(broker or ""):
        raise Refusal("AGENT_INVALID_REQUEST", "Available")
    request = {"machine": name, "broker": broker}
    for key, filename in (("ensure_sha256", "ensure_agent.sh"),
                          ("installer_sha256", "transaction_install.py"), ("agent_sha256", "agent.py")):
        request[key] = hashlib.sha256((turbo / filename).read_bytes()).hexdigest()
    payload = (root / "resume_agent.py").read_text() + "\nif __name__ == '__main__':\n"
    payload += "    raise SystemExit(main(json.loads(" + repr(json.dumps(request)) + ")))\n"

    def bound_output():
        # Even SSH/provider diagnostics stay in bounded, private temporary files.
        resource.setrlimit(resource.RLIMIT_FSIZE, (65536, 65536))

    with tempfile.TemporaryFile() as stdout, tempfile.TemporaryFile() as stderr:
        try:
            result = subprocess.run(
                ["gh", "codespace", "ssh", "-c", name, "--", "python3 -I -"],
                input=payload.encode(), stdout=stdout, stderr=stderr, timeout=min(65, timeout),
                check=False, env={**os.environ, "GH_PROMPT_DISABLED": "1"}, preexec_fn=bound_output,
            )
        except (OSError, subprocess.TimeoutExpired):
            # SSH may have disconnected after launch. Never automatically replay.
            raise Refusal("AGENT_RESUME_OUTCOME_PENDING", "Available") from None
        stdout.seek(0)
        lines = stdout.read(65537).decode("utf-8", "replace").splitlines()
    # No raw stdout/stderr/provider exceptions are ever reported. A zero exit,
    # unrecognized output or duplicate/conflicting markers is not success.
    if len(lines) != 1 or not lines[0].startswith("AARIS_POWER_"):
        raise Refusal("AGENT_UNCONFIRMED", "Available")
    marker = lines[0][len("AARIS_POWER_"):]
    if marker in SUCCESS and result.returncode == 0:
        return marker
    if marker in REFUSALS:
        raise Refusal(marker, "Available")
    raise Refusal("AGENT_UNCONFIRMED", "Available")


def reviewed_config(info):
    if info.get("devcontainer_path") != MINIMAL:
        raise Refusal("STARTUP_REVIEW_REQUIRED", state_of(info))


def observe(read, progress):
    try:
        info = read()
    except APIError as exc:
        hard_failure(exc, progress.state)
        return None
    progress.state = state_of(info)
    return info


def stop_once(api, path, name, read, info, budget, progress, idle_check, *, restarting):
    state = state_of(info)
    if state in STOPPED:
        return "ALREADY_IN_STATE", state
    if state == "ShuttingDown":
        progress.mark("STOP_ACKNOWLEDGED", state)
        return "STOP_ACKNOWLEDGED", state
    if state != "Available":
        raise Refusal("TRANSITION_PENDING", state)
    if restarting:
        reviewed_config(info)
    progress.mark("CHECKING_IDLE", state)
    idle_ok = idle_check(name, timeout=budget.timeout(45))
    budget.timeout(10)
    if not idle_ok:
        raise Refusal("STOP_IDLE_NOT_CONFIRMED", state)
    latest = read()
    state = state_of(latest)
    progress.state = state
    if state != "Available":
        raise Refusal("TRANSITION_PENDING", state)
    if restarting:
        reviewed_config(latest)
    progress.mark("STOP_REQUESTED", state)
    progress.write_attempted = True
    try:
        api(path + "/stop", "POST")
    except APIError as exc:
        hard_failure(exc, state, write=True)
        progress.mark("STOP_OUTCOME_PENDING", state)
    # One STOP maximum, even after a lost response or definite conflict.
    while True:
        latest = observe(read, progress)
        if latest is not None:
            state = state_of(latest)
            if state in STOPPED:
                progress.mark("STOP_CONFIRMED", state)
                return "CONFIRMED", state
            if state == "ShuttingDown":
                progress.mark("STOP_ACKNOWLEDGED", state)
                return "STOP_ACKNOWLEDGED", state
        # Available can still be the old pre-STOP state. It is never success.
        budget.wait(2)


def start_until_available(api, path, read, initial_state, budget, progress, *, restarting,
                          require_start_evidence=False):
    attempts = 0
    in_flight = initial_state in STARTING
    write_outcome = None
    shutdown_start_rejected = False
    if initial_state == "ShuttingDown" and not restarting:
        raise Refusal("TRANSITION_PENDING", initial_state)
    progress.mark("WAITING_FOR_START", initial_state)
    while True:
        latest = observe(read, progress)
        if latest is None:
            budget.wait(2)
            continue
        state = state_of(latest)
        if state == "Available":
            if not require_start_evidence or in_flight or write_outcome in {"accepted", "unknown"}:
                progress.mark("PROVIDER_AVAILABLE", state)
                return "CONFIRMED" if attempts or in_flight else "ALREADY_IN_STATE"
            budget.wait(2)
            continue
        reviewed_config(latest)
        if state in STARTING:
            in_flight = True
            progress.mark("WAITING_FOR_START", state)
        elif state in STOPPED or (restarting and state == "ShuttingDown" and not shutdown_start_rejected):
            if not in_flight and write_outcome is None:
                if attempts >= MAX_START_ATTEMPTS:
                    raise Refusal("START_RETRY_LIMIT", state)
                attempts += 1
                progress.mark("START_REQUESTED", state)
                progress.write_attempted = True
                try:
                    api(path + "/start", "POST")
                except APIError as exc:
                    hard_failure(exc, state, write=True)
                    if exc.status == 409:
                        # Only a definite rejection permits another START.
                        # The next iteration rereads pinned identity/config.
                        # After the prompt transition attempt is rejected, let
                        # shutdown finish before spending another START attempt.
                        if state == "ShuttingDown":
                            shutdown_start_rejected = True
                        progress.mark("START_CONFLICT", state)
                        if attempts >= MAX_START_ATTEMPTS:
                            raise Refusal("START_RETRY_LIMIT", state) from None
                        budget.wait(min(2 ** attempts, 10))
                        continue
                    write_outcome = "unknown"
                    progress.mark("START_OUTCOME_PENDING", state)
                else:
                    write_outcome = "accepted"
                    progress.mark("WAITING_FOR_START", state)
                continue
        elif state == "ShuttingDown" and not restarting and write_outcome is None and not in_flight:
            raise Refusal("TRANSITION_PENDING", state)
        # Accepted/unknown START or an observed Starting means reads only.
        budget.wait(2)


def setup_saved_agent(api, read, name, broker, provider, progress, budget, resume_check):
    api.budget = budget
    try:
        with budget.wall_limit():
            progress.mark("RESUMING_AGENT", provider.state)
            latest = read()
            state = state_of(latest)
            if state != "Available":
                raise Refusal("TRANSITION_PENDING", state)
            reviewed_config(latest)
            if not BROKER_RE.fullmatch(broker or ""):
                raise Refusal("BROKER_NOT_PUBLISHED", state)
            agent = resume_check(name, broker, timeout=budget.timeout(65))
            budget.timeout(1)
            if agent not in {"AGENT_PROCESS_STARTED", "AGENT_ALREADY_RUNNING"}:
                raise Refusal("AGENT_UNCONFIRMED", state)
            progress.mark(agent, state)
            return Outcome(provider.provider, provider.state, agent, state, progress.phase)
    except DeadlineExpired:
        agent, state = "AGENT_RESUME_OUTCOME_PENDING", progress.state
    except Refusal as exc:
        agent, state = exc.code, exc.state
    except APIError as exc:
        try:
            hard_failure(exc, provider.state)
        except Refusal as failure:
            agent, state = failure.code, failure.state
        else:
            agent, state = "AGENT_BACKEND_UNCONFIRMED", provider.state
    except Exception:
        agent, state = "AGENT_UNCONFIRMED", progress.state
    return Outcome(provider.provider, provider.state, agent, state, progress.phase)


def control(api, action, selector, idle_check=idle, sleep=time.sleep, clock=time.monotonic,
            broker=None, resume_check=resume_agent, run_attempt=1, progress=None,
            lifecycle_seconds=LIFECYCLE_SECONDS, setup_seconds=SETUP_SECONDS):
    if action not in COMMANDS.values():
        raise Refusal("INVALID_REQUEST")
    if action != "status" and (type(run_attempt) is not int or run_attempt != 1):
        raise Refusal("MUTATION_REPLAY_REFUSED")
    lifecycle = Budget(lifecycle_seconds, clock, sleep)
    bounded = BoundedAPI(api, lifecycle)
    status = Progress(progress)
    try:
        with lifecycle.wall_limit():
            # One resolve, with numeric machine/owner/repo identities pinned
            # by the closure throughout STOP, START and saved-agent recovery.
            path, name, read = resolve(bounded, selector)
            info = read()
            state = state_of(info)
            status.mark("TARGET_VERIFIED", state)
            if action == "status":
                return Outcome("STATUS", state, phase=status.phase)
            if action == "resume":
                if state != "Available":
                    raise Refusal("TRANSITION_PENDING", state)
                reviewed_config(info)
                provider = Outcome("STATUS", state)
            elif action == "stop":
                code, state = stop_once(bounded, path, name, read, info, lifecycle, status, idle_check, restarting=False)
                return Outcome(code, state, phase=status.phase)
            else:
                if action == "start" and state == "Available":
                    provider = Outcome("ALREADY_IN_STATE", state)
                else:
                    reviewed_config(info)
                    initial_state = state
                    if action == "restart" and state in {"Available", "ShuttingDown"}:
                        _, state = stop_once(bounded, path, name, read, info, lifecycle, status, idle_check, restarting=True)
                    code = start_until_available(
                        bounded, path, read, state, lifecycle, status, restarting=action == "restart",
                        require_start_evidence=action == "restart" and initial_state in {"Available", "ShuttingDown"})
                    if action == "restart":
                        code = ("RESTART_CONFIRMED" if initial_state == "Available" else
                                "STARTED_FROM_STOPPED" if initial_state in STOPPED else "STARTED_FROM_TRANSITION")
                    provider = Outcome(code, "Available")
    except DeadlineExpired:
        code = "OUTCOME_PENDING" if status.write_attempted else "DEADLINE_EXCEEDED"
        raise Refusal(code, status.state) from None
    except APIError as exc:
        hard_failure(exc, status.state)
        raise Refusal("GITHUB_READ_UNCONFIRMED", status.state) from None
    # The separate bounded setup phase reserves time for result publication.
    return setup_saved_agent(bounded, read, name, broker, provider, status,
                             Budget(setup_seconds, clock, sleep), resume_check)


def main():
    code, state = "UNCONFIRMED", "Unknown"
    agent, agent_state, phase = "NOT_REQUESTED", "Unknown", "RESOLVING"
    ok = False

    def report_progress(current_phase, current_state):
        nonlocal phase
        phase = current_phase
        print("AARIS_POWER_PHASE_" + phase + " state=" + current_state, flush=True)

    try:
        with open(os.environ["GITHUB_EVENT_PATH"], encoding="utf-8") as handle:
            event = json.load(handle)
        action, selector = parse_event(event, os.environ.get("AARIS_BROKER", ""))
        token = os.environ.get("GH_TOKEN", "").strip()
        if not token:
            raise Refusal("HOST_CREDENTIAL_NOT_PUBLISHED")
        attempt_text = os.environ.get("GITHUB_RUN_ATTEMPT", "1")
        attempt = int(attempt_text) if re.fullmatch(r"[0-9]{1,6}", attempt_text) else 0
        result = control(GitHub(token), action, selector, broker=os.environ.get("AARIS_BROKER", ""),
                         run_attempt=attempt, progress=report_progress)
        code, state, agent, agent_state, phase = (result.provider, result.state, result.agent,
                                                result.agent_state, result.phase)
        ok = agent in {"NOT_REQUESTED", "AGENT_PROCESS_STARTED", "AGENT_ALREADY_RUNNING"}
    except Refusal as exc:
        code, state = exc.code, exc.state
    except APIError as exc:
        code = "HOST_AUTHORIZATION_REQUIRED" if exc.status in (401, 403) else "GITHUB_READ_UNCONFIRMED"
    except Exception:
        # Do not print provider output, exceptions, environment or token.
        code = "UNCONFIRMED"
    result = "AARIS_POWER_" + code
    agent_result = "AARIS_POWER_" + agent
    print(result + " state=" + state + " agent=" + agent_result + " agent_state=" + agent_state, flush=True)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        output.write("result=" + result + "\nstate=" + state + "\nagent_result=" + agent_result
                     + "\nagent_state=" + agent_state + "\nphase=" + phase + "\n")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
