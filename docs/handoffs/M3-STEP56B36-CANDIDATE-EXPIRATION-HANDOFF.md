# M3 STEP 56B-36 Candidate Expiration handoff

Date: 2026-11-26
Owner: Backend Member 3
Branch: `feature/m3-candidate-expiration-atomic-continuation`
Baseline: `30a54ba47ce1ccda5b73d827c156219a305a4b9d`

## Implemented scope

- User-authorized Candidate Expiration in the existing atomic mutation adapter.
- M1 project owner, AuthorizationVersion, active-account and token-version locks reused in the
  existing M4 transaction runner.
- Receipt-first then candidate lock ordering preserved after project/account authorization.
- MySQL UTC and the existing `CandidateExpiryBoundary` determine eligibility.
- Persisted candidate bindings, exact persisted `ExpiresAtUtc`, Pending-to-Expired transition,
  state plus receipt atomic commit, matching replay, fingerprint conflict and reconciliation.
- Strict payload-v1 receipt decoding. No migration, background worker or public endpoint added.
- Candidate Reject behavior and exact-source F02 isolation remain protected.

Candidate Expiration uses a deterministic RFC-variant version-8 operation UUID derived from
project, plan and candidate under `BuildMind/F02/CandidateExpire/OperationId/V1`. This is scoped
to Candidate Expiration and requires normal Captain/M4 source review; it does not redefine the
shared receipt schema.

## Verified evidence

- Release solution build: PASS, 0 warnings, 0 errors.
- F02 application contracts: 516 passed, 0 failed.
- Application unit regression: 226 passed, 0 failed, 0 skipped.
- Focused expiration codec plus persisted guard: 52 passed, 0 failed, 0 skipped.
- Infrastructure regression: 1427 passed, 1 transient Kestrel transport reset; the exact failed
  request-body-limit case passed 1/1 on immediate focused rerun.
- Candidate Expiration live MySQL: 23 passed, 0 failed, 0 skipped.
- Existing Candidate Reject live MySQL: 25 passed, 0 failed, 0 skipped.
- Remaining disposable test databases: 0; sensitive test environment cleared.

## Outstanding acceptance coverage

Expiration-specific pre-commit, post-commit-lost-acknowledgement, post-save rollback, canonical
session revocation/disable, missing/wrong-scope/tampered candidates, identical/conflicting races and
Reject concurrency pass. A deterministic concurrent canonical ownership-writer timing test remains
outstanding. Candidate Apply remains unsupported, so Expire-vs-Apply is pending.
Production activation and a public expiration endpoint remain prohibited.
