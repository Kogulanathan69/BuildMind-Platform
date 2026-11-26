# M3 STEP 56B-20 to 56B-24 readiness

Date: 2026-11-25
Owner: M3
Branch: `feature/m3-atomic-mysql-adapter`
Baseline HEAD: `19b33cedd1ebd9f4fbf1651ef202487d54b16687`
Production integration: NO-GO

This is an M3-owned local readiness record. It does not overwrite the shared task register or claim cross-member approval.

## STEP 56B-20 — Windows test recovery

The original Infrastructure run reported 1,241 passed and 96 failed. The failures were grouped and re-executed without changing code or system permissions.

| Root cause | Evidence | Result |
|---|---|---|
| Windows Event Log provider cannot write to the protected `.NET Runtime` source | Representative failures across Problem Details, readiness, startup validation, host filtering, request limits, constraint integrity and logging all contained the same `WindowsEventLog.WriteEntry` access-denied chain | A process-local `Logging__EventLog__LogLevel__Default=None` override produced 27/27 passes across six representative failure families. The corrected full run recovered these failures. |
| Real-Kestrel request-body test has class-order/connection-close sensitivity | `RequestBodyLimitTests.The_limit_applies_only_when_a_body_is_read` passed alone, but failed when the complete class/full suite ran because the remote host closed the connection while `HttpClient` buffered a 2 MiB POST response | Corrected full run: 1,344 passed, 1 failed. Isolated test: 1 passed. Full class: 29 passed, 1 failed. This is an M4-owned test portability issue; M3 did not modify it. |

The process-local override disables only the unavailable Windows Event Log sink for the test process. It does not disable product security, exception handling, assertions or other configured test log capture.

## STEP 56B-21/23 — independent persistence readiness

Implemented and kept unregistered:

- exact persisted-candidate lifecycle guard using `CandidateExpiryBoundary`;
- strict candidate-to-`PreparedRevisionSnapshot` reconstruction from locked persisted bytes;
- immutable `PlanRevisionRecord` mapping for Candidate Apply and Revision Append using provider-created revision identity, version and authoritative UTC time;
- final-confirmation record mapping using provider-created confirmation identity and authoritative UTC time;
- exact scope, parent, geometry, applicable-input, validation, actor and issue-code preservation.

No receipt payload, receipt write, replay result or reconciliation semantics were added. Candidate rejection and user expiration have exact locked-state/expiry guards but intentionally have no durable write implementation without the M4 protocol.

Focused final M3 persistence verification: **80 passed, 0 failed, 0 skipped**. The application contract runner, including the F02 production-isolation guard, passed **503/503** after the typed-request mapper correction.

## STEP 56B-22 — isolated HTTP evidence

The four M3 isolated HTTP suites were executed together:

- `PlanEditorEndpointContractTests`
- `AiEditProposalEndpointContractTests`
- `FinalPlanConfirmationEndpointContractTests`
- `RevisionHistoryIntegrationHostTests`

Result: **152 passed, 0 failed, 0 skipped**. These are authenticated isolated hosts with controlled application doubles. They verify request parsing, duplicate/malformed input rejection, actor binding, authorization behavior, safe status mapping and dependency-failure responses. They are not live MySQL end-to-end evidence.

## Seven-endpoint readiness matrix

| Endpoint | Source | Application service | Persistence | Production DI | Isolated HTTP | Live DB | Swagger | Remaining dependency | Verdict |
|---|---|---|---|---|---|---|---|---|---|
| POST `/projects/{projectId}/plans/{planId}/candidates` | Implemented | `EditValidationApplicationFacade` + `CandidatePreviewService` implemented | Provisional store contract only; atomic create provider absent. Preparation/record/lock components exist | Not registered; candidate gate fails closed | Verified in 152-test batch | Not verified | Not visible in default runtime | M2/M5 heads, M6 frozen evidence, M4 receipt protocol | BLOCKED |
| POST `.../candidates/{candidateId}/apply` | Implemented | `TrustedCandidateActionFacade` implemented | Locked reader, lifecycle guard and exact revision mapping exist; atomic revision/head/candidate/receipt write absent | Not registered | Verified in 152-test batch | Not verified | Not visible in default runtime | M4 atomic receipt/write protocol; M6 evidence authority | BLOCKED |
| POST `.../candidates/{candidateId}/reject` | Implemented | `TrustedCandidateActionFacade` implemented | Locked reader and lifecycle guard exist; atomic terminal-state + receipt write absent | Not registered | Verified in 152-test batch | Not verified | Not visible in default runtime | M4 atomic receipt/write protocol | BLOCKED |
| GET `.../versions` | Implemented | `PlanRevisionHistoryService` implemented | Real `MySqlPlanRevisionHistoryQuery` exists | Conditional Development-only registration with M1 auth + DB gates | Verified in 152-test batch | Verified against disposable MySQL in the 25-test live batch | Development OpenAPI document verified to contain the GET operation | Production registration approval | DEVELOPMENT READY / PRODUCTION NO-GO |
| GET `.../versions/{revisionId}` | Implemented | `PlanRevisionHistoryService` implemented | Real `MySqlPlanRevisionHistoryQuery` exists | Conditional Development-only registration with M1 auth + DB gates | Verified in 152-test batch | Verified against disposable MySQL in the 25-test live batch | Development OpenAPI document verified to contain the GET operation | Production registration approval | DEVELOPMENT READY / PRODUCTION NO-GO |
| POST `.../ai-edit/proposals` | Implemented | `AiEditApplicationFacade` + orchestration implemented | Candidate persistence remains provisional/non-atomic; real proposal provider not production-composed | Not registered | Verified in 152-test batch | Not verified | Not visible in default runtime | Approved AI provider, M6 validation, M4 atomic candidate persistence | BLOCKED |
| POST `.../confirm` | Implemented | `FinalPlanConfirmationApplicationFacade` implemented | Exact record mapper exists; atomic confirmation/lifecycle/receipt write absent | Not registered | Verified in 152-test batch | Not verified | Not visible in default runtime | M1 lifecycle, M4 receipt/write protocol, M5 snapshot publication, M6 evidence | BLOCKED |

