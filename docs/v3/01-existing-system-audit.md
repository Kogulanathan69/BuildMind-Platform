# 01 — Existing System Audit (Module 00)

Checkpoints audited: backend `a192409c9d5b4f555f351139530873cbc9d39c27` (`feature/architectural-v2-local-integration`),
frontend `4b29f0c06a98c3e96125edc626f417b0d5bd5608` (`feature/architectural-v2-frontend-integration`).
Both were restored from the supplied Git bundles; the bundle files matched `SHA256SUMS.txt` exactly (all four payload files `OK`).

Audit method: source inspection, route inventory, execution of every test suite that this environment can run, and rendering of
the current drawing package from engine output. A feature counts as present only where code **and** an executed test or rendered
output show it working. Anything resting only on earlier reports is marked as historical.

## 1. Environment and baseline (Gate A — partial)

| Check | Command | Result (executed 2026-12-02) |
| --- | --- | --- |
| python-services tests | `python -m pytest -q` | **1430 passed, 2 failed**. Both failures are `tests/captain/test_ocr_sandbox.py`, and the cause is the OCR guard refusing to run as root (`app/survey/ocr.py:66`), which is intended |
| OCR sandbox as non-root | `su bmtest -c "pytest tests/captain/test_ocr_sandbox.py"` | **11 passed**, so the effective python-services result is 1432/1432 |
| rag-service tests | `python -m pytest -q` | **260 passed** |
| Angular unit tests | `ng test --watch=false` | **927 passed / 88 files** (equals the historical 927) |
| Angular typecheck, lint, format, tokens, contrast | `npm run <gate>` | all exit 0 |
| Angular production + mock builds | `npm run build`, `npm run build:mock` | see `20-final-verification-report.md` / checkpoint log |
| .NET restore/build/test (5,220 historical) | `dotnet test BuildMind.sln` | **BLOCKED**. There is no SDK here, and `api.nuget.org`, `dot.net` and `builds.dotnet.microsoft.com` return HTTP 403 through the session proxy |
| Live stack (MySQL, API, Python, RAG) | — | **BLOCKED**. Without .NET and without the user's WSL host, nothing live can run |

Toolchain: Python 3.13.18 + shapely 2.1.2 + pyproj 3.8.0, Node 22.23.5, Angular 22.3.0, Chrome present, Docker CLI present
(daemon not used). Gate A therefore stays **PARTIAL** until the .NET commands in `17-local-integration-guide.md` run on WSL.

## 2. Repository shape

- Backend: 1,420 tracked files, 146 commits. Clean Architecture `.NET` (API/Application/Domain/Infrastructure), 8 .NET test
  projects, 26 EF Core migrations, 170 HTTP route mappings, `python-services` (FastAPI; architecture, geometry, survey,
  regulations, validation, plan_editor, plans), `rag-service` (regulation extraction + retrieval).
- Frontend: 833 tracked files, 59 commits. Angular 22 standalone components with separate html/css/ts files, zod contracts,
  Konva plan canvas, Mapbox GL land map, Three.js 3D viewer (lazy chunk), and a custom PDF writer.

## 3. Capability audit by V3 module

Status vocabulary: **PRESENT-VERIFIED** (code + test executed here) · **PRESENT-UNVERIFIED** (code exists, test not executable
here, usually .NET) · **PARTIAL** · **ABSENT** · **DEFECT** (exists but conflicts with a V3 rule).

