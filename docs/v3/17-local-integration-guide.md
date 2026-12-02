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
cd ~/bm-v3/backend
dotnet restore BuildMind.sln
dotnet build BuildMind.sln -c Debug 2>&1 | tee build-debug.log
dotnet build BuildMind.sln -c Release 2>&1 | tee build-release.log
dotnet test BuildMind.sln --logger "trx;LogFileName=v3.trx" 2>&1 | tee test.log
dotnet test tests/BuildMind.Application.UnitTests --filter SiteContextV3MapperTests
dotnet test tests/BuildMind.Infrastructure.Tests --filter ApprovedRuleVersionStoreTests
```
Expected until step 2: migration-registry tests may report the model change; that is the pending migration, not a regression.

## 2. Disposable MySQL 8.4 and migration generation
```bash
docker run -d --name bm-v3-db -e MYSQL_ROOT_PASSWORD=disposable-root -e MYSQL_DATABASE=buildmind_v3 \
  -e MYSQL_USER=bm -e MYSQL_PASSWORD=disposable-bm -p 33079:3306 mysql:8.4
export ConnectionStrings__BuildMind="Server=127.0.0.1;Port=33079;Database=buildmind_v3;User=bm;Password=disposable-bm;SslMode=Required"
dotnet tool restore
dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API            # existing 26 migrations
dotnet ef migrations add AddApprovedRuleVersionsV3 -p src/BuildMind.Infrastructure -s src/BuildMind.API
# review Up/Down against docs/v3/13-database-migrations.md (two additive tables only), add the two registry entries, then:
dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API
dotnet ef database update AddDurableJobsMustChangePasswordAndEntitlements -p src/BuildMind.Infrastructure -s src/BuildMind.API  # rollback check
dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API
git add src/BuildMind.Infrastructure/Persistence/Migrations tests && git commit -m "feat(db): approved rule versions v3 migration"
```
(Use the project's real configuration key for the connection string if it differs; see `docs/captain-development/DATABASE-SETUP.md`.)

## 3. Python secret (permanent fix) and services
```bash
BM_STATE=~/bm-v3/state deploy/portable/provision-python-secret.sh
setfacl -b ~/bm-v3/state/secrets/python_internal_token 2>/dev/null || true   # remove the old ACL repair
cd python-services && python -m pytest -q && cd ../rag-service && python -m pytest -q
```

## 4. Live synthetic V3 generation (labelled synthetic evidence only)
1. Start the API with `BuildMind__V3__GenerationEngine=v3` and `BuildMind__V3__JurisdictionId=SYNTH-AUTHORITY-1`
   (`RealRuleActivationAuthorised` stays false).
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
