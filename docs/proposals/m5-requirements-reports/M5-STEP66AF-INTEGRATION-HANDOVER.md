# M5 STEP66A-F combined integration evidence and owner decision request

M5 tested baseline: faac56a339b29e6bed3ec42564f6a2f3f562f8f9
Develop baseline: 7047edb0a0f34b32863aa977dc4c31ba8152269d
Separate authentication candidate: PR #111 at c9f313741d048c67f1c5740825653d3210a3eabd (not integrated; independent security review still required).
STEP66A exact test patch SHA256: 3238E7F1A712565B422429425A7D8FC808B8E227EF5B1B01B840A00AF5BA1A20
New test blob: a9c324db31f1cf3ddea02fd830d0200c3eb5ebbb
Synthetic PDF SHA256: 6393173A5A87938A8AA22708E27F9243BEBBA0A597AA38B74AB678A1498D9721

## Fresh isolated regression on the combined source

- 66A: 5 new canonical requirements-head/isolated receipt compatibility tests.
- 66B: 13 catalogue snapshot tests (synthetic policy only).
- 66C: 29 cross-member readiness tests (missing authority fails closed).
- 66D: 6 real PDF / isolated MySQL tests.
- 66E: 9 G12 consent tests using synthetic grants.
- 66F: 16 signed-JWT isolated HTTP tests and 3 non-Testing registration rejection cases.
- Total: 81 passed, 0 failed, 0 skipped. Dedicated MySQL 8.4.13 TLS and schema/fixture cleanup verified.
- Historical STEP66A: 26/26 verified, not added to the fresh total. Of these, 5 are repeated in the fresh combined batch; 21 earlier cases are retained, not rerun locally here.

## Required owner decisions (not approved by this document)

| Step | Current integration boundary | Required authoritative input / action | Owners |
|---|---|---|---|
| 66A | Canonical revision/head, isolated receipt only | Approve exact operation scope, fingerprint profile, outcome payload, transaction/lock order, versioned receipt schema and migration; provide canonical adapter and current-authority reconciliation | M4 + M5 + M1 + M3 |
| 66B | Hash-bound snapshot candidate, synthetic fixture | Publish approved catalogue values, source hash, schema/version, effective date, project applicability, change and invalidation policy; approve trusted provider | M5 + Captain/Product |
| 66C | Consistency checks only; no dispatch | M1 current project/session authority; M2 persisted confirmed land and CRS/frame; M3 current head and confirmation; M6 authoritative validation/generation contract and source revision binding; M7 reviewed regulatory evidence; M4 consistent read plus atomic freshness recheck | M1/M2/M3/M4/M6/M7 + M5 |
| 66D | Actual PDF renderer, private isolated artifact and MySQL fixture | Approve persisted M3 confirmation lookup, canonical report reservation/receipt CAS, bounded private storage, recovery and owner reauthorization/download; prove post-crash handling | M3/M4/M5 |
| 66E | Synthetic recipient grant; no actual sharing | Approve G12 directory, recipient eligibility, explicit consent scope, policy version, expiry/retention, withdrawal/release cutoff, canonical request/consent/outbox and delivery authorization | Captain/Product + M4/M5/M7 |
| 66F | Isolated Testing HTTP only, production gate remains closed | Approve above authoritative dependencies, complete independent security acceptance, explicit DI/lifetime/route gate, safe HTTP errors and unknown outcome semantics; runtime end-to-end acceptance before activation | Captain + M1/M4/M5 |

### Acceptance response requested

For each relevant row, respond AGREED / REVISE / BLOCKED, cite exact contract path + commit, assign implementation/test owner and provide remaining acceptance evidence. No silence-as-approval. Existing INT-01 through INT-10 decision pack remains the proposal register. No competing schema, fake catalogue, synthetic eligibility in product host, external delivery or automatic activation.

## Canonical receipt detailed handover

# STEP66A - M4/M5/M3 canonical persistence handover

## Verified source boundaries (pinned develop 7047edb; M5 faac56a)
- M4 PR102 adds atomic_plan_mutation_receipts, keyed by project_id, plan_id, operation_id, with a PlanRecord FK and six M3 operation types. Not an M5 receipt schema. Do not invent PlanId or widen it without M4 approval.
- M4 RequirementRevisionRepository writes canonical revisions and heads; its protected overload has actor/version lock and its own TransactionRunner, but no receipt. No nested transaction wrapper.
- M5 isolated receipt adapter already uses canonical revision/head records and the project-first lock, with disposable-only receipt schema. M3 locked head guard consumes the same head. Existing compatibility is not production authorization.

## Proposed shared decisions for M4 approval (not approved)
1. M5 operation type, globally unique vs project-scoped OperationId, actor/version binding and uniqueness constraints; no PlanId dependency.
2. One agreed versioned canonical fingerprint profile, distinguishing stable client intent from server-generated revision/time; do not silently substitute the draft profiles.
3. Versioned immutable outcome payload, exact revision binding and corruption checking (including valid-but-wrong revision substitution), FK/index/delete/retention policy.
4. One transaction: trusted actor, project row lock, receipt check, expected head CAS, immutable revision, receipt and head commit. No nested TransactionRunner; no out-of-transaction partial write.
5. Matching replay returns the historical revision, not current head; conflicting fingerprint denied; current authority rechecked before receipt disclosure; unknown commit reconciled, missing receipt never proves not dispatched; no blind retry.
6. M3 consumes canonical current head under the same project-first lock. Define missing/stale/unauthorized and lifecycle writer ordering with M1/M3/M4/M5. A historical receipt is not applicable-input authority.
7. M4 owns canonical EF model, migration, rollback/restore, registration and disposable live acceptance; M5 owns orchestration and test evidence. No real production or shared schema change.
8. Existing HTTP candidate generates a new OperationId per request and may reject stale head before replay; HTTP retry idempotency is not established. Approve operation-id transport/lifecycle before exposing it.
9. Command-bound reconciliation can reject a substituted existing revision; bare isolated reconciliation does not independently reconstruct the entire original command. Canonical receipt integrity must close this gap.

## Review requested
M4: publish exact approved schema/receipt adapter/fingerprint/profile/transaction contract paths and commit; confirm migration ownership. M3: confirm canonical current-head applicability and lock order. M1: confirm lifecycle authorization/version writer. Captain: coordinate decision and approve shared contract. Isolated development GO; protected integration HOLD; production NO-GO.

## Status

Isolated development and tests PASS. Canonical receipt and authoritative providers remain BLOCKED. This test/docs publication does not make the isolated adapters production-ready. Protected-branch integration HOLD; production NO-GO.