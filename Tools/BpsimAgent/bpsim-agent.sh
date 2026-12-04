#!/usr/bin/env sh
# Works on Linux, macOS, and Android Termux (python3 stdlib only, no pip install needed).
DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
export PYTHONIOENCODING=utf-8
exec python3 "$DIR/bpsim_agent.py" "$@"
