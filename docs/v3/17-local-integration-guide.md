# 17 — Local Integration Guide (WSL): exact commands

All .NET work since `a192409` is uncompiled (see doc 21). Run in this order. Use a **disposable** database only.

## 0. Restore the milestone
```bash
mkdir -p ~/bm-v3 && cd ~/bm-v3
git clone /path/BuildMind-V3-backend.bundle -b feature/regulation-driven-architectural-v3 backend
git clone /path/BuildMind-V3-frontend.bundle -b feature/regulation-driven-architectural-v3-ui frontend
```

## 1. Compile and test .NET (Gate A for C#)
```bash
set -euo pipefail
cd ~/bm-v3/backend
dotnet tool restore                                   # dotnet-ef 10.0.12 from dotnet-tools.json
dotnet restore BuildMind.sln
dotnet build BuildMind.sln -c Debug   2>&1 | tee build-debug.log
dotnet build BuildMind.sln -c Release 2>&1 | tee build-release.log
dotnet test tests/BuildMind.Application.UnitTests   --filter SiteContextV3MapperTests
dotnet test tests/BuildMind.Infrastructure.Tests    --filter ApprovedRuleVersionStoreTests
# Full suite after step 2 (migration registry tests expect the new migration to exist):
```
`set -o pipefail` makes a failing `dotnet build` fail the `| tee` pipeline.

## 2. Disposable MySQL 8.4, migration generation, apply, rollback check
Never point these commands at the existing V2 database.
```bash
set -euo pipefail
cd ~/bm-v3/backend
docker run -d --name bm-v3-db -e MYSQL_ROOT_PASSWORD=disposable-root -e MYSQL_DATABASE=buildmind_v3 \
  -e MYSQL_USER=bm -e MYSQL_PASSWORD=disposable-bm -p 127.0.0.1:33079:3306 mysql:8.4
# wait for readiness (fails after ~120 s)
for i in $(seq 1 60); do
  docker exec bm-v3-db mysqladmin ping -h 127.0.0.1 -ubm -pdisposable-bm --silent && break
  [ "$i" = 60 ] && { echo "MySQL not ready" >&2; exit 1; }; sleep 2
done
# design-time EF factory reads this variable (BuildMindDesignTimeDbContextFactory.ConnectionVariable)
export BUILDMIND_MIGRATIONS_CONNECTION="Server=127.0.0.1;Port=33079;Database=buildmind_v3;User ID=bm;Password=disposable-bm"
# Generate FIRST: EF refuses `database update` while the model has pending changes.
dotnet ef migrations add AddApprovedRuleVersionsV3 -p src/BuildMind.Infrastructure -s src/BuildMind.API
git diff --stat -- src/BuildMind.Infrastructure/Persistence/Migrations
# Review: only two CreateTable calls (regulation_rule_versions, regulation_rule_publication_events) and their indexes/FKs
# (doc 13). Add the two registry entries (doc 13). Then apply all migrations to the empty disposable DB:
dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API
dotnet ef database update AddDurableJobsMustChangePasswordAndEntitlements -p src/BuildMind.Infrastructure -s src/BuildMind.API  # rollback check
dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API
dotnet test BuildMind.sln --logger "trx;LogFileName=v3.trx" 2>&1 | tee test.log
git add src/BuildMind.Infrastructure/Persistence/Migrations tests
git commit -m "feat(db): approved rule versions v3 migration"
```
If `DatabaseOptions.ValidateConnectionString` rejects the string (for example it requires TLS settings for non-loopback hosts),
follow its message. The host is loopback here.

### Running the API against the disposable DB
```bash
export Database__Enabled=true
export ConnectionStrings__BuildMind="$BUILDMIND_MIGRATIONS_CONNECTION"
export BuildMind__V3__GenerationEngine=v3 BuildMind__V3__JurisdictionId=SYNTH-AUTHORITY-1
dotnet run --project src/BuildMind.API
```
Rollback to V2: `export BuildMind__V3__GenerationEngine=v2` and restart.

## 3. Python secret (permanent fix) and services
```bash
BM_STATE=~/bm-v3/state deploy/portable/provision-python-secret.sh
setfacl -b ~/bm-v3/state/secrets/python_internal_token 2>/dev/null || true   # remove the old ACL repair
cd python-services && python -m pytest -q && cd ../rag-service && python -m pytest -q
```

## 4. Live synthetic V3 generation (labelled synthetic evidence only)
1. Start the API as in step 2 "Running the API" (`RealRuleActivationAuthorised` stays false).
2. Register the synthetic rules from `python-services/tests/v3/fixtures.py` (`synthetic: true`, document `SYNTHETIC-FIXTURE`)
   through `ApprovedRuleVersionStore.RegisterAsync` and publish them with `SetPublicationAsync` (admin endpoint pending; use a
   one-off integration test or the debugger).
3. Create a project, confirm land, set edge roles (`PUT /land/edges/{edgeId}/role`), confirm requirements, start generation.
4. Expect outcome `SUCCESS` with diagnostics including `SYNTHETIC_REGULATORY_EVIDENCE`, `REGULATION_CHECKS_REVIEW_REQUIRED`, and
   `BOUNDARY_NOT_SURVEY_VERIFIED`; or a truthful `NEEDS_REVIEW` reason code.
