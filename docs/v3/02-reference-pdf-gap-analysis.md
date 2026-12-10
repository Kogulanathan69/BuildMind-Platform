# 02 — Reference PDF Gap Analysis (Module 33)

Reference: `SRD-2026-001_R1.pdf` (SHA-256 `ab420e55…5484`, verified). It is **one A1 sheet** (2383.9 × 1683.7 pt, landscape),
produced with "Microsoft: Print To PDF" from CAD output and holding one embedded raster (the location map). The whole page was
rasterised at 150 dpi and inspected in 12 tiles. Text was extracted with `pdftotext -layout`.

**Use limits.** This file is a *drawing-quality benchmark only*. It is not a regulatory source. Its numbers (coverage
percentage, FAR, sizes, levels) are not thresholds and must not be reused. Client names, address, deed/survey numbers,
ward and division identifiers, site dimensions and the structural/reinforcement specifications it contains are **private
project data**: none are copied into BuildMind code, fixtures, tests or generated projects. Observations below describe
*conventions*, not content.

BuildMind comparison basis: the current A3 package rendered by `drawingSheets()` at checkpoint `4b29f0c` from the engine fixture
`architectural-engine-sample.json` (two-storey), with a synthetic parcel. It has 8 sheets: site, ground, first, elevations, sections, roof,
2× schedules. Evidence images are in the checkpoint workspace (`samples/baseline-*.png`).

## 1. Sheet inventory: reference regions vs BuildMind sheets

| Reference region (single A1) | BuildMind today | Gap |
| --- | --- | --- |
| Front elevation 1:100 | Elevations sheet (4 elevations, box diagram) | Quality gap (§3.6) |
| Section A-A 1:100 | Sections sheet | Quality gap (§3.7) |
| Section B-B 1:100 | Sections sheet | Quality gap |
| Ground floor plan 1:100 with area | Ground floor sheet | Convention gaps (§3.2–3.5) |
| First floor plan 1:100 with area | First floor sheet | Same |
| Roof-top & rainwater plan 1:100 with area | Roof plan (flat concept) | Roof terrace area, water tank, down-pipes, falls missing |
| Site plan 1:250 | Site sheet (parcel + footprint + edge lengths) | Major gap (§3.1) |
| Site location map + coordinates | — | Blocked: Google Maps on hold. A Mapbox static or "location not shown" panel is possible under M02 |
| Plot coverage + FAR calculation block | — | **Missing** (M17) |
| Door schedule (type mark, W, H, description, count, area) | Door schedule per opening (mark, between, W, H) | Must group by type with count and area |
| Window schedule (same columns) | Window schedule per opening, default heights | Same; heights and sills must come from geometry |
| Floor area schedule (per floor + total) | Area schedule (gross / rooms / circulation / stairs / walls) | Add numbered per-floor GFA total table to match statutory presentation |
| Land administrative references (ward, division, deed, survey plan) | — | Add *fields* (user-entered, optional, unverified label) to land metadata. No values copied |
| Sign-off boxes (architect, engineer, draughtsperson, applicant) | — | Add **empty** review boxes marked "Not reviewed". Never pre-filled, never signed (directive §4) |
| Title, drawn by, date, drawing number | Title block (project, ref, drawing, number, revision, date, scale, units, status) | BuildMind is already stronger on revision, status and units. Add a revision table |
| Legend (roof line, setback line, road centre/limit line, proposed/demolished hatches) | — | **Missing** (M13/M14) |
| Construction details: slab/beam reinforcement, column foundation, staircase, seal pit, waste pit, rainwater tank | — | **Out of scope** for generation. These are structural/engineering specifications (§4 forbids unverified structural specs). BuildMind shows a "details by qualified engineer" placeholder only |

## 2. Sheet format

| Aspect | Reference | BuildMind | Action |
| --- | --- | --- | --- |
| Sheet size | A1 single sheet, all drawings | A3 multi-sheet | Keep A3 as default (printable). Add an **A1 composite** option (M21) |
| Scales | 1:100 plans/elevations/sections, 1:250 site, 1:50/1:25 details | Exact-scale rule (`fitScale`), 1:100 at A3 when it fits | Keep the exact-scale rule. Print the scale under each view title as the reference does |
| View titles | Underlined bold title + "Scale :- 1:100" + "Area :- n Sq.m" | Sheet title only | Per-view title block under each drawing |
| Fonts | CAD fonts, embedded raster of vector text | Non-embedded Helvetica (glyph substitution risk) | Embed a font subset (M21) |

