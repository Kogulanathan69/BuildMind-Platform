#!/usr/bin/env bash
# BuildMind V3 — WSL integration verification (Priority 6, items 1-14).
#
# Runs on a developer WSL machine with NuGet, Docker and Node access. Every stage writes its full log to $OUT and a
# PASS / FAIL / NOT_RUN line to $OUT/SUMMARY.txt. Nothing is marked PASS unless its command exited 0. A FAIL stops the
# stages that depend on it (reported NOT_RUN with the blocking stage). The offline shim (tests/BuildMind.V3.OfflineChecks)
# runs as its own clearly labelled stage and is never counted as the official xUnit result.
#
# Safety: uses a disposable MySQL container on 127.0.0.1:33079 only; refuses to run if BUILDMIND_MIGRATIONS_CONNECTION
# points anywhere else. Never touches the existing V2 database. No pushes. No paid providers (AI edit provider stays
# unconfigured unless you set CaptainIntegration__AiEdit__BaseUrl yourself to a local endpoint).
#
# Usage: tools/v3/wsl-verify.sh [--from N] [--only N] [--frontend ~/bm-v3/frontend]
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
FRONTEND="${FRONTEND:-$ROOT/../frontend}"
OUT="${OUT:-$ROOT/TestResults/v3-wsl-$(date -u +%Y%m%dT%H%M%SZ)}"
FROM=0; ONLY=""
while (($#)); do
  case "$1" in
    --from) FROM="$2"; shift 2 ;;
    --only) ONLY="$2"; shift 2 ;;
    --frontend) FRONTEND="$2"; shift 2 ;;
    *) echo "unknown argument $1" >&2; exit 2 ;;
  esac
done
mkdir -p "$OUT"
SUMMARY="$OUT/SUMMARY.txt"
: > "$SUMMARY"
declare -A RESULT

DB_PORT=33079
DB_CONTAINER=bm-v3-verify-db
DB_PASSWORD="disposable-$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')"   # per run, never written to disk
export BUILDMIND_MIGRATIONS_CONNECTION="Server=127.0.0.1;Port=$DB_PORT;Database=buildmind_v3_verify;User ID=bm;Password=$DB_PASSWORD"
API_URL="${API_URL:-http://127.0.0.1:5180}"
MIGRATION_NAME="AddV3PlanRevisionsArtifactsReviewsAndRules"
PREVIOUS_MIGRATION="${PREVIOUS_MIGRATION:-20261129181904_AddDurableJobsMustChangePasswordAndEntitlements}"   # set to the last V2 migration id for the rollback stage (see doc 13)

record() { # stage-number name status
  RESULT[$1]="$3"
  printf '%-3s %-46s %s\n' "$1" "$2" "$3" | tee -a "$SUMMARY"
}

stage() { # number name dependencies... -- command...
  local n="$1" name="$2"; shift 2
  local deps=()
  while [[ "$1" != "--" ]]; do deps+=("$1"); shift; done; shift
  if [[ -n "$ONLY" && "$n" != "$ONLY" ]] || ((n < FROM)); then return 0; fi
  for d in "${deps[@]}"; do
    if [[ "${RESULT[$d]:-}" != PASS ]]; then record "$n" "$name" "NOT_RUN (needs stage $d: ${RESULT[$d]:-not run})"; return 0; fi
  done
  echo "=== [$n] $name" | tee "$OUT/$n.log"
  if ( cd "$ROOT" && "$@" ) >> "$OUT/$n.log" 2>&1; then record "$n" "$name" PASS; else record "$n" "$name" "FAIL (see $n.log)"; fi
}

# --only/--from: earlier stages are assumed done by a previous run (their own SUMMARY lines are the evidence).
if [[ -n "$ONLY" || "$FROM" -gt 0 ]]; then for i in $(seq 0 15); do RESULT[$i]=PASS; done; fi

s_restore()      { dotnet tool restore && dotnet restore BuildMind.sln; }
s_build()        { dotnet build BuildMind.sln -c Debug --no-restore && dotnet build BuildMind.sln -c Release --no-restore; }
s_offline_shim() { cd tests/BuildMind.V3.OfflineChecks && dotnet run -c Release; }   # labelled: NOT official evidence
s_xunit()        { dotnet test BuildMind.sln -c Release --no-build --logger "trx;LogFileName=v3-official.trx" --results-directory "$OUT/trx"; }

