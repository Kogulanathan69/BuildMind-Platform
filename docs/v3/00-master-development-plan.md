# 00 — BuildMind V3 Master Development Plan

Directive: `BuildMind-V3-Master-Directive.md` (SHA-256 `fff41f67…5295`). Branches: backend
`feature/regulation-driven-architectural-v3` from `a192409`, frontend `feature/regulation-driven-architectural-v3-ui` from `4b29f0c`.
Local commits only, authored as Kogulanathan. Nothing is pushed, merged or deployed.

Standing restrictions: STEP 8B/G06 on hold · no real regulation activation · Google Maps on hold · 3D frozen (viewer preserved) ·
production NO-GO · no invented Sri Lankan rules · no structural specifications · no fabricated evidence.

## 1. Dependency graph

```
M00 audit ─┬─ M33 benchmark
           │
M01 land (edge roles, north, provenance) ─────────────┐
M02 GIS provider (independent, FE)                    │
M03 documents ── M04 approved rule model ── M05 applicability resolver ─┬─ M06 RAG (evidence only)
                                                       │                │
                                                       └── M07 envelope ◄┘
                                                              │
M09 requirements ───────────────┐                             │
                                ▼                             ▼
                 M08 geometry contract V3 ◄──────────── (envelope, site, levels)
                                │
              ┌─────────────────┼───────────────────────┬──────────────┐
              ▼                 ▼                       ▼              ▼
     M10 generation ── M11 geometry QA ── M12 regulation validation   M15 multi-storey
              │                                                        │
              ▼                                                        ▼
   M13 site · M14 floor plans · M16 elev/sect/roof · M17 schedules · M18 parking/access
              │
   M19 editor ── M20 AI refinement
              │
   M21 PDF ── M22 DXF/SVG ── M23 server export storage ── M24 DB (needed earlier for M03/M04/M23)
              │
   M25 API · M26 customer UI · M27 admin review UI · M28 architect review · M29 security · M30 observability
              │
   M31 tests · M32 acceptance A–M          (M34 freeze applies throughout)
```

Critical path: **M04 → M05 → M07 → M08 → M10/M11/M12 → M13/M14/M16/M17 → M21/M22 → M23**.

## 2. Execution environments

| Work | Where it can be verified |
| --- | --- |
| Python services, rag-service, Angular unit tests, Angular builds, export parsing (ezdxf, poppler) | This cloud workspace |
| .NET build/tests, EF migrations, MySQL, live journey, Docker, Playwright against live API | **Only on the WSL host** (NuGet blocked here). Each .NET slice ships with exact commands in `17-local-integration-guide.md` and stays "IMPLEMENTED BUT UNVERIFIED" until they are run |

Consequence: .NET-side work (M23 endpoints, M24 migrations, M25 wiring) is written to compile against the existing patterns and
recorded as unverified. Python/Angular slices land first and carry the authoritative logic, so .NET changes stay thin.

## 3. Prioritised implementation plan (dependency order)

| Step | Slice | Modules | Repo | Verifiable here |
| --- | --- | --- | --- | --- |
| B1 | Approved structured rule model (versioned, reviewer evidence, synthetic flag, publication gate) + V3 applicability resolver with explicit UNRESOLVED/CONFLICT/NOT_APPLICABLE | M04, M05 | backend/python | Yes |
| B2 | Regulation-driven buildable envelope V3: setbacks by **edge role**, road reservation, easements/no-build zones, coverage/FAR/height capacity, per-constraint evidence, FEASIBLE/INFEASIBLE/REVIEW_REQUIRED. Remove the invented 3.0 m height default | M07, M05 | backend/python | Yes |
| B3 | Land V3 metadata: north bearing, survey provenance (USER_ESTIMATED / SURVEY_EXTRACTED / PROFESSIONALLY_VERIFIED), edge roles into generation input | M01 | python + .NET (unverified) | Partly |
| B4 | GIS provider abstraction around Mapbox (geocode, search, render, availability, quota errors) | M02 | frontend | Yes |
| B5 | Document registry metadata (authority, version, effective/superseded, review/publication state, audit) | M03, M27 | rag-service + .NET | Partly |
| C1 | Geometry contract **V3** (`bm-geometry/3.0`): site, envelope, levels with heights, spaces, walls, openings with ids/types/heights/sills, furniture, stairs, voids, roof, metrics (gross/footprint/net/circulation/wall), CRS/units, integrity hash; up-converter from 0.1-draft + V2; `floorAreaM2` resolved as `grossFloorAreaM2` with legacy label | M08 | python + Angular zod | Yes |
| C2 | Generation consumes envelope V3 + edge roles; validation split into blocking/warning/recommendation; five regulation outcomes with rule provenance | M10, M11, M12 | python | Yes |
| C3 | Requirements V3 fields + pre-generation conflict validation | M09 | python + .NET + Angular | Partly |
| D1 | Drawing upgrades: mm 3-tier dimensions, opening marks, section markers, north arrow, stair numbering, room codes, per-view titles, legend | M14, M15 | frontend | Yes |
| D2 | Site plan V3: road, setbacks, envelope, offsets, access/parking, coverage/FAR block | M13, M17, M18 | frontend | Yes |
| D3 | Elevations/sections V3: opening frames, level datums (mm), cut/beyond weights, slab bands, ground hatch | M16 | frontend | Yes |
| E1 | Editor: furniture edits, layers, pan; server gate re-run after edits | M19 | python + Angular | Yes |
| E2 | AI refinement proposals validated by the V3 gate before confirmation | M20 | python + .NET | Partly |
| E3 | PDF: embedded fonts, cover, evidence summary, revision table, empty review boxes, A1 composite | M21 | frontend (renderer shared) | Yes |
| E4 | DXF DIMENSION entities, site layer; ezdxf re-validation | M22 | frontend | Yes |
| E5 | Server-side export generation/storage bound to revision + geometry hash | M23, M24 | python renderer + .NET endpoints/migration | Partly |
| F | API, security (permanent internal-secret mechanism), observability | M25, M29, M30 | .NET mainly | Unverified here |
| G | Acceptance suite A–M (engine/fixture level here; live on WSL) | M31, M32 | both | Partly |

## 4. Quality gates

| Gate | Status at Phase A close |
| --- | --- |
| A Baseline | **PARTIAL**: Python 1432/1432 (incl. non-root OCR), rag 260/260, Angular 927/927 + typecheck/lint/format/tokens/contrast/build/build:mock passed. .NET not runnable here |
| B–J | Not started |
| K Real regulation activation | **BLOCKED** (STEP 8B/G06) |
| L Professional review | **BLOCKED** (requires a qualified reviewer) |

## 5. Checkpoint discipline

`docs/v3/CHECKPOINT.md` is updated at the end of every slice, with phase, modules, branch/commit, files, tests run, results,
blockers and the next exact task. A copy of the repos is bundled after each phase.
