#!/usr/bin/env bash
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
set -euo pipefail
ulimit -c 0

if (( EUID == 0 )) || [[ -z ${DISPLAY:-} || -z ${DBUS_SESSION_BUS_ADDRESS:-} ]]; then
  printf 'Use an unprivileged graphical session with D-Bus for the Fedora launch test.\n' >&2
  exit 1
fi

test -x /usr/bin/pw-record
test -x /usr/bin/pw-play

log=$(mktemp)
/usr/bin/aegis-node >"$log" 2>&1 &
process=$!

cleanup() {
  kill "$process" 2>/dev/null || true
  wait "$process" 2>/dev/null || true
  cat "$log"
  rm -f -- "$log"
}
trap cleanup EXIT

for ((attempt = 0; attempt < 120; attempt++)); do
  if ! kill -0 "$process" 2>/dev/null; then
    printf 'Aegis exited before opening its window.\n' >&2
    exit 1
  fi
  if xdotool search --onlyvisible --all --pid "$process" --name '^Aegis$' >/dev/null; then
    # Check again after startup events and the WebView child have time to run.
    sleep 4
    if kill -0 "$process" 2>/dev/null &&
      xdotool search --onlyvisible --all --pid "$process" --name '^Aegis$' >/dev/null; then
      printf 'Aegis opened its visible window and stayed running.\n'
      exit 0
    fi
    printf 'Aegis closed immediately after opening its window.\n' >&2
    exit 1
  fi
  sleep 0.25
done

printf 'Aegis did not open a visible window within 30 seconds.\n' >&2
exit 1
