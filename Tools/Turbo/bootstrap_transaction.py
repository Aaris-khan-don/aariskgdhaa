#!/usr/bin/env python3
"""Owner-only GitHub OIDC bootstrap; candidate credentials never replace the live secret.

Every public line is a fixed marker, validated identity or integer. Raw provider
responses and all credentials stay in private runner files. The workflow is the
sole OIDC trust entry point and remains pinned to canonical main.
"""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import shlex
import subprocess
import sys
import time
import urllib.error
import urllib.request

CANONICAL = "sundamunda299-rok/Unity-Game-Aris"
REPOSITORY_ID = "1476186335"
OWNER = "sundamunda299-rok"
ACTOR_ID = "362433507"
REPO_NAME = CANONICAL.rsplit("/", 1)[1]
BROKER_RE = re.compile(r"https://aaris-turbo-unity-game-aris\.[a-z0-9-]+\.workers\.dev\Z")
MACHINE_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{2,119}\Z")
LOGIN_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9-]{0,38}\Z")
SOURCE_RE = re.compile(r"[0-9a-f]{40}\Z")
DEVCONTAINER = ".devcontainer/minimal-ubuntu/devcontainer.json"
STARTUP_FILES = (DEVCONTAINER, "Tools/Turbo/ensure_agent.sh")
STARTUP_HISTORY_LIMIT = 64
STARTUP_WORKSPACE = "/workspaces/" + REPO_NAME
STARTUP_FILE_LIMIT = 1024 * 1024
STARTUP_REVIEW_REASONS = frozenset({
    "MISSING_SELECTION_PROVENANCE", "SELECTION_IDENTITY_INVALID", "HOST_IDENTITY_CHANGED",
    "DEVCONTAINER_UNREVIEWED", "GIT_STATE_UNCONFIRMED", "LOCAL_CHANGES_PRESENT",
    "GIT_REF_UNREVIEWED", "STARTUP_SOURCE_UNCONFIRMED", "STARTUP_CONTENT_CHANGED",
    "STARTUP_HISTORY_UNCONFIRMED", "PROVIDER_METADATA_CHANGED",
    "LOCAL_CHECKOUT_UNCONFIRMED", "LOCAL_STARTUP_CONTENT_CHANGED",
})
TRANSIENT_HTTP = {408, 429, 500, 502, 503, 504}


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Failure(Exception):
    def __init__(self, code, http=0):
        self.code, self.http = code, http
        super().__init__(code)


def mark(code, value=None):
    print(code + ("=" + str(value) if value is not None else ""), flush=True)


def run(argv, *, payload=None, check=True, timeout=90):
    try:
        result = subprocess.run(argv, input=payload, text=True,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout)
    except (OSError, subprocess.TimeoutExpired):
        if check:
            raise Failure("TURBO_PROVIDER_OUTCOME_UNCONFIRMED") from None
        return subprocess.CompletedProcess(argv, 75, "", "")
    if result.returncode and check:
        match = re.search(r"HTTP (\d{3})|\b(401|403|404|409|422|429)\b", result.stderr)
        http = int(next(x for x in match.groups() if x)) if match else 0
        raise Failure("TURBO_PROVIDER_COMMAND_FAILED", http)
    return result


def api(path, method="GET", body=None, check=True):
    argv = ["gh", "api", "--method", method, path]
    if body is not None:
        argv += ["--input", "-"]
    # GET retries are safe. A write is sent once: a lost/5xx response is an
    # unknown outcome, whereas 4xx denial is a concrete failure, never None.
    while True:
        result = run(argv, payload=json.dumps(body) if body is not None else None, check=False)
        if result.returncode:
            match = re.search(r"(?:HTTP[/0-9.]*\s+|\bHTTP\s+)(\d{3})\b", result.stderr)
            http = int(match.group(1)) if match else 0
            if http and http not in TRANSIENT_HTTP:
                raise Failure("TURBO_PROVIDER_REQUEST_REJECTED", http)
            if method != "GET":
                if http == 429:
                    raise Failure("TURBO_PROVIDER_RATE_LIMITED", http)
                if not check:
                    return None
                raise Failure("TURBO_PROVIDER_WRITE_OUTCOME_UNCONFIRMED", http)
            mark("TURBO_WAITING_FOR_PROVIDER_READ")
            time.sleep(10)
            continue
        try:
            data = json.loads(result.stdout or "null")
            if not isinstance(data, dict):
                raise ValueError("object_required")
            return data
        except ValueError:
            if method != "GET" and not check:
                return None
            raise Failure("TURBO_PROVIDER_RESPONSE_UNCONFIRMED") from None


def request(url, *, bearer=None, data=None, attempts=3):
    headers = {"User-Agent": "Mozilla/5.0 Aaris-Setup", "Accept": "application/json"}
    if bearer:
        headers["Authorization"] = "Bearer " + bearer
    if data is not None:
        headers["Content-Type"] = "application/json"
    for attempt in range(attempts):
        try:
            req = urllib.request.Request(url, data=None if data is None else json.dumps(data).encode(), headers=headers)
            with urllib.request.build_opener(NoRedirect()).open(req, timeout=90) as response:
                raw = response.read(1024 * 1024 + 1)
                if len(raw) > 1024 * 1024:
                    raise ValueError("response_too_large")
                result = json.loads(raw)
                if not isinstance(result, dict):
                    raise ValueError("object_required")
                return result
        except urllib.error.HTTPError as exc:
            if exc.code not in (408, 429, 500, 502, 503, 504) or attempt + 1 == attempts:
                raise Failure("TURBO_HTTP_REQUEST_FAILED", exc.code) from None
        except (OSError, ValueError):
            if attempt + 1 == attempts:
                raise Failure("TURBO_NETWORK_OR_RESPONSE_UNCONFIRMED") from None
        time.sleep(2 ** (attempt + 1))


