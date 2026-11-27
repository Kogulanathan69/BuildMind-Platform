# M2 D06 — Confirmed Land Revision Technical Handoff

**Branch:** `feature/m2-survey-land-d06`
**Date:** 2026-11-26
**Status:** PARTIAL — confirmed-revision provider and M6 land-router integration merged; canonical schema integration and shared geometry-contract acceptance remain pending.

## 1. Purpose

This document records the current M2 confirmed-land integration contract for M3 and the outstanding M4/M6 dependencies.

It does not claim that all seven D06 deliverables are complete.

## 2. Confirmed land revision provider

Implementation:

`src/BuildMind.Infrastructure/Integration/Land/ConfirmedLandRevisionProvider.cs`

Registration:

`IConfirmedLandRevisionPort` is registered through the Land Infrastructure service collection extension.

The provider performs one EF Core query and returns a result only when:

1. The requested project ID and revision ID are non-empty.
2. The revision belongs to the requested project.
3. No newer revision exists for that project.
4. A confirmation exists for that exact project and revision.

The query uses `AsNoTracking()` and projects only the required fields. Boundary JSON is parsed and cloned before returning.

Infrastructure project build previously succeeded after this implementation.

## 3. Current M3 consumer contract

Current provisional contract:

`src/BuildMind.Application/Features/PlanEditor/Integration/ProvisionalIntegrationPorts.cs`

`ConfirmedLandRevision` currently exposes:

- `ProjectId`
- `RevisionId`
- `GeometrySchemaVersion`
- `BoundaryGeometry`

Current M3 candidate preview verifies that the returned land revision matches the applicable land revision ID and project ID.

Current candidate preview does not consume the returned land boundary geometry to construct plan geometry. It uses the existing plan revision geometry as its source geometry.

Do not assume that the current provider contract already supplies geometry hash, CRS, coordinate-frame identity, normalized metric geometry, or stable edge identifiers.

## 4. D06 deliverable status

| # | Deliverable | Current status | Owner / next dependency |
|---|---|---|---|
| 1 | Confirmed land revision provider | Implemented; Infrastructure project build passed; dedicated `ConfirmedLandRevisionProviderTests` passed 8/8 on 2026-11-26. | M2 |
| 2 | Exact boundary JSON and geometry hash | Land revision persistence/domain mapping stores exact JSON and validates the stored geometry hash. Provider currently returns JSON but not the hash. | M2/M3 contract coordination |
| 3 | Source CRS and calculation CRS | Not implemented in the current confirmed-land contract. | M6 authoritative CRS decision |
| 4 | Projected origin and immutable coordinate-frame identity | Not implemented. | M6 coordinate-frame contract |
| 5 | Normalized metric parcel geometry | Not exposed by current provider contract. | M6 canonical geometry rules |
| 6 | Stable source-edge identifiers | Not implemented. | M6 edge identity and lineage contract |
| 7 | Authoritative revision and confirmation verification | Provider verifies latest revision and matching confirmation in one query. Dedicated provider regression tests cover latest, stale, unconfirmed, cross-project, empty-ID, and invalid/non-object JSON cases (8/8 cases). Canonical M4 schema integration and live database verification remain pending. | M2/M4 |

## 5. Persistence and migration dependency — M4

Land feature records/configurations exist in the Infrastructure feature code.

The shared EF migration history and model snapshot inspected for this handoff do not yet contain the Land revision and Land confirmation tables.

M4 owns shared migrations, model snapshot, canonical schema, and atomic persistence integration.

M2 must not independently edit shared migration files, the shared model snapshot, shared DbContext, or transaction infrastructure.

The separate `BuildMind.Persistence.IntegrationTests` project is a BE-M4-D02 synthetic provider-compatibility spike. Its model uses synthetic tables and is not the BuildMind Land feature schema. It must not be treated as a Land provider integration test suite.

Do not run the live compatibility suite locally unless its documented disposable MySQL 8.4 environment is configured. Never use `buildmind_dev` for these tests.

## 6. Geometry and coordinate dependency — M6

M2 does not invent or select:

- Source CRS
- Calculation CRS
- CRS transformation pipeline
- Projected origin / anchor
- Immutable coordinate-frame identity
- Metric normalization rules
- Stable source-edge identifiers
- Cross-revision edge lineage rules
- Geometry tolerances or precision policy

M6 must provide the authoritative geometry and coordinate contract before these fields are implemented or exposed to M3.

Geometry validation must not be represented as legal ownership verification. Legal boundary authenticity remains unverified unless supported by an authoritative external process.

## 7. Required next actions

### M2
- Add dedicated provider tests against an approved Land schema/database test fixture.
- Verify exact JSON and geometry-hash contract requirements with M3 before changing the provisional DTO.
- Complete M2-owned feature work after M4/M6 contracts are available.

### M3
- Continue using the provider result only for the currently implemented project/revision/confirmation checks.
- Do not assume the provider currently supplies CRS, frame, normalized geometry, or edge lineage.
- Confirm whether M3 requires geometry hash in the consumer DTO before M2 changes that shared contract.

### M4
- Integrate Land revision and confirmation records into the canonical schema, migration history, and model snapshot.
- Confirm transaction and persistence compatibility for the Land confirmation workflow.

### M6
- Publish the authoritative CRS, coordinate-frame, normalization, tolerance, and source-edge identity contract.
- Provide the required geometry metadata and revision-lineage rules for M2/M3 integration.

## 8. Acceptance statement

The confirmed-land provider implementation is present and its Infrastructure project build passed.

D06 is **not fully complete**. Provider regression coverage is implemented, and M6 router integration was merged through PR #126 (`bee34c716980e37d636aff74d3021af96cb62b51`). Completion still depends on M4 canonical schema/migration integration, M6 authoritative geometry/coordinate decisions, M3 DTO/hash agreement, and integrated acceptance.


## 9. Verification update — 2026-11-26

The following local evidence was reported from the M2 development workstation after the handoff draft:

- `BuildMind.Infrastructure.Tests` project build: succeeded.
- Filtered `ConfirmedLandRevisionProviderTests`: **8 passed, 0 failed**.
- Provider hardening commit: `3b6e0a4` (`fix(land): fail closed on invalid confirmed geometry`).
- The commit was pushed to `origin/feature/m2-survey-land-d06`.

The snapshot ZIP does not contain `.git`, so this report preserves the supplied terminal evidence; it does not independently verify the remote branch state.

D06 remains **PARTIAL**. The 8/8 provider regression cases and merged M6 router integration do not replace M4 canonical schema/migration integration, live database verification, M6 coordinate-frame and edge-identity acceptance, M3 hash/DTO agreement, or joint integrated acceptance.

## 13. M6 land-router integration update — 2026-11-27

- M6 PR #126, **JC-01 reconciliation and M2 land-router integration**, is merged.
- Merge commit: `bee34c716980e37d636aff74d3021af96cb62b51`.
- M2 D06 land geometry validation router is registered in the M6 Python application.
- M2 contracts from PR #113 are reused; this does not create a second FastAPI application.
- Reported M6 verification included 1,104 Python regression tests and M2 HTTP integration responses for valid and invalid geometry.
- One JC-01 C# parity test was deselected because `JC01_PARITY_DLL` was not configured.
- This merge does not establish M4 canonical Land schema/migration integration or approve the unresolved shared coordinate-frame, edge-identity, and geometry DTO contract.
- Production activation remains **NO-GO** pending the outstanding owner decisions and integrated acceptance.