## 3. Drawing-by-drawing conventions

### 3.1 Site plan (M13): largest gap
Reference shows boundary with every edge dimensioned, building footprint hatched, proposed elements (car park, pits, tank), boundary
wall type, road name direction, offsets from building to boundaries, a radius annotation for wells, and a north arrow.
BuildMind shows parcel, footprint and edge lengths only.
**Missing:** north arrow · road frontage + road label · setback lines per edge with values · buildable envelope outline · building-to-boundary
offsets · access/driveway · parking bay · outdoor areas · legend · scale bar on sheet · coverage/FAR block.
**Dependencies:** M01 (edge roles, north), M07 (envelope + evidence), M18 (access/parking), M17 (coverage/FAR).

### 3.2 Walls and poché (M14)
Reference: external block walls drawn as double lines with cross-hatch fill; internal walls thinner; columns shown.
BuildMind: solid black exterior, solid grey interior, thicknesses from the 0.23/0.115 m design defaults.
**Gap:** hatch pattern option and column markers. Wall material labelling (e.g. "250 mm block wall") only when it is a user/engineer input, never invented.

### 3.3 Openings (M14)
Reference: door leaf + swing arc, window as triple line in wall, **type marks on plan** (D, D1, D2, W, W1–W3, FL) matched to schedules, A/C units, sills.
BuildMind: leaf + arc and window lines are drawn; marks are only in the schedules.
**Gap:** plan-level opening marks · type grouping · sliding/double-leaf variants.

### 3.4 Dimensions (M14)
Reference: millimetre integers, tick (oblique slash) terminators, **three dimension tiers** on each side (openings/walls → rooms → overall), extension lines offset from wall face.
BuildMind: metres with 2 decimals, one room tier + one overall tier on two sides, simple ticks.
**Gap:** mm option (default for drawings) · third (opening) tier · all four sides where useful.

### 3.5 Labels, stairs, levels, markers (M14/M15)
Reference: room letter code + name + area (m²) · stair treads **numbered** with "UP" arrow and walk line · "Open above" voids with cross lines · section markers A/B with direction arrows at both ends of cut line · grid/axis references.
BuildMind: name + size + area · treads with direction · no numbering, no void, no section markers.
**Gap:** room codes · tread numbering + UP · void ("open above") geometry (requires M08 + M15) · section cut markers consistent with M16.

### 3.6 Elevations (M16)
Reference: drawn facade with window frames, doors, roof tiles/parapet, columns, railings; level datum symbols (quartered circle) with mm levels (Ground 0, Ground Floor 610, First Floor 3785, Terrace 6960, Roof 8671); vertical dimension chain.
BuildMind: outline boxes per floor with flat-filled openings, text level marks in metres.
**Gap:** opening frame/sill representation · level datum symbol + mm levels · vertical dimension chain · parapet/roof profile from geometry. Heights must be labelled concept defaults unless the user supplies them.

### 3.7 Sections (M16)
Reference: cut slabs and walls thick, beyond-elements thin, ground hatch, stair in section, floor-to-floor and slab-bottom levels, room labels in section, horizontal dimension chain.
BuildMind: solid black fill of cut floor zones (reads as a block), no slab/ground distinction, no labels.
**Gap:** cut vs beyond line weights · slab bands (thickness = labelled concept default) · ground hatch · room names · level datums · horizontal chain. No structural member sizing (out of scope).

### 3.8 Schedules and calculations (M17)
Reference coverage block: *ground floor area ÷ plot area × 100* and FAR block: *total floor area ÷ plot area*. These are presented as
calculations. The thresholds themselves are absent, so the reference shows the computation, not compliance.
BuildMind: area breakdown by type, no coverage/FAR.
**Gap:** coverage + FAR **calculation** block with explicit formula, units and source of each area (gross per M08). The compliance
outcome is shown only when an approved rule exists (M12), otherwise "Threshold: not established".

