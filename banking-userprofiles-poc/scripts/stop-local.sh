#!/usr/bin/env bash
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
[ -f "$ROOT/logs/pids" ] || { echo "nothing to stop"; exit 0; }
while read -r pid; do kill "$pid" 2>/dev/null || true; done < "$ROOT/logs/pids"
: > "$ROOT/logs/pids"; echo "stopped"
