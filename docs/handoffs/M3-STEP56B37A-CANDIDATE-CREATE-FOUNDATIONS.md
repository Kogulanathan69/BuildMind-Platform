# M3 STEP 56B-37A — Candidate Create foundations and joint contract proposal

Date: 2026-11-26
Owner: M3
Baseline: `origin/develop` `30a54ba47ce1ccda5b73d827c156219a305a4b9d`
Runtime status: **BLOCKED / fail closed**
Production activation: **NO-GO**

This handoff records independently implemented M3 preparation hardening and the
minimum joint contracts required before Candidate Create may persist. It does
not approve a shared contract, activate DI, or claim authoritative runtime
integration.

## 1. Independently implemented preparation boundary

`CandidatePreviewService.PrepareWithoutPersistenceAsync` continues to perform
all compute and external validation work before any protected database
transaction. A successful result is now passed through
`CandidatePreparationInvariantGuard`, which freezes it into the already
existing `PreparedCandidateSnapshot` type.

The guard verifies:

- nonempty candidate, actor, land and requirements identities;
- exact project, plan, actor, base revision and command bindings;
- Pending state and strictly increasing UTC microsecond timestamps;
- strict plan-geometry deserialization and canonical SHA-256 consistency;
- exact geometry project, plan, land and requirements bindings;
- validation identity, known regulatory status and exact geometry hash;
- mutation-safe validation (`GeometryValid` and no blocking issues); and
- a defensive copy of preparation diagnostics, kept separate from authoritative
  validation issue evidence.

The result exposes both the existing provisional `CandidatePreviewSnapshot`
and the immutable `PreparedCandidateSnapshot`. It remains **untrusted for
persistence** until the observations below are re-established in the same
protected transaction as the candidate and receipt writes.

## 2. Prepared Candidate handoff proposal (review required)

No sealed public shared contract was changed in this step. The following is the
proposed minimum handoff from application preparation to the atomic provider.

| Value | Preparation source | Trust at handoff | Required protected-transaction check |
|---|---|---|---|
| Project, plan, actor | trusted route/current user | identity intent only | active session, ownership and `AuthorizationVersion` under lock |
| Operation ID and fingerprint | existing `MutationFingerprintProfileV1` | canonical intent | exact receipt identity/fingerprint comparison |
| Command ID/payload | strict Plan Editor command | immutable intent | command ID must match persisted candidate |
| Base revision | current plan observed during preparation | provisional observation | lock plan and match exact head and input revisions |
| Land revision | `IConfirmedLandRevisionPort` | provisional observation | lock authoritative confirmed-land head and confirmation; reject missing, stale or revoked |
| Requirements revision | authorized requirements read | provisional observation | lock head, retrieve exact immutable snapshot, verify readiness/confirmation/revocation |
| Geometry JSON/hash | server compute result | immutable prepared value | recompute canonical hash and verify exact scope/bindings |
| Validation evidence | trusted validation source/verifier | immutable evidence claim | verify identity, geometry hash, land/requirements bindings, freshness and revocation |
| Warning/critical state | validation summary plus diagnostics | prepared disclosure | enforce approved warning policy; critical/blocking state must fail |
| Prepared timestamps | trusted `TimeProvider` | freshness hint only | replace creation time with authoritative database UTC; apply approved lifetime/expiry rule |

### Contract decision needed

The current `CandidateCreateMutationRequest` contains canonical command intent
but not a prepared candidate. The joint contract must choose one of these
reviewed approaches:

1. add an immutable prepared-candidate member/factory to the sealed request; or
2. approve a separate, narrowly scoped preparation handoff consumed by the
   existing atomic provider.

The handoff must not accept frontend actor, authority, validation or readiness
assertions. M3 does not recommend injecting the concrete preview service into
Infrastructure or using a service locator.

The current validation DTO has only summary evidence and no authoritative issue
identity/source references. Compute diagnostics remain separate and are not
promoted into `FrozenValidationEvidence.IssueCodes`; doing so would fabricate
M6/M7 evidence provenance.

## 3. Candidate Create receipt protocol proposal (M4 review required)

Reuse the canonical key `(project_id, plan_id, operation_id)`, receipt table,
`AtomicReceiptOperation.CandidateCreate`, fingerprint profile V1 and
`M3ReceiptIdentityGuard`.

### Proposed payload V1

The receipt should contain only immutable outcome disclosure required for safe
replay, with the candidate row remaining the full canonical snapshot:

- `version = 1`
- `operation = "CandidateCreate"`
- `projectId`, `planId`, `candidateId`
- `stateAtCreation = "Pending"`
- exact `baseRevisionId`, `landRevisionId`, `requirementsRevisionId`
- exact `commandId`, `geometryHash`, `validationEvidenceId`
- exact database `createdAtUtc` and `expiresAtUtc`

M4 must approve payload size, canonical JSON rules and whether replay reads and
locks the candidate row after validating receipt identity. Duplicating complete
geometry in the receipt is not proposed.

### Required behavior

1. Lock receipt identity after project/session/authorization locks.
2. Existing receipt with matching operation, actor, historical authorization,
   profile and fingerprint: validate payload, read the exact candidate and
   return `MatchingDuplicate`.