## Exact cross-member requests

### M2 — confirmed land authority

**Status: BLOCKED — authoritative confirmed-land provider is not ready.**

M2 dependency update received 2026-11-25. Preliminary work is on `feature/m2-survey-land-d06`; persistence PR #105; JC-01 handoff commit `0c859b7`. Available preliminary components are `LandRevisionService.GetLatestAsync()`, persisted `LandRevision` geometry/hash/area/perimeter/schema version, and `LandRevisionService.PersistValidatedAsync()`.

The latest persisted land revision is not an authoritative confirmed revision and M3 must not treat it as one. The inspected preliminary model has no explicit confirmation state, approved CRS/immutable coordinate-frame identity, or transaction-compatible confirmed-head read/lock contract. M2 also reports integrated M6 Python geometry validation as pending. These components may be used only for read-only compatibility analysis; they do not unblock candidate creation, application, revision append, confirmation or production endpoint composition.

M3 still requires an authoritative persisted confirmed-land head read/lock contract for a project inside the protected transaction. It must return the exact confirmed boundary revision ID and immutable coordinate-frame identity, distinguish missing/stale/unauthorized without resource leakage, and define lock ordering relative to project authorization, plan head, requirements head and candidate. `GetLatestAsync()`, an interface, or a request-supplied land ID is not sufficient authority.

### M4 — durable mutation protocol

Approve one versioned receipt outcome-payload schema per operation (Candidate Create/Apply/Reject/Expire, Revision Append, Final Confirmation), including canonical serialization, durable outcome identity and safe disclosure fields. Specify atomic insert/read behavior, duplicate replay with matching fingerprint and historical authorization, conflicting replay rejection, unknown-commit classification, current-authorization reconciliation, lock order and exact transaction isolation. Confirm whether a receipt is inserted in the same transaction as every state mutation and how a unique-key race is resolved without retrying an unknown write.

**STEP 56B-32D inspection status (2026-11-26): BLOCKED for durable mutation writes.** PR #102 head `e8cef2a8e3d11a54631b0829712ba542d51928ac`, including migration/index correction `b12d069e65e156c7f0db760292a370c1f67df279`, defines the canonical receipt/candidate/confirmation tables and EF mappings. The receipt key is `(project_id, plan_id, operation_id)` and its persisted metadata includes operation, Fingerprint V1 profile/digest, actor, AuthorizationVersion, durable outcome ID, payload version/JSON and database timestamp. The current M3 branch carries an equivalent corrected schema tree through squash commit `a8331ad`.

The inspected M4 source does not define the content or canonical serialization of any operation-specific outcome payload, nor a production receipt write/read adapter, matching-duplicate replay, conflicting-fingerprint response, unknown-commit reconciliation service, unique-key race protocol or approved cross-feature lock order. PR #102 is not an ancestor of current `origin/develop` (`7047edb0a0f34b32863aa977dc4c31ba8152269d`). `M3MutationTransactionBoundary` proves only project-first owner/AuthorizationVersion locking inside an M4 transaction; it does not supply the missing receipt/reconciliation decisions. Therefore no `IAtomicPlanMutationPort` success path may be persisted yet.

Independent work completed without inventing that protocol: `M3CandidateTerminalTransition` performs exact persisted Reject and user Expire state transitions after the existing persisted guard and `CandidateExpiryBoundary`. STEP 56B-32C focused TRX evidence: **26 total, 26 executed, 26 passed, 0 failed, 0 not executed**. These transitions remain unregistered and are not durable success operations until M4 supplies the atomic receipt protocol.

### M5 — applicable requirements authority

Confirm `project_requirement_heads.current_revision_id` as the authoritative applicable requirements binding for M3 mutations, including missing/stale semantics and lock ordering. Confirm whether any design-method or report-facing snapshot identity must also be frozen. Existing M3 locked-head verification can consume the approved current revision; it will not infer applicability from request values.

### M6 — frozen validation evidence

