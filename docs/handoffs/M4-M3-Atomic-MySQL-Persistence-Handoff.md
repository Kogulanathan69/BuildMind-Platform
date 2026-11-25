# BuildMind - M4 to M3 Atomic MySQL Persistence Handover

Date: 2026-11-25
Owner: Backend Member 4
Recipient: Backend Member 3
Tracking: GitHub Issue #100
Branch: feature/m4-m3-atomic-mysql-integration
Baseline: c668ddda8bc1851907387523db8ab07737440b53

## 1. Handover Decision

Persistence foundation verified on disposable MySQL 8.4.13.
M3 isolated atomic adapter development: GO.
Shared production integration: NO-GO.
Protected branch merge: NOT AUTHORIZED.

## 2. Delivered Persistence Components

- PlanEditCandidateRecord and EF configuration.
- FinalPlanConfirmationRecord and EF configuration.
- AtomicMutationReceiptRecord and EF configuration.
- Extended PlanRevisionRecord geometry limit to 4 MiB.
- Nullable revision validation issue codes for historical compatibility.
- AddAtomicPlanMutationPersistence migration and model snapshot.
- Updated migration regression tests.
- AtomicPlanMutationSchemaTests.

Migration ID:
20261125053527_AddAtomicPlanMutationPersistence

## 3. Database Tables

plan_edit_candidates:
Composite key: project_id, plan_id, candidate_id.
States: Pending, Applied, Rejected, Expired.
Includes base revision, applicable input revisions, geometry,
validation evidence, expiry and optional applied revision.

final_plan_confirmations:
Composite key: project_id, plan_id, confirmation_id.
Includes exact revision, geometry hash, validation evidence,
applicable input revisions, confirming actor and warning acknowledgement.

atomic_plan_mutation_receipts:
Composite key: project_id, plan_id, operation_id.
Includes operation, fingerprint profile, fingerprint,
historical actor and authorization version, durable outcome,
versioned outcome payload and recorded timestamp.

Receipt identity scope and payload format remain provisional
until joint contract review.

## 4. Verified Evidence

Environment:
- MySQL 8.4.13.
- Ubuntu 24.04 WSL.
- .NET Release configuration.
- VerifyFull TLS with dedicated client certificate.
- Disposable test schemas and restricted test account.

Distinct live tests: 7 PASS, 0 FAIL, 0 SKIPPED.

Migration regression: 5 PASS.
Existing revision schema acceptance: 1 PASS.
Atomic persistence schema acceptance: 1 PASS.

Final atomic test rerun after static SQL correction: 1 PASS.
EF1002 warnings in final rerun: 0.

Verified:
- Five migrations and eleven feature tables.
- Model snapshot consistency.
- Full and incremental ranged SQL deployment.
- Disposable migration rollback and reapply.
- Exact geometry preservation and 4 MiB revision limit.
- Candidate state, expiry and validation constraints.
- Cross-plan foreign key rejection.
- Final confirmation revision foreign key protection.
- Duplicate receipt rejection.
- Invalid fingerprint and JSON rejection.
- Candidate and receipt transaction rollback.

The VSTest artifacts-directory warning remains non-blocking.

## 5. M3 Development Assignment

Implement the existing IAtomicPlanMutationPort operations:

- CreateCandidateAsync
- ApplyCandidateAsync
- RejectCandidateAsync
- ExpireCandidateAsUserAsync
- AppendPlanRevisionAsync
- ConfirmFinalPlanAsync
- ReconcileAsync

Use the delivered persistence records and existing application
contracts. Do not create competing migrations or change shared
contracts without coordination.

## 6. Required Transaction Protocol

- Use trusted server-side actor identity.
- Begin one database transaction.
- Acquire project ownership lock before feature locks.
- Use ProjectMutationAuthorization.LockAndCheckAsync.
- Verify authoritative AuthorizationVersion.
- Verify exact project, plan, revision and applicable inputs.
- Preserve the existing canonical command fingerprint.
- Check durable receipt identity before executing a new mutation.
- Enforce candidate state and expiry using authoritative database time.
- Apply immutable revision append and conditional head update atomically.
- Persist successful mutation receipt in the same transaction.
- Roll back all partial writes on definite failure.
- Do not return a normal failure result after partial writes.
- Do not blindly retry an uncertain commit or rollback.
- Reconcile uncertain outcomes using current disclosure authority
  and exact historical mutation identity.

This protocol is an implementation requirement, not a claim
that the atomic adapter has already been implemented or tested.

## 7. Outstanding Acceptance Requirements

- Authoritative MySQL atomic mutation adapter.
- Production DI registration and authenticated HTTP integration.
- Ownership revocation and concurrent mutation tests.
- Candidate Apply/Reject/Expire lifecycle enforcement.
- Head compare-and-swap and stale input rejection.
- Exact confirmation evidence and warning acknowledgement checks.
- Strict versioned receipt serialization and matching replay.
- Fingerprint conflict and reconciliation tests.
- Cancellation, rollback failure and unknown commit tests.
- Joint decision on receipt identity and any outbox requirements.
- Candidate preparation and validation orchestration.

The schema does not independently guarantee these behaviours.
Synthetic JSON fixtures are not approved production receipt payloads.

## 8. Migration Safety

Downgrade removes candidate, confirmation and receipt tables
and revision validation issue codes.

Restoring the previous 256 KiB geometry constraint may fail
if larger revision geometry has already been persisted.

MySQL DDL may implicitly commit. Disposable rollback success
does not establish safe production rollback.

Production migration requires separate backup, restore,
compatibility and deployment review.

## 9. Ownership Boundaries

M4 remains the shared persistence and migration coordinator.
M3 owns delegated atomic adapter development and acceptance tests.

Routine isolated development may proceed without repeated approval.
Shared contract changes and production activation remain gated.

Captain independent backend and frontend are separate.
Regulation RAG STEP 8B remains ON HOLD.
RH09 provider timeout recovery remains unresolved and outside
this persistence foundation handover.

## 10. Final Status

M4 persistence foundation: VERIFIED.
M3 isolated adapter development: GO.
Complete atomic mutation integration: PENDING.
Production readiness: NO-GO.
