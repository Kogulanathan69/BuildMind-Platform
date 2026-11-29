# M3 STEP56B-38A — Candidate Apply foundations

Date: 2026-11-27
Owner: M3
Workspace: `C:\BuildMind\M3-Candidate-Apply-Continuation`
Branch: `feature/m3-candidate-apply-atomic-integration`
Baseline: `30a54ba47ce1ccda5b73d827c156219a305a4b9d` (`origin/develop`)
Status: independently safe foundations implemented; runtime remains fail-closed.

This M3-owned progress record supplements the shared registers. It does not
change another member's documentation or claim production readiness.

## Implemented

- Added an exact Apply preparation guard over an already locked persisted
  candidate. It reuses `M3PersistedCandidateGuard`, `CandidateExpiryBoundary`
  and `M3CandidateRevisionMapper`.
- Reconstructed immutable revision material from persisted bytes, then compared
  every frozen geometry and validation field with the typed Apply request.
- Preserved source `CandidateId` and edit `CommandId` in the preparation result.
- Added a single-use in-memory terminal transition from `Pending` to `Applied`
  with an exact provider-created revision identity. The transition refuses the
  base revision identity and binds `AppliedRevisionId` only after preparation.
- Added a versioned Candidate Apply receipt codec compatible with the existing
  F02 receipt envelope. It binds operation/fingerprint/actor/authorization,
  source candidate, resulting revision, exact geometry, validation, land and
  requirements identities and rejects corrupt or conflicting replay material.

No endpoint, DI registration, migration, database write orchestration or
production configuration changed. `M3AtomicPlanMutationPort.ApplyCandidateAsync`
continues to return its explicit fail-closed dependency result.

## Verified behavior

- New Candidate Apply foundation tests: 18 passed, 0 failed.
- Focused Apply and reusable persistence regression: 115 passed, 0 failed.
- Application contract runner: 516 passed, 0 failed. This includes fingerprint
  golden vectors, warning-policy rejection, typed response validation,
  authorization/session normalization and F02 isolation.
- Isolated Plan Editor HTTP contracts: 67 passed, 0 failed. These are controlled
  HTTP-host tests, not live MySQL end-to-end evidence.
- Full solution Release build: PASS, 0 warnings, 0 errors.

The first fresh-worktree Release invocation lacked restored assets for five
unchanged test projects. After `dotnet restore BuildMind.sln`, the same Release
build passed. This was an environment preparation miss, not a source failure.

No live MySQL test was run for this slice because no database operation consumes
the new guard or codec yet. Existing MySQL tests therefore cannot establish an
atomic Candidate Apply acceptance claim.

## Preserved security and policy boundaries

- Apply eligibility remains `database UTC < ExpiresAtUtc`; equality is expired.
- Request geometry or validation bytes cannot replace persisted candidate data.
- Blocking validation fails closed.
- Fingerprint V1 cannot represent warning acknowledgement, so the existing
  request factory continues to reject warning-requiring Apply requests. No
  acknowledgement bit or alternative fingerprint was invented.
- The receipt codec is persistence-local readiness only. It does not authorize,
  transact, replay, reconcile or disclose a successful mutation by itself.
- Production activation remains NO-GO.

## Runtime blockers

1. **M2 land authority** — Candidate Apply still needs a transaction-compatible
   authoritative confirmed-land head/frame verification. Latest land is not
   confirmed-land authority.
2. **M5 requirements authority** — current `origin/develop` contains the M5
   transaction-scoped provider candidate, but the stronger M3/M5 consumption
   guard remains in the preserved combined workspace and was not imported.
3. **M6 validation authority** — current develop contains hardened validation
   contracts, but the Apply transaction still needs an approved authoritative
   retrieval/freshness decision for the persisted validation identity.
4. **M4 atomic orchestration** — the final lock order, immutable revision/head
   write, candidate transition, durable receipt insert, duplicate race,
   unknown-commit reconciliation and rollback path must execute in one approved
   transaction. This slice does not synthesize that orchestration.
5. **Warning protocol** — Apply with warning-requiring evidence needs an approved
   fingerprint/contract version carrying explicit acknowledgement. V1 remains
   fail-closed.

PR #123 Candidate Reject is integrated in the baseline. Remote Candidate
Expiration commit `21e2ce6f975342473d4b08306736d9d3ef1f1813` and Candidate
Create commit `e9f4513e4418eba035db2dc96dfa6241cd7279c0` are not ancestors of
`origin/develop`; neither was imported.
