# Architectural V2 — final verification and task register

Statuses: IMPLEMENTED AND VERIFIED · IMPLEMENTED BUT UNVERIFIED · PARTIAL · BLOCKED · NOT IMPLEMENTED.
"Verified" means executed in the cloud workspace (Python 3.13 + shapely 2.1.2, Node/Angular, Chrome).
Nothing here was verified against the live .NET API or the WSL database (see REMAINING-BLOCKERS).
BE = `python-services/app/architecture/*`, FE = `src/app/shared/plan/*`, `src/app/features/customer/{plans,generation}/*`.

## Test evidence (exact)

| Command | Result |
| --- | --- |
| `python -m pytest -q` (python-services) | 1428 passed, 2 failed (`test_ocr_sandbox` ×2: container runs as root, OCR refuses root by design) |
| `python -m pytest -q tests/architecture` | 30 passed |
| `npm run verify` (frontend) | typecheck, lint, format, tokens, contrast 56/56, **890/890** unit tests, prod + mock builds |
| `npx playwright test e2e/accessibility.spec.ts` (mock build, 4 viewports) | 141 passed, 3 skipped (checkpoint run; skips are tests gated on live-backend env vars) |
| `ezdxf.recover.readfile(two-storey.dxf)` | 0 errors, 0 fixes; LINE 138, POLYLINE 103, TEXT 29, ARC 12, CIRCLE 5; `$INSUNITS`=6 (m) |
| `pdftotext` on generated sheets | m², ×, titles, schedules extracted correctly |
| `dotnet build` / `dotnet test` | **BLOCKED** (NuGet 403) — commands in LOCAL-INTEGRATION §4 |
| Live journey | **BLOCKED** (device not connected) |
| Performance | 28–47 ms per generation (Scenarios A–C), bounded (5 strategies × 3 sizing levels) |

## Register

