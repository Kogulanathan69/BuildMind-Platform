# BuildMind — M2 → M6 JC-01 Geometry Handoff

**Owner:** Backend Member 2 — Survey & Land  
**Recipient:** Backend Member 6 — Geometry / Footprint  
**Status:** TECHNICAL EVIDENCE DRAFT — JOINT APPROVAL PENDING  
**Scope:** JC-01 coordinate frame, CRS transformation, parcel-edge identity and precision/tolerance evidence

---

## 1. Purpose and Status Classification

This document consolidates M2 evidence and proposals requested by M6 for JC-01.

Status labels:

- **IMPLEMENTED:** Present in the inspected implementation.
- **OBSERVED:** Produced by the local runtime experiment.
- **INDEPENDENTLY VERIFIED:** Confirmed against a genuinely independent reference.
- **PROPOSED:** M2 technical proposal, not an approved shared contract.
- **PENDING APPROVAL:** Requires agreement from the responsible module owners.
- **NOT IMPLEMENTED:** No implementation was identified in the inspected source.

The fixture in this document is synthetic. It is not a cadastral survey or a legally verified parcel.

## 2. Actual Geometry Fixture Values

### 2.1 Fixture definition

**Source CRS:** EPSG:4326  
**Calculation CRS:** EPSG:32644  
**Axis order:** Longitude, latitude  
**Transformation setting:** `always_xy=True`

Original source exterior ring:

```json
[
  [79.8, 9.6],
  [79.8, 9.61],
  [79.81, 9.61],
  [79.81, 9.6],
  [79.8, 9.6]
]
```

### 2.2 Projected coordinates

Observed projected coordinates in metres, ordered as Easting, Northing:

```json
[
  [368318.5817234892, 1061417.5993328472],
  [368322.4467667083, 1062523.439434728],
  [369419.9103523682, 1062519.6176857483],
  [369416.0775405904, 1061413.7814112825],
  [368318.5817234892, 1061417.5993328472]
]
```

### 2.3 Proposed projected anchor

The first projected vertex is used as the fixture anchor for this experiment.

- E0 = 368318.5817234892
- N0 = 1061417.5993328472

**Status:** PROPOSED — fixture-specific only.

This does not establish a universal parcel-origin rule. Anchor persistence, immutability and frame identity require M2/M4/M6 agreement.

### 2.4 Translated local coordinates

Using:

- x = E - E0
- y = N - N0

Observed local coordinates:

```json
[
  [0.0, 0.0],
  [3.8650432190624997, 1105.8401018807199],
  [1101.3286288789823, 1102.0183529010974],
  [1097.4958171012113, -3.8179215646814555],
  [0.0, 0.0]
]
```

This is a translation-only mapping calculated from the observed projected coordinates using the proposed fixture anchor. It is a derived experiment result, not a coordinate-frame output currently persisted or returned by the inspected normalize_land_crs implementation. No rotation, snapping or coordinate rounding was applied in this calculation.

### 2.5 Geometry measurements

Observed from the M2 `normalize_land_crs` runtime:

- Area: 1,213,649.6668006217 m²
- Perimeter: 4,406.662470793574 m

The normalized metric exterior returned by the current validator is:

```text
(
 (368318.5817234892, 1061417.5993328472),
 (369416.0775405904, 1061413.7814112825),
 (369419.9103523682, 1062519.6176857483),
 (368322.4467667083, 1062523.439434728),
 (368318.5817234892, 1061417.5993328472)
)
```

**Important ordering note:** The normalized metric exterior has a different traversal order from the original input ring because the M2 validator normalizes polygon orientation. The local-coordinate list above follows the original source order. A formal original-to-normalized vertex/edge mapping is not yet implemented.

## 3. CRS Transformation Provenance

### 3.1 Runtime versions

| Component | Observed version |
|---|---|
| PyProj | 3.8.0 |
| PROJ | 9.8.1 |
| Shapely | 2.1.2 |
| GEOS | 3.13.1 |

### 3.2 Transformation configuration

- Source CRS: EPSG:4326
- Calculation CRS: EPSG:32644
- Axis order: longitude, latitude
- `always_xy=True`
- `allow_ballpark=False`
- `only_best=True`
- Forward transformation uses `errcheck=True`
- Inverse transformation uses `errcheck=True`

Observed operation description:

```text
UTM zone 44N (with axis order normalized for visualization)
```

Observed operation definition:

```text
proj=pipeline step proj=unitconvert xy_in=deg xy_out=rad step proj=utm zone=44 ellps=WGS84
```

Observed operation accuracy:

