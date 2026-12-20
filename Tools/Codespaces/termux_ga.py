#!/usr/bin/env python3
"""Termux GA. Keep Google authorization on the direct, interactive SSH channel."""
import base64
import hashlib
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
from urllib.parse import parse_qs, urlsplit

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
from switch_controller import Controller, DEFAULT_MAIN, SetupError, atomic_json, read_json

# Transfer a single reviewed, content-addressed file from the installed release.
# The login that follows inherits the phone tty. No code in argv, a journal or a queue.
RECEIVE = """
import hashlib, os, pathlib, pwd, sys, tempfile
os.umask(0o077)
machine, digest = sys.argv[1:]
if os.environ.get("CODESPACE_NAME", machine) != machine:
    sys.exit("GA_TRANSFER_HOST_MISMATCH")
data = sys.stdin.buffer.read(131073)
if len(data) > 131072 or hashlib.sha256(data).hexdigest() != digest:
    sys.exit("GA_TRANSFER_FAILED")
compile(data, "ga.py", "exec")
folder = pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)/".local/share/aaris-ga/releases"
folder.mkdir(parents=True, mode=0o700, exist_ok=True)
if folder.resolve() != folder or folder.stat().st_uid != os.geteuid() or folder.stat().st_mode & 0o077:
    sys.exit("GA_UNSAFE_DIRECTORY")
path = folder/(digest+".py")
if not path.exists():
    with tempfile.NamedTemporaryFile(dir=folder, delete=False) as f:
        f.write(data)
    os.replace(f.name, path)
if path.is_symlink() or path.read_bytes() != data:
    sys.exit("GA_RELEASE_MISMATCH")
print(digest)
"""
LAUNCH = """
import hashlib, os, pathlib, pwd, sys
machine, digest = sys.argv[1:3]
path = pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)/".local/share/aaris-ga/releases"/(digest+".py")
data = path.read_bytes()
if (os.environ.get("CODESPACE_NAME", machine) != machine or path.resolve() != path
        or hashlib.sha256(data).hexdigest() != digest):
    sys.exit("GA_RELEASE_MISMATCH")
sys.argv = [str(path)] + sys.argv[3:]
exec(compile(data, str(path), "exec"), {"__file__": str(path), "__name__": "__main__"})
"""


def validate(args):
    if not args or args in ([cmd] for cmd in ("start", "models", "status", "report", "stop", "logout",
                                              "best", "resume", "doctor")):
        return
    if (len(args) == 2 and args[0] == "use"
            and re.fullmatch(r"best|highest|[1-9][0-9]{0,2}|gemini-[a-z0-9][a-z0-9._-]{0,90}", args[1])):
        return
    raise SetupError("GA · models | use ID | best | status | report | stop | resume | logout")


def selected(c, start):
    if not c.lock.acquire():
        raise SetupError("GA_SWITCH_BUSY")
    c.config = read_json(c.config_file, c.config)
    chosen = c.read_codespace_selection("codespace_selected")
    latest = c.read_codespace_selection("codespace_selection_operation")
    if not chosen:
        raise SetupError("GA_RUN_CD_FIRST")
    if latest and latest["id"] != chosen["id"] and latest.get("status") != "CANCELLED":
        raise SetupError("GA_COMPLETE_CD_SELECTION")
    if c.main_selection() != DEFAULT_MAIN:
        raise SetupError("GA_EXPECTED_UNITY_GAME_ARIS_MAIN")
    c.op = c.active_terminal_operation(chosen)
    if not c.op:
        if start:
            return None
        raise SetupError("GA_RUN_CD_TERMINAL")
    profile = chosen["hosting_profile"]
    c.saved_handover = True
    user = c.github_user(profile)
    if user.get("id") != chosen["hosting_user_id"] or user["login"].lower() != chosen["hosting_login"].lower():
        raise SetupError("GA_HOSTING_ACCOUNT_CHANGED")
    info = c.verify_codespace_owner(c.gh_json(["api", "user/codespaces/" + chosen["machine"]],
                                             profile, transport_limit=25))
    if type(chosen.get("machine_id")) is not int or info["id"] != chosen["machine_id"]:
        raise SetupError("GA_MACHINE_ID_MISMATCH")
    if info["name"] != chosen["machine"]:
        raise SetupError("GA_MACHINE_NAME_MISMATCH")
    # GitHub can link an existing Codespace to the hosting user's fork.
    # Reuse CD's lineage check on this one exact machine. Never list, select
    # or fall back to another host. The audit input remains canonical main.
    canonical = DEFAULT_MAIN.repository.lower()
    fork = chosen["hosting_login"].lower() + "/" + canonical.split("/")[1]
    original = str(chosen.get("machine_repository", "")).lower()
    current = info["repository"]["full_name"].lower()
    if original not in (canonical, fork) or current not in (canonical, fork):
        raise SetupError("GA_REPOSITORY_MISMATCH")
    if c.existing_codespace([info], profile) is not info:
        raise SetupError("GA_REPOSITORY_ANCESTRY_UNVERIFIED")
    if info["state"] != "Available":
        if start and info["state"] in ("Shutdown", "Stopped"):
            return None
        raise SetupError("GA_CODESPACE_OFFLINE")
    if current != original:
        print("GA · उसी Codespace का GitHub fork सत्यापित। ऑडिट का स्रोत Unity-Game-Aris/main है।",
              flush=True)
    return chosen