| ID | Requirement | Status | Files / tests | Limitation |
| --- | --- | --- | --- | --- |
| A01 | Versioned architectural contract | PARTIAL | `drawing-export.ts`, `architectural-drawing.ts` derive envelope, wall classes, swings, furniture, stairs, dimensions, areas from 0.1-draft | No 0.2-draft schema; extras derived, not persisted |
| A02 | Python schema integration | PARTIAL | Validators unchanged; plan validation + D06 ignore hallways (`plan_validation.py`, `d06/comparison.py`) | No new Pydantic version |
| A03 | .NET contract integration | BLOCKED | No C# change needed for 0.1-draft output; unverified (no build) | Run .NET tests |
| A04 | Angular contract integration | IMPLEMENTED AND VERIFIED | Existing zod schemas accept engine output (mock fixtures from engine) | — |
| A05 | Historical compatibility | IMPLEMENTED AND VERIFIED | Assessment/renderer read legacy geometry (`test_legacy_*`); legacy metrics not reinterpreted in UI | Legacy `floorAreaM2` shown as the server value with the label "gross floor area" — see D02 |
| A06 | Geometry hashing | IMPLEMENTED BUT UNVERIFIED | Engine uses the existing `_canonical_hash`; no hash domain changed | .NET binding not re-run |
| A07 | Database compatibility | IMPLEMENTED BUT UNVERIFIED | No migration; JSON shape unchanged | Live DB not checked |
| B01 | Min/preferred/max dimensions | IMPLEMENTED AND VERIFIED | `program.py`, `test_room_sizes_are_not_always_the_minimum` | .NET sends min dims only |
| B02 | Target gross area | NOT IMPLEMENTED | `target_gross_area()` exists, not wired | Needs requirements + .NET fields |
| B03 | Additional spaces not discarded | NOT IMPLEMENTED | .NET `BuildRoomProgram` still skips unknown options | C# change |
| B04 | Room-level adjacency | NOT IMPLEMENTED | .NET maps first room of type; engine scores zoning, not per-slot preferences | C# + engine |
| B05 | Floor allocation | PARTIAL | Engine honours `floorLevel` per slot; .NET assigns levels by rule | — |
| B06 | Design preferences / zoning | PARTIAL | Public/service/private zoning in strategies | Styles not supported (not claimed) |
| B07 | Requirements UI | NOT IMPLEMENTED | — | Depends on B02–B05 |
| C01 | Envelope containment incl. wall face | IMPLEMENTED AND VERIFIED | `engine.fit_envelope`; Scenario D test | — |
| C02 | Optimisation | IMPLEMENTED AND VERIFIED | 5 strategies, sizing levels, quality ranking | Not CP-SAT |
| C03 | Circulation validation | IMPLEMENTED AND VERIFIED | `assessment.circulation_problems`; 4 tests (stairs, unreachable, bathroom pass-through, narrow hallway) | Furniture obstruction of paths not modelled |
| C04 | Diversity | IMPLEMENTED AND VERIFIED | `adjacency_signature`; Scenario F tests | — |
| C05 | Shared walls | IMPLEMENTED AND VERIFIED | `walls.py`; `test_walls_are_canonical_and_classified` | — |
| C06 | Doors | IMPLEMENTED AND VERIFIED | `openings.py` + FE `doorSymbols`; swing tests both sides | Hinge side fixed by convention |
| C07 | Windows | PARTIAL | Exterior-only, schedules with **default** height/sill | Heights not in geometry |
| C08 | Furniture | IMPLEMENTED AND VERIFIED | BE `furniture.py` + FE port, cross-tested | Derived, not persisted |
| C09 | Staircases | PARTIAL | Aligned stair rooms, treads + direction, vertical connectivity check | No landings/floor-opening geometry, no elevations |
| C10 | Multi-floor | IMPLEMENTED AND VERIFIED | Repack, support, stairs; Scenario C tests | Mock catalogue max 2 floors; 3 floors engine-supported, not demoed |
| C11 | Separate quality layers | PARTIAL | Engine gate separate from geometryValid | Contract still single flags |
| C12 | Quality ranking | IMPLEMENTED AND VERIFIED | `QUALITY_WEIGHTS`, explanations | Explanations not in API |
| D01 | Area definitions | PARTIAL | gross/net/circulation/stair/wall/unassigned (BE+FE agree ≤0.001 m²) | No courtyard/balcony/outdoor areas |
| D02 | floorAreaM2 semantics | PARTIAL | New jobs: gross (algorithm `bm-architectural-engine/2`); legacy jobs keep their stored meaning | UI does not yet label legacy values differently |
| D03 | Cross-check areas | IMPLEMENTED AND VERIFIED | `architectural-drawing.spec.ts` vs engine fixture | .NET not cross-checked |
| D04 | Coverage/FAR | NOT IMPLEMENTED | Existing compliance evaluator unchanged | — |
| D05 | Building height | NOT IMPLEMENTED | — | No level heights modelled |
| D06 | Lighting/ventilation | PARTIAL | Exterior-window check, NOT ESTABLISHED statement | No opening area/height evidence |
| D07 | Missing evidence ≠ compliant | IMPLEMENTED AND VERIFIED | PDF/schedules show NOT ESTABLISHED; synthetic warning kept | — |
| E01–E02 | Orientation / road entrance | NOT IMPLEMENTED | Explicitly stated as not established | No road-edge input |
| E03 | Site plan | PARTIAL | PDF site sheet: parcel, footprint, edge lengths | No setbacks/road/access path |
| E04 | Parking | NOT IMPLEMENTED | — | — |
| E05–E06 | Land methods / Mapbox | IMPLEMENTED AND VERIFIED (V3.1 branch, mock) | Unchanged here | — |
| F01 | Renderer uses backend geometry | IMPLEMENTED AND VERIFIED (mock) | `plan-canvas` | Live not run |
| F02–F05 | Walls, openings, furniture, dimensions | IMPLEMENTED AND VERIFIED | canvas + specs | Interior room dimensions in labels only |
| F06 | Labels | PARTIAL | Size-fitted labels with halo | No full collision solver |
| F07 | Controls | PARTIAL | Zoom, fit, full screen, floors, 3 layers | No pan gesture, no site layer on screen |
| F08 | Presentation | IMPLEMENTED AND VERIFIED | Ivory sheet inside the dark theme; axe pass | — |
| F09 | Generation page | PARTIAL | Status, previews, gross area, schedules, warnings | No quality explanation panel |
| F10 | Comparison | PARTIAL | Compact drawings + existing metrics | No per-floor metrics |
| F11–F12 | Select / confirm | IMPLEMENTED AND VERIFIED (mock) | Existing flow + tests | Live not run |
| F13 | Reports page | IMPLEMENTED AND VERIFIED (mock, unchanged) | — | — |
| G01–G03 | Editing new geometry, move/resize | IMPLEMENTED AND VERIFIED (Python) | edit-preview with `adjustAdjacent`; invalid moves rejected | UI uses existing neighbour policy control |
| G04–G07 | Re-normalise walls, re-attach openings, re-check overlap/access after edits | IMPLEMENTED AND VERIFIED (Python) | `architecture/normalize.py`, `internal/plan_edit.py`, 2 new tests + updated edit test | Furniture/areas recomputed on the client from the candidate |
| G05–G08 | Openings/furniture/circulation/area after edit | PARTIAL | Frontend recomputes drawing, furniture and areas from the server candidate | Server does not re-run the architectural gate on edits |
| G09–G11 | Hashes, save/confirm, AI edits | IMPLEMENTED BUT UNVERIFIED | Unchanged server flows | Live not run |
| H01–H09 | Title block, site, floor sheets, stairs, area/room/door/window schedules | IMPLEMENTED AND VERIFIED | `drawing-export.ts`, `pdf-writer.ts`, 9 + 2 tests, rendered with poppler | Browser-generated download, not stored by the server |
| H10 | Quality summary | IMPLEMENTED AND VERIFIED | Schedules sheet | — |
| H11 | Regulatory appendix improvements | NOT IMPLEMENTED | Existing .NET evidence report unchanged | — |
| H12 | Exact scale | IMPLEMENTED AND VERIFIED | `fitScale`; "1:100 at A3" only when exact | — |
| H13 | Browser/PDF consistency | IMPLEMENTED AND VERIFIED | Same drawing model for screen, PDF, SVG, DXF | — |
| H14–H15 | PDF safety / server download | PARTIAL | Built from the authorised plan revision; server limits unchanged | Not persisted server-side |
| I01 | SVG export | IMPLEMENTED AND VERIFIED | `floorSvg` test (DOMParser) | — |
| I02 | DXF export | IMPLEMENTED AND VERIFIED | `plansDxf` tests + ezdxf audit | R12 POLYLINE, TEXT (no DIMENSION entities) |
| I03–I04 | Front/rear/left/right elevations | IMPLEMENTED AND VERIFIED | FE `building-model.ts`, `building-drawings.ts`, `building-model.spec.ts`; PDF sheet A2 | Heights are declared concept defaults (plinth 0.45, floor-to-floor 3.0, parapet 0.9) |
| I05 | Sections A-A / B-B | IMPLEMENTED AND VERIFIED | same; PDF sheet A3 | No structural layers |
| I06–I07 | Roof plan / lower roof-terrace | IMPLEMENTED AND VERIFIED | `roofPlan`, PDF sheet A4 | Flat roof concept only; no pitched roofs |
| I08–I09 | 3D model + viewer | IMPLEMENTED AND VERIFIED (mock app, Chrome/SwiftShader) | `building-3d.ts`, Three.js 0.181.0 lazy chunk; orbit, zoom, reset, floor visibility | Not live; scope change vs CLAUDE.md '2D MVP' invariant — flagged for Team Captain |
| I10 | Cross-output consistency | IMPLEMENTED AND VERIFIED | 2D, PDF, SVG, DXF, elevations, sections, roof and 3D all derive from the same floors (`buildingBoxes`) | — |
| J | Regulation/RAG boundaries | IMPLEMENTED AND VERIFIED | No rules invented; NOT ESTABLISHED shown | 8B/G06, Google Maps on hold |
| K01–K05 | Auth, ownership, revisions, writes, idempotency | IMPLEMENTED BUT UNVERIFIED | No auth/persistence code changed | — |
| K06–K09 | Jobs, DB, Docker, readiness | BLOCKED | Commands in LOCAL-INTEGRATION | — |
| K10 | Performance | IMPLEMENTED AND VERIFIED | 28–47 ms; cancellation test | — |
| K11 | Secrets | IMPLEMENTED AND VERIFIED | Diffs scanned; no config/tokens committed | — |
| L01 | Python suite + OCR investigation | IMPLEMENTED AND VERIFIED | Root cause documented | — |
| L02–L03 | .NET build/tests | BLOCKED | — | — |
| L04 | Angular | IMPLEMENTED AND VERIFIED | `npm run verify` | — |
| L05–L06 | Playwright / a11y | IMPLEMENTED AND VERIFIED (mock) | 141 passed, 3 skipped | Live specs need env |
| L07–L08 | PDF / export tests | IMPLEMENTED AND VERIFIED | specs + ezdxf + poppler | — |
| L09 | Security regression | BLOCKED | .NET suites | — |
| M1–M3, M5–M7, M11, M12 | Scenarios | IMPLEMENTED AND VERIFIED (engine/fixture) | `tests/architecture` | Not live |
| M4 | Three storeys | PARTIAL | Engine supports levels 0–2; no dedicated test | — |
| M8 | Editing | PARTIAL | Python edit-preview tests | Live save/confirm not run |
| M9–M10 | PDF / export consistency | IMPLEMENTED AND VERIFIED (fixture) | exports from engine geometry | Not live |
| N | Live journey | BLOCKED | DEMO-GUIDE | — |
| O | Delivery package | IMPLEMENTED AND VERIFIED | bundles + patches + LOCAL-INTEGRATION | — |

Screenshots delivered so far are **mock application** (engine-produced fixture data) or **fixture renders**;
none is live-backend evidence.
