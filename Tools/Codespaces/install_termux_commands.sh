#!/data/data/com.termux/files/usr/bin/bash
# One-time command installation. Credentials and account selection are separate.
set -Eeuo pipefail
umask 077
REPO='sundamunda299-rok/Unity-Game-Aris'
if ! command -v pkg >/dev/null || [[ -n "${PD_CONTAINER:-}" || "$HOME" == /root ]]; then
  echo 'Run this installer in Android Termux. If you are inside PRoot, run exit first.'
  exit 2
fi
ROOT_DIR="$HOME/.local/share/aaris-termux/repos/1476186335"
mkdir -p "$ROOT_DIR/releases" "$HOME/.config/aaris-ai"
chmod 700 "$ROOT_DIR" "$ROOT_DIR/releases" "$HOME/.config/aaris-ai"
# Existing installations already provide flock. Bootstrap only that primitive
# if absent; never run the full package transaction while a switch owns the lock.
command -v flock >/dev/null || pkg install -y util-linux
exec 8>"$HOME/.config/aaris-ai/switch.lock"
flock -n 8 || { echo 'An account switch is running; finish or resume it before installing commands.'; exit 75; }
exec 9>"$ROOT_DIR/install.lock"
flock -n 9 || { echo 'An Aaris command installation is already running.'; exit 75; }
missing_packages=()
for requirement in python3:python gh:gh curl:curl jq:jq sha256sum:coreutils proot-distro:proot-distro; do
  if ! command -v "${requirement%:*}" >/dev/null; then
    missing_packages+=("${requirement#*:}")
  fi
