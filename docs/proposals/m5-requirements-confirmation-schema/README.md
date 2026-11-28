# M5 requirements confirmation schema reconciliation proposal

**Review only.** These Up/Down SQL files are a proposed additive schema package for M4, not a registered EF Core migration. Do not run the SQL against a shared, customer, or production database. The Down SQL destroys confirmation rows; it is tested only against disposable databases. No shared DbContext/model snapshot/migration history or DI registration is modified.

## Existing schema compatibility
The initial feature migration and RequirementRecordConfigurations establish requirement_revisions(project_id,id) as an alternate key and users(id) as a primary key. The proposed composite foreign key prevents a confirmation from referencing a different project's revision. The two actor foreign keys preserve confirmation/revocation referential integrity. The proposal uses CHAR(36) with utf8mb4_0900_ai_ci for FK columns, subject to verification against the migrated disposable schema and M4's canonical collation policy. Confirmation and revoke-operation identities remain binary ASCII UUID text. Existing primary/unique keys and lifecycle checks remain. The SQL files are exported from the exact candidate DDL and corresponding Down constant. Only permanent disposable tests execute these constants.

## Candidate lifecycle, not final policy
- Confirmation: exact current revision, actor, AuthorizationVersion, active trusted session, snapshot digest, server UTC, single confirmation per revision. Same identity may replay; conflicting identity cannot replace it.
- Revocation: terminal for that revision under the current proposal. Exact revoke operation may replay; another operation conflicts. No implicit reconfirmation of the revoked revision.
- Supersession: the requirements head advances; the previous confirmation is retained but cannot authorize the new revision. New revision needs its own explicit confirmation when policy requires it. No automatic revocation or transfer of confirmation is implied.
- Existing candidate project/session/head/confirmation transaction path is exercised with real MySQL. Interceptors observe project-lock commands and bounded wait windows. This does not establish a globally approved lock order, deterministic server lock telemetry, actual M3 mutation atomicity, or global deadlock freedom.
- M4 must reconcile composite FK types and collation, migration ID, EF mapping/snapshot, backup and recovery, retention, operation namespace, receipt/fingerprint persistence and unknown-commit reconciliation. Existing databases containing a prior candidate table require an explicit migration/retention decision; the proposed Up SQL intentionally fails on an existing table.
- M1/M2/M4 authoritative workflow, catalogue, land and session sources; M6 trusted validation provenance/freshness; M3 actual consuming mutations; Captain protected integration and M7 independent QA remain gates. Synthetic test dependencies are not production authority.

## Permanent acceptance cases
PA02 concurrent confirms; PA03 read versus revoke; PA04 revoke versus read; PA05 real requirements writer versus confirmation reader; PA06 revision supersession and retained old revoked row; PA07 cross-project/orphan/actor FK rejection; PA08 proposed Up-Down-Up; PA09 concurrent revoke and exact/conflicting replay. Existing PA01 fifteen scenarios remain unchanged. The full targeted filter also includes the prior 73 recovery/pooling regression cases.

## Reconciliation and CI
PR128 is a dependent draft until PR127's exact latest-head CI and Captain integration are verified. No force push, protected merge or CI workflow/security configuration changes. After parent merge, verify all ten reviewed PR127 files against develop, merge that baseline into the isolated PR128 worktree, repeat the 96-case targeted regression, and retarget PR128 only after exact remote SHA verification. CI must then finish on the current head; do not treat an empty stacked-base run list as success.
