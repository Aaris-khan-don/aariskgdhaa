#!/data/data/com.termux/files/usr/bin/bash
# Set up a per-Codespace, single-repository GitHub SSH deploy key.
# The master account's token NEVER enters a Codespace. No new worktree.
set -euo pipefail
umask 077
SOURCE_REPO="sundamunda299-rok/Unity-Game-Aris"
REPO="${AARIS_MAIN_REPOSITORY:-$SOURCE_REPO}"
EXPECTED_REPO_ID="${AARIS_MAIN_REPOSITORY_ID:-1476186335}"
EXPECTED_OWNER_ID="${AARIS_MAIN_OWNER_ID:-362433507}"
MAIN_BRANCH="${AARIS_MAIN_BRANCH:-main}"
export GH_HOST=github.com
[[ "$REPO" =~ ^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}$ && "${REPO#*/}" != . && "${REPO#*/}" != .. &&
   "$EXPECTED_REPO_ID" =~ ^[1-9][0-9]*$ && "$EXPECTED_OWNER_ID" =~ ^[1-9][0-9]*$ &&
   "$MAIN_BRANCH" =~ ^[A-Za-z0-9][A-Za-z0-9._/-]{0,249}$ ]] || {
  echo AARIS_GIT_BRIDGE_INVALID_MAIN_SELECTION; exit 6;
}
BASE="$HOME/.config/aaris-ai/repos/1476186335"
MASTER="${AARIS_MASTER_AUTH_DIR:-$BASE/master-gh}"
WORKER="${AARIS_CODESPACE_AUTH_DIR:-$BASE/codespace-gh}"
PROJECT="${AARIS_PROJECT_DIR:-}"

command -v pkg >/dev/null || { echo "AARIS_GIT_BRIDGE_TERMUX_REQUIRED"; exit 2; }
for tool in gh curl jq base64; do
  command -v "$tool" >/dev/null || { echo "AARIS_GIT_BRIDGE_TOOL_MISSING=$tool"; exit 3; }
done
# Prove that both saved profiles actually authenticate to the GitHub
# API. gh auth status can report a credential-helper warning even though
# gh api user and Codespaces list succeeded in the account switch.
OWNER="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api user --jq .login 2>/dev/null)" || {
  echo "AARIS_GIT_BRIDGE_MAIN_ACCOUNT_LOGIN_REQUIRED"; exit 4;
}
CS_LOGIN="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$WORKER" gh api user --jq .login 2>/dev/null)" || {
  echo "AARIS_GIT_BRIDGE_CODESPACE_ACCOUNT_LOGIN_REQUIRED"; exit 5;
}
[[ "$CS_LOGIN" =~ ^[A-Za-z0-9][A-Za-z0-9-]{0,38}$ ]] || {
  echo "AARIS_GIT_BRIDGE_INVALID_CODESPACE_ACCOUNT"; exit 5;
}
EXPECTED_OWNER="${REPO%%/*}"
[[ "${OWNER,,}" == "${EXPECTED_OWNER,,}" ]] || {
  echo "AARIS_GIT_BRIDGE_WRONG_MAIN_ACCOUNT"; exit 6;
}
OWNER_ID="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api user --jq .id)"
REPO_ID="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api "repos/$REPO" --jq .id)"
REPO_OWNER_ID="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api "repos/$REPO" --jq .owner.id)"
[[ "$OWNER_ID" == "$EXPECTED_OWNER_ID" && "$REPO_ID" == "$EXPECTED_REPO_ID" && "$REPO_OWNER_ID" == "$EXPECTED_OWNER_ID" ]] || {
  echo "AARIS_GIT_BRIDGE_REPOSITORY_IDENTITY_MISMATCH"; exit 6;
}
PERM="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh repo view "$REPO" --json viewerPermission -q .viewerPermission)"
[[ "$PERM" == ADMIN ]] || {
  echo "AARIS_GIT_BRIDGE_DEPLOY_KEY_REQUIRES_REPO_ADMIN"; exit 7;
}

