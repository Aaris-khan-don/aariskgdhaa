# Aaris interactive Termux shortcuts. Sourced by ~/.bashrc; never exported.
# Bash expands aliases while parsing the next compound command. Remove only
# these explicitly installed names before parsing their function definitions.
if [[ $- == *i* ]]; then
  unalias CCF CF cf MAIN CD cd GA 2>/dev/null || true
fi
if [[ $- == *i* ]]; then
  _aaris_control() {
    bash "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_controller.sh" "$@"
  }
  CCF() { _aaris_control cf "$@"; }
  CF() { _aaris_control cf "$@"; }
  cf() { _aaris_control cf "$@"; }
  MAIN() { _aaris_control main "$@"; }
  GA() {
    python3 -I "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_ga.py" "$@"
  }
  if ! type -t GH >/dev/null 2>&1; then
    function GH { GA "$@"; }
  fi
  CD() {
    if [[ $# -eq 1 && "$1" == resume ]]; then
      _aaris_control codespace --resume
    else
      _aaris_control codespace "$@"
    fi
  }
  cd() {
    if [[ $# -eq 0 ]]; then
      _aaris_control codespace
    elif [[ $# -eq 1 && "$1" == resume ]]; then
      _aaris_control codespace --resume
    elif [[ $# -eq 1 && ( "$1" == --status || "$1" == --resume || "$1" == --terminal ) ]]; then
      _aaris_control codespace "$1"
    elif [[ $# -eq 2 && "$1" == --terminal && "$2" == --detach-stale ]]; then
      _aaris_control codespace "$@"
    else
      builtin cd "$@"
    fi
  }
fi
