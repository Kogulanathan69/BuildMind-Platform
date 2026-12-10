# 07 — Regulation-Driven Buildable Envelope (`bm-envelope/3.0`)

Code: `python-services/app/geometry/envelope_v3.py` · tests: `python-services/tests/v3/test_envelope_v3.py` (13 tests).

## Inputs
Confirmed metric parcel (true polygon, caller's vertex order) · one `EdgeRole` per exterior edge (`FRONT`/`REAR`/`SIDE`/`UNKNOWN`) ·
V3 `ApplicabilityResult` · optional road centrelines · declared `Exclusion` zones (easement / no-build / access restriction, with
provenance `USER_DECLARED` / `SURVEY_EXTRACTED` / `PROFESSIONALLY_VERIFIED`) · optional `RequestedProgramme` (ground/total gross area,
floors, and **design inputs** floor-to-floor, plinth, parapet).

## Method
1. Setback per edge from the rule resolved for that edge's role. Offsets reuse `footprint/setbacks.build_footprint` (closed Euclidean
   neighbourhood of each edge, arcs inflated so the envelope is never closer than the setback; holes preserved).
2. Road reservation: `buffer(centreline, value)` removed. If a reservation rule applies but no centreline is established → review.
3. Exclusion zones removed; user-declared zones force review.
4. Capacities: footprint = min(coverage % × land area, envelope area); GFA = FAR × land area; floors = min(floor-count rule,
   ⌊(height − plinth − parapet) / floor-to-floor⌋) when the floor height is supplied. Height always adds `HEIGHT_DATUM_REVIEW`, because
   the regulation's measurement datum must be confirmed by a reviewer.
5. Programme check against established capacities only.

## Outcomes
`FEASIBLE` = all required categories (setback per present role, coverage, FAR) established, envelope non-empty and connected, programme fits.
It means feasible *against the evaluated rules*; `notEvaluated` lists the rest. `INFEASIBLE` = an established constraint is violated.
`REVIEW_REQUIRED` = otherwise. `SYNTHETIC_REGULATORY_EVIDENCE` and `PRELIMINARY_NOT_APPROVAL` are always attached as applicable.
No envelope geometry is produced while any edge setback is unknown: a partial envelope would imply a legal value of zero.

## Acceptance coverage (engine level)
A rectangle · B irregular polygon (true offsets, not bounding box) · E insufficient land / capacity exceeded / minimum plot ·
G missing evidence (no envelope, no defaults) · H unresolved jurisdiction · conflicting rules · unknown edge role · road reservation ·
easement split (disconnected → review) · real rules refused under the 8B hold.

## Integration (next)
C2 feeds `envelopeParts` into `architecture.engine.fit_envelope` and edge roles from `PUT /land/edges/{edgeId}/role` (.NET) into the
generation input, replacing the edge-indexed synthetic snapshot path. The M6 D01 `assess_feasibility` stays for existing callers.