5. Rollback: `BuildMind__V3__GenerationEngine=v2`, restart; the next job uses the V2 path.

## 5. Frontend
```bash
cd ~/bm-v3/frontend && npm ci && npm run verify && npx playwright test
```

## 6. Clean up
`docker rm -f bm-v3-db`


## Session 3 additions

**0. Offline evidence first (no NuGet needed)**
```bash
set -euo pipefail
cd tests/BuildMind.V3.OfflineChecks && dotnet run -c Release   # expect "18 passed, 0 failed", exit 0
```
**1. Full build and tests** — as §1 above (`dotnet restore && dotnet build -c Debug && dotnet build -c Release && dotnet test`).
Fix compile errors in the IMPLEMENTED_UNVERIFIED files listed in doc 21 first; do not weaken tests.

**2. Migration** — doc 13, session 3 section (generate → review → apply to disposable DB → rollback check).

**3. Configuration for V3 artifacts** (development only; keep secrets out of files):
```bash
export BuildMind__V3__GenerationEngine=v3            # rollback: v2
export BuildMind__V3__JurisdictionId=SYNTH-AUTHORITY-1
export BuildMind__V3__Artifacts__StorageRoot=/var/lib/buildmind/artifacts   # writable by the API user only
pip install -r python-services/requirements.txt       # adds fonttools + uharfbuzz (drawing engine)
```
**4. Live journey** — register/login, project, land, north/frontage, PUT `/api/v1/v3/projects/{id}/requirements`, generate
(V3 job reports `algorithmVersion = bm-architectural-engine/3`), GET `/api/v1/v3/projects/{p}/plans/{plan}/revisions`,
POST `.../edits`, `.../refinements`, `.../refinements/{id}/confirm`, `.../artifact-jobs` (PDF_A3, PDF_A1, DXF, SVG),
GET `/api/v1/v3/artifact-jobs/{job}`, download each artifact, verify `sha256sum` equals the reported checksum and the
`X-BuildMind-Geometry-Hash` header equals the revision hash; a second user must get 404 on the same download URL.

**5. Frontend** — after step 4 succeeds, change the `customer.v3.*` contracts in `customer.contracts.ts` from MOCK to
VERIFIED with method, path and the evidence reference, then `npm run verify`.


## Session 4: one runner for all 14 items

```bash
cd ~/bm-v3/backend
export FRONTEND=~/bm-v3/frontend
# administrators for rule registration/publication (two different ADMIN accounts; never commit these)
export BM_ADMIN_EMAIL=... BM_ADMIN_PASSWORD=... BM_ADMIN2_EMAIL=... BM_ADMIN2_PASSWORD=...
# architect account for the review stage (bootstrap via the existing admin architect verification)
export BM_JOURNEY_ARCHITECT_TOKEN=... BM_JOURNEY_ARCHITECT_ID=...
tools/v3/wsl-verify.sh            # all stages; or --only N / --from N
cat TestResults/v3-wsl-*/SUMMARY.txt
```

| Item (directive) | Stage | What it runs |
| --- | --- | --- |
| 1 restore | 1 | `dotnet tool restore && dotnet restore BuildMind.sln` |
| 2 Debug/Release | 2 | `dotnet build -c Debug` and `-c Release` |
| 3 xUnit | 3 | `dotnet test BuildMind.sln` (trx under the run folder) — the offline shim is stage 0 and is NOT counted |
| 4 EF migration | 4 | `dotnet ef migrations add AddV3PlanRevisionsArtifactsReviewsAndRules`; fails if it drops/alters columns |
| 5 MySQL apply | 5 | disposable `mysql:8.4` on 127.0.0.1:33079 (random password, guarded connection string), `dotnet ef database update` |
| 6 rollback | 6 | update to `20261129181904_AddDurableJobsMustChangePasswordAndEntitlements`, assert V3 tables gone, reapply |
| 7 Docker | 7 | `tools/captain/compose-verify.sh` |
| 8 token permissions | 8 | secret mode 0600/0400, no ACL entries, python suite |
| 9 synthetic V3 generation | 9 + 13 | API in V3 mode, synthetic rules registered + published by two admins, generation journey |
| 10 Angular live | 10 | `npm ci && npm run verify && npm run build`, then the existing live specs (`customer-live`, `planning-journey-live`) through `serve-dist` proxied to the API; V3 screens become live only after the contract flip (next step) |
| 11 edits/revisions | 13 | edit → revision 2, stale 409, cross-user 404 |
| 12 artifacts/downloads | 13 | artifact job, sha256 + `X-BuildMind-Geometry-Hash`, cross-user 404, anonymous 401 |
| 13 full journey | 13 | `tools/v3/v3_journey.py` (evidence JSON + downloaded files in the run folder) |
| 14 security | 14 | anonymous 401 on V3/admin routes, malformed JSON 400, secret pattern scan |

The V2 database is never used: stage 5 refuses any connection string other than the disposable one.
