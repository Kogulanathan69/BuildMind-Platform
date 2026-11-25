# M3 STEP 56B-18 local progress

Date: 2026-11-25
Owner: M3
Branch: `feature/m3-atomic-mysql-adapter`
Baseline HEAD: `19b33cedd1ebd9f4fbf1651ef202487d54b16687`
Status: development and live MySQL verification complete; production integration prohibited.

This M3-owned record supplements, and does not replace, the shared task register.

## Completed implementation

- Added `M3PersistedCandidateGuard` as a persistence-internal, non-authorizing guard over an already locked candidate row.
- Enforced exact project, plan, candidate, actor, base revision, land revision, requirements revision, geometry hash and validation identity binding.
- Recomputed the exact geometry digest and verified validation-to-geometry binding.
- Validated frozen evidence values and validation issue-code JSON.
- Classified pending, applied, rejected and expired states without adding shared mutation response semantics.
- Reused `CandidateExpiryBoundary`; apply/reject eligibility is strictly `now < expiresAt`, while the exact expiry instant is no longer eligible.
- Added `M3CandidateRevisionMapper`, which reconstructs `PreparedRevisionSnapshot` only from locked persisted material. It accepts no request-supplied geometry or evidence values.
- Kept all new components unregistered for production.

## Recovery evidence

- Pre-step backup: `D:\BuildMind-Backups\M3-STEP56B18-PRE-20261125-211137-221`
  - 12 files copied; 12/12 source-to-backup SHA-256 matches.
  - manifest SHA-256: `8F50819494FC160D64213B37582823BCC9D9DA2617A46D622E7DE2317AB1EE71`.
- Post-guard backup: `D:\BuildMind-Backups\M3-STEP56B18-POST-20261125-212541-231`
  - 14 files copied; 14/14 source-to-backup SHA-256 matches.
- Post-mapper backup: `D:\BuildMind-Backups\M3-STEP56B19-POST-20261125-212952-444`
  - 17 files copied; 17/17 source-to-backup SHA-256 matches.
  - manifest SHA-256: `E18032D07E992119772C6AD0C2D972EB75DCCD03C451B2E455EF94E61206E177`.

## Verification evidence

- `BuildMind.Infrastructure.Tests` Release build: PASS, 0 warnings, 0 errors.
- `BuildMind.Persistence.IntegrationTests` Release build: PASS, 0 warnings, 0 errors.
- `BuildMind.Application.ContractTests` Release build: PASS, 0 warnings, 0 errors.
- Complete `BuildMind.sln` Release build: PASS, 0 warnings, 0 errors.
- New persisted-candidate guard scenarios: 21 passed, 0 failed, 0 skipped.
- Focused M3 persistence regression after the revision mapper: 70 passed, 0 failed, 0 skipped.
- Application contract runner: 503 passed, 0 failed. Existing exact-byte vectors, golden vectors, 128 concurrent computations and 10,000-wall stress verification passed.
- Initial full Infrastructure regression on this Windows host: 1,241 passed, 96 failed, 0 skipped. STEP 56B-20 later separated 95 Event Log-related failures from one real-Kestrel test portability failure; see `M3-STEP56B20-24-READINESS.md`.
- The initial live MySQL attempt safely failed before database creation because `BUILDMIND_TEST_MYSQL` was absent. STEP 56B-25 then used the authorized DPAPI-protected `bm_test` credential with required TLS: 25 passed, 0 failed, with zero disposable databases remaining and the process-scoped environment variable cleared.

## Remaining blockers

- Candidate preparation cannot be converted to frozen atomic evidence because `PlanValidationReferenceDto` does not independently carry land/requirements revision bindings or validation issue codes. Do not derive these from request values.
- Atomic mutation writes require the approved M4 durable receipt/reconciliation protocol and exact unknown-commit behavior.
- M1 persisted authorization, M2 confirmed land authority, M5 applicable requirements authority and M6 trusted validation evidence remain external authorities.
- Production DI/API activation and endpoint registration remain prohibited. STEP 56B-26 separately authorizes controlled feature-branch publication and Draft PR creation; it does not authorize production activation or merge.

Continuation evidence and the seven-endpoint matrix are recorded in
`M3-STEP56B20-24-READINESS.md`.

## API and readiness status

- M3 endpoint definitions in source: 7.
- Default runtime-registered M3 endpoints: 0.
- Conditional Development-only revision-history definitions: 2.
- Development-only revision-history endpoints verified through live MySQL HTTP tests: 2.
- Production readiness: NO-GO.
