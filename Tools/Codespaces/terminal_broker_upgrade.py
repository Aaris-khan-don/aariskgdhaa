#!/usr/bin/env python3
"""Upgrade the selected terminal broker with saved Cloudflare authorization.

This is deliberately separate from CF account selection: no login, subdomain
creation, credential installation, namespace migration or account switch exists
here. The existing Wrangler OAuth refresh remains in its original profile.
"""
import argparse
import base64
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
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request

REPOSITORY = "sundamunda299-rok/Unity-Game-Aris"
REPOSITORY_ID = 1476186335
OWNER_ID = 362433507
WORKER = "aaris-turbo-unity-game-aris"
HEX32 = re.compile(r"[0-9a-f]{32}\Z")
HEX40 = re.compile(r"[0-9a-f]{40}\Z")
BROKER = re.compile(r"https://aaris-turbo-unity-game-aris\.[a-z0-9-]+\.workers\.dev\Z")
RUNTIME_BINDING = "AARIS_TERMINAL_RUNTIME_SHA"
FILES = ("worker.mjs", "watch_page.mjs")
NAMESPACE_PAGE_SIZE = 1000
NAMESPACE_MAX_PAGES = 10
PRESERVED_SETTINGS = frozenset(("compatibility_date", "compatibility_flags", "usage_model",
    "placement", "tags", "tail_consumers", "logpush", "observability", "limits", "cache_options"))
KNOWN_SETTINGS = PRESERVED_SETTINGS | {"bindings", "annotations", "migration_tag"}


class UpgradeError(Exception):
    def __init__(self, code, http=0):
        self.code, self.http = code, http
        super().__init__(code)


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        raise UpgradeError("TERMINAL_BROKER_REDIRECT_REFUSED", code)


def private_dir(path):
    path = Path(path)
    if path.is_symlink():
        raise UpgradeError("TERMINAL_BROKER_UNSAFE_STATE")
    path.mkdir(parents=True, exist_ok=True, mode=0o700)
    info = path.stat()
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.geteuid() or info.st_mode & 0o077:
        raise UpgradeError("TERMINAL_BROKER_UNSAFE_STATE")
    return path