def validate_source(env):
    """Defense in depth; the workflow also validates before checkout/execution."""
    source = env.get("AARIS_SOURCE_SHA", "")
    if not SOURCE_RE.fullmatch(source):
        raise Failure("TURBO_CANONICAL_SOURCE_REQUIRED")
    head = run(["git", "rev-parse", "HEAD"]).stdout.strip()
    if head != source:
        raise Failure("TURBO_CHECKOUT_SOURCE_MISMATCH")
    main = api("repos/" + CANONICAL + "/git/ref/heads/main").get("object", {}).get("sha", "")
    if not SOURCE_RE.fullmatch(main):
        raise Failure("TURBO_CANONICAL_MAIN_UNCONFIRMED")
    comparison = api("repos/" + CANONICAL + "/compare/" + source + "..." + main)
    if comparison.get("status") not in ("ahead", "identical") or comparison.get("merge_base_commit", {}).get("sha") != source:
        raise Failure("TURBO_SOURCE_NOT_CANONICAL_MAIN_HISTORY")
    return source


def verify_minimal_devcontainer(source):
    result = api("repos/" + CANONICAL + "/contents/" + DEVCONTAINER + "?ref=" + source)
    try:
        content = base64.b64decode(result["content"], validate=False)
        local = (Path(__file__).resolve().parents[2] / DEVCONTAINER).read_bytes()
        config = json.loads(content)
    except (KeyError, ValueError, TypeError, OSError):
        raise Failure("TURBO_MINIMAL_DEVCONTAINER_UNCONFIRMED") from None
    hooks = {"initializeCommand", "onCreateCommand", "updateContentCommand", "postCreateCommand", "postAttachCommand"}
    if (content != local or config.get("containerEnv", {}).get("GIT_LFS_SKIP_SMUDGE") != "1"
            or any(config.get(key) for key in hooks)
            or config.get("postStartCommand") != "bash Tools/Turbo/ensure_agent.sh"):
        raise Failure("TURBO_UNITY_FIRST_DEVCONTAINER_REQUIRED")


def identities(env):
    if (env.get("GITHUB_REPOSITORY") != CANONICAL or env.get("GITHUB_ACTOR") != OWNER
            or str(env.get("GITHUB_REPOSITORY_ID")) != REPOSITORY_ID
            or str(env.get("GITHUB_ACTOR_ID")) != ACTOR_ID
            or env.get("GITHUB_EVENT_NAME") != "workflow_dispatch"):
        raise Failure("TURBO_CANONICAL_OWNER_REQUIRED")
    txn = env.get("INPUT_TRANSACTION_ID", "")
    modern = bool(txn)
    if not txn:
        txn = hashlib.sha256((env.get("GITHUB_RUN_ID", "") + ":" + env.get("GITHUB_RUN_ATTEMPT", "1")).encode()).hexdigest()[:32]
    if not re.fullmatch(r"[0-9a-f]{32}", txn):
        raise Failure("TURBO_INVALID_TRANSACTION")
    candidate = env.get("INPUT_CREDENTIAL_SECRET", "")
    if modern:
        if candidate != "AARIS_STAGE_" + txn.upper():
            raise Failure("TURBO_INVALID_CANDIDATE_SECRET_NAME")
        try:
            credentials = json.loads(env.get("AARIS_CANDIDATE_CREDENTIAL", ""))
        except ValueError:
            raise Failure("TURBO_CANDIDATE_CREDENTIAL_MISSING") from None
        if not isinstance(credentials, dict):
            raise Failure("TURBO_CANDIDATE_CREDENTIAL_INVALID")
        host_token = credentials.get("hosting_token", "")
        agent_token = credentials.get("agent_token", "")
        if (not isinstance(host_token, str) or not re.fullmatch(r"[A-Za-z0-9_]{20,255}", host_token)
                or not isinstance(agent_token, str) or not re.fullmatch(r"[0-9a-f]{64}", agent_token)):
            raise Failure("TURBO_CANDIDATE_CREDENTIAL_INVALID")
        # GitHub command is protocol masking, not a public credential disclosure.
        print("::add-mask::" + host_token, flush=True)
        print("::add-mask::" + agent_token, flush=True)
        os.environ["GH_TOKEN"] = host_token
    else:
        agent_token = secrets.token_hex(32)
        print("::add-mask::" + agent_token, flush=True)
    broker = env.get("INPUT_BROKER", "") or env.get("AARIS_BROKER", "")
    if not BROKER_RE.fullmatch(broker):
        raise Failure("TURBO_INVALID_BROKER")
    expected = env.get("EXPECTED_HOST_LOGIN", "")
    if modern and not LOGIN_RE.fullmatch(expected):
        raise Failure("TURBO_EXPECTED_HOST_REQUIRED")
    if not os.environ.get("GH_TOKEN"):
        raise Failure("TURBO_HOST_CREDENTIAL_MISSING")
    return txn, modern, agent_token, broker, expected