```text
-1.0
```

An accuracy value of -1.0 means the operation reports unknown accuracy. It must not be interpreted as zero error or as a stated accuracy guarantee.

### 3.3 Round-trip observation

Observed inverse-transformed coordinates:

```json
[
  [79.8, 9.6],
  [79.8, 9.61],
  [79.81, 9.61],
  [79.81, 9.599999999999998],
  [79.8, 9.6]
]
```

Maximum observed absolute coordinate difference:

```text
1.7763568394002505e-15 degrees
```

**Evidence classification:** OBSERVED — same PROJ transformation pipeline forward/inverse consistency only.

This is not independent CRS reference verification. Independent reference coordinates and comparisons remain outstanding.

### 3.4 CRS policy proposal

- EPSG:4326 longitude/latitude is the proposed interchange representation.
- Metric geometry calculations require an appropriate projected CRS.
- EPSG:32644 is used only for this synthetic fixture.
- EPSG:32644 must not be treated as the universal projected CRS for all Sri Lankan locations.
- Calculation CRS selection must be location-aware and explicitly recorded.
- The selected operation and its provenance must be retained with the land revision.

**Status:** PROPOSED — joint M2/M6 approval required.

## 4. Stable Physical Parcel-Edge Identity

### 4.1 Existing implementation findings

The inspected M6 `MetricLand` contract contains:

- Coordinate system metadata
- Exterior ring coordinates
- Interior ring coordinates
- Schema version

The inspected M6 `ValidatedParcel` exposes Shapely polygon and edge geometries.

The inspected parcel validator constructs edges from consecutive exterior coordinates:

```python
edges = tuple(
    LineString([start, end])
    for start, end in zip(shell, shell[1:])
)
```

The existing test named `test_rectangle_keeps_exact_caller_edge_ids` checks coordinate-order preservation. It does not create or assert UUID edge identifiers.

The inspected M6 validator constructs its edges tuple from exterior-ring segments only; interior-ring (hole) edges are not included in that tuple. No M2 production implementation of physical edge UUIDs, parent-edge IDs, child-edge IDs or edge-lineage records was identified in the inspected source search.

**Status:** NOT IMPLEMENTED — stable physical edge UUID mapping.

### 4.2 Proposed edge identity model

Each physical parcel edge should have an immutable UUID.

Proposed edge record fields:

- `edgeId`
- `landRevisionId`
- `ringRole` — exterior or interior
- `ringIdentity`
- `startVertexIdentity`
- `endVertexIdentity`
- `parentEdgeId` — nullable
- `lineageOperation` — nullable
- `sourceEdgeReference` — nullable

This is a proposal, not a published DTO.

### 4.3 Ring reversal and cyclic rotation

Proposed behaviour:

- Ring reversal must not silently create a different physical edge identity for unchanged edges.
- Cyclic rotation of the starting vertex must not silently change physical edge identity.
- Ring index alone must not be treated as a permanent edge identity.
- Original-to-normalized edge mapping must be explicit and testable.
- Ambiguous matches must be rejected or sent for review rather than guessed.

### 4.4 Edge split and lineage

For a split operation:

- The original edge UUID is retained as the parent identity.
- Each resulting child edge receives a new UUID.
- Each child records its parent edge UUID.
- The split operation and source/target land revisions are recorded.
- Setback inheritance must not be inferred without M7 approval.

For missing, duplicate or ambiguous identity mappings, the system should fail closed and require explicit resolution.

**Status:** PROPOSED — M2/M6/M3/M7 agreement required.

## 5. Precision and Tolerance Proposal

### 5.1 Existing behaviour

M2 land validation currently:

- Requires finite numeric coordinates.
- Requires exact ring closure.
- Rejects consecutive duplicate vertices.
- Rejects invalid polygon topology.
- Does not repair or snap invalid geometry.
- Calculates area and perimeter in the supplied metric coordinate system.

M6 parcel validation currently:

- Requires exact ring closure.
- Rejects invalid topology without repair.
- Limits exterior edges to 128.
- Limits total vertices to 512.
- Limits holes to 16.
- Limits coordinate magnitude to 1,000,000 metres.
- Requires minimum edge clearance of 0.000001 metres.
- Requires minimum polygon area of 0.000000000001 m².

The M2 provisional limits currently allow up to 10,000 ring points and 100 holes. These limits are not yet reconciled with M6's stricter limits.

### 5.2 Proposed numeric representation