SOURCE_SHA="${AARIS_SOURCE_SHA:-}"
if [[ -z "$SOURCE_SHA" ]]; then
  SOURCE_SHA="$(env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api "repos/$SOURCE_REPO/git/ref/heads/main" --jq .object.sha)"
fi
[[ "$SOURCE_SHA" =~ ^[0-9a-f]{40}$ ]] || exit 8
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
curl -fsSL --retry 3 \
  "https://raw.githubusercontent.com/$SOURCE_REPO/$SOURCE_SHA/Tools/Codespaces/canonical_git.sh" \
  -o "$TMP/canonical_git.sh"
bash -n "$TMP/canonical_git.sh" || exit 9

# The shared controller passes its exact verified identity. Legacy manual usage
# may select only a single unambiguous Available machine; never newest/first.
MACHINE="${AARIS_CODESPACE_NAME:-}"
env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$WORKER" gh codespace list --limit 100 --json name,state,repository > "$TMP/machines.json"
if [[ -n "$MACHINE" ]]; then
  [[ "$MACHINE" =~ ^[A-Za-z0-9][A-Za-z0-9-]{2,119}$ ]] || { echo AARIS_GIT_BRIDGE_INVALID_MACHINE; exit 10; }
  jq -e --arg m "$MACHINE" --arg r "$CS_LOGIN/Unity-Game-Aris" --arg canonical "$SOURCE_REPO" '[.[]|select(.name==$m and .state=="Available" and (.repository==$r or .repository==$canonical))]|length==1' "$TMP/machines.json" >/dev/null || {
    echo AARIS_GIT_BRIDGE_EXACT_MACHINE_NOT_READY; exit 11;
  }
else
  count="$(jq --arg r "$CS_LOGIN/Unity-Game-Aris" --arg canonical "$SOURCE_REPO" '[.[]|select(.state=="Available" and (.repository==$r or .repository==$canonical))]|length' "$TMP/machines.json")"
  [[ "$count" == 1 ]] || { echo AARIS_GIT_BRIDGE_EXACT_MACHINE_REQUIRED; exit 11; }
  MACHINE="$(jq -r --arg r "$CS_LOGIN/Unity-Game-Aris" --arg canonical "$SOURCE_REPO" '.[]|select(.state=="Available" and (.repository==$r or .repository==$canonical))|.name' "$TMP/machines.json")"
fi

# SSH generates/stores a brand-new private key ONLY inside that Codespace.
# The canonical helper (public source) is sent over SSH stdin; no password/token.
REMOTE_INSTALL="$(cat <<'PY'
import base64
import json
import os
import pathlib
import pwd
import re
import shlex
import subprocess
import sys
import tempfile

encoded = sys.stdin.readline().strip()
script = base64.b64decode(encoded, validate=True)
requested_project = json.loads(sys.stdin.readline())
selection = json.loads(sys.stdin.readline())
repository = selection["repository"]
repository_id = selection["repository_id"]
branch = selection["branch"]
if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}", repository)
        or not re.fullmatch(r"[1-9][0-9]*", repository_id)
        or subprocess.run(["git", "check-ref-format", "refs/heads/" + branch],
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode):
    raise SystemExit("AARIS_GIT_BRIDGE_INVALID_MAIN_SELECTION")
if not script.startswith(b"#!/usr/bin/env bash\n"):
    raise SystemExit("AARIS_GIT_BRIDGE_UNEXPECTED_SCRIPT")
subprocess.run(["bash", "-n"], input=script, check=True)
project = pathlib.Path(requested_project or pathlib.Path.cwd()).resolve(strict=True)
root = subprocess.run(["git", "-C", str(project), "rev-parse", "--show-toplevel"],
                      check=True, stdout=subprocess.PIPE, text=True).stdout.strip()
