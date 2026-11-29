#!/usr/bin/env bash
set -Eeuo pipefail
SCRIPT_DIR="$(CDPATH= builtin cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
command -v python3 >/dev/null || { printf '%s\n' 'Python missing: pkg install python'; exit 2; }
# The controller selects the pinned release under its transaction lock.
exec python3 "$SCRIPT_DIR/switch_controller.py" "$@"
