# M5 persisted requirements authority candidate (STEP137-138)

Status: proposed, isolated feature branch; production activation NO-GO.

## Persistence and lifecycle
- Exact current requirements revision is read through the existing M5 applicability guard; digest computed from the persisted immutable snapshot.
- Confirmation ID, revision, revision number, digest, actor, authorization version and server UTC timestamp persisted in a proposed isolated table.
- Same confirmation ID on the same still-current revision is an exact duplicate; different ID is conflict. Revocation requires exact confirmation ID and a unique revoke operation ID. Exact revocation replay is accepted; conflicting replay fails closed.
- Proposed lifecycle: revocation is terminal for that revision, and authorization version changes invalidate the observation. Reconfirmation on the same revision, ownership transfers, foreign keys, global operation namespaces, and historical reconciliation require joint decisions. No canonical migration or shared schema edits are supplied.
- DDL is embedded in the candidate and is executed ONLY by the permanent tests after creation of a unique disposable database. M4 must reconcile the proposed schema (including FK types/indexes, canonical migrations, down migration and receipt protocol) before adoption. No direct public API or DI activation.

## Transaction and authority boundary
- Caller owns ReadCommitted; candidate locks existing project authorization, account session, requirements head and confirmation row. When consumed by M3, caller must already hold the applicable project/session locks before calling the existing gate (which locks the requirements head). This is a proposal, not a declaration of global lock order.
- Readiness composition reuses the actual persisted requirements snapshot and existing readiness evaluator. Catalogue, confirmed land, workflow eligibility, operation-specific policy and trusted validation remain explicitly server-owned dependencies. Test fixtures supply synthetic values only; they never certify production authority.
- The existing M5 joint gate enforces exact operation/revision/policy and validation confirmation binding. The external dependency adapter cannot substitute a fake confirmation. Revoked/invalid authority is fail-closed.
- M6 freshness and invalidation, authorization/receipt reconciliation (including unknown commits and concurrent revocation versus consuming mutation), real catalogue/land/workflow providers, and final M3 mutations require joint integration. This candidate must not be activated before that verification.

## Test coverage
15 proposed permanent live MySQL cases: persistence/replay, absence, wrong session/actor/version, conflicting confirmation, revoke and revoke replay, rollback confirmation and revocation, stale revision, digest tampering, gate with persisted confirmation, fake external confirmation ignored, missing external authority, ineligible workflow. The M3 session-aware reject boundary is reused only as a transaction test harness, not proof of a final-confirmation endpoint. All other data is synthetic and isolated.
