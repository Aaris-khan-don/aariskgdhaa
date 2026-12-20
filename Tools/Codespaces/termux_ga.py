#!/usr/bin/env python3
"""Termux GA. Keep Google authorization on the direct, interactive SSH channel."""
import hashlib
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
from switch_controller import Controller, DEFAULT_MAIN, SetupError, read_json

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
    # Let OpenSSH own the controlling terminal. Never capture the login link or reply.
    return subprocess.call(["gh", *ssh, "-tt", remote(LAUNCH, *args)], env=c.profile_env(profile))


def main(args):
    validate(args)
    os.umask(0o077)
    c = Controller()
    try:
        chosen = selected(c, not args or args == ["start"])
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
        return connect(c, chosen, args)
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