def verified_machine(info):
    machine = info.get("name", "")
    repository = (info.get("repository") or {}).get("full_name", "")
    if not isinstance(machine, str) or not MACHINE_RE.fullmatch(machine):
        raise Failure("TURBO_INVALID_MACHINE_RESPONSE")
    if repository != CANONICAL:
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9-]{0,38}/" + re.escape(REPO_NAME), repository):
            raise Failure("TURBO_MACHINE_REPOSITORY_REJECTED")
        details = api("repos/" + repository)
        if not details.get("fork") or CANONICAL not in {
                (details.get("parent") or {}).get("full_name"),
                (details.get("source") or {}).get("full_name")}:
            raise Failure("TURBO_MACHINE_NOT_CANONICAL_FORK")
    return machine


def choose_machine(txn, expected, requested, source, progress=None):
    progress = progress if progress is not None else {}
    user = api("user").get("login", "")
    if not LOGIN_RE.fullmatch(user) or (expected and user != expected):
        raise Failure("TURBO_CODESPACE_ACCOUNT_MISMATCH")
    mark("TURBO_AUTHORIZED_CODESPACE_ACCOUNT", user)
    if requested and requested not in {"auto", "new"}:
        if not MACHINE_RE.fullmatch(requested):
            raise Failure("TURBO_INVALID_MACHINE")
        selected = api("user/codespaces/" + requested)
        owner = selected.get("owner") or {}
        if (selected.get("name") != requested or not isinstance(owner, dict)
                or str(owner.get("login", "")).lower() != user.lower()
                or not (selected.get("repository") or {}).get("full_name", "").endswith("/" + REPO_NAME)):
            raise Failure("TURBO_EXACT_MACHINE_NOT_FOUND")
        return verified_machine(selected)
    listing = api("user/codespaces?per_page=100").get("codespaces", [])
    if len(listing) == 100:
        raise Failure("TURBO_MACHINE_LIST_REQUIRES_EXACT_REVIEW")
    eligible = [m for m in listing if (m.get("repository") or {}).get("full_name", "").endswith("/" + REPO_NAME)]
    display = "aaris-setup-" + txn[:16]
    ours = [m for m in eligible if m.get("display_name") == display]
    if len(ours) == 1:
        return verified_machine(ours[0])
    if len(ours) > 1:
        raise Failure("TURBO_DUPLICATE_CREATION_REQUIRES_REVIEW")
    if len(eligible) == 1 and requested != "new":
        return verified_machine(eligible[0])
    if eligible and requested != "new":
        raise Failure("TURBO_EXACT_MACHINE_SELECTION_REQUIRED")
    # Codespace ownership follows this hosting token, independently of repo
    # ownership. No fork or stale fork startup hooks are required.
    verify_minimal_devcontainer(source)
    machines = api("repos/" + CANONICAL + "/codespaces/machines?ref=" + source).get("machines", [])
    if not any(m.get("name") == "standardLinux32gb" for m in machines):
        raise Failure("TURBO_REQUIRED_MACHINE_TYPE_UNAVAILABLE")
    mark("TURBO_CREATE_REQUESTED_ONCE")
    progress["create_outcome"] = "REQUESTED"
    try:
        created = api("repos/" + CANONICAL + "/codespaces", "POST", {
            "ref": source, "machine": "standardLinux32gb",
            "devcontainer_path": DEVCONTAINER,
            "display_name": display, "idle_timeout_minutes": 240,
        }, check=False)
    except Failure as exc:
        progress["create_outcome"] = "REJECTED" if 400 <= exc.http < 500 and exc.http != 408 else "UNKNOWN"
        raise
    if created and MACHINE_RE.fullmatch(created.get("name", "")):
        progress["create_outcome"] = "CONFIRMED"
        return created["name"]
    progress["create_outcome"] = "UNKNOWN"
    # Creation may have succeeded despite a lost response. Never create twice.
    while True:
        mark("TURBO_CREATE_OUTCOME_PENDING")
        time.sleep(10)
        candidates = api("user/codespaces?per_page=100").get("codespaces", [])
        ours = [m for m in candidates if m.get("display_name") == display and (m.get("repository") or {}).get("full_name") == CANONICAL]
        if len(ours) == 1:
            progress["create_outcome"] = "CONFIRMED"
            return verified_machine(ours[0])
        if len(ours) > 1:
            raise Failure("TURBO_DUPLICATE_CREATION_REQUIRES_REVIEW")


def startup_refusal(reason):
    if reason not in STARTUP_REVIEW_REASONS:
        raise ValueError("unknown_startup_reason")
    mark("TURBO_STARTUP_REVIEW_REASON", reason)
    raise Failure("TURBO_EXISTING_STARTUP_REVIEW_REQUIRED")


def candidate_selected_host(env):
    # identities() already validated/masked this private staged document. An
    # absent old-format field retains the narrow legacy startup rule below.
    try:
        candidate = json.loads(env.get("AARIS_CANDIDATE_CREDENTIAL", "{}"))
    except (ValueError, TypeError):
        startup_refusal("SELECTION_IDENTITY_INVALID")
    if not isinstance(candidate, dict):
        startup_refusal("SELECTION_IDENTITY_INVALID")
    return candidate.get("selected_host")


