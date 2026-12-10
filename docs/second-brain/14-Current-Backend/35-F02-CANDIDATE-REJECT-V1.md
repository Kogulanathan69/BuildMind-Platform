# F02-CANDIDATE-REJECT-V1 — controlled integration-development decision

Date: 2026-11-26
Status: authorized for scoped integration development and Draft PR review
Production activation: NO-GO

## Authority and scope

The Team Captain and Backend Member 4 authorized promotion of Candidate Reject only from the
provisional F02 isolation boundary. The authorization covers its atomic MySQL adapter, durable receipt,
matching replay, fingerprint conflict, unknown-commit reconciliation, authenticated Development HTTP
route, exact contract-test policy and controlled Draft publication.

Candidate Create, Apply, Expire, plan-revision append, AI Edit and Final Confirmation remain provisional
or otherwise gated. This record supersedes no historical handoff and does not claim final Captain, M1 or
production acceptance.

## Receipt protocol under review

| Decision | Candidate Reject V1 development position |
|---|---|
| Operation identity | Deterministic RFC-variant version-8 UUID derived from project, plan and candidate under the domain `BuildMind/F02/CandidateReject/OperationId/V1`. Raw CandidateId is not used because the shared receipt primary key omits operation kind. |
| Receipt identity | Existing composite key `(ProjectId, PlanId, OperationId)`. |
| Fingerprint | `MutationFingerprintProfileV1`, profile number 1, over trusted scope, candidate and the absent optional reason. |
| Payload | Strict JSON payload version 1: `version`, `operation`, `projectId`, `planId`, `candidateId`, `state`, `geometryHash`, `validationEvidenceId`. Duplicate, unknown and case-mismatched properties fail closed. |
| Historical authority | Trusted ActorId and project AuthorizationVersion are receipt metadata and are exact replay bindings. |
| Durable outcome | CandidateId. It is distinct from the domain-separated OperationId. |
| Matching replay | Reconstructs the exact persisted rejected-candidate result from the receipt; it does not execute the terminal transition again. |
| HTTP request | Bodyless POST. V1 has no rejection-reason input, so the canonical optional reason is absent. |
| Outbox | Not required for the current workflow because Reject has no external side effect: candidate transition and receipt commit in one local MySQL transaction. Any future event publication requires a separate outbox decision. |
| Retention/evolution | No receipt deletion or rewriting is implemented. Readers accept only payload version 1 and fail closed otherwise. Future payload versions require explicit additive readers and compatibility tests. Retention duration remains an unresolved operational policy and is not invented here. |

Final technical acceptance of this protocol depends on source review, mandatory regression, live MySQL,
runtime HTTP evidence and exact published CI results.

## Transaction and lock ordering

1. Snapshot trusted actor and validated JWT session generation.
2. Begin the M4 transaction.
3. Lock and verify project owner plus AuthorizationVersion.
4. Lock and verify the actor account is active and its token version still matches the JWT.
5. Lock/read the scoped operation receipt.
6. Lock the scoped candidate when no receipt already determines replay/conflict.
7. Read authoritative database UTC.
8. Validate persisted immutable candidate bindings and Pending/unexpired state.
9. Persist Rejected state and receipt in one `SaveChanges` and transaction commit.

Receipt lookup occurs after project and account authority are established. Candidate/receipt concurrency
must never weaken the project-first ordering.

## Security invariants

- Actor identity and session generation come only from the validated authenticated principal.
- Middleware checks are not the transactional authority; account state and token generation are rechecked
  under a database lock inside the mutation transaction.
- Project ownership and AuthorizationVersion are rechecked under the project lock.
- Candidate project, plan, candidate, owner, revision, geometry and validation bindings remain immutable.
- Reject accepts only Pending candidates strictly before expiry according to MySQL UTC.
- Matching replay requires exact operation, actor, AuthorizationVersion, fingerprint profile and fingerprint.
- Conflicting fingerprints never replay.
- Arbitrary database errors never become success.
- Unknown commit/rollback remains unknown and never authorizes automatic retry.
- Reconciliation requires current disclosure authority and exact historical receipt identity.
- No land, requirements, geometry generation or regulatory dependency is introduced into Reject.
- Only Development registration is authorized; unsupported operations remain unregistered and fail closed.

## Remaining limitations and acceptance requirements

- Receipt retention duration requires a future operational decision.
- Production DI/API activation requires separate authorization.
- The exact published commit must pass mandatory local and GitHub checks.
- Review must confirm the domain-separated operation ID and payload-v1 protocol before final acceptance.
- Protected-branch merge and deployment remain unauthorized.