3. Same operation ID with any conflicting identity or fingerprint: return
   `FingerprintConflict` without disclosing the existing outcome.
4. For a new operation, lock/revalidate all authorities, read database UTC,
   insert Pending candidate and receipt, then commit once.
5. Any failure before confirmed commit rolls back both writes.
6. Lost acknowledgement or uncertain commit returns
   `TransactionOutcomeUnknown` with the existing reconciliation reference; it
   must not retry the mutation.
7. Reconciliation requires a fresh trusted actor/session/owner authorization,
   then compares the receipt against the historical authorization and mutation
   identity. Matching receipt returns `CommittedMatching`; confirmed absence is
   returned only after an authoritative locked read.
8. Unknown payload version, invalid JSON, wrong casing, duplicate members,
   inconsistent fields or candidate/receipt mismatch fails closed as invalid
   dependency/corrupt persistence.

### M4 decisions

- final receipt/candidate lock order relative to land and requirements heads;
- payload canonicalization and maximum supported size;
- duplicate-key race handling after rollback;
- exact isolation level and absent-row/gap-lock semantics;
- candidate-read behavior for replay after later terminal transition; and
- test fault-injection points for pre-commit, post-save and lost-acknowledgement outcomes.

## 4. Dependency matrix

| Owner | Existing source | Available implementation | Missing capability / required review | M3 consumer | Required test | Independent work |
|---|---|---|---|---|---|---|
| M1 | `ICurrentUser`, `IProjectAuthorizationPort`; `HttpContextCurrentUser`, `ProjectOwnerAuthorizationPort`, `ProjectMutationAuthorization` | trusted actor, session version, owner and AuthorizationVersion checks | approve Create-specific protected boundary and canonical lock order | consumer and future atomic provider | concurrent session disable, ownership revocation, AuthorizationVersion change | preparation invariants: yes |
| M2 | `IConfirmedLandRevisionPort`; proposed `ConfirmedLandRevisionProvider` on `feature/m2-survey-land-d06` | unmerged single `AsNoTracking` latest+confirmation query | transaction-scoped confirmed-land head/confirmation lock; geometry hash, CRS/frame and revocation semantics | preview preparation and future provider | concurrent new land revision and confirmation revocation | no authoritative persistence |
| M4 | `TransactionRunner`, receipt record/configuration, `M3ReceiptIdentityGuard` | canonical transaction and receipt storage; Reject protocol implemented | Create payload, lock order, duplicate race and fault protocol approval | `M3AtomicPlanMutationPort` | candidate+receipt atomicity, rollback, replay, conflict, unknown commit | design/specification: yes |
| M5 | `M3LockedRequirementsHeadGuard`, `M5ApplicableRequirementsCandidate`, `M5RequirementsRevisionProviderCandidate` | merged transaction-scoped current-head/snapshot candidate | readiness, confirmation and revocation semantics for Candidate Create | preview and future provider | concurrent head change and confirmation revocation | head-binding tests already possible |
| M6 | `ICandidateValidationEvidenceSource`, `IPlanValidationEvidenceVerifier` | contracts and geometry hardening; no real Infrastructure implementation/DI | authoritative evidence retrieval, freshness/revocation and land/frame binding | `CandidatePreviewService` | stale/tampered evidence and geometry/frame mismatch | invariant guard: yes |
| M7 | regulatory evidence status in `PlanValidationReferenceDto` | summary field only | authoritative rule evidence identity, provenance and mismatch policy | preparation and future provider | regulatory evidence mismatch/revocation | no authoritative runtime test |

## 5. Joint runtime acceptance specification

These scenarios are specifications until real shared providers are integrated;
synthetic coverage must not be reported as authoritative integration.

| Scenario | Required orchestration point | Expected durable outcome |
|---|---|---|
| Land head changes after preparation | land lock/revalidation inside transaction | stale input; no candidate or receipt |
| Land confirmation revoked | confirmed-land verification under lock | denied/stale; no writes |
| Requirements head changes | requirements head lock | stale input; no writes |
| Requirements confirmation revoked | immutable snapshot/readiness check | denied; no writes |
| Session or ownership revoked | project/session locks first | authorization denied; no writes |
| AuthorizationVersion changes | ownership lock | authorization denied; no writes |
| Validation becomes stale/revoked | evidence verification after authority locks | validation rejected/unavailable; no writes |
| Regulatory evidence mismatches | M7 evidence binding | invalid dependency/rejected; no writes |
| Candidate succeeds | one protected transaction | one Pending candidate and one receipt |
| Exact replay | receipt identity and candidate read | same candidate, `MatchingDuplicate`, no extra rows |
| Fingerprint conflicts | receipt identity guard | conflict, no outcome disclosure or writes |
| Commit result unknown | transaction runner classification | unknown reference only; no automatic retry |
| Authorized reconciliation | fresh current authority plus historical identity | committed matching or confirmed absent |
| Failure between writes | M4 fault injection | rollback candidate and receipt |

## 6. Activation gate

Candidate Create remains unsupported in `M3AtomicPlanMutationPort` and is not
registered in Development or production. Activation requires accepted M1/M2/M4/
M5/M6/M7 contracts, real providers, disposable MySQL joint tests, authenticated
HTTP tests and Captain approval.
