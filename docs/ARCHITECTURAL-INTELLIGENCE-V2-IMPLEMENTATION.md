# Architectural Intelligence V2 — implementation register and continuation

Branch: `feature/architectural-intelligence-v2` (backend, from `develop` 0cb1a84) ·
Frontend: `feature/professional-architectural-plans-v2` (from `develop` 33a53e9).
Status: **checkpoint 2** — the authoritative task register is now `ARCHITECTURAL-V2-FINAL-VERIFICATION.md`
(this file keeps the design description; its phase table reflects checkpoint 1). Local commits only: nothing pushed, no PR opened, nothing merged, nothing deployed.

## 1. What changed and why

The live defect (project 08a68efd…, job a3ac3b01…, `captain-generation-adapter/1+d04`): three translated copies of
one layout, 44.25 m² of rooms inside an ~18 × 15.5 m (279 m²) exterior-wall envelope (≈84 % residual space called
circulation), metrics that reported summed room area as both floor and footprint area.

A new engine, `python-services/app/architecture/` (`bm-architectural-engine/2`), replaces the generation path
behind the unchanged internal endpoint and the unchanged `0.1-draft` geometry contract:

| Stage | Module | Method |
| --- | --- | --- |
| Space programme | `program.py` | One space per requested slot (counts preserved). Furniture-driven concept sizes raised from the customer minimum; maxima respected; sizing steps preferred → halfway → minimum only when the site needs it. |
| Floor planning | `planner.py` | Deterministic banded plan (double-loaded corridor): entrance band / explicit hallway / private band. Five strategies (compact-family, privacy-split, open-living, zoned-wings, hall-entry). Shorter band stretches ≤ 25 %, rest becomes an L-notch (no inflated rooms). Shallow service rooms on the top storey are recessed (service yard). Upper floors re-packed into the ground band capacities; ground grows living rooms to carry them; staircase pinned first in the north band on every level. |
| Envelope fit | `engine.fit_envelope` | Footprint outline grown by half the exterior wall (mitre) must be **covered by the buildable region** (holes, irregular parcels, setbacks preserved). 0.25 m search grid, two orientations, deterministic preference. |
| Walls | `walls.py` | Canonical network from the tiling: split at T/X junctions, merged when separating the same rooms, shared walls exist once and are referenced by both rooms. Exterior = single owner (0.23 m), interior (0.115 m) — design defaults. Checks: duplicates, >2 sides, slivers < 0.3 m, closed outline. |
| Openings | `openings.py` | Entrance on the public room's exterior wall (or hall end); every room has a door straight to the hallway (no bedroom/bathroom pass-through); kitchen–dining / living–dining connections; windows on exterior walls only. Swing convention documented (hinge at offset start, into the served room). |
| Furniture | `furniture.py` | Library with real dimensions; deterministic placement inside the clear interior, avoiding door swings and keeping 0.6 m access to beds/sofas/tables/counters/WC. Missing required items → `FURNITURE_LAYOUT_INCOMPLETE`. |
| Assessment | `assessment.py` | Independent of the planner (reads contract geometry, so it also judges legacy plans): gross/net/circulation/stair/wall/unassigned areas, translation/mirror/relabel-invariant adjacency signature, topology distance, quality gate + transparent weighted score with explanations. |
| Diversity | `engine.generate_concepts` | Concepts kept best-score-first only if topology distance ≥ 2 from every kept concept. < 3 acceptable → `NEEDS_REVIEW / INSUFFICIENT_DIVERSITY` (no padding). |

Integration (`app/internal/generation.py`): `run_generation` now calls `_run_architectural` for both
`captain-generation-run/1` and `/2`. **Rollback switch**: `BM_GENERATION_ENGINE=legacy` restores the previous engine
unchanged. Metrics now mean what they say: `floorAreaM2` = total gross floor area, `footprintAreaM2` = ground gross
area, `roomCount` = all spaces (incl. hallways, consistent with D05 bridge). Plan validation and D06 comparison
ignore generated hallways when counting customer rooms.

Diagnostics added (all WARNING, never approvals): `ARCHITECTURAL_DESIGN_DEFAULTS`,
`CONCEPT_REQUIRES_PROFESSIONAL_REVIEW`, plus quality warnings. `SYNTHETIC_REGULATORY_EVIDENCE` stays.

### Area conventions (geometric, not statutory)
envelope = union of space polygons (wall centrelines) · gross = envelope + half exterior wall (outer face) ·
footprint = ground gross · clear = space minus half of each bounding wall · net = clear area of rooms (not hallway,
not stair) · wall area = gross − Σ clear (no double counting) · unassigned = area enclosed by walls but outside all
spaces (the legacy residual-space defect).

## 2. Implementation register

