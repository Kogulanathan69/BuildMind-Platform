# M2 D05 — Location and Land Metrics

**Status:** Implemented locally; full test suite passed
**Branch:** `feature/m2-survey-land-d05`
**Date:** 2026-11-23
**Owner:** Member 2 — Survey and Land

## 1. Scope

D05 adds pure Python location validation and land-metric comparison logic.

The implementation reuses the existing D04 land geometry result. It does not create a second geometry calculation engine.

## 2. Implementation

### 2.1 Location DTO

File: `python-services/app/geometry/land/location.py`

Model: `LandLocation`

- Optional locality name and source.
- Optional longitude and latitude.
- Longitude range: -180 to 180.
- Latitude range: -90 to 90.
- Longitude and latitude must be provided together.
- Location details require an explicit source.
- A source cannot be set without location details.
- Explicit location states: `MISSING`, `USER_PROVIDED`, `VERIFIED`.

`GEOCODER_VERIFIED` must only be supplied by a future approved verification workflow. The DTO itself does not verify a location or connect to a geocoding provider.

### 2.2 Land metrics

File: `python-services/app/geometry/land/metrics.py`

Function: `build_land_metrics`

- Reuses `LandGeometryResult.area_m2` and `perimeter_m`.
- Preserves the original `ExtractedArea` separately.
- Converts reported square feet to square metres.
- Returns an explicit review status for unknown units.
- Calculates the absolute difference between reported and calculated area.
- Does not assume an unapproved discrepancy tolerance.
- Uses an explicit tolerance only when a caller supplies one.

### 2.3 Tests

- `python-services/tests/test_land_location.py`
- `python-services/tests/test_land_metrics.py`

Coverage includes missing location, coordinate validation, coordinate-pair validation, verified-location requirements, rectangle metrics, reported-area preservation, square-foot conversion, unknown units and explicit-tolerance comparisons.

## 3. Acceptance Evidence

Known rectangle: 20 m × 10 m.

| Measurement | Expected | Verified |
|---|---:|---:|
| Area | 200 m² | 200 m² |
| Perimeter | 60 m | 60 m |

Test command:

`py -3.13 -m pytest tests -q`

Recorded result: **958 passed, 1 warning**.

The 14 new D05 tests passed alongside the existing test suite.

## 4. Limitations and Pending Work

- No public C# API endpoints or internal Python routes added.
- No database persistence or migrations added.
- No geocoding provider integrated.
- No approved area-discrepancy tolerance assumed.
- No legal survey verification or boundary confirmation implied.
- Location and metric persistence/version metadata remain pending shared infrastructure coordination.
- Shared geometry handoff remains subject to the M2/M6 compatibility decisions.

## 5. Files Added

- `python-services/app/geometry/land/location.py`
- `python-services/app/geometry/land/metrics.py`
- `python-services/tests/test_land_location.py`
- `python-services/tests/test_land_metrics.py`
- `docs/second-brain/04-Survey/M2-D05-LOCATION-METRICS.md`
