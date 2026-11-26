# M2 Survey & Land — D01–D07 source audit

**Audit date:** 2026-11-26  
**Repository snapshot:** `BuildMind-M2-Full-Snapshot.zip`  
**Reported branch:** `feature/m2-survey-land-d06`  
**Reported HEAD:** `3b6e0a4` (from the development terminal conversation; the ZIP excludes `.git`, so branch/HEAD are not independently verifiable here)  
**Scope:** M2-owned source, tests, handoffs and integration dependencies. This is a source audit, not an independent acceptance sign-off.

## Executive result

M2 has meaningful implementation across contracts, PDF extraction, geometry/CRS normalization, location/metrics, land revision persistence adapters, edit/confirmation services and the confirmed-revision provider.

**D01–D07 are not all complete.** The largest remaining gaps are:
- Survey upload has no repository/persistence implementation or complete DI wiring.
- PDF extraction has no registered FastAPI endpoint, C# extraction client, durable result storage or OCR.
- Python Land and Survey routers are not registered in the FastAPI bootstrap.
- C# Land and Survey endpoint modules are not registered by the API composition root.
- Land persistence records/configurations exist, but this snapshot contains no canonical migration/model-snapshot integration for `land_revisions` / `land_confirmations`.
- M6's local coordinate-frame/origin, parcel-edge identity and exclusion semantics are not accepted.
- D07 full end-to-end and independent QA evidence is absent.

A task is not Done merely because its source code exists. The original M2 plan requires verified acceptance tests, evidence and review.

## Task status

| Task | Source-level evidence | Status | Main remaining work |
|---|---|---|---|
| **D01 — Contracts and land models** | Python strict Pydantic survey/land contracts; C# Survey domain entity and DTOs; LandRevision domain entity with exact-JSON SHA-256; contract tests. | **Implemented, review/contract closure pending** | Publish agreed sample payloads and close M1/M4/M6 contract dependencies. |
| **D02 — Secure upload API** | Authenticated project-owner checks in `SurveyUploadService`; 6 MiB limit; filename/MIME/signature validation; private file-storage adapter; upload/status endpoint source. | **Partial** | No `ISurveyRepository` implementation or Survey persistence records/configuration/migration; no production storage/DI registration; `AddSurveyFeature` is not called by `Program.cs`; no upload-service/API authorization test suite. |
| **D03 — Extraction pipeline** | PDF page-text extraction; conservative labelled boundary length, lot/block and reported-area extraction; corrupt/encrypted/blank handling; ambiguity review; synthetic tests. | **Partial** | No OCR/image extraction; no registered `/survey/extract` route; no C# adapter; no persisted extraction result or background processing workflow; no real survey sample coverage. |
| **D04 — Geometry and CRS normalization** | Shapely polygon validation; PyProj explicit CRS transforms; metre-only projected calculation CRS; WGS84 GeoJSON; Python router source; C# validator adapter and authenticated endpoint module. | **Implemented in isolation; integration pending** | FastAPI router is not included in `app/main.py`; `AddLandFeature` is not wired into `Program.cs`; M6 local frame/origin, edge identity and tolerance contract remain unresolved. |
| **D05 — Location, area and perimeter** | Location validation; geometry-derived area/perimeter; reported-area comparison; LandRevision location/reported-area fields and EF configuration. | **Partial** | No geocoder; no dedicated location update/read API; discrepancy tolerance remains unapproved; canonical migration/schema integration is M4-owned; survey evidence is not yet carried end-to-end into a revision. |
| **D06 — Boundary edit and confirmation** | C# edit/confirm services, owner checks, revision-aware repository saves, transaction runner, confirmation repository, endpoint source, latest-confirmed provider. Provider tests passed 8/8 in the reported 2026-11-26 run. | **Partial** | M4 migration/schema integration; M3 geometry-hash DTO agreement; M6 CRS/frame/metric geometry/edge lineage; no edit/confirm service-level tests; endpoint composition-root registration; joint real-provider acceptance. |
| **D07 — End-to-end QA** | Unit/contract tests exist across Python geometry, survey extraction and C# provider. | **Blocked / not complete** | No real upload→extract→review→edit→confirm flow; cross-user storage tests unavailable without persistence/auth wiring; M6 acceptance and M7 independent QA/review pending; real survey samples and accuracy limits not established. |

## Verified implementation details