- Preserve input coordinate values as binary64 floating-point values.
- Do not apply unapproved decimal rounding.
- Do not apply unapproved snapping.
- Preserve original source geometry separately from transformed geometry.
- Record the transformation operation and software versions.
- Version the geometry digest encoding independently from other module fingerprints.
- Do not use display formatting as canonical geometry serialization.

**Status:** PROPOSED — M2/M4/M6 agreement required.

### 5.3 Tolerance categories requiring decisions

| Comparison | Current evidence | Decision |
|---|---|---|
| Ring closure | Exact equality in M2 and M6 | Existing behaviour; future change requires approval |
| Forward/inverse CRS | Observed max difference 1.7763568394002505e-15 degrees | Independent reference and approved threshold pending |
| Local coordinate comparison | No agreed threshold | Pending |
| Boundary/containment comparison | M6 validates topology and containment without snapping | Joint policy pending |
| Area comparison | No agreed tolerance | Pending |
| Perimeter comparison | No agreed tolerance | Pending |
| Canonical geometry digest | D05 hashes exact UTF-8 geometry JSON; shared cross-module encoding not approved | M4/M2/M6 decision pending |

M6's 0.000001 m minimum edge clearance is a geometry acceptance constraint. It is not a CRS transformation tolerance or area/perimeter comparison tolerance.

### 5.4 Failure policy proposal

- Reject non-finite coordinates.
- Reject invalid or unsupported geometry.
- Reject stale or mismatched project/land revision bindings.
- Do not silently repair, snap or round geometry.
- Return an explicit diagnostic for unsupported precision.
- Require review where transformation provenance or edge identity is ambiguous.

**Status:** PROPOSED — joint approval pending.

## 6. Revision and Coordinate Frame Binding

The inspected M6 parcel input binds:

- `projectId`
- `landRevisionId`
- `land`

The M6 validator checks the supplied project and land revision UUIDs against the expected values and rejects mismatches.

The current `MetricLand` draft coordinate-system object contains:

- `type = localCartesian`
- `unit = m`
- `origin`
- `xDirection = right`
- `yDirection = up`

It does not currently carry the full CRS transformation provenance or a persistent projected-anchor identity.

Proposed future frame provenance:

- Source CRS identifier
- Calculation CRS identifier
- Axis-order convention
- Transformation operation definition
- PyProj and PROJ versions
- Projected anchor coordinates
- Local origin semantics
- Immutable coordinate-frame identity
- Source geometry digest and version
- Normalized metric geometry digest and version
- ProjectId and LandRevisionId binding

**Status:** PROPOSED — M2/M4/M6 approval required.

## 7. Outstanding Evidence and Decisions

| Item | Status | Responsible coordination |
|---|---|---|
| Independent CRS reference values | Outstanding | M2 / M6 |
| Transformation accuracy interpretation | Unknown in observed operation | M2 / M6 |
| Location-aware projected CRS policy | Proposed | M2 / M6 |
| Projected anchor persistence | Not in inspected MetricLand contract | M2 / M4 / M6 |
| Stable physical edge UUIDs | Not implemented | M2 / M6 / M3 |
| Ring normalization edge mapping | Not implemented | M2 / M6 |
| Split/merge lineage | Not implemented | M2 / M6 / M7 |
| Coordinate and measurement tolerances | Not approved | M2 / M4 / M6 |
| Canonical geometry digest contract | Not approved | M2 / M4 / M6 |
| Shared contract publication | Not authorized by this document | Team Captain / relevant owners |

## 8. Scope and Integration Boundary

This handoff is technical evidence and a proposal for joint review.

It does not:

- Publish or activate a shared DTO.
- Approve a production coordinate-frame contract.
- Approve production CRS selection for all Sri Lankan locations.
- Approve shared persistence changes or migrations.
- Authorize edits to M6-owned production files.
- Authorize protected-branch merges or production deployment.
- Represent synthetic fixture data as legally verified survey evidence.

M2 remains responsible for its Survey & Land implementation scope. M4 remains responsible for shared persistence and migration coordination. M6 remains responsible for its geometry validation implementation and compatibility review.

## 9. Review Requested from M6

M2 requests M6 review of:

1. The synthetic fixture and projected/local coordinate values.
2. The CRS operation provenance and missing independent reference evidence.
3. The proposed physical edge UUID and lineage model.
4. The proposed precision and tolerance categories.
5. The M2/M6 validation-limit differences.
6. The proposed coordinate-frame provenance fields.

Please identify accepted items, rejected items, required changes and unresolved decisions for the JC-01 decision register.

---

**Prepared by:** Backend Member 2 — Survey & Land  
**Document status:** Draft for technical coordination  
**Approval:** Pending relevant module owners and Team Captain