def read_private(path, *, optional=False):
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except FileNotFoundError:
        if optional:
            return None
        raise UpgradeError("TERMINAL_BROKER_SAVED_PROFILE_REQUIRED") from None
    except OSError:
        raise UpgradeError("TERMINAL_BROKER_UNSAFE_STATE") from None
    with os.fdopen(fd, "rb") as source:
        info = os.fstat(source.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid() or info.st_mode & 0o077:
            raise UpgradeError("TERMINAL_BROKER_UNSAFE_STATE")
        raw = source.read(2 * 1024 * 1024 + 1)
    if len(raw) > 2 * 1024 * 1024:
        raise UpgradeError("TERMINAL_BROKER_INVALID_STATE")
    try:
        value = json.loads(raw)
    except (ValueError, UnicodeDecodeError):
        raise UpgradeError("TERMINAL_BROKER_INVALID_STATE") from None
    if not isinstance(value, dict):
        raise UpgradeError("TERMINAL_BROKER_INVALID_STATE")
    return value


def atomic_json(path, value):
    path = Path(path)
    private_dir(path.parent)
    if path.is_symlink():
        raise UpgradeError("TERMINAL_BROKER_UNSAFE_STATE")
    fd, name = tempfile.mkstemp(prefix=".upgrade-", dir=path.parent)
    try:
        os.fchmod(fd, 0o600)
        with os.fdopen(fd, "w") as output:
            json.dump(value, output, sort_keys=True)
            output.write("\n")
            output.flush()
            os.fsync(output.fileno())
        os.replace(name, path)
    finally:
        if os.path.exists(name):
            os.unlink(name)


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"))


def digest(value):
    return hashlib.sha256(canonical(value).encode()).hexdigest()


def selected_profile(base, broker, account=None):
    expected = {"repository": REPOSITORY, "repository_id": str(REPOSITORY_ID), "worker_name": WORKER}
    if read_private(base / "repository.json") != expected:
        raise UpgradeError("TERMINAL_BROKER_REPOSITORY_MISMATCH")
    selected = read_private(base / "current-profile.json")
    if (not HEX32.fullmatch(str(selected.get("operation_id", "")))
            or not HEX32.fullmatch(str(selected.get("account_id", "")))
            or not HEX40.fullmatch(str(selected.get("source_sha", "")))
            or selected.get("broker_url") != broker
            or (account and selected.get("account_id") != account)):
        raise UpgradeError("TERMINAL_BROKER_SELECTED_PROFILE_MISMATCH")
    # A missing saved profile cannot be repaired by logging in here.
    auth = base / "operations" / selected["operation_id"] / "profile/.wrangler/config/default.toml"
    for parent in auth.parents:
        if parent == base:
            break
        if parent.is_symlink() or not parent.is_dir():
            raise UpgradeError("TERMINAL_BROKER_UNSAFE_STATE")
    if (not auth.is_file() or auth.is_symlink() or auth.stat().st_mode & 0o077
            or auth.stat().st_uid != os.geteuid()):
        raise UpgradeError("TERMINAL_BROKER_SAVED_AUTHORIZATION_REQUIRED")
    return selected


# This child prints its token only into this helper's private anonymous pipe.
# Never pass it through the controller's ordinary command logger.
TOKEN_CHILD = r'''
import json,os,pathlib,subprocess,sys
base=pathlib.Path('/aaris-cf-state')
operation=sys.argv[1]
if (pathlib.Path.home()/'.wrangler').exists(): raise SystemExit(2)
arch={'aarch64':'arm64','x86_64':'x64'}.get(os.uname().machine)
if not arch: raise SystemExit(2)
root=base/('node-22.16.0-'+arch)
if not (root/'bin/node').is_file() or (root/'bin/node').is_symlink(): raise SystemExit(2)
receipt=base/('wrangler-4.119.0-'+root.name+'.json')
if receipt.is_symlink(): raise SystemExit(2)
entry=pathlib.Path(json.loads(receipt.read_text())['entry']).resolve(strict=True)
cache=(pathlib.Path.home()/'.npm').resolve()
if not entry.is_relative_to(cache) or entry.parts[-4:]!=('node_modules','wrangler','bin','wrangler.js'): raise SystemExit(2)
package=json.loads((entry.parent.parent/'package.json').read_text())
if package.get('name')!='wrangler' or package.get('version')!='4.119.0': raise SystemExit(2)
env={k:v for k,v in os.environ.items() if not k.startswith(('GH_','GITHUB_','CLOUDFLARE_','CF_','UNITY_','WRANGLER_')) and k not in ('NODE_OPTIONS','DEBUG')}
env.update(XDG_CONFIG_HOME=str(base/'operations'/operation/'profile'),XDG_CACHE_HOME=str(base/'cache'),
 CI='true',WRANGLER_SEND_METRICS='false',NO_COLOR='1',WRANGLER_LOG='log',
 WRANGLER_WRITE_LOGS='false',WRANGLER_LOG_SANITIZE='true')
result=subprocess.run([str(root/'bin/node'),str(entry),'auth','token','--json'],env=env,
 stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,timeout=25,check=False)
if result.returncode: raise SystemExit(3)
try: value=json.loads(result.stdout)
except ValueError: raise SystemExit(3)
if value.get('type')!='oauth' or not isinstance(value.get('token'),str) or not value['token']: raise SystemExit(3)
sys.stdout.write(json.dumps({'token':value['token']}))
'''


def saved_token(base, profile):
    guest = "aaris-cf-1476186335"
    if (base / "guest-recovery-owner.json").is_file():
        guest += "-recovery"
    owner = read_private(base / ("guest-recovery-owner.json" if guest.endswith("-recovery") else "guest-owner.json"))
    if owner.get("owner") != "aaris-cf-runner" or owner.get("guest") != guest:
        raise UpgradeError("TERMINAL_BROKER_SAVED_RUNNER_REQUIRED")
    env = {k: v for k, v in os.environ.items()
           if not k.startswith(("GH_", "GITHUB_", "CLOUDFLARE_", "CF_", "UNITY_", "WRANGLER_"))
           and k not in ("NODE_OPTIONS", "DEBUG")}
    try:
        result = subprocess.run(["proot-distro", "login", guest, "--bind", str(base) + ":/aaris-cf-state",
            "--", "/usr/bin/python3", "-c", TOKEN_CHILD, profile["operation_id"]],
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
            env=env, timeout=35, check=False)
        value = json.loads(result.stdout) if not result.returncode else {}
    except (OSError, subprocess.TimeoutExpired, ValueError):
        value = {}
    token = value.get("token") if isinstance(value, dict) else None
    if not isinstance(token, str) or not 20 <= len(token) <= 8192 or any(c.isspace() for c in token):
        raise UpgradeError("TERMINAL_BROKER_SAVED_AUTHORIZATION_REQUIRED")
    return token


class Client:
    def __init__(self, token):
        self.token = token

    def request(self, url, *, method="GET", body=None, content_type=None):
        parsed = urllib.parse.urlsplit(url)
        if (parsed.scheme != "https" or parsed.username or parsed.password or parsed.fragment
                or parsed.hostname not in ("api.cloudflare.com", "api.github.com")
                and not BROKER.fullmatch("https://" + str(parsed.hostname))):
            raise UpgradeError("TERMINAL_BROKER_UNSAFE_ENDPOINT")
        headers = {"Accept": "application/json", "User-Agent": "Aaris-Terminal-Upgrade/1.0"}
        if parsed.hostname == "api.cloudflare.com":
            headers["Authorization"] = "Bearer " + self.token
        if body is not None:
            headers["Content-Type"] = content_type or "application/json"
            if not isinstance(body, bytes):
                body = canonical(body).encode()
        request = urllib.request.Request(url, body, headers, method=method)
        try:
            with urllib.request.build_opener(NoRedirect()).open(request, timeout=45 if method == "PUT" else 12) as reply:
                raw = reply.read(2 * 1024 * 1024 + 1)
                if len(raw) > 2 * 1024 * 1024:
                    raise UpgradeError("TERMINAL_BROKER_RESPONSE_TOO_LARGE")
                result = json.loads(raw)
        except urllib.error.HTTPError as error:
            raise UpgradeError("TERMINAL_BROKER_HTTP_FAILED", error.code) from None
        except (OSError, ValueError):
            raise UpgradeError("TERMINAL_BROKER_RESPONSE_UNCONFIRMED") from None
        if not isinstance(result, dict):
            raise UpgradeError("TERMINAL_BROKER_RESPONSE_UNCONFIRMED")
        return result

    def api(self, account, suffix, **kwargs):
        result = self.request("https://api.cloudflare.com/client/v4/accounts/" + account + suffix, **kwargs)
        if result.get("success") is not True or "result" not in result:
            raise UpgradeError("TERMINAL_BROKER_PROVIDER_REQUEST_REJECTED")
        return result["result"]


def review_settings(settings):
    if (not isinstance(settings, dict) or set(settings) - KNOWN_SETTINGS
            or not isinstance(settings.get("bindings"), list)
            or not isinstance(settings.get("compatibility_date"), str)):
        raise UpgradeError("TERMINAL_BROKER_SETTINGS_REVIEW_REQUIRED")
    bindings = settings["bindings"]
    if any(not isinstance(b, dict) or not isinstance(b.get("name"), str)
           or not isinstance(b.get("type"), str) for b in bindings):
        raise UpgradeError("TERMINAL_BROKER_SETTINGS_REVIEW_REQUIRED")
    named = {b["name"]: b for b in bindings}
    machine = named.get("MACHINES", {})
    if (len(named) != len(bindings) or machine.get("type") != "durable_object_namespace"
            or machine.get("class_name") != "TurboMachine"
            or not HEX32.fullmatch(str(machine.get("namespace_id", "")))
            or named.get("BROKER_PROBE_HASH", {}).get("type") != "secret_text"
            or named.get("WATCH_TOKEN_HASH", {}).get("type") != "secret_text"
            or named.get("AARIS_SOURCE_SHA", {}).get("type") != "plain_text"
            or not HEX40.fullmatch(str(named.get("AARIS_SOURCE_SHA", {}).get("text", "")))
            or named.get("AARIS_DEPLOY_OPERATION", {}).get("type") != "plain_text"
            or not HEX32.fullmatch(str(named.get("AARIS_DEPLOY_OPERATION", {}).get("text", "")))):
        raise UpgradeError("TERMINAL_BROKER_NAMESPACE_OR_IDENTITY_MISMATCH")
    return machine["namespace_id"]


def review_namespace_inventory(client, account, namespace):
    """Prove the complete set of classes owned by this script before export reconciliation."""
    entries, total = [], None
    for page in range(1, NAMESPACE_MAX_PAGES + 1):
        value = client.request("https://api.cloudflare.com/client/v4/accounts/" + account
            + "/workers/durable_objects/namespaces?page=" + str(page)
            + "&per_page=" + str(NAMESPACE_PAGE_SIZE))
        rows, info = value.get("result"), value.get("result_info")
        if (value.get("success") is not True or not isinstance(rows, list)
                or not isinstance(info, dict) or info.get("page") != page
                or info.get("per_page") != NAMESPACE_PAGE_SIZE
                or type(info.get("count")) is not int or info["count"] != len(rows)
                or len(rows) > NAMESPACE_PAGE_SIZE or type(info.get("total_count")) is not int
                or not 0 <= info["total_count"] <= NAMESPACE_PAGE_SIZE * NAMESPACE_MAX_PAGES):
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_UNCONFIRMED")
        if total is None:
            total = info["total_count"]
        if total != info["total_count"]:
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_CHANGED")
        if any(not isinstance(row, dict) or not HEX32.fullmatch(str(row.get("id", "")))
                or not isinstance(row.get("script"), str) or not isinstance(row.get("class"), str)
                or type(row.get("use_sqlite")) is not bool for row in rows):
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_UNCONFIRMED")
        entries.extend(rows)
        if len(entries) > total or len({row["id"] for row in entries}) != len(entries):
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_CHANGED")
        if len(entries) == total:
            owned = [row for row in entries if row["script"] == WORKER]
            if (len(owned) != 1 or owned[0]["id"] != namespace or owned[0]["class"] != "TurboMachine"
                    or owned[0]["use_sqlite"] is not True):
                raise UpgradeError("TERMINAL_BROKER_NAMESPACE_OR_IDENTITY_MISMATCH")
            return {key: owned[0][key] for key in ("id", "script", "class", "use_sqlite")}
        if len(rows) != NAMESPACE_PAGE_SIZE:
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_UNCONFIRMED")
    raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_UNCONFIRMED")


def preservation_view(settings):
    return {**{key: settings[key] for key in PRESERVED_SETTINGS if key in settings},
            "bindings": sorted((b for b in settings["bindings"] if b["name"] != RUNTIME_BINDING), key=lambda b: b["name"]),
            "migration_tag": settings.get("migration_tag")}


def runtime_matches(settings, source):
    return any(b.get("name") == RUNTIME_BINDING and b.get("type") == "plain_text" and b.get("text") == source
               for b in settings.get("bindings", []))


def source_files(client, source):
    repo = client.request("https://api.github.com/repos/" + REPOSITORY)
    if (repo.get("id") != REPOSITORY_ID or repo.get("owner", {}).get("id") != OWNER_ID
            or repo.get("full_name", "").lower() != REPOSITORY.lower()):
        raise UpgradeError("TERMINAL_BROKER_REPOSITORY_MISMATCH")
    comparison = client.request("https://api.github.com/repos/" + REPOSITORY + "/compare/" + source + "...main")
    if comparison.get("status") not in ("ahead", "identical") or comparison.get("merge_base_commit", {}).get("sha") != source:
        raise UpgradeError("TERMINAL_BROKER_SOURCE_NOT_CANONICAL_MAIN")
    contents = {}
    for name in FILES:
        value = client.request("https://api.github.com/repos/" + REPOSITORY + "/contents/Tools/Turbo/" + name + "?ref=" + source)
        try:
            content = base64.b64decode(value["content"], validate=False)
        except (KeyError, ValueError, TypeError):
            raise UpgradeError("TERMINAL_BROKER_SOURCE_INVALID") from None
        object_hash = hashlib.sha1(b"blob " + str(len(content)).encode() + b"\0" + content).hexdigest()
        if (value.get("type") != "file" or value.get("encoding") != "base64" or not content
                or len(content) > 1024 * 1024 or value.get("size") != len(content) or value.get("sha") != object_hash):
            raise UpgradeError("TERMINAL_BROKER_SOURCE_INVALID")
        contents[name] = content
    return contents


def multipart(settings, source, contents, namespace_record):
    # All existing binding types are retained by the provider. No secret values
    # are read, copied, generated or uploaded. The upload API requires the
    # existing provisioned class in exports even when its binding is retained.
    # Complete inventory review proves this describes exactly one existing
    # SQLite class, without adding, renaming or deleting any namespace.
    if namespace_record != {"id": review_settings(settings), "script": WORKER,
                            "class": "TurboMachine", "use_sqlite": True}:
        raise UpgradeError("TERMINAL_BROKER_NAMESPACE_OR_IDENTITY_MISMATCH")
    metadata = {key: settings[key] for key in PRESERVED_SETTINGS if key in settings}
    metadata.update(main_module="worker.mjs", keep_assets=True,
        keep_bindings=sorted({b["type"] for b in settings["bindings"]}),
        bindings=[{"type": "plain_text", "name": RUNTIME_BINDING, "text": source}],
        exports={"TurboMachine": {"type": "durable-object", "storage": "sqlite"}},
        annotations={"workers/message": "Reviewed terminal controls " + source[:12]})
    boundary = "aaris-terminal-" + secrets.token_hex(16)
    parts = [("metadata", None, "application/json", canonical(metadata).encode())]
    parts += [(name, name, "application/javascript+module", contents[name]) for name in FILES]
    data = bytearray()
    for name, filename, content_type, content in parts:
        data.extend(("--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + name + "\""
                     + ("; filename=\"" + filename + "\"" if filename else "")
                     + "\r\nContent-Type: " + content_type + "\r\n\r\n").encode())
        data.extend(content)
        data.extend(b"\r\n")
    data.extend(("--" + boundary + "--\r\n").encode())
    return bytes(data), "multipart/form-data; boundary=" + boundary


def ensure_upgrade(client, source, broker, account, state_dir):
    if not HEX40.fullmatch(source) or not BROKER.fullmatch(broker) or not HEX32.fullmatch(account):
        raise UpgradeError("TERMINAL_BROKER_INVALID_REQUEST")
    state_dir = private_dir(state_dir)
    receipt_path = state_dir / "receipt.json"
    receipt = read_private(receipt_path, optional=True)
    identity = {"source_sha": source, "broker_url": broker, "account_id": account}
    if receipt and any(receipt.get(k) != v for k, v in identity.items()):
        raise UpgradeError("TERMINAL_BROKER_UPGRADE_IDENTITY_CHANGED")
    subdomain = client.api(account, "/workers/subdomain")
    if not isinstance(subdomain, dict) or broker != "https://" + WORKER + "." + str(subdomain.get("subdomain")) + ".workers.dev":
        raise UpgradeError("TERMINAL_BROKER_ORIGIN_MISMATCH")
    path = "/workers/scripts/" + WORKER
    settings = client.api(account, path + "/settings")
    namespace = review_settings(settings)
    namespace_record = review_namespace_inventory(client, account, namespace)
    preserved = preservation_view(settings)
    if receipt and (receipt.get("namespace_id") != namespace or receipt.get("settings_sha256") != digest(preserved)
            or receipt.get("namespace_sha256", digest(namespace_record)) != digest(namespace_record)):
        raise UpgradeError("TERMINAL_BROKER_SETTINGS_CHANGED")
    if not runtime_matches(settings, source):
        # After an uncertain write, only reads reconcile it. A missing marker is
        # not proof that the upload failed, and never authorizes another PUT.
        if receipt and receipt.get("state") in ("UPLOAD_REQUESTED", "COMPLETE"):
            raise UpgradeError("TERMINAL_BROKER_UPLOAD_OUTCOME_UNCONFIRMED")
        contents = source_files(client, source)
        body, content_type = multipart(settings, source, contents, namespace_record)
        latest = client.api(account, path + "/settings")
        if latest != settings:
            raise UpgradeError("TERMINAL_BROKER_SETTINGS_CHANGED")
        if review_namespace_inventory(client, account, namespace) != namespace_record:
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_CHANGED")
        receipt = {**identity, "namespace_id": namespace, "state": "UPLOAD_REQUESTED",
                   "namespace_sha256": digest(namespace_record),
                   "settings_sha256": digest(preserved),
                   "files_sha256": {name: hashlib.sha256(value).hexdigest() for name, value in contents.items()},
                   "requested_at": int(time.time())}
        atomic_json(receipt_path, receipt)
        try:
            client.api(account, path, method="PUT", body=body, content_type=content_type)
        except UpgradeError as error:
            if 400 <= error.http < 500 and error.http not in (408, 409, 429):
                # A definite HTTP rejection did not accept an upload. Preserve
                # that fact and its code, permitting a later corrected request.
                receipt.update(state="UPLOAD_REJECTED", http_status=error.http)
                atomic_json(receipt_path, receipt)
                raise
            # Keep the intent even on a transport error; inspect deployment.
            pass
        settings = client.api(account, path + "/settings")
        if (review_settings(settings) != namespace or preservation_view(settings) != preserved):
            raise UpgradeError("TERMINAL_BROKER_SETTINGS_CHANGED")
        if review_namespace_inventory(client, account, namespace) != namespace_record:
            raise UpgradeError("TERMINAL_BROKER_NAMESPACE_INVENTORY_CHANGED")
        if not runtime_matches(settings, source):
            raise UpgradeError("TERMINAL_BROKER_UPLOAD_OUTCOME_UNCONFIRMED")
    health = client.request(broker + "/health")
    bindings = {b["name"]: b for b in settings["bindings"]}
    if (health.get("service") != "aaris-turbo" or health.get("status") != "ready"
            or health.get("transaction_protocol") != 1 or health.get("terminal_control_protocol") != 1
            or health.get("detach_protocol") != 1
            or health.get("source_sha") != bindings["AARIS_SOURCE_SHA"]["text"]
            or health.get("deployment_operation") != bindings["AARIS_DEPLOY_OPERATION"]["text"]):
        raise UpgradeError("TERMINAL_BROKER_EDGE_VERIFICATION_PENDING")
    receipt = {**(receipt or {}), **identity, "namespace_id": namespace,
               "namespace_sha256": digest(namespace_record),
               "settings_sha256": digest(preservation_view(settings)), "state": "COMPLETE", "verified_at": int(time.time())}
    atomic_json(receipt_path, receipt)
    return receipt


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-sha", required=True)
    parser.add_argument("--broker", required=True)
    parser.add_argument("--account")
    parser.add_argument("--state-dir", required=True)
    args = parser.parse_args(argv)
    os.umask(0o077)
    locks = []
    try:
        if not HEX40.fullmatch(args.source_sha) or not BROKER.fullmatch(args.broker) or args.account and not HEX32.fullmatch(args.account):
            raise UpgradeError("TERMINAL_BROKER_INVALID_REQUEST")
        base = Path.home() / ".local/share/aaris-cf-runner/repos/1476186335"
        if not base.is_dir() or base.is_symlink():
            raise UpgradeError("TERMINAL_BROKER_SAVED_PROFILE_REQUIRED")
        for name in ("phone-runner.lock", "linux-runner.lock"):
            fd = os.open(base / name, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW, 0o600)
            locks.append(fd)
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise UpgradeError("TERMINAL_BROKER_RUNNER_BUSY") from None
        profile = selected_profile(base, args.broker, args.account)
        client = Client(saved_token(base, profile))
        result = ensure_upgrade(client, args.source_sha, args.broker, profile["account_id"], args.state_dir)
        print("AARIS_TERMINAL_BROKER_READY")
        return 0
    except UpgradeError as error:
        print(error.code)
        if error.http:
            print("AARIS_TERMINAL_BROKER_HTTP_STATUS=" + str(error.http))
        return 75
    except (OSError, ValueError, KeyError, TypeError):
        print("TERMINAL_BROKER_LOCAL_STATE_UNCONFIRMED")
        return 75
    finally:
        for fd in reversed(locks):
            os.close(fd)


if __name__ == "__main__":
    raise SystemExit(main())