def startup_fingerprint(info):
    git, owner, repository = (info.get("git_status") or {}, info.get("owner") or {},
                              info.get("repository") or {})
    if not all(isinstance(value, dict) for value in (git, owner, repository)):
        startup_refusal("PROVIDER_METADATA_CHANGED")
    return {"machine": {key: info.get(key) for key in (
                "name", "id", "display_name", "devcontainer_path")},
            "owner": {key: owner.get(key) for key in ("login", "id")},
            "repository": {key: repository.get(key) for key in ("full_name", "id")},
            "git": {key: git.get(key) for key in (
                "ref", "ahead", "behind", "has_uncommitted_changes", "has_unpushed_changes")}}


def validate_selected_host(receipt, machine, expected_host):
    if (not isinstance(receipt, dict) or type(receipt.get("version")) is not int
            or receipt["version"] != 1 or receipt.get("created_codespace") is not True
            or not isinstance(receipt.get("selection_id"), str)
            or not re.fullmatch(r"[0-9a-f]{32}", receipt["selection_id"])
            or receipt.get("machine") != machine
            or type(receipt.get("machine_id")) is not int or receipt["machine_id"] < 1
            or receipt.get("repository") != CANONICAL
            or type(receipt.get("hosting_user_id")) is not int or receipt["hosting_user_id"] < 1
            or not isinstance(receipt.get("hosting_login"), str)
            or not LOGIN_RE.fullmatch(receipt["hosting_login"])
            or not isinstance(receipt.get("source_sha"), str)
            or not SOURCE_RE.fullmatch(receipt["source_sha"])
            or receipt.get("create_display_name") != "aaris-setup-" + receipt["selection_id"][:16]
            or (expected_host and receipt["hosting_login"].lower() != expected_host.lower())):
        startup_refusal("SELECTION_IDENTITY_INVALID")


def startup_target_identity(info):
    owner, repository = info.get("owner") or {}, info.get("repository") or {}
    if (not isinstance(owner, dict) or not isinstance(repository, dict)
            or type(info.get("id")) is not int or info["id"] < 1
            or not isinstance(info.get("name"), str) or not MACHINE_RE.fullmatch(info["name"])
            or type(owner.get("id")) is not int or owner["id"] < 1
            or not isinstance(owner.get("login"), str) or not LOGIN_RE.fullmatch(owner["login"])
            or type(repository.get("id")) is not int or repository["id"] != int(REPOSITORY_ID)
            or repository.get("full_name") != CANONICAL):
        startup_refusal("HOST_IDENTITY_CHANGED")
    return (info["name"], info["id"], owner["login"].lower(), owner["id"],
            repository["full_name"], repository["id"])


def verify_selected_host_identity(info, receipt):
    if startup_target_identity(info) != (receipt["machine"], receipt["machine_id"],
            receipt["hosting_login"].lower(), receipt["hosting_user_id"], CANONICAL, int(REPOSITORY_ID)):
        startup_refusal("HOST_IDENTITY_CHANGED")


def canonical_startup_main():
    result = api("repos/" + CANONICAL + "/git/ref/heads/main")
    obj = result.get("object") or {}
    main = obj.get("sha") if isinstance(obj, dict) else None
    if (not isinstance(main, str) or not SOURCE_RE.fullmatch(main)
            or result.get("ref") != "refs/heads/main" or obj.get("type") != "commit"):
        startup_refusal("STARTUP_SOURCE_UNCONFIRMED")
    return main


def canonical_ancestor(ancestor, descendant):
    if ancestor == descendant:
        return {"total_commits": 0, "commits": []}
    result = api("repos/" + CANONICAL + "/compare/" + ancestor + "..." + descendant
                 + "?per_page=" + str(STARTUP_HISTORY_LIMIT + 1) + "&page=1")
    merge_base = result.get("merge_base_commit")
    if (result.get("status") not in ("ahead", "identical") or not isinstance(merge_base, dict)
            or merge_base.get("sha") != ancestor):
        startup_refusal("STARTUP_HISTORY_UNCONFIRMED")
    return result


def review_startup_files(source):
    root = Path(__file__).resolve().parents[2]
    for path in STARTUP_FILES:
        result = api("repos/" + CANONICAL + "/contents/" + path + "?ref=" + source)
        try:
            local = (root / path).read_bytes()
            raw = base64.b64decode(result["content"], validate=False)
        except (KeyError, OSError, ValueError, TypeError):
            startup_refusal("STARTUP_SOURCE_UNCONFIRMED")
        expected_blob = hashlib.sha1(b"blob " + str(len(local)).encode("ascii") + b"\0" + local).hexdigest()
        if (result.get("type") != "file" or result.get("path") != path
                or result.get("encoding") != "base64" or result.get("sha") != expected_blob
                or raw != local):
            startup_refusal("STARTUP_CONTENT_CHANGED")
        if path == DEVCONTAINER:
            try:
                config = json.loads(raw)
            except (ValueError, TypeError):
                startup_refusal("STARTUP_CONTENT_CHANGED")
            hooks = ("initializeCommand", "onCreateCommand", "updateContentCommand",
                     "postCreateCommand", "postAttachCommand")
            if (config.get("containerEnv", {}).get("GIT_LFS_SKIP_SMUDGE") != "1"
                    or any(config.get(key) for key in hooks)
                    or config.get("postStartCommand") != "bash Tools/Turbo/ensure_agent.sh"):
                startup_refusal("STARTUP_CONTENT_CHANGED")