### Survey upload
- `SurveyUploadService` obtains the authenticated user from `ICurrentUser`, checks project ownership, streams the content with a size cap, validates file signature, computes SHA-256, stores bytes privately and attempts to save metadata.
- `SurveyUploadValidator` accepts `application/pdf`, `image/jpeg` and `image/png`; maximum size is 6 MiB.
- `PrivateSurveyFileStorage` writes opaque GUID-named blobs into a pre-provisioned private directory.
- `ISurveyRepository` is only an abstraction in this snapshot; no concrete implementation was found.
- `SurveyFeatureRegistration` registers application services and the endpoint module only. It does not supply the missing repository/storage dependencies.

### Survey extraction
- `extract_pdf_page_text` uses `pypdf`, preserves one-based page numbers and fails encrypted/corrupt PDFs truthfully.
- Extractors only accept explicitly labelled values; they do not infer coordinates or construct parcel geometry.
- Scanned/blank documents produce `NEEDS_REVIEW`; OCR is not present.
- The extraction functions are Python callables, not a registered HTTP workflow.

### Land geometry and location
- The geometry pipeline requires explicit source and calculation CRS identifiers; calculation CRS must be projected and metre-based.
- GeoJSON output is EPSG:4326 longitude/latitude.
- The geometry route is declared in `app/geometry/land/routes.py`, but `app/main.py` in this snapshot only maps `/health`.
- The C# `PythonLandGeometryValidator` calls the private Python service path, but no registered Python route is available yet.
- Location input distinguishes user-provided from verified location; no geocoding provider is present.
- No legal boundary verification is claimed.

### Edit and confirmation
- Land edit and confirmation application services use authenticated project ownership.
- Repository writes use the shared `TransactionRunner` and project mutation authorization lock/version protocol.
- The confirmed revision provider returns only a requested revision that is the latest revision and has a matching confirmation; malformed or non-object JSON fails closed.
- The provider currently returns project ID, revision ID, geometry schema version and boundary JSON. It does not return geometry hash, CRS, coordinate frame, projected origin, normalized metric geometry or stable edge lineage.

## Ownership dependencies — do not bypass

| Dependency | Owner | Required action |
|---|---|---|
| Survey repository, canonical persistence, migrations/model snapshot, private-storage registration and API composition root | **M4** | Implement Survey persistence and register approved M2 feature services/endpoints; integrate Land tables in canonical schema. |
| Python bootstrap `app/main.py` and shared Python dependencies | **M6 custodian** | Register M2 Survey and Land routers after internal route/auth conventions are approved. |
| Source/calculation CRS agreement, localCartesian origin semantics, stable edge identity/lineage, exclusion semantics and tolerances | **M6 + M2** | Agree and verify one synthetic parcel fixture before publishing the M2→M6 contract. |
| Geometry hash representation and confirmed-land DTO consumption | **M2 + M3 + M6** | Agree exact hash and DTO fields; M3's consumer must bind the geometry evidence to the correct project/revision. |
| Project identity/owner access and authenticated API activation | **M1 + M4** | Supply accepted project/auth integration for end-to-end cross-user checks. |
| Independent test review and end-to-end acceptance | **M7** | Execute/review integrated evidence after the service and schema dependencies exist. |
| Real survey sample coverage, supported formats, OCR, quotas and accuracy limitations | **M2 + lead decision G05** | Do not claim support beyond verified samples or invent limits/tolerances. |

## Verification evidence in this snapshot

- The reported C# provider test run on 2026-11-26: `ConfirmedLandRevisionProviderTests` **8/8 passed**; Infrastructure project build succeeded; commit `3b6e0a4` pushed.
- A separate isolated verification of the survey extraction changes accompanying this audit ran the relevant synthetic survey suites: **60 passed**. This is not a run on the user's workstation or a full-repository test.
- The archive does not include `.git`; branch status, uncommitted changes, PR state and remote HEAD cannot be independently inspected.
- Build outputs and Python bytecode are present in nested directories; they were excluded from this source-level review.

## Go / no-go

- **M2 independent source development:** GO.
- **M2 survey upload/extraction end-to-end:** NO-GO until M4 persistence/storage wiring and M6 Python route registration are available.
- **M2 land geometry shared contract:** NO-GO until M6 coordinate-frame/edge identity decisions are accepted.
- **D06 final acceptance:** PENDING M3/M4/M6 integration evidence.
- **D07 final acceptance:** NO-GO / BLOCKED pending M1/M4/M6/M7 and real survey evidence.
- **Production activation:** NO-GO.

This audit deliberately does not mark D01–D07 Done where the task plan's acceptance evidence is missing.