| Module | Existing evidence | Status | Main gaps for V3 |
| --- | --- | --- | --- |
| M01 Land & survey | Python `geometry/land/{crs,metrics,validation,location,geocoding}.py`, `geometry/land_integrity.py`, `edge_lineage.py`; survey PDF/OCR pipeline (`app/survey/*`); .NET `PUT /land`, `POST /land/validate`, `/land/confirm`, `/land/transform-preview`, `/land/revisions`, `PUT /land/edges/{edgeId}/role`; `LandRevision` entity; tests `test_land_*`, `test_survey_*` pass | PRESENT-VERIFIED (Python) / PRESENT-UNVERIFIED (.NET) | Confirmed edge roles (road frontage) are **not passed into generation** (V2 blocker E01–E04). There is no explicit north/orientation field on the land revision, and the provenance flag "user-estimated vs professionally surveyed" is not a first-class field |
| M02 GIS provider | Mapbox used directly in `land-map.ts`, `place-search.ts`, `land-location*.ts`; `runtime-config.schema.ts` holds the token config; backend refuses the client geocoder as a source of truth | PARTIAL | No provider abstraction (geocoding, search, rendering, availability). Quota or imagery failures are handled inside components rather than behind an interface |
| M03 Regulatory documents | rag-service `document_loader.py` (hash identity), routes `/documents`, `/extractions/{jobId}/review-package` | PARTIAL | No issuing authority, effective date, supersession, publication state or document audit history model |
| M04 Structured rules | `regulation_extraction/schemas.py` `CandidateRule` (ruleId, category, operator, value, unit, applicability with conditions, exceptions, source page/clause/table/char span, effective dates, extractionMethod); `reviewStatus` limited to PENDING/NEEDS_CORRECTION and `active: Literal[False]`; .NET `/rule-candidates` (+verify/reject/publish-proposal) | PARTIAL (candidate side strong) | There is **no approved, versioned rule model** that calculations may consume, and no reviewer-evidence record. Python calculations consume a flat `ApplicableRegulatoryConstraints` without per-value rule provenance |
| M05 Applicability | `applicability_evaluator.py` (floors, height, coverage, FAR, parking, room minima), `constraint_resolver.py` (gap list), rag `jurisdiction_resolver.py`, `conflict_detector.py` | PARTIAL + **DEFECT** | Rule *selection* by authority, zone, use, road class or floors is not implemented. `maxBuildingHeightM` uses `assumedFloorHeightM or 3.0`, a default inside a legal comparison, which violates the "no invented legal values" rule |
| M06 RAG | `regulation_retrieval/*`, `POST /regulations/retrieve`, `/regulations/assistant`; corpus absent ⇒ readiness degraded | PARTIAL (by design) | Real corpus blocked (STEP 8B/G06). Behaviour when the corpus is unavailable must stay explicit |
| M07 Buildable envelope | `geometry/footprint/{setbacks,feasibility,parcel}.py`: true polygon offsets per edge, holes preserved, conservative inner/outer bounds, FEASIBLE/INFEASIBLE/NEEDS_REVIEW | PRESENT-VERIFIED for setbacks | Setbacks are indexed by raw edge index, not edge role. Only a *synthetic* snapshot is accepted. There is no road reservation, easement or no-build zone, and coverage, FAR and height are not part of the envelope result. There is also no per-constraint evidence list in the response |
| M08 Geometry contract | `0.1-draft` geometry (rooms, walls, openings) shared Python/.NET/Angular; V2 derives furniture, swings and area breakdown on both sides (cross-tested ≤0.001 m²); `validation/geometry_hash.py`; .NET has 4 `FloorAreaM2` references | PARTIAL | There is no versioned V3 contract for envelope, levels/heights, opening ids/heights/sills, furniture, stairs, roof, metrics or integrity. `floorAreaM2` meaning differs between legacy jobs (Σ rooms) and V2 jobs (gross), and the UI does not label legacy values |
| M09 Requirements | `.NET Features/Requirements`, `RequirementRevision`, catalogue endpoint (`3a9c6ae`); engine supports min/preferred/max sizing | PARTIAL | No target area, budget, per-room adjacency, privacy, parking, outdoor or accessibility fields, and no pre-generation conflict validation. .NET `BuildRoomProgram` still skips unknown additional spaces (V2 B03) |
| M10 Generation | `app/architecture/*` (`bm-architectural-engine/2`): programme, banded planner (5 strategies), envelope fit, canonical walls, openings, furniture, assessment, diversity (topology distance ≥2, mirror/translation/relabel invariant); 30 architecture tests pass | PRESENT-VERIFIED (engine) | The engine does not consume road edge, orientation, parking or outdoor spaces. Light/ventilation is only "has an exterior window". There are no structural plausibility indicators |
| M11 Geometry QA | `assessment.py` circulation/door graph, overlap, containment, wall checks; `validation/geometry_checks.py`; `exact_plan_validation.py` | PARTIAL | Blocking, warning and recommendation are not separated in the API contract. Furniture-in-path and stair landing checks are missing |
| M12 Regulation validation | `compliance_evaluator.py` with fixed diagnostic codes | PARTIAL | Outcomes are not the five V3 outcomes (compliant / non-compliant / insufficient evidence / not applicable / professional review), and results carry no rule provenance |
| M13 Site plan | FE `drawing-export.ts` site sheet: parcel outline, edge lengths, footprint | PARTIAL | No north arrow, road frontage, setback lines, envelope, access, parking, coverage/FAR block or scale bar on the site sheet (see 02) |
| M14 Floor plans | FE `architectural-drawing.ts`: poché walls, door leaves/arcs, windows, furniture, stair treads, room labels, dimension chains, scale bar, schedules | PRESENT-VERIFIED (rendered) | Plan-level door/window marks, section markers, grid, overall + intermediate chains, millimetre dimensions, FFL tags, room codes, stair numbering/UP arrow and wet-room fittings detail are missing (see 02) |
| M15 Multi-storey | Engine levels 0–2, aligned stairs, upper-floor support; Scenario C tests | PARTIAL | No void/opening-above geometry, no floor-specific requirements, no three-storey acceptance test |
| M16 Elevations/sections/roof | FE `building-model.ts`, `building-drawings.ts` (4 elevations, A-A/B-B, roof plan) from the same boxes | PARTIAL | Elevations and sections are box diagrams (solid-filled cut). Openings are not drawn as frames/sills, roofs are flat only, and there are no level datums in mm, no material annotation and no section-mark coordination on plans |
| M17 Schedules | FE area/room/door/window schedules; quality summary | PARTIAL | No land/buildable/coverage/FAR schedule, no floor-wise GFA vs net table to the reference standard, and no opening type marks grouped by type with counts |
| M18 Parking/access | — | ABSENT | — |
| M19 Editor | Python `plan_editor/*`, `internal/plan_edit.py`, re-normalisation (`architecture/normalize.py`); FE `plan-canvas`, `plan-drag`, `plan-command-panel`; .NET `/plans/{id}/edits/validate`, `/versions`, `/revert` | PARTIAL | Furniture editing, layer visibility (only 3 layers), pan gesture and server re-running of the architectural gate after edits are missing |
| M20 AI refinement | .NET `POST /plans/{planId}/ai-edit/proposals`, FE `plan-intents.ts`, command schema with parity tool | PRESENT-UNVERIFIED | Live path is unverified, and proposals are not validated against the V3 gate |
| M21 PDF package | FE `drawingSheets` (A3, 6–8 sheets, title block, exact-scale rule); .NET `PreliminaryPdfRenderer` (evidence report) | PARTIAL | Generated in the browser only. Fonts are not embedded (a substitute renderer dropped the "²" glyph in this audit), and there is no cover sheet, regulation evidence summary sheet or revision table |
| M22 DXF/SVG | FE `plansDxf` (R12, metres, layers), `floorSvg`; historical ezdxf audit 0 errors | PRESENT-VERIFIED (FE tests) | No DIMENSION entities or site layer. The independent parser check has to be re-run for V3 |
| M23 Server export storage | none (no export artifact entity or endpoint) | ABSENT | Entire module |
| M24 Database | 26 migrations, MySQL 8.4, records/repositories | PRESENT-UNVERIFIED | No tables for rule versions, review records, validation evidence or export artifacts |
| M25 API integration | 170 routes; idempotency/concurrency headers allowed in CORS (`ed7bfec`) | PRESENT-UNVERIFIED | Live end-to-end journey never verified (V2 group N) |
| M26 Customer UI | Journey stepper, land, survey, requirements, generation, compare, plan, exports, review, reports pages | PARTIAL | Evidence review step and envelope/regulation panels missing; V3 states (blocked / review-required) are not consistent across pages |
| M27 Admin regulation review | FE `features/admin` (99 files); .NET rule-candidate endpoints | PARTIAL | Document versioning, supersession, publication controls and audit trail UI are missing |
| M28 Architect review | `ArchitectRequest` entity, `/architect-requests*`, FE `features/architect` | PARTIAL | Not bound to an immutable plan revision or drawing package hash |
| M29 Security | JWT, OTP, password policy, internal auth (`app/internal/auth.py`), ownership policy entity | PRESENT-UNVERIFIED | Internal secret readability is fixed only by a local ACL, with no permanent mechanism. .NET security suites were not run |
| M30 Observability | Correlation/readiness pieces exist in .NET; generation bounded (28–47 ms) with cancellation test | PARTIAL | No unified failure classification and no export performance measurement |
| M31 Testing | 1432 py + 260 rag + 927 ng executed here; Playwright config present | PARTIAL | .NET and Playwright not executed in this session |
| M32 Acceptance | `tests/architecture` scenarios A–F (engine level) | PARTIAL | V3 scenarios A–M are not implemented as a suite |
| M34 3D freeze | `building-3d.ts` present | PRESERVED | No changes are permitted, and none are planned |