def review_stopped_startup(info, machine, txn, source, selected_host=None, expected_host=""):
    """Review provider metadata and canonical history, not on-disk file hashes.

    The selected host was explicitly authorized for START. A branch name is
    not a checkout SHA: accept canonical main only while both startup files
    have remained unchanged throughout its possible post-creation history.
    Definite clean/ahead/behind metadata bounds that history. Literal HEAD
    remains unresolved: the owner's lifecycle authorization covers the exact
    originally created minimal host, followed by mandatory on-disk verification
    before any new grant. That later proof cannot attest what START already ran.
    Missing metadata, dirty source and full/custom hooks still require review.
    """
    if info.get("devcontainer_path") != DEVCONTAINER:
        startup_refusal("DEVCONTAINER_UNREVIEWED")
    git = info.get("git_status") or {}
    if not isinstance(git, dict) or any(type(git.get(key)) is not bool for key in (
            "has_uncommitted_changes", "has_unpushed_changes")):
        startup_refusal("GIT_STATE_UNCONFIRMED")
    if git["has_uncommitted_changes"] or git["has_unpushed_changes"]:
        startup_refusal("LOCAL_CHANGES_PRESENT")
    if selected_host is None:
        # Preserve the old operation-owned, exact-source creation path. New
        # transactions for an older selection must supply its original receipt.
        if (info.get("display_name") != "aaris-setup-" + txn[:16]
                or git.get("ref") != source):
            startup_refusal("MISSING_SELECTION_PROVENANCE")
        creation = source
    else:
        receipt = selected_host
        validate_selected_host(receipt, machine, expected_host)
        verify_selected_host_identity(info, receipt)
        creation = receipt["source_sha"]
        if (info.get("id") != receipt["machine_id"]
                or info.get("display_name") != receipt["create_display_name"]):
            startup_refusal("HOST_IDENTITY_CHANGED")
    user = api("user")
    owner, repository = info.get("owner") or {}, info.get("repository") or {}
    if (not isinstance(owner, dict) or not isinstance(repository, dict)
            or type(user.get("id")) is not int or user["id"] < 1
            or not isinstance(user.get("login"), str) or not LOGIN_RE.fullmatch(user["login"])
            or (expected_host and user["login"].lower() != expected_host.lower())
            or info.get("name") != machine or type(info.get("id")) is not int or info["id"] < 1
            or type(owner.get("id")) is not int or owner["id"] != user["id"]
            or str(owner.get("login", "")).lower() != user["login"].lower()
            or type(repository.get("id")) is not int or repository["id"] != int(REPOSITORY_ID)
            or repository.get("full_name") != CANONICAL
            or (selected_host is not None and (user["id"] != selected_host["hosting_user_id"]
                or user["login"].lower() != selected_host["hosting_login"].lower()))):
        startup_refusal("HOST_IDENTITY_CHANGED")
    ref = git.get("ref")
    if not isinstance(ref, str) or not (SOURCE_RE.fullmatch(ref) or ref in ("main", "refs/heads/main", "HEAD")):
        startup_refusal("GIT_REF_UNREVIEWED")
    if ref == "HEAD":
        if selected_host is None:
            startup_refusal("MISSING_SELECTION_PROVENANCE")
        if (type(git.get("ahead")) is not int or type(git.get("behind")) is not int
                or git["ahead"] < 0 or git["behind"] < 0):
            startup_refusal("GIT_STATE_UNCONFIRMED")
        if git["ahead"] != 0:
            startup_refusal("LOCAL_CHANGES_PRESENT")
        if git["behind"] != 0:
            startup_refusal("GIT_STATE_UNCONFIRMED")
        main = canonical_startup_main()
        canonical_ancestor(creation, main)
        review_startup_files(creation)
        # Do not resolve the provider's opaque HEAD against the remote default
        # branch or infer a current disk revision from this creation receipt.
        return main
    main = canonical_startup_main()
    interval = canonical_ancestor(creation, main)
    review_startup_files(creation)
    if SOURCE_RE.fullmatch(ref):
        canonical_ancestor(ref, main)
        if ref != creation:
            review_startup_files(ref)
        return main
    if (type(git.get("ahead")) is not int or type(git.get("behind")) is not int
            or git["ahead"] < 0 or git["behind"] < 0):
        startup_refusal("GIT_STATE_UNCONFIRMED")
    if git["ahead"] != 0:
        startup_refusal("LOCAL_CHANGES_PRESENT")
    distance = interval.get("total_commits")
    if type(distance) is not int or distance < 0 or git["behind"] > distance:
        startup_refusal("STARTUP_HISTORY_UNCONFIRMED")
    commits = interval.get("commits")
    if (distance > STARTUP_HISTORY_LIMIT or not isinstance(commits, list) or len(commits) != distance
            or any(not isinstance(item, dict) or not isinstance(item.get("sha"), str)
                   or not SOURCE_RE.fullmatch(item["sha"]) for item in commits)):
        startup_refusal("STARTUP_HISTORY_UNCONFIRMED")
    revisions = [item["sha"] for item in commits]
    if (len(set(revisions)) != distance or (distance and main not in revisions)
            or creation in revisions or (not distance and creation != main)):
        startup_refusal("STARTUP_HISTORY_UNCONFIRMED")
    # Compare supplies the complete bounded commit interval, including merged
    # side histories. Path-filtered history can simplify away an unsafe merge
    # parent; equal endpoints (or the latest touching commit) are insufficient.
    for revision in revisions:
        review_startup_files(revision)
    return main