project = pathlib.Path(root).resolve(strict=True)
if not (project / "ProjectSettings/ProjectVersion.txt").is_file() or not (project / "Assets").is_dir():
    raise SystemExit("AARIS_GIT_BRIDGE_NOT_UNITY_PROJECT")

owner_home = pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)
private = owner_home / ".config" / "aaris-ai"
bin_dir = owner_home / ".local" / "share" / "aaris-git" / "repos" / repository_id
for folder in (private, bin_dir):
    if folder.is_symlink():
        raise SystemExit("AARIS_GIT_BRIDGE_UNSAFE_SYMLINK_DIR")
    folder.mkdir(parents=True, exist_ok=True, mode=0o700)
    folder.chmod(0o700)

def save_atomic(dest, data, mode):
    fd, tmpname = tempfile.mkstemp(dir=str(dest.parent), prefix=".aaris-git.")
    try:
        os.fchmod(fd, mode)
        with os.fdopen(fd, "wb") as handle:
            handle.write(data)
        os.replace(tmpname, dest)
        os.chmod(dest, mode)
    finally:
        if os.path.exists(tmpname):
            os.unlink(tmpname)

if (repository, repository_id, branch) != ("sundamunda299-rok/Unity-Game-Aris", "1476186335", "main"):
    marker = b"# AARIS_MAIN_SELECTION\n"
    if script.count(marker) != 1:
        raise SystemExit("AARIS_GIT_BRIDGE_MAIN_TEMPLATE_INVALID")
    values = {"MAIN_REPOSITORY": repository, "MAIN_REPOSITORY_ID": repository_id, "MAIN_BRANCH": branch}
    header = "".join(f"{name}={shlex.quote(value)}\n" for name, value in values.items())
    script = script.replace(marker, header.encode("ascii"), 1)
save_atomic(bin_dir / "canonical_git.sh", script, 0o700)
key = private / ("canonical-deploy-key-" + repository_id)
public = key.with_suffix(".pub")
if key.is_symlink() or public.is_symlink():
    raise SystemExit("AARIS_GIT_BRIDGE_UNSAFE_KEY_SYMLINK")
if not key.exists() and not public.exists():
    subprocess.run(
        ["ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", str(key),
         "-C", "aaris-repo-" + repository_id + "-only"], check=True,
        stdout=subprocess.DEVNULL
    )
elif not key.is_file() or not public.is_file():
    raise SystemExit("AARIS_GIT_BRIDGE_INCOMPLETE_EXISTING_KEYPAIR")
key.chmod(0o600)
parts = public.read_text(encoding="ascii").strip().split()
if len(parts) < 2 or parts[0] != "ssh-ed25519":
    raise SystemExit("AARIS_GIT_BRIDGE_INVALID_PUBLIC_KEY")
# No private key/token is ever included in stdout.
print("AARIS_GIT_DEPLOY_PUBLIC_KEY " + parts[0] + " " + parts[1])
print("AARIS_GIT_BRIDGE_PRIVATE_KEY_READY")
print("AARIS_GIT_BRIDGE_PROJECT_JSON " + json.dumps(str(project)))
PY
)"
REMOTE_INSTALL_B64="$(printf '%s' "$REMOTE_INSTALL" | base64 -w0)"
{
  base64 -w0 "$TMP/canonical_git.sh"
  printf '\n'
  jq -cn --arg project "$PROJECT" '$project'
  jq -cn --arg repository "$REPO" --arg repository_id "$REPO_ID" --arg branch "$MAIN_BRANCH" \
    '{repository:$repository,repository_id:$repository_id,branch:$branch}'
} | env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$WORKER" gh codespace ssh -c "$MACHINE" -- \
  "python3 -c 'import base64;exec(base64.b64decode(\"$REMOTE_INSTALL_B64\"))'" > "$TMP/install.log"

