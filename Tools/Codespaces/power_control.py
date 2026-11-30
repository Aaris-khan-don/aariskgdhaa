#!/usr/bin/env python3
"""Owner-requested power control, independent of the live Codespace agent.

Uses the existing Termux-published CODESPACE_PAT and AARIS_BROKER_URL.
Public issue bodies carry only SHA-256 selectors, never names or credentials.
Only exact verified GitHub account/repo/machine identities can be mutated.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import resource
import shlex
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
            "AARIS POWER RESUME": "resume"}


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


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class GitHub:
    def __init__(self, token):
        self.token = token
        self.opener = urllib.request.build_opener(NoRedirect())

    def __call__(self, path, method="GET"):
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
            with self.opener.open(request, timeout=20) as response:
                if method == "POST":
                    return {}
                return json.load(response)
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


def idle(name):
    try:
        result = subprocess.run(
            ["gh", "codespace", "ssh", "-c", name, "--",
             "python3 -c " + shlex.quote(IDLE_PROBE)],
            capture_output=True, text=True, timeout=45, check=False,
            env={**os.environ, "GH_PROMPT_DISABLED": "1"},
        )
        return result.returncode == 0 and "AARIS_POWER_IDLE" in result.stdout.splitlines()
    except (OSError, subprocess.TimeoutExpired):
        return False


def resume_agent(name, broker):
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
                input=payload.encode(), stdout=stdout, stderr=stderr, timeout=65,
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


def control(api, action, selector, idle_check=idle, sleep=time.sleep, polls=24,
            broker=None, resume_check=resume_agent):
    path, name, read = resolve(api, selector)
    info = read()
    state = state_of(info)
    if action == "status":
        return "STATUS", state
    if action == "resume":
        if state != "Available":
            raise Refusal("TRANSITION_PENDING", state)
        if info.get("devcontainer_path") != MINIMAL:
            raise Refusal("STARTUP_REVIEW_REQUIRED", state)
        if not BROKER_RE.fullmatch(broker or ""):
            raise Refusal("BROKER_NOT_PUBLISHED", state)
        # Recheck provider identity/state immediately before SSH. RESUME never
        # enters the lifecycle POST path or starts a stopped machine.
        latest = read()
        state = state_of(latest)
        if state != "Available":
            raise Refusal("TRANSITION_PENDING", state)
        if latest.get("devcontainer_path") != MINIMAL:
            raise Refusal("STARTUP_REVIEW_REQUIRED", state)
        return resume_check(name, broker), state
    desired = {"Available"} if action == "start" else STOPPED
    if state in desired:
        return "ALREADY_IN_STATE", state
    if action == "start":
        if state in STOPPED:
            # Do not wake an unreviewed legacy devcontainer automatically.
            if info.get("devcontainer_path") != MINIMAL:
                raise Refusal("STARTUP_REVIEW_REQUIRED", state)
        elif state not in STARTING:
            raise Refusal("TRANSITION_PENDING", state)
    elif action == "stop":
        if state == "Available":
            if not idle_check(name):
                raise Refusal("STOP_IDLE_NOT_CONFIRMED", state)
            state = state_of(read())
            if state != "Available":
                raise Refusal("TRANSITION_PENDING", state)
        elif state != "ShuttingDown":
            raise Refusal("TRANSITION_PENDING", state)
    else:
        raise Refusal("INVALID_REQUEST")

    # At most one write, even if HTTP response is lost. Reconcile through reads.
    if (action == "start" and state in STOPPED) or (action == "stop" and state == "Available"):
        try:
            api(path + "/" + action, "POST")
        except APIError as exc:
            if 400 <= exc.status < 500 and exc.status not in (408, 409, 429):
                if exc.status == 402:
                    raise Refusal("QUOTA_OR_BILLING_BLOCKED", state) from None
                if exc.status in (401, 403):
                    raise Refusal("HOST_AUTHORIZATION_REQUIRED", state) from None
                raise Refusal("LIFECYCLE_REJECTED", state) from None
    for _ in range(polls):
        try:
            state = state_of(read())
        except APIError:
            pass
        else:
            if state in desired:
                return "CONFIRMED", state
        sleep(5)
    raise Refusal("OUTCOME_PENDING", state)


def main():
    code, state = "UNCONFIRMED", "Unknown"
    ok = False
    try:
        with open(os.environ["GITHUB_EVENT_PATH"], encoding="utf-8") as handle:
            event = json.load(handle)
        action, selector = parse_event(event, os.environ.get("AARIS_BROKER", ""))
        token = os.environ.get("GH_TOKEN", "").strip()
        if not token:
            raise Refusal("HOST_CREDENTIAL_NOT_PUBLISHED")
        code, state = control(GitHub(token), action, selector, broker=os.environ.get("AARIS_BROKER", ""))
        ok = True
    except Refusal as exc:
        code, state = exc.code, exc.state
    except APIError as exc:
        code = "HOST_AUTHORIZATION_REQUIRED" if exc.status in (401, 403) else "GITHUB_READ_UNCONFIRMED"
    except Exception:
        # Do not print provider output, exceptions, environment or token.
        code = "UNCONFIRMED"
    result = "AARIS_POWER_" + code
    print(result + " state=" + state, flush=True)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        output.write("result=" + result + "\nstate=" + state + "\n")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
