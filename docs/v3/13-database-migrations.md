# 13 — Database and Migrations (V3)

## Status: model changed, migration NOT generated (must be done on WSL)
Commit `8b6e9ad` adds two EF entities (namespace `Persistence.Configurations.RegulationV3`). The EF migration and model snapshot
were **not hand-written**: the snapshot must be produced by the EF tool, and a forged snapshot can block every future migration.
Until this step runs, `dotnet ef database update` reports pending model changes. The application does not migrate at startup.

### Procedure (WSL, against a disposable or backed-up database: no destructive operation)
```bash
set -euo pipefail
export BUILDMIND_MIGRATIONS_CONNECTION='<disposable DB connection string>'   # design-time factory variable
dotnet ef migrations add AddApprovedRuleVersionsV3 -p src/BuildMind.Infrastructure -s src/BuildMind.API
# review the generated Up/Down against the expected schema below, then:
dotnet ef migrations script <previous> AddApprovedRuleVersionsV3 -p src/BuildMind.Infrastructure -s src/BuildMind.API -o v3-rules.sql
dotnet ef database update -p src/BuildMind.Infrastructure -s src/BuildMind.API
```
Add the new migration to both registries (expected-set tests):
- `tests/BuildMind.Infrastructure.Tests/Persistence/PersistenceRegistrationTests.cs`:
  `("<timestamp>_AddApprovedRuleVersionsV3", ["regulation_rule_publication_events", "regulation_rule_versions"], ["fk_regulation_rule_publication_events_rule_versions", "fk_regulation_rule_versions_users_created_by"])`
- `tests/BuildMind.Persistence.IntegrationTests/BuildMindMigrationTests.cs`: same, with `=RESTRICT` suffixes on both FKs.

### Expected schema (additive only; existing tables untouched)
`regulation_rule_versions`: `id char(36)` PK · `rule_id varchar(100)` · `version int` · `category varchar(48)` · `payload_json mediumtext` ·
`payload_sha256 varchar(71)` · `synthetic tinyint(1)` · `publication varchar(16)` · `effective_from date` · `effective_to date null` ·
`reviewer_id varchar(120)` · `reviewed_on date` · `created_by char(36)` FK→`users(id)` RESTRICT · `created_at_utc datetime(6)` ·
`row_version bigint` (concurrency token) · unique `(rule_id, version)` · index `publication`.
`regulation_rule_publication_events`: `id char(36)` PK · `rule_version_id char(36)` FK→`regulation_rule_versions(id)` RESTRICT · `action varchar(16)` ·
`actor char(36)` · `at_utc datetime(6)` · `note varchar(500) null` · index `rule_version_id`.

### Rollback
`dotnet ef database update AddDurableJobsMustChangePasswordAndEntitlements` (drops only the two new tables), then `git revert 8b6e9ad`.
Runtime rollback without schema change: `BuildMind:V3:GenerationEngine=v2` (default).

## Still pending (M24)
Persistence of V3 geometry documents per revision (read-side upgrade route exists), land boundary provenance and north on
`land_revisions`, validation reports and export artifacts.


## Session 3 additions (generate with EF tooling on WSL — never hand-written)

New tables (configurations in `Persistence/Configurations/PlanV3/PlanV3Configurations.cs`, discovered by namespace):

| Table | Keys / constraints | Purpose |
| --- | --- | --- |
| `plan_revisions_v3` | PK id; unique (plan_id, revision); unique integrity_hash; FK owner → users, project → projects (restrict) | Immutable bm-geometry/3.x revisions (GENERATED/EDITED/REFINED) |
| `refinement_proposals_v3` | unique (owner_id, plan_id, proposal_id); row_version concurrency token | Validated refinement proposals and their decision state |
| `artifact_jobs_v3` | unique (owner_id, idempotency_key); index (state, next_attempt_at_utc, created_at_utc); version concurrency token | Server-side drawing jobs |
| `artifacts_v3` | FK job → artifact_jobs_v3, owner → users; index expires_at_utc | Artifact metadata (checksum, geometry hash, revision); bytes live in the blob store |
| `requirements_revisions_v3` | unique (project_id, revision) | bm-requirements/3.0 revisions with recorded conflicts |

Existing V1/V2 tables are not altered. Generate together with the session-2 rule-version tables:

```bash
set -euo pipefail
export BUILDMIND_MIGRATIONS_CONNECTION='Server=127.0.0.1;Port=3307;Database=buildmind_v3_scratch;User=root;Password=<disposable>'
dotnet tool restore
dotnet ef migrations add AddV3PlanRevisionsArtifactsReviewsAndRules \
  --project src/BuildMind.Infrastructure --startup-project src/BuildMind.API --output-dir Persistence/Migrations
dotnet ef migrations script --idempotent --project src/BuildMind.Infrastructure --startup-project src/BuildMind.API -o /tmp/v3.sql
dotnet ef database update --project src/BuildMind.Infrastructure --startup-project src/BuildMind.API
dotnet ef database update <PreviousMigrationName> --project src/BuildMind.Infrastructure --startup-project src/BuildMind.API  # rollback check
```
Review the generated migration against the table list above before applying; apply only to the disposable database.
Status: **BLOCKED** (BL-01) — not generated in the session environment.
