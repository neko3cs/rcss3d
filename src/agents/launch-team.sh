#!/usr/bin/env bash
set -euo pipefail

# .NET 11 エージェントを 1 チーム（既定 11 体）または 2 チーム対戦で一括起動するランチャー。
# 1 チーム内の異種タイプ制約（MaxRobotTypeCount=7, MinRobotTypesCount=3, MaxSumTwoRobotTypes=9）を満たすよう
# unum 1..11 に Type 0..3 を配分する。SIGINT / SIGTERM で全子プロセスを停止する。

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
BIN="${AGENT_BIN:-$SCRIPT_DIR/Rcss3d.Agent/bin/Debug/net11.0/Rcss3d.Agent}"
TEAM="FC-neko3cs"
OPPONENT=""
PLAYERS=11
INTERVAL="0.25"
EXTRA_ARGS=()

while [[ $# -gt 0 ]]; do
  case "$1" in
    --team)
      TEAM="$2"
      shift 2
      ;;
    --opponent)
      OPPONENT="$2"
      shift 2
      ;;
    --players)
      PLAYERS="$2"
      shift 2
      ;;
    --interval)
      INTERVAL="$2"
      shift 2
      ;;
    --)
      shift
      EXTRA_ARGS+=("$@")
      break
      ;;
    *)
      EXTRA_ARGS+=("$1")
      shift
      ;;
  esac
done

if [[ ! -x "$BIN" ]]; then
  echo "Error: agent binary not found at $BIN (run 'make agent-build' first)." >&2
  exit 1
fi

if ! [[ "$PLAYERS" =~ ^[0-9]+$ ]] || (( PLAYERS < 1 || PLAYERS > 11 )); then
  echo "Error: --players must be an integer in [1, 11]." >&2
  exit 1
fi

# unum:  1  2  3  4  5  6  7  8  9 10 11
TYPES=(0 0 0 0 1 1 1 2 2 3 3)

pids=()
cleanup() {
  for pid in "${pids[@]:-}"; do
    kill "$pid" 2>/dev/null || true
  done
  wait 2>/dev/null || true
}
trap cleanup INT TERM EXIT

launch_team() {
  local team="$1"
  shift
  local team_args=("$@")
  echo "Launching $team ($PLAYERS players)..."
  for ((i = 0; i < PLAYERS; i++)); do
    local unum=$((i + 1))
    local type="${TYPES[$i]}"
    "$BIN" --team "$team" --unum "$unum" --type "$type" --soccer ${team_args[@]+"${team_args[@]}"} ${EXTRA_ARGS[@]+"${EXTRA_ARGS[@]}"} >/dev/null 2>&1 &
    pids+=($!)
    sleep "$INTERVAL"
  done
}

launch_team "$TEAM"
if [[ -n "$OPPONENT" ]]; then
  launch_team "$OPPONENT" --no-draw
  echo "All $((PLAYERS * 2)) players launched ($TEAM vs $OPPONENT). Press Ctrl+C to stop."
else
  echo "All $PLAYERS players launched ($TEAM). Press Ctrl+C to stop."
fi

wait
