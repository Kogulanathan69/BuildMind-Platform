# 06 — Land Intelligence (Module 01): V3 integration

## Existing (audited, unchanged)
CRS transform and metric frame (`python-services/app/internal/land_frame.py`, axes grid-east/grid-north, canonical edge ids),
land validation/metrics, survey PDF/OCR extraction, land revisions, and **reviewed edge roles**
(`src/BuildMind.Infrastructure/CaptainIntegration/LandEdgeRoles.cs`). Roles `ROAD_FRONTAGE`/`SIDE`/`REAR`/`UNASSIGNED` are recorded only from
an explicit customer review, bound to the land revision and physical edge id. Nothing is inferred.

## V3 additions
| Item | Where | Status |
| --- | --- | --- |
| Site context on the generation wire: `northBearingDeg`, `boundaryProvenance` (USER_ESTIMATED / MAP_DERIVED / SURVEY_EXTRACTED / PROFESSIONALLY_VERIFIED), `edgeRoles` (FRONT/REAR/SIDE/UNKNOWN), road centrelines, exclusions | `app/internal/generation_v3.py` (`SiteContextV3`) | Verified (python tests) |
| Role mapping ROAD_FRONTAGE→FRONT, UNASSIGNED→UNKNOWN, matched by edge coordinates (either direction) | `.NET SiteContextV3Mapper` | Implemented, **unverified** (BL-01) |
| North: grid north (0°) only when the land frame comes from a projected CRS; otherwise `null`. Convergence not applied, and drawings say "grid north" | `.NET SiteContextV3Mapper.GridNorthBearing`, PDF site/plan sheets | Mapper unverified; drawings verified |
| Road-facing entrance: buildable region turned by exact quarter turns so the confirmed front faces the engine's entrance side, then turned back; `ENTRANCE_NOT_ROAD_FACING` measured per alternative | `app/architecture/site_orientation.py` | Verified (4 road sides) |
| Boundary provenance reported: `BOUNDARY_NOT_SURVEY_VERIFIED` unless PROFESSIONALLY_VERIFIED; envelope result exposes `legallyCertifiedBoundary` | generation_v3 | Verified |

## Known limitations
- A frontage not parallel to a land-frame axis is oriented to the nearest axis (`FRONTAGE_ORIENTATION_APPROXIMATED`). A road-aligned plan frame needs a plan transform in the contract (future M08 revision).
- Land administrative references (ward, division, deed, survey plan numbers) are not modelled yet (gap G19).
- Provenance values are not yet persisted on `LandRevisionRecord` (needs an M24 migration, unverified here).