def read_startup_checkout(machine):
    """Return a bounded local proof, or None while read-only SSH is not ready."""
    if not isinstance(machine, str) or not MACHINE_RE.fullmatch(machine):
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    try:
        probe = (Path(__file__).resolve().parent / "startup_probe.py").read_text()
    except (OSError, ValueError):
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    if not 0 < len(probe) <= 65536:
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    result = run(["gh", "codespace", "ssh", "-c", machine, "--", "/usr/bin/python3 -I -"],
                 payload=probe, check=False, timeout=45)
    if len(result.stdout) > 16384:
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    try:
        def unique_keys(pairs):
            item = {}
            for key, value in pairs:
                if key in item:
                    raise ValueError("duplicate_key")
                item[key] = value
            return item
        proof = json.loads(result.stdout, object_pairs_hook=unique_keys)
    except (ValueError, TypeError):
        if result.returncode:
            return None
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    if result.returncode:
        if (isinstance(proof, dict) and set(proof) == {"version", "error"}
                and type(proof.get("version")) is int and proof["version"] == 1
                and isinstance(proof.get("error"), str)
                and proof.get("error") in {"LOCAL_CHECKOUT_UNCONFIRMED", "LOCAL_STARTUP_CONTENT_CHANGED"}):
            startup_refusal(proof["error"])
        return None
    if (not isinstance(proof, dict) or set(proof) != {"version", "root", "head", "files"}
            or type(proof.get("version")) is not int or proof["version"] != 1
            or proof.get("root") != STARTUP_WORKSPACE
            or not isinstance(proof.get("head"), str) or not SOURCE_RE.fullmatch(proof["head"])
            or not isinstance(proof.get("files"), dict) or set(proof["files"]) != set(STARTUP_FILES)):
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    for value in proof["files"].values():
        if (not isinstance(value, dict) or set(value) != {"sha256", "size"}
                or not isinstance(value.get("sha256"), str)
                or not re.fullmatch(r"[0-9a-f]{64}", value["sha256"])
                or type(value.get("size")) is not int or not 0 < value["size"] <= STARTUP_FILE_LIMIT):
            startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    return proof


def verify_running_startup(info, machine, selected_host):
    """Observe actual local HEAD and startup files before granting a session.

    Run for every selected-host Available observation, including retries after
    a failed proof. Unrelated working-tree edits do not prevent reconnection.
    """
    validate_selected_host(selected_host, machine, "")
    proof = None
    for attempt in range(3):
        if attempt:
            info = api("user/codespaces/" + machine)
        verify_selected_host_identity(info, selected_host)
        if info.get("state") != "Available":
            startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
        if info.get("devcontainer_path") != DEVCONTAINER:
            startup_refusal("DEVCONTAINER_UNREVIEWED")
        proof = read_startup_checkout(machine)
        if proof is not None:
            break
        if attempt < 2:
            mark("TURBO_WAITING_FOR_STARTUP_CHECK")
            time.sleep(3)
    if proof is None:
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    main = canonical_startup_main()
    canonical_ancestor(proof["head"], main)
    review_startup_files(proof["head"])
    root = Path(__file__).resolve().parents[2]
    for path in STARTUP_FILES:
        try:
            content = (root / path).read_bytes()
        except OSError:
            startup_refusal("STARTUP_SOURCE_UNCONFIRMED")
        if proof["files"][path] != {"sha256": hashlib.sha256(content).hexdigest(), "size": len(content)}:
            startup_refusal("LOCAL_STARTUP_CONTENT_CHANGED")
    latest = api("user/codespaces/" + machine)
    verify_selected_host_identity(latest, selected_host)
    if latest.get("state") != "Available":
        startup_refusal("LOCAL_CHECKOUT_UNCONFIRMED")
    if latest.get("devcontainer_path") != DEVCONTAINER:
        startup_refusal("DEVCONTAINER_UNREVIEWED")
    mark("TURBO_LOCAL_STARTUP_VERIFIED")


