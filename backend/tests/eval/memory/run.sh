#!/bin/bash
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
# Offline memory evaluation with a disposable PostgreSQL (see README.md). Touches no other container.
# Usage: run.sh <run-name> [<dotnet --filter>]   |   run.sh --cleanup
# Env: EVAL_OUT (output root, default $HOME/aegis-memory-eval), EVAL_ONLY (story ids), EVAL_LOGS (log dir),
#      AEGIS_MEMORY_EVAL_* (passed through, see README), DOTNET_HOME (cache for the SDK container).
set -u
WT=$(cd "$(dirname "$0")/../../../.." && pwd)
OUT=${EVAL_OUT:-$HOME/aegis-memory-eval}; LOGS=${EVAL_LOGS:-$OUT/logs}; DOTNET_HOME=${DOTNET_HOME:-$OUT/dotnet-home}
if [ "${1:-}" = "--cleanup" ]; then docker rm -f aegis-eval-pg aegis-eval-dotnet >/dev/null 2>&1; docker network rm aegis-eval-net >/dev/null 2>&1; echo cleaned; exit 0; fi
NAME=${1:?run name}; FILTER=${2:-FullyQualifiedName~MemoryEval}
mkdir -p "$OUT/$NAME" "$LOGS" "$DOTNET_HOME"
# One run at a time: the containers below are shared.
exec 9>"$OUT/run.lock"; flock 9
docker network inspect aegis-eval-net >/dev/null 2>&1 || docker network create aegis-eval-net >/dev/null
if ! docker ps --format '{{.Names}}' | grep -qx aegis-eval-pg; then
  docker rm -f aegis-eval-pg >/dev/null 2>&1
  docker run -d --rm --name aegis-eval-pg --network aegis-eval-net --memory 1g -e POSTGRES_PASSWORD=test -e POSTGRES_DB=aegis_eval_test postgres:16-alpine >/dev/null
  sleep 8
fi
CONN='Host=aegis-eval-pg;Database=aegis_eval_test;Username=postgres;Password=test;Pooling=false'
nice -n 10 docker run --rm --name aegis-eval-dotnet --network aegis-eval-net --cpus 3 --memory 4g --security-opt label=disable \
  --user "$(id -u):$(id -g)" -e HOME=/tmp/home -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  -e AEGIS_MEMORY_TEST_DATABASE="$CONN" -e AEGIS_MEMORY_EVAL=1 -e AEGIS_MEMORY_EVAL_OUT=/out/"$NAME" \
  -e AEGIS_MEMORY_EVAL_ONLY="${EVAL_ONLY:-}" -e AEGIS_MEMORY_EVAL_MODE="${AEGIS_MEMORY_EVAL_MODE:-scripted}" \
  -e AEGIS_MEMORY_EVAL_MODALITY="${AEGIS_MEMORY_EVAL_MODALITY:-text}" -e AEGIS_MEMORY_CLAIMS_ENABLED="${AEGIS_MEMORY_CLAIMS_ENABLED:-}" \
  -e AEGIS_MEMORY_EVAL_ANTHROPIC_KEY -e AEGIS_MEMORY_EVAL_OPENAI_KEY -e AEGIS_MEMORY_EVAL_BUDGET_USD="${AEGIS_MEMORY_EVAL_BUDGET_USD:-2}" \
  -v "$OUT:/out" -v "$DOTNET_HOME:/tmp/home" -v "$WT:$WT" -w "$WT" \
  mcr.microsoft.com/dotnet/sdk:8.0 dotnet test backend/tests/Aegis.Application.Tests/Aegis.Application.Tests.csproj --filter "$FILTER" > "$LOGS/$NAME.log" 2>&1
echo "exit=$? log=$LOGS/$NAME.log out=$OUT/$NAME"
grep -E "error [A-Z]+[0-9]+" "$LOGS/$NAME.log" | sed 's/\[\/.*//' | sort -u | head -20
grep -E "^\s+Failed [A-Za-z]" "$LOGS/$NAME.log" | head -30
grep -E "^(Passed|Failed)!" "$LOGS/$NAME.log"