s_db_up() {
  docker rm -f "$DB_CONTAINER" >/dev/null 2>&1 || true
  docker run -d --name "$DB_CONTAINER" -e MYSQL_RANDOM_ROOT_PASSWORD=yes -e MYSQL_DATABASE=buildmind_v3_verify \
    -e MYSQL_USER=bm -e MYSQL_PASSWORD="$DB_PASSWORD" -p 127.0.0.1:$DB_PORT:3306 mysql:8.4 >/dev/null
  for i in $(seq 1 60); do
    docker exec "$DB_CONTAINER" mysqladmin ping -h 127.0.0.1 -ubm -p"$DB_PASSWORD" --silent 2>/dev/null && return 0
    sleep 2
  done
  echo "MySQL not ready after 120 s"; return 1
}

guard_disposable() {
  [[ "$BUILDMIND_MIGRATIONS_CONNECTION" == *"Server=127.0.0.1;Port=$DB_PORT;Database=buildmind_v3_verify;"* ]] \
    || { echo "refusing: migrations connection is not the disposable verify database"; return 1; }
}

s_migration_generate() {
  guard_disposable || return 1
  if ls src/BuildMind.Infrastructure/Persistence/Migrations/*_"$MIGRATION_NAME".cs >/dev/null 2>&1; then
    echo "migration $MIGRATION_NAME already exists; checking the model has no pending changes"
    dotnet ef migrations has-pending-model-changes -p src/BuildMind.Infrastructure -s src/BuildMind.API && return 1 || return 0
  fi
  dotnet ef migrations add "$MIGRATION_NAME" -p src/BuildMind.Infrastructure -s src/BuildMind.API || return 1
  git status --short -- src/BuildMind.Infrastructure/Persistence/Migrations
  echo "REVIEW the generated migration: it must only CREATE the V3 tables (doc 13) and never alter V2 tables."
  ! grep -nE "DropTable|DropColumn|RenameColumn|AlterColumn" src/BuildMind.Infrastructure/Persistence/Migrations/*_"$MIGRATION_NAME".cs
}

s_migration_apply()    { s_db_up && guard_disposable && dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API; }
s_migration_rollback() {
  guard_disposable || return 1
  [[ -n "$PREVIOUS_MIGRATION" ]] || { echo "set PREVIOUS_MIGRATION to the migration before $MIGRATION_NAME"; return 1; }
  dotnet ef database update "$PREVIOUS_MIGRATION" -p src/BuildMind.Infrastructure -s src/BuildMind.API || return 1
  if docker exec "$DB_CONTAINER" mysql -ubm -p"$DB_PASSWORD" buildmind_v3_verify -Nse "SELECT table_name FROM information_schema.tables WHERE table_schema='buildmind_v3_verify' AND (table_name LIKE '%\\_v3' OR table_name LIKE 'regulation\\_rule\\_%')" | grep -q .; then
    echo "V3 tables still present after rollback"; return 1
  fi
  dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API
}

s_docker() { tools/captain/compose-verify.sh; }

s_python_token() {
  local secret="${BM_STATE:-$HOME/bm-v3/state}/secrets/python_internal_token"
  [[ -f "$secret" ]] || { echo "missing $secret (run deploy/portable/provision-python-secret.sh)"; return 1; }
  local mode owner; mode=$(stat -c %a "$secret"); owner=$(stat -c %U "$secret")
  echo "mode=$mode owner=$owner"
  [[ "$mode" == 600 || "$mode" == 400 ]] || return 1
  getfacl -p "$secret" 2>/dev/null | grep -qE '^(user|group):[^:]+:' && { echo "unexpected ACL entries"; return 1; }
  (cd python-services && python -m pytest -q)
}

s_api_up() {
  export Database__Enabled=true ConnectionStrings__BuildMind="$BUILDMIND_MIGRATIONS_CONNECTION"
  export BuildMind__V3__GenerationEngine=v3 BuildMind__V3__JurisdictionId=SYNTH-AUTHORITY-1
  # WP17: the credential-free provider, so the AI refinement path is exercised without a paid provider.
  export CaptainIntegration__AiEdit__Provider=deterministic-test
  export BuildMind__V3__Artifacts__StorageRoot="$OUT/artifact-store"; mkdir -p "$BuildMind__V3__Artifacts__StorageRoot"; chmod 700 "$BuildMind__V3__Artifacts__StorageRoot"
  nohup dotnet run --project src/BuildMind.API -c Release --no-build --urls "$API_URL" > "$OUT/api.log" 2>&1 &
  echo $! > "$OUT/api.pid"
  for i in $(seq 1 60); do curl -fsS "$API_URL/health/ready" >/dev/null 2>&1 && return 0; sleep 2; done
  echo "API not ready"; return 1
}

s_api_and_rules()   { s_api_up && python3 tools/v3/register_synthetic_rules.py "$API_URL"; }
s_journey()         { python3 tools/v3/v3_journey.py "$API_URL" --evidence "$OUT/journey"; }
s_benchmarks()      { (cd python-services && python ../tools/v3/benchmark.py --repeats 3 --json "$OUT/v3-benchmarks.json"); }

s_angular_live() {
  [[ -d "$FRONTEND" ]] || { echo "frontend not found at $FRONTEND"; return 1; }
  # Existing live specs against the running API (production build proxied to it). The V3 studio calls stay MOCK in
  # production builds until their contracts are flipped to VERIFIED with this run's journey evidence (doc 17).
  cd "$FRONTEND" && npm ci && npm run verify && npm run build &&
  BUILDMIND_API_PROXY="$API_URL" BUILDMIND_LIVE_API="$API_URL" \
    npx playwright test e2e/customer-live.spec.ts e2e/planning-journey-live.spec.ts --project=desktop-1280
}

s_security() {
  # unauthenticated, cross-user and malformed requests against the V3 surface (also covered inside the journey)
  local code
  for path in /api/v1/v3/reviews/assigned /api/v1/admin/v3/rules "/api/v1/v3/artifact-jobs/$(uuidgen)"; do
    code=$(curl -s -o /dev/null -w '%{http_code}' "$API_URL$path"); echo "$path anonymous -> $code"; [[ "$code" == 401 ]] || return 1
  done
  code=$(curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' --data '{' "$API_URL/api/v1/auth/login")
  echo "malformed JSON -> $code"; [[ "$code" == 400 ]] || return 1
  python3 tools/captain/mtls_tests.py --help >/dev/null 2>&1 || true
  grep -rnE "(api[_-]?key|password)\s*[:=]\s*['\"][^'\"]{8,}" src --include=*.cs --include=*.json | grep -v "Example\|Placeholder\|disposable" && return 1 || return 0
}

stage 0  "offline shim (NOT official evidence)"   -- s_offline_shim
stage 1  "official dependency restore"            -- s_restore
stage 2  "Debug + Release build (whole solution)" 1 -- s_build
stage 4  "EF migration generation (dotnet ef)"    2 -- s_migration_generate
stage 5  "migration apply (disposable MySQL 8.4)" 4 -- s_migration_apply
stage 6  "migration rollback + reapply"           5 -- s_migration_rollback
stage 3  "official xUnit (full solution)"         2 5 -- s_xunit
stage 7  "Docker integration (compose-verify)"    2 -- s_docker
stage 8  "Python internal-token permissions"      -- s_python_token
stage 9  "API (V3 mode) + synthetic rules"        3 5 -- s_api_and_rules
stage 13 "V3 journey (items 9, 11, 12, 13)"       9 -- s_journey
stage 10 "Angular live integration"               13 -- s_angular_live
stage 14 "security and authorization probes"      9 -- s_security
stage 15 "V3 performance benchmarks (measured)"   -- s_benchmarks

[[ -f "$OUT/api.pid" ]] && kill "$(cat "$OUT/api.pid")" 2>/dev/null || true
[[ "${KEEP_DB:-0}" == 1 ]] || docker rm -f "$DB_CONTAINER" >/dev/null 2>&1 || true
echo; echo "Summary: $SUMMARY"; cat "$SUMMARY"
grep -q "FAIL\|NOT_RUN" "$SUMMARY" && exit 1 || exit 0