def wait_available(machine, txn, source, progress=None, *, selected_host=None, expected_host=""):
    progress = progress if progress is not None else {}
    start_requested = False
    frozen_identity = None
    if selected_host is not None:
        validate_selected_host(selected_host, machine, expected_host)
    while True:
        info = api("user/codespaces/" + machine)
        if selected_host is not None:
            verify_selected_host_identity(info, selected_host)
        if frozen_identity is not None and startup_target_identity(info) != frozen_identity:
            startup_refusal("HOST_IDENTITY_CHANGED")
        state = info.get("state")
        if state == "Available":
            if start_requested:
                progress["start_outcome"] = "CONFIRMED"
            if selected_host is not None:
                verify_running_startup(info, machine, selected_host)
            mark("TURBO_CODESPACE_AVAILABLE")
            return
        if state in ("Shutdown", "Stopped") and not start_requested:
            reviewed_main = review_stopped_startup(info, machine, txn, source, selected_host, expected_host)
            if canonical_startup_main() != reviewed_main:
                startup_refusal("PROVIDER_METADATA_CHANGED")
            latest = api("user/codespaces/" + machine)
            if startup_fingerprint(latest) != startup_fingerprint(info):
                startup_refusal("PROVIDER_METADATA_CHANGED")
            if latest.get("state") == "Available":
                if selected_host is not None:
                    verify_running_startup(latest, machine, selected_host)
                mark("TURBO_CODESPACE_AVAILABLE")
                return
            if latest.get("state") not in ("Shutdown", "Stopped"):
                if latest.get("state") not in ("ShuttingDown", "Starting", "Queued", "Provisioning", "Rebuilding", "Updating", "Awaiting"):
                    raise Failure("TURBO_CODESPACE_UNSAFE_OR_FAILED_STATE")
                mark("TURBO_WAITING_FOR_CODESPACE")
                time.sleep(10)
                continue
            frozen_identity = startup_target_identity(latest)
            start_requested = True
            progress["start_outcome"] = "REQUESTED"
            mark("TURBO_CODESPACE_START_REQUESTED")
            try:
                started = api("user/codespaces/" + machine + "/start", "POST", check=False)
            except Failure as exc:
                progress["start_outcome"] = "REJECTED" if 400 <= exc.http < 500 and exc.http != 408 else "UNKNOWN"
                raise
            progress["start_outcome"] = "CONFIRMED" if started else "UNKNOWN"
        elif state not in ("Shutdown", "Stopped", "ShuttingDown", "Starting", "Queued", "Provisioning", "Rebuilding", "Updating", "Awaiting"):
            raise Failure("TURBO_CODESPACE_UNSAFE_OR_FAILED_STATE")
        mark("TURBO_WAITING_FOR_CODESPACE")
        time.sleep(10)


def oidc():
    url = os.environ["ACTIONS_ID_TOKEN_REQUEST_URL"] + "&audience=aaris-turbo-bootstrap-v1"
    token = request(url, bearer=os.environ["ACTIONS_ID_TOKEN_REQUEST_TOKEN"])["value"]
    try:
        payload = token.split(".")[1]
        claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
    except (KeyError, ValueError, IndexError):
        raise Failure("TURBO_OIDC_INVALID") from None
    required = {"iss": "https://token.actions.githubusercontent.com", "aud": "aaris-turbo-bootstrap-v1",
                "repository": CANONICAL, "repository_id": REPOSITORY_ID, "actor_id": ACTOR_ID,
                "ref": "refs/heads/main", "workflow_ref": CANONICAL + "/.github/workflows/aaris-turbo-bootstrap.yml@refs/heads/main"}
    if any(str(claims.get(k)) != v for k, v in required.items()):
        raise Failure("TURBO_OIDC_CLAIMS_REJECTED")
    if claims.get("event_name") != "workflow_dispatch" or not time.time() < claims.get("exp", 0) <= time.time() + 1800:
        raise Failure("TURBO_OIDC_SCOPE_OR_EXPIRY_REJECTED")
    return token


def pre_agent_failure_receipt(txn, source, hosting, progress, failure):
    """Emit only before the first broker grant request; never infer from silence.

    The phone accepts this only from the exact completed owner-dispatched
    canonical workflow. Unknown create/start writes cannot authorize a retry.
    """
    outcomes = {"NOT_REQUESTED", "REJECTED", "CONFIRMED", "REQUESTED", "UNKNOWN"}
    create = progress.get("create_outcome", "NOT_REQUESTED")
    start = progress.get("start_outcome", "NOT_REQUESTED")
    if create not in outcomes or start not in outcomes:
        raise ValueError("invalid_progress")
    machine = progress.get("machine")
    if machine is not None and not MACHINE_RE.fullmatch(machine):
        raise ValueError("invalid_machine")
    receipt = {"version": 1, "canonical": CANONICAL, "repository_id": int(REPOSITORY_ID),
               "actor_id": int(ACTOR_ID), "transaction_id": txn, "source_sha": source,
               "hosting_login": hosting, "machine": machine, "agent_prepare_sent": False,
               "create_outcome": create, "start_outcome": start,
               "retry_safe": create not in {"REQUESTED", "UNKNOWN"} and start not in {"REQUESTED", "UNKNOWN"},
               "error": failure.code, "http_status": failure.http}
    encoded = base64.urlsafe_b64encode(json.dumps(receipt, separators=(",", ":")).encode()).decode().rstrip("=")
    mark("TURBO_PRE_AGENT_FAILURE", encoded)
    return receipt


def remote_invocation(txn, operation):
    if not re.fullmatch(r"[0-9a-f]{32}", txn) or operation not in {"status", "resume"}:
        raise Failure("TURBO_REMOTE_INVOCATION_INVALID")
    code = ("import json,os,pwd,runpy,sys\nfrom pathlib import Path\n"
            "p=Path(pwd.getpwuid(os.geteuid()).pw_dir)/'.local/share/aaris-turbo/transaction_install.py'\n"
            "sys.argv=[str(p),'--" + operation + "','" + txn + "']" +
            ("+['--wait','0']" if operation == "resume" else "") + "\n"
            "if p.is_file():\n runpy.run_path(str(p),run_name='__main__')\nelse:\n"
            " print(json.dumps({'transaction_id':'" + txn + "','state':'NOT_FOUND'}))\n")
    return "python3 -c " + shlex.quote(code)


