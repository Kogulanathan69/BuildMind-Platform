# Architectural V2 — local integration (WSL backend + Windows frontend)

Nothing was pushed. Both branches travel as **git bundles** (full history, verifiable) with patch files as
a fallback. Only the **Python service** changed in the backend; the .NET API, database schema and
migrations are unchanged, so only the `python-services` image needs rebuilding.

| Repo | Branch | Base (develop) | Final |
| --- | --- | --- | --- |
| BuildMind-Platform | `feature/architectural-intelligence-v2` | `0cb1a84` | see `git log -1` in the bundle (listed in the delivery report) |
| BuildMind-Platform-Frontend | `feature/professional-architectural-plans-v2` | `33a53e9` | see the delivery report |

Dependencies added: frontend `three@0.181.0` (MIT, lazy-loaded 3D viewer) and `@types/three@0.181.0` (dev); backend **none** (backend uses the pinned `shapely` already in `requirements.txt`;
frontend PDF/DXF/SVG writers are dependency-free). Environment variables: none required.
Optional rollback switch: `BM_GENERATION_ENGINE=legacy` on the python-services container.

## 1. Protect the catalogue fix first (WSL)

```bash
cd /home/buildmind/bm-integration-20261201
git status --short                      # the 5 catalogue files + CaptainLocalIntegration.cs should show
git branch --show-current               # expected: fix/customer-requirements-catalogue
git add <the catalogue files listed in status>
git commit -m "fix(requirements): customer requirements catalogue endpoint"   # your own commit, not pushed
git stash list                          # keep any stashes as they are
```

## 2. Import the backend branch

```bash
cp /mnt/c/Users/kogul/Downloads/buildmind-backend-arch-v2.bundle /tmp/
git bundle verify /tmp/buildmind-backend-arch-v2.bundle
git fetch /tmp/buildmind-backend-arch-v2.bundle \
  feature/architectural-intelligence-v2:feature/architectural-intelligence-v2
git switch feature/architectural-intelligence-v2
git log --oneline 0cb1a84..HEAD         # 6 commits, author Kogulanathan
# Optional: run catalogue fix + architecture together on a scratch branch
git switch -c integration/arch-v2-with-catalogue
git merge --no-ff fix/customer-requirements-catalogue   # files do not overlap; conflicts are not expected
```

Patch fallback: `git am /tmp/backend-patches/*.patch` on a branch created from `0cb1a84`.

## 3. Python checks (non-root user)

```bash
cd python-services
python3 -m venv .venv && . .venv/bin/activate
pip install -r requirements-dev.txt
python -m pytest -q                                   # expect all pass incl. the 2 OCR sandbox tests (non-root)
python -m pytest -q tests/architecture -v             # 30 architectural tests
```

## 4. .NET checks (never run in the cloud session)

```bash
cd /home/buildmind/bm-integration-20261201
dotnet restore BuildMind.sln
dotnet build BuildMind.sln -c Debug && dotnet build BuildMind.sln -c Release
dotnet test tests/BuildMind.Application.ContractTests
dotnet test tests/BuildMind.Application.UnitTests
dotnet test tests/BuildMind.Infrastructure.Tests
dotnet test tests/BuildMind.Requirements.Tests
dotnet test tests/BuildMind.Reports.Tests
dotnet test tests/BuildMind.Workflow.Tests
```

Expected: unchanged results (no C# changed). If a .NET test asserts the old engine's exact output,
record it — do not weaken it — and send the failing name.

## 5. Rebuild and restart only python-services

```bash
docker compose -p bm-integration-20261201 ps          # note the compose files the project uses
docker compose -p bm-integration-20261201 -f <same compose files> build python-services
docker compose -p bm-integration-20261201 -f <same compose files> up -d --no-deps python-services
curl -s http://127.0.0.1:5282/health
curl -s -o /dev/null -w "%{http_code}\n" http://127.0.0.1:5282/health/ready   # RAG may stay Degraded (no corpus) — expected
```

Rollback without rebuilding: add `BM_GENERATION_ENGINE=legacy` to the python-services environment and
`up -d --no-deps python-services`; or switch back to your previous branch and rebuild.

## 6. Frontend (Windows, PowerShell)

```powershell
cd C:\Users\kogul\Documents\BuildMind-Frontend-V3
git status                                   # keep public/config.json (Mapbox, apiBaseUrl) untouched
git stash list                               # keep existing stashes
git bundle verify $HOME\Downloads\buildmind-frontend-arch-v2.bundle
git fetch $HOME\Downloads\buildmind-frontend-arch-v2.bundle feature/professional-architectural-plans-v2:feature/professional-architectural-plans-v2
git switch feature/professional-architectural-plans-v2     # if local changes block the switch: git stash push -m "local-config", switch, git stash pop
npm ci
npm run verify
npm start -- --port 4300
```

The branch is based on `develop`, not on `feat/premium-customer-experience-v3`; to demo both together,
`git switch -c demo/v3-plus-arch feat/premium-customer-experience-v3` then
`git merge --no-ff feature/professional-architectural-plans-v2` (only `plan-*` files, `tokens.css`,
`components.css`, the generation page and one mock overlap; resolve by keeping both sides).

## 7. Live verification (fills Group N)

Follow `ARCHITECTURAL-V2-DEMO-GUIDE.md` with a disposable project. Evidence to keep:
browser network log (`/generation-jobs`, `/candidates`, `/plans/...`), and

```sql
SELECT id, status, algorithm_version, created_at_utc FROM generation_jobs ORDER BY created_at_utc DESC LIMIT 3;
SELECT job_id, ordinal, JSON_EXTRACT(metrics_json,'$.floorAreaM2') FROM generation_candidates
  WHERE job_id = '<new job id>';
```

(adjust column names to the actual schema; read-only queries only). Do not touch job `a3ac3b01…`.