Provide authoritative validation evidence containing independent `landRevisionId`, `requirementsRevisionId`, exact canonical geometry hash, validation ID, validator version, whole-microsecond UTC validation time, geometry validity, requirements result, regulatory evidence status, blocking flag and bounded issue codes. Define retrieval/verification authority and expiry/staleness rules. The existing `PlanValidationReferenceDto` lacks the independent revision bindings and issue codes required to construct `FrozenValidationEvidence` safely.

## Secure local MySQL handoff

The approved test contract requires a process-local `BUILDMIND_TEST_MYSQL` connection string for `bm_test`. It must use TLS and must not use `root`. The disposable helper ignores any database name, creates only `buildmind_test_<guid>`, and drops only the exact database it created.

For secure handoff without chat or Git, the user can create a Windows DPAPI-encrypted `SecureString` file outside the repository:

```powershell
Read-Host 'bm_test password' -AsSecureString |
  Export-Clixml -LiteralPath 'D:\BuildMind-Backups\secrets\bm-test-password.clixml'
```

After the path is confirmed, the test process can import the password, construct `BUILDMIND_TEST_MYSQL` in memory for that process only, run the approved tests, clear the environment variable and zero the unmanaged password buffer. The password is never printed or committed.

## STEP 56B-25 — live MySQL and Development OpenAPI evidence

The DPAPI-protected `bm_test` password was imported outside the repository and held only in memory. A process-scoped connection string used `127.0.0.1`, the non-root `bm_test` account and `SslMode=Required`. Neither the password nor the connection string was printed or persisted in the workspace.

The combined `M3AtomicFoundationMySqlTests`, `RevisionHistoryHttpMySqlTests` and `PlanRevisionHistoryMySqlTests` Release run passed **25/25**. This verified the atomic foundation, exact persisted-candidate lifecycle and revision bindings, database-authoritative UTC, row locking/concurrency, rollback and unchanged-state cases, plus both authorized Development revision-history HTTP endpoints against disposable MySQL.

Post-run audit evidence:

- TLS was negotiated by the live test connection.
- Zero `buildmind_test_<guid>` disposable databases remained.
- `BUILDMIND_TEST_MYSQL` was absent after each secure test/audit process.
- The unmanaged plaintext buffer was zeroed in `finally`.
- An isolated Development OpenAPI test passed **1/1** and showed exactly the two authorized revision-history GET paths; candidate, AI-edit and confirmation routes were absent.
- No production DI or endpoint registration was enabled.

## Current blockers and verdict

- Candidate Create: M2/M5 current heads, M6 frozen evidence and M4 receipt protocol.
- Candidate Apply/Reject/Expire, Revision Append and Final Confirmation: M4 receipt/write/reconciliation protocol; operation-specific authorities as listed above.
- Request-body portability failure: M4-owned test handoff.
- Production endpoint registration, DI activation and merge remain prohibited. STEP 56B-26 separately authorizes controlled feature-branch publication and Draft PR creation.

Production readiness remains **NO-GO**.

## Publication preparation

Pre-publication verification on 2026-11-25 found `origin` at `https://github.com/Kogulanathan69/BuildMind-Platform.git`, remote `develop` at `07636e1045a0d143fff48e085b6611b3a28a9397`, and no remote `feature/m3-atomic-mysql-adapter` branch at that time. STEP 56B-26 subsequently authorized a controlled commit, feature-branch push and Draft pull request; it did not authorize production activation or merge.

Proposed commit message:

```text
feat(m3): complete atomic persistence readiness verification
```

Proposed pull request title:

```text
feat(m3): complete atomic persistence readiness verification
```

Proposed pull request description:

```markdown
## Summary

- harden candidate preparation against exact persisted land, requirements and plan-head bindings
- add database UTC, locked candidate reads, persisted lifecycle guards and strict candidate-to-revision reconstruction
- add immutable mutation/confirmation record mapping without introducing receipt or replay semantics
- extend disposable MySQL coverage for lifecycle, revision identity, locking, concurrency, rollback and unchanged-state behavior
- verify the two authorized Development revision-history endpoints through live MySQL HTTP and OpenAPI tests

## Verification

- full solution Release build: PASS (0 warnings, 0 errors)
- focused M3 persistence: 80/80 PASS
- application contracts: 503/503 PASS
- isolated M3 HTTP contracts: 152/152 PASS
- live MySQL + HTTP integration: 25/25 PASS with TLS
- Development OpenAPI route verification: 1/1 PASS
- disposable MySQL cleanup: 0 databases remaining
- corrected full Infrastructure regression: 1,344 PASS, 1 FAIL

## Known failure

`RequestBodyLimitTests.The_limit_applies_only_when_a_body_is_read` passes alone but fails in the full class/suite when the real Kestrel connection closes while `HttpClient` sends the 2 MiB body. This is recorded for the M4-owned portability follow-up; no test was disabled or suppressed.

## Safety and scope

- no secrets or connection strings are included
- no migration, production DI/API activation or permanent database change
- durable receipts, replay and reconciliation remain blocked on the approved M4 protocol
- authoritative M2 land, M5 requirements and M6 validation dependencies remain explicit
- production integration remains NO-GO
```