| Phase | Capability | Status |
| --- | --- | --- |
| 0 | Branches, baseline (1398 py pass / 2 env OCR failures), register | IMPLEMENTED AND VERIFIED |
| 0 | Protect catalogue fix (WSL workspace) | BLOCKED — device not connected; fix is not on GitHub; this branch does not touch those files |
| 1 | Preferred/min/max sizing, furniture minima, counts preserved, disclosed defaults | IMPLEMENTED AND VERIFIED |
| 1 | Target gross area, aspect preferences, floor allocation from customer, entrance/orientation prefs | PARTIAL — no requirements-contract fields yet; budget function exists, not exposed |
| 1 | Adjacency preferences from .NET (first-room-of-type mapping), unsupported additional spaces silently skipped | NOT IMPLEMENTED (.NET `PlanningServices.BuildAdjacency/BuildRoomProgram`) |
| 2 | Building footprint inside buildable region incl. wall face, holes, irregular land, L-shapes | IMPLEMENTED AND VERIFIED |
| 2 | Courtyards, parking/outdoor areas, edge-role/road-aware placement | NOT IMPLEMENTED |
| 3 | Deterministic constructive optimiser (strategies + sizing levels + scoring), bounded, cancellable | IMPLEMENTED AND VERIFIED (≈30–50 ms per run) |
| 3 | CP-SAT / local optimisation | NOT IMPLEMENTED (not needed for current programmes; no new dependency added) |
| 4 | Explicit hallway geometry, entrance, direct door access, no pass-through | IMPLEMENTED AND VERIFIED |
| 4 | Path-width/bottleneck/dead-end analysis beyond corridor width | PARTIAL |
| 5 | Translation/relabel/mirror-invariant diversity; honest INSUFFICIENT_DIVERSITY | IMPLEMENTED AND VERIFIED |
| 6 | Canonical shared walls, junction splitting, ext/int classes, closed envelope | IMPLEMENTED AND VERIFIED |
| 6 | Wall consistency after editor operations on split segments | IMPLEMENTED BUT NOT FULLY VERIFIED (editor accepts adjustAdjacent moves/resizes; post-edit wall re-canonicalisation not implemented) |
| 7 | Entrance, internal doors, windows on exterior only, swing convention, opening collision | IMPLEMENTED AND VERIFIED |
| 7 | Door height/sill, window types/ids in contract | NOT IMPLEMENTED (contract) |
| 8 | Furniture library, placement, containment, collision, swing clearance | IMPLEMENTED AND VERIFIED (Python + TS port cross-tested) |
| 8 | Furniture persisted in contract | NOT IMPLEMENTED (derived deterministically for display) |
| 9 | Floor programmes, stair alignment, upper floors supported, multi-floor GFA | IMPLEMENTED AND VERIFIED |
| 9 | Balconies/terraces modelled, elevations, wet stacking, structural checks | NOT IMPLEMENTED / BLOCKED (engineering inputs) |
| 10 | Versioned contract extension (furniture, swings, metrics, diagnostics) | NOT IMPLEMENTED — deliberately kept 0.1-draft; needs coordinated Python/.NET/Angular/DB change |
| 11 | Correct gross/footprint/net/circulation/wall metrics; clean display | IMPLEMENTED AND VERIFIED (Python ↔ TS agree to 0.001 m²) |
| 11 | Site coverage/FAR for compliance | PARTIAL — existing `evaluate_plan_compliance` still consumes room polygons |
| 12 | Separate quality gate (blocking/warning) independent of geometryValid | PARTIAL — engine gate implemented; ValidationResult contract still single flags |
| 13 | Quality scoring, weights, explanations, hard gates first | IMPLEMENTED BUT NOT FULLY VERIFIED (explanations computed, not yet in API contract) |
| 14 | Professional SVG renderer (poché walls, door leaves/arcs, windows, furniture, stairs, labels, chained dimensions, scale bar, layers, schedule) | IMPLEMENTED AND VERIFIED (unit + mock screenshots) |
| 14 | Zoom/pan beyond existing zoom, label collision avoidance beyond halo, north arrow, site overlay | PARTIAL |
| 15 | Floor switching, gross area display, schedules, compact compare | IMPLEMENTED AND VERIFIED (mock) |
| 15 | Full-screen viewer, quality explanations UI, regulatory status panel | NOT IMPLEMENTED |
| 16 | PDF drawing sheets | NOT IMPLEMENTED (.NET `PreliminaryPdfRenderer` untouched) |
| 17 | SVG/DXF export, elevations, sections, 3D | NOT IMPLEMENTED |
| 18 | Regulation boundaries (no invented rules, G06/8B on hold, Google Maps on hold) | RESPECTED |
| 19 | Security/ownership/idempotency untouched; bounded runtime; deterministic | VERIFIED (no auth/persistence code changed) |
| 20 | Python 1423 pass; Angular 872 pass + verify; .NET | .NET BLOCKED in cloud (NuGet 403) — run locally |
| 21 | Scenarios A–F | VERIFIED (tests/architecture) · G partial · H not implemented |
| 22 | Live integration | BLOCKED — local stack unreachable from this session |

## 3. Test evidence (cloud workspace)

```
python -m pytest -q python-services        # 1423 passed, 2 failed (OCR sandbox, container limits; same as baseline)
python -m pytest -q python-services/tests/architecture   # 25 passed
npm run verify  (frontend)                 # typecheck, lint, format, tokens, contrast 56/56, 872 tests, builds
dotnet build BuildMind.sln                 # BLOCKED: api.nuget.org 403 through the session proxy
```

## 4. Continuation (next slices, in order)

1. Run `dotnet test` locally (no C# changed; confirms contract round-trip with the new output) and the live
   journey on a disposable project; compare with job a3ac3b01 (do not modify it).
2. .NET `BuildRoomProgram`: stop dropping unknown additional spaces silently; map adjacency per slot.
3. Contract `0.2-draft` (coordinated): furniture, door swing, metrics breakdown, quality explanations, typed spaces.
4. PDF sheets from persisted geometry (reuse `PreliminaryPdfRenderer`, same drawing conventions).
5. Post-edit wall re-canonicalisation in `app/plan_editor` for split segments.

## 5. Rollback

Set `BM_GENERATION_ENGINE=legacy` on the Python service (no redeploy of .NET needed), or revert the branch.
No migrations, no schema changes, no data changes. Historical candidates are untouched.