## 4. Technical debt and inconsistencies found

1. **Invented default in legal check**: `applicability_evaluator.py` uses `assumedFloorHeightM or 3.0` in the height comparison.
2. **Flat constraint contract**: `ApplicableRegulatoryConstraints` holds bare numbers, so a calculation cannot cite which rule
   (id, version, page) produced a threshold.
3. **Two setback paths**: `geometry/footprint/setbacks.py` (edge-indexed synthetic snapshot) and
   `constraint_adapter.py` (coverage/FAR) are separate. They need to be unified in one envelope result.
4. **`floorAreaM2` ambiguity** (directive §8): legacy = Σ room area, V2 = gross. Stored revisions are not versioned for this meaning.
5. **Derived-not-persisted** architecture data (furniture, swings, opening heights) is computed independently in Python and TypeScript.
   They are cross-tested, but this is duplicated logic.
6. **Browser-only authoritative drawings** (M21/M23): deliverables are not stored, hashed or bound to a revision server-side.
7. **Non-embedded PDF fonts**: output appearance depends on the viewer.
8. **Docs sprawl**: >60 `FINAL-*` reports under `docs/captain-development`. V3 registers live under `docs/v3/` and supersede them for V3 scope.

## 5. Integration blockers (summary; full list in `18-blocker-register.md`)

.NET toolchain/NuGet unavailable here · live stack unavailable · real regulation activation blocked (8B/G06) · professional review not available.
