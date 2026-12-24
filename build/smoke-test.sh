#!/usr/bin/env bash
# Starts a published HISA and checks that it keeps running and saves its first settings.
# Usage: smoke-test.sh <folder with HISA> [database it creates]
set -uo pipefail

cd "${1:?Pass the folder that contains HISA}" || exit 1
case "$(uname -s)" in
  Linux) database="${XDG_DATA_HOME:-$HOME/.local/share}/HISA/hisa.db" ;;
  *) database="$(cygpath -u "$LOCALAPPDATA")/HISA/hisa.db" ;;
esac
database="${2:-$database}"
# .NET reports no data folder at all when it does not exist yet, as in a bare container.
mkdir -p "$(dirname "$(dirname "$database")")"
python=""
for candidate in python3 python; do
  # Windows can have a python3 that only opens the Microsoft Store.
  if "$candidate" -c "import sqlite3" 2>/dev/null; then python="$candidate"; break; fi
done
[[ -n "$python" ]] || { echo "This check needs Python."; exit 1; }
log="$(mktemp)"

saved_settings() {
  "$python" - "$database" <<'PY'
import sqlite3
import sys

try:
    keys = {row[0] for row in sqlite3.connect(sys.argv[1]).execute("SELECT Key FROM Settings")}
except sqlite3.Error:
    keys = set()
# Written by the window and by the alert rules, so both the interface and the JSON code ran.
sys.exit(0 if {"Map.SelectedViewMode", "Alerts.Rules"} <= keys else 1)
PY
}

./HISA > "$log" 2>&1 &
pid=$!
for ((second = 1; second <= 90; second++)); do
  sleep 1
  if ! kill -0 "$pid" 2>/dev/null; then
    wait "$pid"
    echo "HISA stopped after $second seconds with exit code $?."
    cat "$log"
    exit 1
  fi
  if ((second >= 30)) && [[ -f "$database" ]] && saved_settings; then
    echo "HISA ran for $second seconds and saved its settings."
    [[ "$(uname -s)" == Linux ]] && ps -o rss= -p "$pid" | awk '{ printf "Memory in use: %d MB\n", $1 / 1024 }'
    kill "$pid"
    exit 0
  fi
done
echo "HISA is running but did not save its settings."
cat "$log"
kill "$pid"
exit 1
