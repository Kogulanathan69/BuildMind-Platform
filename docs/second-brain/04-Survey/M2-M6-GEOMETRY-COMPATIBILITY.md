# BuildMind — M2/M6 D04 Geometry Compatibility

**Status:** ISOLATED DEVELOPMENT — GO
**Shared contract:** PROVISIONAL
**Production integration:** NO-GO
**Last updated:** 2026-11-22
**Owner:** Backend Member 2
**Coordination:** Backend Member 6 / Backend Member 4

## 1. Purpose

This document records the M2 land-geometry handoff proposal and the current compatibility position for M6 feasibility and generation work.

It distinguishes Captain-approved technical conventions, existing M2 implementation evidence, provisional proposals and unresolved shared decisions.

This document does not publish or authorize a shared API contract, persistence migration or production integration.

## 2. Approved Technical Baseline

The following conventions are approved by the Team Captain for isolated development:

- Canonical interchange CRS: EPSG:4326 (WGS84).
- GeoJSON coordinate order: longitude, latitude.
- Metric calculations must use a suitable projected CRS.
- Distance and perimeter units: metres.
- Area unit: square metres.
- Preserve original source CRS and source coordinate values.
- Use explicit PyProj transformations with `Transformer.from_crs(..., always_xy=True)`.
- Exterior rings: counterclockwise.
- Interior rings: clockwise.
- Validate geometry after transformation.
- Do not silently assign a CRS to unlabelled coordinates.
- Do not hardcode one UTM zone globally.

These conventions do not constitute acceptance of the current implementation.

## 3. Existing M2 Implementation

Current local implementation references:

- `python-services/app/geometry/land/validation.py`
- `python-services/app/geometry/land/__init__.py`
- `python-services/tests/test_land_geometry.py`

Current validator characteristics:

- Accepts coordinates already expressed in a confirmed local metric frame.
- Checks coordinate shape, numeric values and finiteness.
- Rejects unclosed rings and duplicate consecutive vertices.
- Checks polygon topology and invalid geometry.
- Calculates area in square metres and perimeter in metres, assuming the input frame is metric.

Current limitations:

- No source CRS parsing or preservation contract.
- No CRS transformation.
- No projected calculation CRS selection.
- No exterior/interior orientation normalization.
- No WGS84 GeoJSON output.
- No ProjectId or LandRevisionId binding.
- No parcel-edge identity or exclusion semantics.

Previously reported results: 10 focused tests and 874 Python regression tests passed before CRS implementation. These are historical pre-CRS results and must not be treated as CRS acceptance evidence.

## 4. Proposed M2-to-M6 Geometry DTO

**Status: PROVISIONAL — for isolated compatibility analysis only.**

Illustrative structure:

    {
      "contract_version": "0.1-provisional",
      "project_id": "project-id",
      "land_revision_id": "land-revision-id",
      "source_crs": "EPSG:4326",
      "calculation_crs": "UNRESOLVED",
      "geometry_crs": "EPSG:4326",
      "geometry": {
        "type": "Polygon",
        "coordinates": []
      },
      "area_m2": null,
      "perimeter_m": null,
      "validation_status": "PENDING",
      "validation_diagnostics": []
    }

Field intent:

- `contract_version`: identifies the proposed DTO version.
- `project_id`: project identity; persistence binding is pending M4.
- `land_revision_id`: immutable land revision identity; binding is pending M4.
- `source_crs`: CRS of the original input coordinates.
- `calculation_crs`: actual projected CRS used for metric calculations.
- `geometry_crs`: CRS of the output geometry; proposed EPSG:4326.
- `geometry`: GeoJSON geometry in longitude/latitude order.
- `area_m2`: area calculated in the projected metric frame.
- `perimeter_m`: perimeter calculated in the projected metric frame.
- `validation_status`: proposed validation outcome; final enum is unresolved.
- `validation_diagnostics`: structured validation findings; final schema is unresolved.

Polygon versus MultiPolygon support, nullability, numeric precision, diagnostic codes and final field names require joint contract verification.

## 5. Provisional and Unresolved Decisions

The following must not be silently defaulted:

| Decision | Status | Coordination |
|---|---|---|
| Exact calculation CRS | Unresolved | M2/M6 |
| Coordinate origin and local frame | Unresolved | M2/M6 |
| Coordinate precision | Unresolved | M2/M6 |
| Boundary comparison tolerance | Unresolved | M2/M6 |
| Geometry validity tolerance | Unresolved | M2/M6 |
| Area/perimeter comparison tolerance | Unresolved | M2/M6 |
| Confirmed parcel binding | Unresolved | M2/M4 |
| LandRevisionId persistence binding | Unresolved | M4 |
| Parcel-edge identity | Unresolved | M2/M6 |
| Exclusion semantics | Unresolved | M2/M6 |
| Final geometry DTO and version | Provisional | M2/M6/M4 |
| Candidate/editor geometry acceptance | M3-owned | M3 |

## 6. Synthetic Acceptance Fixture Plan

### Positive fixtures

1. EPSG:4326-labelled known rectangle transforms into an explicitly selected projected CRS.
2. Source CRS and original coordinate values remain preserved.
3. A projected geometry transforms back to WGS84 in longitude/latitude order.
4. Exterior ring is normalized counterclockwise.
5. Interior ring is normalized clockwise.
6. Polygon remains closed and valid after normalization.
7. Metric area and perimeter are consistent with an independently calculated expected result within an explicitly agreed tolerance.
8. Same geometry and same land revision retain consistent identity in a synthetic handoff fixture.

### Negative fixtures

1. Missing source CRS is rejected as ambiguous.
2. Unsupported CRS identifier is rejected explicitly.
3. Invalid coordinate values are rejected.
4. Latitude/longitude values outside EPSG:4326 valid ranges are rejected.
5. Self-intersecting geometry is rejected.
6. Empty geometry is rejected.
7. Invalid geometry after transformation is rejected.
8. A stale or mismatched LandRevisionId is rejected or marked inconclusive according to the future agreed contract.
9. Missing required parcel-edge identity is not silently inferred.
10. Unknown exclusion semantics must not be interpreted as confirmed buildable area.

These are planned fixtures, not completed test results.

## 7. PyProj Environment Blocker

Selected candidate dependency: `pyproj==3.8.0`.

Environment evidence:

- Python 3.13.17.
- Environment: `python-services\.venv313`.
- CPython 3.13 Windows wheel dry-run succeeded.
- Package installation succeeded.
- Runtime import is blocked by Windows Application Control.

Code Integrity evidence:

- Event IDs: 3077 and 3033.
- Timestamp: 2026-11-22 4:45:29 PM.
- Policy ID: `0283ac0f-fff1-49ae-ada1-8a933130cad6`.
- Blocked dependency DLL: `pyproj.libs\tiff-69dcdf91c822b00d23e8dbf49655fe78.dll`.
- DLL SHA256: `AD27D079A0CA8D75FB72093EC4E01B21F9105CC71A16B2277C6511F87DC94AAA`.

PyProj runtime transformation tests remain blocked pending an IT-approved environment. No security policy bypass or modification is authorized.

## 8. Ownership Boundaries

- M2: survey and land input, CRS normalization, land geometry validation and proposed handoff.
- M6: feasibility/generation compatibility and its own validation interface.
- M4: persistence, project/land revision identity, infrastructure and shared schema coordination.
- M3: candidate/editor geometry integration acceptance.

No M2 change to M6-owned files, M3 authoritative contracts, shared bootstrap, dependency lock or protected CI configuration is authorized by this document.

## 9. Current Acceptance Status

| Area | Status |
|---|---|
| Approved CRS conventions documented | Complete |
| Existing M2 validator documented | Complete |
| Proposed DTO documented | Provisional |
| CRS transformation implementation | Blocked by environment |
| Ring orientation implementation | Pending |
| WGS84 GeoJSON implementation | Pending |
| Precision/tolerance decisions | Unresolved |
| Parcel and revision binding | Unresolved |
| M6 compatibility verification | Pending |
| Production integration | NO-GO |
| M7 STEP 8B | STRICT ON HOLD |

## 10. Next Actions

1. M2 prepares independent synthetic fixtures and contract documentation.
2. M6 compares the proposal with existing D02/D03/D04 coordinate assumptions.
3. M4 coordinates persistence and immutable revision identity decisions.
4. IT provides an approved environment for PyProj runtime verification.
5. M2 and M6 record compatibility findings and exact test evidence.
6. Shared contract publication and production activation remain subject to the required joint decisions and approvals.
