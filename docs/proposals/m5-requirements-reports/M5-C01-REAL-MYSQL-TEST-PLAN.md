# BuildMind M5 - C01 Real MySQL Integration Test Plan

Status: PROPOSED - JOINT M4/M5 APPROVAL PENDING
Owner: M5 requirements testing, with M4 persistence implementation
Environment: Isolated disposable MySQL 8.4
Production: NO-GO

## Current evidence

- M5 Requirements regression: 577 PASS
- Latest M5 commit: 332354d
- Draft PR: #97
- GitHub CI: 3/3 PASS
- Real C01 tests: 0/18 VERIFIED

Existing MySQL provider and repository tests are not
equivalent to full C01 integration acceptance.

## Required implementation

M4 must implement the authoritative boundary:

IM5C01AuthoritativeAtomicPort

Required operations:

1. ExecuteAuthorizedOnceAsync
2. ReconcileAuthorizedReadOnlyAsync

The implementation must provide:

- Trusted actor and project binding
- Transaction-time ownership validation
- AuthorizationVersion validation
- Project-row locking and concurrency handling
- Atomic revision/head persistence
- Durable OperationId and fingerprint handling
- Idempotent replay verification
- Unknown-commit reconciliation
- Transaction rollback and safe failure handling

M4/M5 must agree on the canonical fingerprint specification
before finalizing executable replay expectations.

## Proposed C01 scenario matrix

| ID | Scenario | Required evidence |
|---|---|---|
| C01-01 | First authorized revision save | Exactly one revision and current head |
| C01-02 | Authorized next revision save | Head advances; old revision retained |
| C01-03 | Stale expected revision | Conflict; no extra revision or head change |
| C01-04 | Exact duplicate OperationId and fingerprint | One durable save; confirmed replay |
| C01-05 | Same OperationId with changed payload | Fingerprint conflict; no additional write |
| C01-06 | Same logical replay with regenerated revision metadata | Behavior matches approved canonical profile |
| C01-07 | Unauthorized actor attempts save | Denied; no protected state disclosure |
| C01-08 | Ownership transfer before mutation | Transaction denies stale owner; no writes |
| C01-09 | Stale AuthorizationVersion | Denied; no revision/head changes |
| C01-10 | Cross-project operation reuse | Scope mismatch denied |
| C01-11 | Concurrent writes against one head | Exactly one successful mutation |
| C01-12 | Cancellation before mutation | No database changes |
| C01-13 | Failure after revision insert | Entire transaction rolled back |
| C01-14 | Lock timeout or deadlock | Safe classification; no false success |
| C01-15 | Unknown commit reconciles to durable saved receipt | Exact operation, fingerprint and revision verified |
| C01-16 | Unknown operation or unconfirmed outcome | No fabricated saved result |
| C01-17 | Ownership revoked before reconciliation | Read denied without protected disclosure |
| C01-18 | Retry and reconciliation isolation | No duplicate mutation or cross-actor disclosure |

These IDs and expected outcomes are proposed acceptance
criteria. They require M4/M5/Captain agreement before
being treated as the final C01 contract.

## Execution requirements

1. Approved M4 authoritative atomic port.
2. Agreed canonical fingerprint and replay semantics.
3. Dedicated disposable MySQL 8.4 test database.
4. Test-only credentials with least privileges.
5. Synthetic fixtures; no production data.
6. Executable tests for each agreed C01 scenario.
7. Database-level before/after assertions.
8. Real test run with PASS/FAIL evidence.

## Explicitly prohibited

- Production database changes
- Protected branch merge without authorization
- Production DI or endpoint activation
- Automatic migrations on an existing application database
- Treating mocks or keyword matches as real MySQL evidence

## Acceptance register

C01-01 through C01-18: NOT EXECUTED

Real MySQL C01 verified count: 0/18

Joint integration: PENDING
Production activation: NO-GO