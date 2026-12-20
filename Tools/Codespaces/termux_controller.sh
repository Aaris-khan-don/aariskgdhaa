#!/usr/bin/env bash
set -Eeuo pipefail
SCRIPT_DIR="$(CDPATH= builtin cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
command -v python3 >/dev/null || { printf '%s\n' 'Python missing: pkg install python'; exit 2; }

# Saved-machine CD --resume and CD --terminal follow the reviewed release channel.
# The installer takes the common switch lock, verifies canonical numeric IDs
# and atomically publishes an immutable release. Never update CF or MAIN as a side effect.
refresh_cd_release() (
  umask 077
  local_root="$HOME/.local/share/aaris-termux/repos/1476186335"
  repo='sundamunda299-rok/Unity-Game-Aris'
  work="$(mktemp -d "${TMPDIR:-$PREFIX/tmp}/aaris-resume-update.XXXXXXXX")" || exit 75
  trap 'rm -rf -- "$work"' EXIT
  trap 'exit 130' INT
  trap 'exit 143' TERM
  opts=(-fsS --http1.1 --proto '=https' --connect-timeout 5 --max-time 12)
  fetch() {
    local ref="$1" path="$2" target="$3"
    curl "${opts[@]}" "https://raw.githubusercontent.com/$repo/$ref/$path" -o "$target" ||
      curl "${opts[@]}" -H 'Accept: application/vnd.github.raw+json' \
        "https://api.github.com/repos/$repo/contents/$path?ref=$ref" -o "$target"
  }
  if ! fetch main Tools/Codespaces/termux_release.json "$work/release.json"; then
    echo 'Release channel unavailable; using the installed verified controller.'
    exit 0
  fi
  release="$(python3 - "$work/release.json" <<'PY'
import json,re,sys
with open(sys.argv[1], encoding="utf-8") as f:
    r=json.load(f)
if (r.get("schema") != 1 or r.get("repository_id") != 1476186335
        or r.get("owner_id") != 362433507
        or not re.fullmatch(r"[0-9a-f]{40}", str(r.get("source_sha","")))
        or not re.fullmatch(r"[0-9a-f]{64}", str(r.get("installer_sha256","")))):
    raise SystemExit("Invalid reviewed CD release manifest")
print(r["source_sha"], r["installer_sha256"])
PY
)" || exit 4
  read -r sha digest <<< "$release"
  if [[ "$(cat "$local_root/current/SOURCE_SHA")" == "$sha" ]]; then
    exit 0
  fi
  echo 'CD: installing reviewed compatible controller update.'
  fetch "$sha" Tools/Codespaces/install_termux_commands.sh "$work/installer.sh" || exit 75
  printf '%s  %s\n' "$digest" "$work/installer.sh" | sha256sum -c --status || {
    echo 'CD release installer checksum mismatch; existing state preserved.'
    exit 4
  }
  bash -n "$work/installer.sh" || exit 4
  AARIS_INSTALL_BUNDLE_DIR='' AARIS_INSTALL_SHA="$sha" bash "$work/installer.sh" || exit $?
)
if { [[ $# -eq 2 && "$1" == codespace && ( "$2" == --resume || "$2" == --terminal ) ]] ||
     [[ $# -eq 3 && "$1" == codespace && "$2" == --terminal && "$3" == --detach-stale ]]; } &&
   [[ -n "${PREFIX:-}" && -z "${PD_CONTAINER:-}" ]] &&
   command -v pkg >/dev/null &&
   [[ -f "$HOME/.local/share/aaris-termux/repos/1476186335/current/SOURCE_SHA" ]]; then
  refresh_cd_release || exit $?
  SCRIPT_DIR="$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces"
fi
# Controller reconciles the saved journal under the same transaction lock.
if [[ $# -eq 2 && "$1" == codespace && ( "$2" == --resume || "$2" == --terminal ) &&
      -s "$HOME/.config/aaris-ai/repos/1476186335/ga-selection.json" ]]; then
  python3 "$SCRIPT_DIR/switch_controller.py" "$@" || exit $?
  # Revalidate the selection after CD releases the lock. Never block a
  # successful terminal handover on an optional, noninteractive recovery.
  python3 -I "$SCRIPT_DIR/termux_ga.py" recover </dev/null ||
    echo 'GA · ऑडिट की स्थिति के लिए GA status चलाएँ।' >&2
  exit 0
fi
exec python3 "$SCRIPT_DIR/switch_controller.py" "$@"
