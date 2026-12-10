# 08 — Geometry Contract V3 (`bm-geometry/3.0`)

Code: `python-services/app/geometry/contract_v3.py`; route `POST /internal/v3/geometry/upgrade` (authenticated). Tests:
`tests/v3/test_contract_v3.py` (6).

## Shape
Identity (project, plan, land/requirements revisions, `revision`, `parentIntegrityHash`) · `coordinateSystem`, `units: m` · `site`
(parcel, edges with roles and lengths, north bearing + reference, boundary provenance, land area) · `envelope` (parts, status, policy,
rule-set version, synthetic flag) · `levels` (FFL, floor-to-floor, source) · `floors` (coded spaces with category ROOM/CIRCULATION/STAIR,
walls EXTERIOR/INTERIOR with thickness, openings with **building-wide type marks**, width/height/sill, swing hinge + served space,
connected spaces, height source; furniture rectangles) · `roof` (FLAT_CONCEPT, parapet) · `sectionCuts` A-A/B-B · `areas` · `provenance`.

## floorAreaM2 resolution
No field named `floorAreaM2`. `roomPolygonAreaM2` (Σ polygons at wall centrelines) and `grossFloorAreaM2` (to the outer face) are separate.
`provenance.legacyFloorAreaM2Meaning` records what the stored `metrics.floorAreaM2` meant: `ROOM_POLYGON_SUM` for
`captain-generation-adapter/*`, `GROSS_FLOOR_AREA` for `bm-architectural-engine/*`, otherwise `UNKNOWN`. Coverage/FAR *calculation* areas are
explicit (`regulatoryCoverageAreaM2` = footprint gross, `regulatoryFarAreaM2` = total gross) with `regulatoryAreaDefinitionReviewed=false`
until a reviewed rule defines which area a regulation counts.

## Design values
Heights are labelled `DESIGN_DEFAULT` (floor-to-floor 3.0, plinth 0.45, parapet 0.9, door 2.1, window 1.2/0.9, wet-room window 0.6/1.5;
identical to the Angular renderer) or `DESIGN_INPUT` when supplied. They are never used as legal values.

## Hashing
`integrityHash = "sha256:" + sha256(canonical_bytes)`, where canonical bytes are UTF-8 JSON with sorted keys, compact separators,
`ensure_ascii=False`, `allow_nan=False`, floats rounded to 6 decimals at construction, and `integrityHash` excluded. The source 0.1-draft
exact-byte hash is preserved as `provenance.sourceGeometryHash`, so existing validation bindings are untouched.
**.NET parity of the canonical form is not implemented yet** (must be added with persistence; unverified here).

## Compatibility
Read-side upgrade only: no stored revision is rewritten. V1 legacy and V2 engine revisions both upgrade (tested).


## bm-geometry/3.1 (session 3)
Readers accept 3.0 and 3.1. Additions (all derived, hashed like every other field):
`footprint` (RECTANGULAR | STEPPED | LINEAR | L_SHAPED | COURTYARD | U_SHAPED | UNKNOWN);
`voids[]` (COURTYARD at level 0, STAIR_OPENING on the upper level; never floor area);
`stairs[]` (type, levels, lower/upper space ids, riser count/height, going, width, flights with nosing lines and base
height, landings with height, opening void id, arrival point, headroom with a stated slab assumption, source,
`legalStatus = REVIEW_REQUIRED`, assumptions). Furniture uses `bm-furniture/3` on V3 documents (per-side wall faces).