## 4. Where BuildMind already meets or exceeds the reference

- Revision, status ("PRELIMINARY CONCEPT — NOT FOR CONSTRUCTION"), units and regulatory status in every title block.
- Exact-scale rule (the scale is never printed when it is not true).
- Single geometry source for screen, PDF, SVG and DXF (V2 I10).
- Room schedule with clear areas and an explicit quality summary.
- Professional-review notice on every sheet.

## 5. Gap → module → dependency register

| # | Gap | Module | Depends on | Priority |
| --- | --- | --- | --- | --- |
| G1 | North arrow on site + plans | M13/M14 | M01 orientation field | P1 |
| G2 | Road frontage, setback lines, envelope on site plan | M13 | M01 edge roles → M07 envelope evidence | P1 |
| G3 | Coverage/FAR calculation block | M17 | M08 gross-area semantics, M07 land area | P1 |
| G4 | Opening type marks on plans + grouped schedules | M14/M17 | M08 opening ids/types | P1 |
| G5 | mm dimensions, 3-tier chains, tick terminators | M14 | none (presentation) | P1 |
| G6 | Section cut markers on plans coordinated with sections | M14/M16 | M16 cut definitions | P1 |
| G7 | Stair numbering, UP arrow, walk line | M14/M15 | M08 stair object | P2 |
| G8 | Void / open-above geometry | M15 | M08 levels + voids | P2 |
| G9 | Elevation openings, level datums (mm), vertical chains | M16 | M08 level heights/opening heights | P1 |
| G10 | Section line weights, slab bands, ground hatch, labels | M16 | M08 levels | P1 |
| G11 | Legend | M13/M14 | none | P2 |
| G12 | Empty, unsigned professional review boxes | M21 | M28 status | P2 |
| G13 | Per-view titles with scale + area | M21 | none | P1 |
| G14 | Embedded fonts | M21 | none | P1 |
| G15 | A1 composite sheet option | M21 | G1–G13 | P3 |
| G16 | Server-generated, stored, hash-bound package | M23 | M08, M24 | P1 |
| G17 | Location map panel | M02 | Mapbox static; Google on hold | P3 |
| G18 | Access/driveway/parking on site plan | M18 | M07, M09 parking | P2 |
| G19 | Land admin reference fields (optional, user-declared) | M01 | M24 | P3 |
| — | Construction/structural details | — | **Not generated** (directive §4) | Excluded |


## 6. Session 4 status of the E3 review findings

| Finding (E3 PDF review) | Status | Evidence |
| --- | --- | --- |
| Second A1 sheet almost empty | **Fixed**: free-rectangle packer, largest drawings first, schedules/notes fill gaps; scales unchanged | `test_a1_packs_the_courtyard_package_onto_one_sheet_without_rescaling`; `samples/*-A1.pdf` |
| Dimension spacing / collisions | **Improved**: chain points closer than 0.12 m (tier 0) / 0.24 m (outer tiers) merged; full collision avoidance not claimed | visual review of samples |
| Elevation articulation | **Improved** from geometry only: plinth at ground FFL, slab bands per upper FFL, coping and roof-slab line on parapet faces, hatch on recessed planes | `test_elevation_articulation_lines_come_from_the_levels` |
| Roof access / representation | **Partial**: roof plan shows rainwater outlets at the two lowest inner corners labelled "assumed position"; no roof access hatch is invented (no regulation or design input) | roof plan in samples |
| Per-rule evidence in the package | **Done** for the render path: one row per rule (category, scope, measured, operator, limit, rule id/version, source page), labelled SYNTHETIC when synthetic | `test_render_computes_per_rule_evidence_for_the_exact_revision` |
| Fonts / cross-format consistency | Unchanged and still tested (embedded Noto subsets; SVG/DXF/PDF same geometry and marks) | `tests/v3/test_drawings_v3.py` 19 passed |
| Drawings verified against the accepted revision | Every artifact carries and is checked against the revision integrity hash (render refuses mismatches; download header) | drawings tests; OfflineChecks |
