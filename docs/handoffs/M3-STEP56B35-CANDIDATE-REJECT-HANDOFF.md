# M3 STEP 56B-35 Candidate Reject handoff

Date: 2026-11-26
Owner: Backend Member 3
Branch: `feature/m3-candidate-reject-atomic-integration`
Baseline: `61caf037dc480bd048f1889cf2c93e645dbb5682`

## Verified implementation

The working tree contains an isolated Candidate Reject implementation and tests for:

- strict versioned durable receipt encoding and reconstruction;
- project-first transactional authorization, account-session locking and candidate row locking;
- authoritative database UTC, persisted-candidate integrity and Pending-to-Rejected transition;
- atomic candidate and receipt persistence, exact replay, fingerprint conflict handling and duplicate-key races;
- unknown-commit reconciliation without automatic retry;
- Development-only DI, authenticated HTTP mapping and OpenAPI visibility;
- real loopback Kestrel, JWT/session checks and disposable MySQL persistence.

Candidate Create, Apply, Expire, Final Confirmation and AI Edit remain unregistered by this slice.

## Verification evidence

- Full solution Release build: PASS, 0 warnings, 0 errors.
- F02 application contract executable: 516 passed, 0 failed.
- Focused codec/DI/HTTP/OpenAPI/session: 53 passed, 0 failed, 0 skipped.
- Application unit regression: 226 passed, 0 failed, 0 skipped.
- Infrastructure regression: 1423 passed, 0 failed, 0 skipped.
- Live Candidate Reject MySQL/Kestrel suite: 14 passed, 0 failed, 0 skipped.
- Live migration/schema/foundation/history compatibility: 9 passed, 0 failed, 0 skipped.
- Live cases include commit and replay, fingerprint conflict, rollback/no receipt, concurrency,
  stale authorization, secure reconciliation, owner-transfer replay denial, anonymous/outsider denial,
  transactional concurrent account disable/session revocation, renewed-session replay, database UTC expiry,
  domain-separated operation identity and actual loopback Kestrel JWT enforcement.
- Disposable MySQL databases after cleanup: 0.
- Sensitive test environment variables after execution: cleared.
- `git diff --check`: PASS.
- Final pre-publication backup: `D:\BuildMind-Backups\M3-STEP56B35D-FINAL-20261126-160149-370`.
- Backup verification: 19/19 file hashes PASS; manifest SHA-256
  `4B236963ED5F212B9BE30920B532A36F5802144EE9184634A5DCEABEF989447C`.

Python was not affected and was not rerun.

## Controlled contract promotion

STEP 56B-35B received Team Captain/M4 authorization for Candidate Reject-specific promotion.
The contract guard now retains all 18 protected declaration checks and separates:

- the two contract-only consumers, which remain prohibited from DI, EF and HTTP activation; and
- the exact three promoted Candidate Reject consumers.

The raw CandidateId operation-key proposal was corrected because the shared receipt primary key does not
include operation kind. Candidate Reject now derives a deterministic, domain-separated operation UUID while
retaining CandidateId as DurableOutcomeId. The current bodyless Reject flow has no external side effect, so
candidate state and receipt are the complete local transaction; future event publication would require a
separate outbox decision.

The scoped decision and remaining acceptance limits are recorded in
`docs/second-brain/14-Current-Backend/35-F02-CANDIDATE-REJECT-V1.md`.
Final receipt-protocol acceptance remains subject to source review and published CI evidence.
Production activation remains NO-GO.

## Repository safety

PR #120 and its branch were not modified, reset, force-pushed or merged. No migration was added or changed.
No production or permanent database was mutated. The DPAPI credential file remained outside the repository.

## Final independent QA correction and local verification

Date: 2026-11-26
Scope: Candidate Reject only.

### QA corrections

- Receipt duplicate recovery now requires the exact receipt table
  and PRIMARY constraint.
- Missing table metadata and unrelated primary-key violations do
  not enter receipt duplicate recovery.
- Added five duplicate-key classification cases.
- Added real MySQL transaction-boundary fault injection before
  commit and after successful commit.
- Verified post-save rollback of candidate and receipt writes.
- Verified canonical M1 account-disable and session-revocation
  writers deny stale-session replay.
- Verified canonical project authorization version advancement
  denies stale authorization replay.

### Final local verification

- Release solution build: PASS, zero warnings and errors.
- Persistence integration project Release build: PASS, zero
  warnings and errors.
- Application contracts: 516 PASS, 0 FAIL.
- Application unit tests: 226 PASS, 0 FAIL.
- Infrastructure regression: 1423 PASS, 0 FAIL.
- Candidate Reject suite: 25 PASS, 0 FAIL, 0 skipped.
- Candidate Reject suite includes 20 live database cases and
  five database-free classification cases.
- Total across the four principal suites: 2190 passed executions.
  Counts are not represented as unique cross-suite scenarios.
- MySQL: 8.4.13.
- Verified test identity: bm_test@localhost.
- TLS cipher: TLS_AES_128_GCM_SHA256.
- Remaining visible disposable test databases: 0.
- Test connection environment variable cleared.
- Python source unchanged; Python regression not rerun locally.

### Evidence

- Regression evidence: M3-STEP56B35R04D-20261126-163229-104.
- Live evidence: M3-STEP56B35R05C-20261126-163900-293.
- Live TRX SHA-256:
  4AAE84037E437C428D53D6582640DD3FFBBEF3F82F281C1FA3FA879A64A0E0C7.

### Remaining review limitations

- Post-save rollback has been verified. A separate failure injected
  specifically between the candidate and receipt database writes
  has not been executed.
- Concurrent direct database revocation and canonical writer
  replay-denial tests passed. Full concurrent canonical writer
  lock-order compatibility remains subject to joint review.
- These limitations must not be represented as completed evidence.
- Final shared receipt policy acceptance and production activation
  remain separate approval gates.

### Publication scope

Local development verification passed.
Prepared for controlled feature-branch publication and draft review.
Final integration acceptance remains conditional on outstanding
review requirements.

No production activation, protected branch push, protected branch
merge, or unrelated mutation activation is authorized by this report.