def google_login(line):
    """Only the CLI's initial PKCE request, never a callback or a reply."""
    if (not line.startswith("https://accounts.google.com/") or len(line) > 4096
            or not re.fullmatch(r"[A-Za-z0-9./?%=&_~:+-]+", line)):
        return False
    try:
        url = urlsplit(line)
        query = parse_qs(url.query, strict_parsing=True, keep_blank_values=True, max_num_fields=16)
    except ValueError:
        return False
    if (url.netloc != "accounts.google.com" or url.path not in ("/o/oauth2/auth", "/o/oauth2/v2/auth")
            or any(len(v) != 1 for v in query.values())):
        return False
    q = {k: v[0] for k, v in query.items()}
    return bool(q.get("redirect_uri") == "https://antigravity.google/oauth-callback"
                and q.get("response_type") == "code" and q.get("code_challenge_method") == "S256"
                and re.fullmatch(r"[A-Za-z0-9_-]{43}", q.get("code_challenge", ""))
                and re.fullmatch(r"[A-Za-z0-9_-]{12,128}", q.get("state", ""))
                and re.fullmatch(r"[0-9]+-[a-z0-9]+\.apps\.googleusercontent\.com", q.get("client_id", ""))
                and q.get("scope") == "https://www.googleapis.com/auth/flexible-api"
                and q.keys() <= {"redirect_uri", "response_type", "code_challenge_method", "code_challenge",
                                 "state", "client_id", "scope", "access_type", "prompt"})


def phone_action(name, *args, data=b""):
    path = shutil.which(name)
    if path:
        try:
            return subprocess.run([path, *args], input=data, timeout=3, stdout=subprocess.DEVNULL,
                                  stderr=subprocess.DEVNULL).returncode == 0
        except (OSError, subprocess.TimeoutExpired):
            pass
    return False


def open_login(url):
    if not phone_action("termux-clipboard-set", data=url.encode("ascii")):
        # Write only. Android or the terminal multiplexer can block OSC 52.
        sys.stdout.buffer.write(b"\033]52;c;" + base64.b64encode(url.encode("ascii")) + b"\007")
        sys.stdout.buffer.flush()
    if not (phone_action("termux-open-url", url) or
            phone_action("am", "start", "-a", "android.intent.action.VIEW", "-d", url)):
        print("\r\nGA · ब्राउज़र नहीं खुला तो ऊपर का Google लिंक खोलें।", flush=True)


def relay(stream, output):
    # Never read stdin. Stop inspecting output immediately after the first
    # complete login link or at the picker. Always forward partial prompts.
    header = b"Open this URL in a browser to sign in with Google:"
    prefix = b""
    while chunk := stream.read1(4096):
        output.write(chunk)
        output.flush()
        if prefix is None:
            continue
        prefix += chunk
        match = re.search(re.escape(header) + rb"[ \t\r\n]+([^\r\n]+)[\r\n]", prefix)
        if match:
            url = match[1].strip().decode("ascii", "replace")
            prefix = None
            if google_login(url):
                open_login(url)
        elif len(prefix) > 16384 or b"Model number /" in prefix or b"Paste the authorization" in prefix:
            prefix = None


def connect(c, chosen, args):
    machine, profile = chosen["machine"], chosen["hosting_profile"]
    data = (ROOT/"ga.py").read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    def remote(program, *extra):
        return shlex.join(["/usr/bin/python3", "-I", "-c", program, machine, digest, *extra])
    ssh = ["codespace", "ssh", "-c", machine, "--"]
    _, receipt = c.gh([*ssh, remote(RECEIVE)], profile, data=data, transport_limit=90)
    if digest not in receipt.splitlines():
        raise SetupError("GA_INSTALL_NOT_VERIFIED")
    if args == ["recover"]:
        # No interactive login during CD. Do not forward remote diagnostics.
        rc, response = c.gh([*ssh, remote(LAUNCH, "recover")], profile, data=b"",
                            check=False, transport_limit=150)
        if not rc and "GA_WORKER_RUNNING" in response:
            print("GA · उसी मॉडल से ऑडिट फिर शुरू हुआ।")
        return rc
    argv = ["gh", *ssh, "-tt", remote(LAUNCH, *args)]
    if (not args or args == ["start"]) and sys.stdin.isatty() and sys.stdout.isatty():
        with subprocess.Popen(argv, env=c.profile_env(profile), stdout=subprocess.PIPE) as ssh_client:
            relay(ssh_client.stdout, sys.stdout.buffer)
            return ssh_client.wait()
    return subprocess.call(argv, env=c.profile_env(profile))


def main(args):
    recover = args == ["recover"]
    if not recover:
        validate(args)
    os.umask(0o077)
    c = Controller()
    try:
        marker = c.base/"ga-selection.json"
        if recover and (not marker.is_file() or read_json(marker) != c.config.get("codespace_selected")):
            return 0
        chosen = selected(c, not args or args == ["start"])
        if recover and read_json(marker) != chosen["id"]:
            return 0
        if not chosen:
            ident = c.config["codespace_selected"]
            c.close()
            print("Connecting the saved Codespace with CD --terminal…", flush=True)
            ret = subprocess.call(["bash", str(ROOT/"termux_controller.sh"), "codespace", "--terminal"])
            if ret:
                return ret
            c = Controller()
            chosen = selected(c, False)
            if chosen["id"] != ident:
                raise SetupError("GA_SELECTION_CHANGED")
        result = connect(c, chosen, args)
        if not result and not recover:
            if args in (["stop"], ["logout"]):
                marker.unlink(missing_ok=True)
            else:
                atomic_json(marker, chosen["id"])
        return result
    finally:
        c.close()


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except SetupError as exc:
        sys.exit(exc.code)
    except KeyboardInterrupt:
        sys.exit(130)
    except (OSError, ValueError, subprocess.SubprocessError):
        sys.exit("GA_CONNECTION_FAILED")