PUBLIC_KEY="$(sed -nE 's/^AARIS_GIT_DEPLOY_PUBLIC_KEY (ssh-ed25519 [A-Za-z0-9+\/=]+)$/\1/p' "$TMP/install.log" | tail -1)"
REMOTE_PROJECT_JSON="$(sed -n 's/^AARIS_GIT_BRIDGE_PROJECT_JSON //p' "$TMP/install.log")"
printf '%s\n' "$REMOTE_PROJECT_JSON" | jq -e 'type == "string" and startswith("/")' >/dev/null || {
  echo "AARIS_GIT_BRIDGE_PROJECT_UNCONFIRMED"; exit 13;
}
[[ "$PUBLIC_KEY" =~ ^ssh-ed25519\ [A-Za-z0-9+/=]+$ ]] || {
  echo "AARIS_GIT_BRIDGE_NO_VERIFIED_PUBLIC_KEY"; exit 13;
}

env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api "repos/$REPO/keys?per_page=100" > "$TMP/keys.json"
READ_ONLY="$(jq -r --arg key "$PUBLIC_KEY" '[.[] | select((.key | split(" ") | .[0:2] | join(" ")) == $key) | .read_only] | if length == 0 then "absent" else .[0] | tostring end' "$TMP/keys.json")"
case "$READ_ONLY" in
  false)
    echo "AARIS_GIT_BRIDGE_EXISTING_WRITE_DEPLOY_KEY_REUSED"
    ;;
  true)
    echo "AARIS_GIT_BRIDGE_EXISTING_KEY_IS_READ_ONLY: manual review required"
    exit 14
    ;;
  absent)
    env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$MASTER" gh api --method POST "repos/$REPO/keys" \
      -f "title=aaris-repo-$REPO_ID-codespace-$MACHINE" \
      -f "key=$PUBLIC_KEY" -F read_only=false \
      --jq '.read_only' > "$TMP/key-created.txt"
    [[ "$(cat "$TMP/key-created.txt")" == false ]] || {
      echo "AARIS_GIT_BRIDGE_WRITE_KEY_REGISTRATION_FAILED"; exit 15;
    }
    echo "AARIS_GIT_BRIDGE_REPO_ONLY_WRITE_DEPLOY_KEY_REGISTERED"
    ;;
  *)
    echo "AARIS_GIT_BRIDGE_UNEXPECTED_DEPLOY_KEY_RESPONSE"; exit 16
    ;;
esac

echo "AARIS_GIT_BRIDGE_SELECTED_MACHINE=$MACHINE"
VERIFY_REMOTE_B64="$(cat <<'PY' | base64 -w0
import json,os,pathlib,pwd,subprocess,sys
owner_home=pathlib.Path(pwd.getpwuid(os.geteuid()).pw_dir)
repository_id=json.loads(sys.stdin.readline())
if not isinstance(repository_id,str) or not repository_id.isascii() or not repository_id.isdecimal():
    raise SystemExit("AARIS_GIT_BRIDGE_INVALID_MAIN_SELECTION")
script=owner_home/'.local/share/aaris-git/repos'/repository_id/'canonical_git.sh'
project=json.loads(sys.stdin.readline())
for mode in ('status','verify'):
    subprocess.run(['bash',str(script),mode],check=True,env={**os.environ,'AARIS_PROJECT_DIR':project})
PY
)"
printf '%s\n' "$(jq -cn --arg id "$REPO_ID" '$id')" "$REMOTE_PROJECT_JSON" | env -u GH_TOKEN -u GITHUB_TOKEN GH_CONFIG_DIR="$WORKER" gh codespace ssh -c "$MACHINE" -- \
  "python3 -c 'import base64;exec(base64.b64decode(\"$VERIFY_REMOTE_B64\"))'"
echo "AARIS_GIT_BRIDGE_READY: canonical fetch/pull/commit/publish/push-main available via Turbo terminal"