def install_and_observe(machine, txn, generation, payload, modern):
    """Replay only immutable local staging, never Codespace creation.

    SSH output is untrusted status transport: successful exit, exact transaction,
    machine and generation must agree before a fixed success marker is emitted.
    """
    ssh = ["gh", "codespace", "ssh", "-c", machine, "--"]
    installed = run(ssh + ["bash -s"], payload=payload, check=False, timeout=240)
    status_cmd = remote_invocation(txn,"status")
    target = "PREPARED" if modern else "READY"
    failures = {"FAILED", "ABORTED", "ROLLED_BACK", "ROLLBACK_FAILED", "RECONCILE_REQUIRED"}
    while True:
        checked = run(ssh + [status_cmd], check=False, timeout=45)
        result = None
        if checked.returncode == 0:
            try:
                result = json.loads(checked.stdout.strip())
            except ValueError:
                raise Failure("TURBO_REMOTE_STATUS_INVALID") from None
            if not isinstance(result, dict) or result.get("transaction_id") != txn:
                raise Failure("TURBO_REMOTE_TRANSACTION_MISMATCH")
            state = result.get("state", "")
            if state == "NOT_FOUND":
                if installed.returncode not in (0, 75):
                    raise Failure("TURBO_INSTALL_FAILED_BEFORE_STAGING")
                # Confirmed absence is safe to retry: exact txn and every byte
                # are unchanged; stage() rejects mismatched immutable payloads.
                mark("TURBO_REPLAYING_IMMUTABLE_STAGE")
                installed = run(ssh + ["bash -s"], payload=payload, check=False, timeout=240)
            else:
                if (result.get("machine") != machine or type(result.get("generation")) is not int
                        or result.get("generation") != generation):
                    raise Failure("TURBO_REMOTE_GENERATION_MISMATCH")
                if state == target or (modern and state == "READY"):
                    mark("TURBO_TRANSACTION_" + state)
                    return 0
                if state in failures:
                    raise Failure("TURBO_TRANSACTION_" + state)
                if state not in {"STAGED", "WAITING_FOR_NETWORK", "DRAINING", "CUTOVER_REQUESTED", "VERIFYING_AGENT", "PREPARED", "ROLLING_BACK"}:
                    raise Failure("TURBO_REMOTE_STATE_UNRECOGNIZED")
                # Reconcile a detached supervisor crash without changing intent.
                run(ssh + [remote_invocation(txn,"resume")], check=False, timeout=45)
        mark("TURBO_TRANSACTION_PENDING")
        time.sleep(10)


def main():
    os.umask(0o077)
    txn, modern, token, broker, expected = identities(dict(os.environ))
    source = validate_source(dict(os.environ))
    mark("TURBO_TRANSACTION_ID", txn)
    progress = {"create_outcome": "NOT_REQUESTED", "start_outcome": "NOT_REQUESTED", "machine": None}
    try:
        health = request(broker + "/health")
        if health.get("service") != "aaris-turbo" or health.get("transaction_protocol") != 1:
            raise Failure("TURBO_BROKER_UPGRADE_REQUIRED_RUN_CCF")
        requested = os.environ.get("INPUT_MACHINE", "auto") or "auto"
        machine = choose_machine(txn, expected, requested, source, progress)
        if not MACHINE_RE.fullmatch(machine):
            raise Failure("TURBO_INVALID_MACHINE_RESPONSE")
        progress["machine"] = machine
        mark("TURBO_MACHINE", machine)
        wait_available(machine, txn, source, progress,
                       selected_host=candidate_selected_host(dict(os.environ)), expected_host=expected)
        authorization = oidc()
    except Failure as exc:
        pre_agent_failure_receipt(txn, source, expected, progress, exc)
        raise
    # The recovery receipt above must never cover this possibly accepted write.
    request_data = {"machine": machine, "mode": "prepare", "transaction_id": txn, "token": token}
    grant = request(broker + "/bootstrap", bearer=authorization, data=request_data)
    if grant.get("machine") != machine or grant.get("transaction_id") != txn or grant.get("endpoint") != broker + "/agent/" + machine:
        raise Failure("TURBO_CANDIDATE_GRANT_MISMATCH")
    if type(grant.get("generation")) is not int or grant["generation"] < 1:
        raise Failure("TURBO_CANDIDATE_GENERATION_INVALID")
    if type(grant.get("expires_at")) is not int or grant["expires_at"] <= time.time() + 60:
        raise Failure("TURBO_CANDIDATE_EXPIRY_INVALID")
    root = Path(__file__).resolve().parent
    values = {"AARIS_AGENT_TOKEN": token, "AARIS_ENDPOINT": grant["endpoint"],
              "AARIS_AGENT_EXPIRES_AT": str(grant["expires_at"]), "AARIS_TRANSACTION_ID": txn,
              "AARIS_AGENT_GENERATION": str(grant["generation"]),
              "AARIS_TRANSACTION_PREPARE_ONLY": "1" if modern else "0"}
    for name, filename in (("AGENT", "agent.py"), ("GUI", "gui_agent.py"), ("GUI_SETUP", "gui_setup.sh"), ("TRANSACTION_INSTALL", "transaction_install.py")):
        values["AARIS_" + name + "_BASE64"] = base64.b64encode((root / filename).read_bytes()).decode()
    payload = "\n".join("export " + k + "=" + shlex.quote(v) for k, v in values.items()) + "\n" + (root / "remote_install.sh").read_text()
    return install_and_observe(machine, txn, grant["generation"], payload, modern)


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Failure as exc:
        mark(exc.code)
        if exc.http:
            mark("TURBO_HTTP_STATUS", exc.http)
        raise SystemExit(1)