done
if (( ${#missing_packages[@]} )); then
  pkg install -y "${missing_packages[@]}"
fi
TEMP_DIR="$(mktemp -d "${TMPDIR:-$PREFIX/tmp}/aaris-command-install.XXXXXXXX")"
trap 'rm -rf "$TEMP_DIR"' EXIT
curl --fail --silent --show-error --retry 3 \
  "https://api.github.com/repos/$REPO" -o "$TEMP_DIR/repository.json"
python3 - "$TEMP_DIR/repository.json" <<'PY'
import json,sys
repo=json.load(open(sys.argv[1]))
if (repo.get('id')!=1476186335 or repo.get('owner',{}).get('id')!=362433507
        or repo.get('full_name','').lower()!='sundamunda299-rok/unity-game-aris'):
    raise SystemExit('Canonical repository identity changed; installation stopped.')
PY
SOURCE_SHA="${AARIS_INSTALL_SHA:-}"
if [[ -z "$SOURCE_SHA" ]]; then
  curl --fail --silent --show-error --retry 3 \
    "https://api.github.com/repos/$REPO/git/ref/heads/main" -o "$TEMP_DIR/ref.json"
  SOURCE_SHA="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["object"]["sha"])' "$TEMP_DIR/ref.json")"
fi
[[ "$SOURCE_SHA" =~ ^[0-9a-f]{40}$ ]] || { echo 'Canonical source SHA could not be verified.'; exit 3; }
RELEASE="$ROOT_DIR/releases/$SOURCE_SHA"
FILES=(
  Tools/Codespaces/termux_controller.sh
  Tools/Codespaces/termux_functions.sh
  Tools/Codespaces/switch_controller.py
  Tools/Codespaces/main_repository.py
  Tools/Codespaces/termux_cf_runner.sh
  Tools/Codespaces/termux_git_bridge.sh
  Tools/Codespaces/canonical_git.sh
  Tools/Codespaces/termux_unity_login_recover.sh
  Tools/Codespaces/mobile_license.py
  Tools/Codespaces/auto_provision_codespace.sh
  Tools/Codespaces/provision_codespace.py
  Tools/Codespaces/install_unity.sh
  Tools/Codespaces/verify_lfs.py
  Tools/Codespaces/unity_gui_deps.sh
  Tools/Turbo/cloudflare_account_switch_linux.sh
  Tools/Turbo/device_oauth_parse.py
  Tools/Turbo/wrangler_auth_diag.py
)
verified_release() (
  [[ -d "$RELEASE" && ! -L "$RELEASE" && -f "$RELEASE/CHECKSUMS" && ! -L "$RELEASE/CHECKSUMS" ]] || exit 1
  builtin cd -- "$RELEASE"
  [[ -f SOURCE_SHA && ! -L SOURCE_SHA && "$(cat SOURCE_SHA)" == "$SOURCE_SHA" ]] || exit 1
  for FILE in "${FILES[@]}"; do
    [[ -s "$FILE" && ! -L "$FILE" ]] || exit 1
  done
  sha256sum "${FILES[@]}" | cmp -s - CHECKSUMS
)
if ! verified_release; then
  STAGE="$ROOT_DIR/releases/.staging-$SOURCE_SHA-$$"
  mkdir -p "$STAGE/Tools/Codespaces" "$STAGE/Tools/Turbo"
  cleanup() { rm -rf "$TEMP_DIR" "$STAGE"; }
  trap cleanup EXIT
  downloads=()
  for FILE in "${FILES[@]}"; do
    downloads+=("https://raw.githubusercontent.com/$REPO/$SOURCE_SHA/$FILE" -o "$STAGE/$FILE")
  done
  curl --parallel --parallel-max 4 --fail-early --fail --silent --show-error --retry 3 \
    --proto '=https' --connect-timeout 15 --max-time 60 "${downloads[@]}"
  for FILE in "${FILES[@]}"; do
    test -s "$STAGE/$FILE"
    case "$FILE" in
      *.sh) bash -n "$STAGE/$FILE" ;;
      *.py) python3 - "$STAGE/$FILE" <<'PY'
import pathlib,sys
p=pathlib.Path(sys.argv[1]); compile(p.read_bytes(), str(p), 'exec')
PY
        ;;
    esac
    chmod 700 "$STAGE/$FILE"
  done
  printf '%s\n' "$SOURCE_SHA" > "$STAGE/SOURCE_SHA"
  (builtin cd -- "$STAGE" && sha256sum "${FILES[@]}" > CHECKSUMS)
  if [[ -e "$RELEASE" || -L "$RELEASE" ]]; then
    # Earlier releases have no checksum receipt. Verify by exact comparison.
    [[ -d "$RELEASE" && ! -L "$RELEASE" ]] || exit 4
    for FILE in SOURCE_SHA "${FILES[@]}"; do
      [[ ! -L "$RELEASE/$FILE" ]] && cmp -s "$STAGE/$FILE" "$RELEASE/$FILE" \
        || { echo 'Installed release differs; preserved for review.'; exit 4; }
    done
  else
    mv "$STAGE" "$RELEASE"
  fi
fi
if [[ "$(readlink "$ROOT_DIR/current")" != "$RELEASE" ]]; then
  ln -s "$RELEASE" "$ROOT_DIR/.current-$$"
  mv -Tf "$ROOT_DIR/.current-$$" "$ROOT_DIR/current"
fi
python3 - <<'PY'
from pathlib import Path
import os,tempfile,time
rc=Path.home()/'.bashrc'
line='source "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_functions.sh"'
old=rc.read_text() if rc.exists() else ''
if line not in old.splitlines() and rc.is_symlink():
    print('Add this line to your shell startup file to load the shortcuts in new Termux sessions:')
    print(line)
elif line not in old.splitlines():
    backup=Path.home()/'.config/aaris-ai/repos/1476186335/install-backups'
    backup.mkdir(parents=True,exist_ok=True,mode=0o700)
    if rc.exists():
        dest=backup/('bashrc-'+str(time.time_ns()))
        dest.write_bytes(rc.read_bytes());dest.chmod(0o600)
    mode=(rc.stat().st_mode & 0o777) if rc.exists() else 0o600
    fd,name=tempfile.mkstemp(dir=rc.parent,prefix='.aaris-bashrc-')
    with os.fdopen(fd,'w') as f:
        f.write(old+('\n' if old and not old.endswith('\n') else '')+'\n# Aaris verified command launcher\n'+line+'\n')
        f.flush();os.fsync(f.fileno())
    os.chmod(name,mode);os.replace(name,rc)
PY
printf '%s\n' '✅ CF / MAIN / CD commands तैयार हैं।' \
  'Cloudflare के लिए CF, Codespace के लिए CD। Project repo बदलने के लिए MAIN OWNER/REPO [BRANCH]।'
