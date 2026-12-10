# M6 to M3 validation integration — isolated delegated implementation

Date: 2026-11-26

Branch: `feature/m3-m6-geometry-validation-integration`

Status: isolated Development integration; production registration remains prohibited

## Implemented scope

- Exact M3 geometry hash compatibility over the unchanged UTF-8 bytes of the geometry JSON string. The wire form is
  `sha256:` plus 64 lowercase hexadecimal characters. No parsing, canonicalization or BM-JCS-1 quantization occurs.
- Cross-language vectors cover whitespace, numeric spelling, Unicode and line breaks. The same fixture is executed by
  Python and `PlanRevisionService.ComputeGeometryHash` in the C# application contract harness.
- Deterministic candidate checks reuse the existing M3 structural validator and add Shapely checks for valid room
  polygons, positive area, room interior overlap, referenced wall placement on room boundaries, and overlapping
  openings on a host wall. The resolved geometry object is never mutated.
- Trusted evidence is computed only from a server-resolved candidate snapshot. It binds project, plan, candidate,
  land revision, requirements revision, exact geometry hash, validator version, issue codes, UTC validation time and
  provenance. No freshness interval is asserted because no approved freshness policy exists.
- Requirements and regulatory outcomes must be supplied by a trusted resolver. Missing or non-passing authority is
  represented as blocking evidence; it is never converted to success.
- An unregistered private FastAPI application exposes `POST /plans/validate` only when a caller supplies a server-side
  resolver and one or two internal-service tokens. It has no OpenAPI or interactive documentation.
- The route uses constant-time internal-token comparison, rejects repeated auth headers, bounds streamed request
  bodies, requires JSON, rejects duplicate properties and malformed contracts, bounds resolver time, sanitizes all
  failures and verifies the client-known hash against the resolved durable snapshot.
- `PythonServiceClient.ValidatePlanAsync` uses the existing M4 private client for timeout, cancellation, fixed
  destination, internal authentication, response-size limits and strict JSON parsing. It independently verifies every
  identity, revision, hash, validator, provenance, issue-code and blocking-state binding. It is not registered into an
  M3 mutation or production endpoint.

## Explicit limitations

- Parcel containment cannot be authoritative until M2 publishes the confirmed boundary, source/calculation CRS,
  local metric frame and stable edge lineage.
- Requirements success depends on M5's approved applicable-revision authority.
- Regulatory success depends on approved M7 evidence and applicability semantics.
- `freshnessPolicyVersion` and `freshUntilUtc` remain null. No validity duration is inferred.
- The older provisional M6 generation-result digest remains an unprefixed 64-character SHA-256 value. The prefixed
  exact-byte hash is scoped to the new trusted M3 evidence response so unrelated job and fingerprint contracts are
  not silently changed.
- The private validation app is deliberately not mounted by `python-services/app/main.py`; production DI and routing
  require the retained M4/M1 integration approvals.

## Verified evidence

- Python services regression: **974 passed, 0 failed**. One existing Starlette `TestClient` deprecation warning was
  emitted; no dependency was upgraded.
- Focused C# M6 adapter: **13 passed, 0 failed**.
- Affected C# internal-service/auth/Python integration group: **96 passed, 0 failed**.
- Application contract harness: **516 passed, 0 failed**, including five shared exact-byte hash vectors.
- Full solution Release build: **PASS**, 0 warnings and 0 errors.

These counts describe overlapping executions where noted and must not be added together as unique tests.

## STEP 56B-33A — land and coordinate-frame integration

### M2 Draft PR #113 inspection

The inspected Draft head is `f3dbb254d30bb15bb18e942423fb97c273b3b356`, based on
`feature/m2-survey-land-d05`, not `develop`. Available persisted fields are the land revision ID and number, project
ID, schema version, exact boundary JSON and `sha256:` hash, computed area/perimeter and creation time. A confirmation
row binds project, land revision, confirming actor and confirmation time. The Python validation response carries the
explicit source CRS, calculation CRS, normalized metric exterior/holes, WGS84 GeoJSON and calculated measurements;
it correctly keeps `legal_boundary_verified=false`.

The proposed `ConfirmedLandRevisionProvider` returns only project ID, revision ID, schema version and boundary JSON.
It omits the persisted geometry hash, source/calculation CRS, local origin, immutable frame/transform identity and
source-edge lineage. Its latest-revision and confirmation reads are non-locking. Therefore it is useful compatibility
evidence but cannot yet satisfy M3/M6's authoritative transaction or coordinate-frame binding.

### Implemented M6 isolation layer

- `ProjectedMetricFrame` requires a caller-supplied frame ID, projected metre CRS and explicit projected origin.
  Mapping to editor coordinates is translation only; the inverse mapping is verified. Geographic CRS values such as
  EPSG:4326 are refused as editor metres. Frame and CRS mismatches, malformed coordinates and non-finite values fail
  closed. Translation preserves polygon orientation and round-trips within the tested floating-point tolerance.
- `assess_building_containment` evaluates Shapely polygons only in one exact frame. It distinguishes contained,
  outside and boundary-crossing outcomes; supports concave parcels and holes; rejects invalid parcel/building
  geometry and explicitly refuses MultiPolygon until the shared contract approves it. Its result is geometric-only,
  never setback compliance or legal-boundary verification.
- Trusted validation evidence now requires the server-resolved coordinate-frame ID, confirmed land revision and
  confirmed land geometry hash. The private HTTP route rejects missing confirmation and inconsistent project,
  revision, frame or hash bindings before computing evidence.
- `compare_edge_lineage` validates explicit source-edge IDs. Start-vertex rotation and whole-ring reversal preserve
  supplied identities. Duplicate/missing IDs, frame mismatch, arbitrary ordering and split/merge ID-set changes fail
  closed. Matching vertex positions never create identity.

### Shared-wall coordination decision

Dynamic shared-wall neighbor movement remains blocked. The current geometry contract identifies a shared wall, but
does not approve: wall ownership, corner-vertex propagation, minimum room dimensions/area, opening offset versus
absolute-position remapping, changes spanning more than two rooms, or edge identity after split/merge. Existing edits
continue to reject shared-wall movement/resizing before mutation, preserving the original geometry. A future approved
operation must update both room rings and the one shared wall atomically, revalidate openings, containment and all
dependent evidence, and define rollback for every failed invariant.

### STEP 56B-33A verification

- New projected-frame, containment and explicit-lineage batch: **22 passed, 0 failed**.
- Combined frame/containment/lineage/evidence/private-HTTP batch after land binding: **43 passed, 0 failed**.
- Full Python services regression: **1000 passed, 0 failed**. One existing Starlette `TestClient` deprecation warning
  remains; no dependency was changed.
- Focused C# validation adapter after frame/hash binding: **15 passed, 0 failed**.
- Affected C# internal-service/auth/Python integration group: **98 passed, 0 failed**.

These executions overlap and are not unique-test totals.


## STEP 56B-33A-R03 - Manual continuation and frame hardening

- Preserved all 13 source files from the interrupted Codex batch.
- Hardened coordinate conversion against invalid directly constructed frames.
- Added controlled numeric overflow handling.
- Added 13 targeted coordinate-frame regression cases.

### Verified execution

- Focused Python regression: 57 passed, 0 failed.
- Full Python regression: 1014 passed, 0 failed.
- Focused C# validation adapter: 15 passed, 0 failed.
- Full solution Release build: PASS.
- Source backup verification: 13/13 PASS.
- One existing Starlette deprecation warning remains.

Test counts describe separate, overlapping executions.

### Remaining authoritative integration requirements

- M2 confirmed land geometry bytes and exact hash binding.
- Approved coordinate-frame identity and transformation metadata.
- Complete exterior building footprint containment.
- Authoritative source-edge identity and revision lineage.
- Shared-wall neighbor adjustment policy.
- M5 requirements authority.
- M7 regulatory evidence authority.
- Validation freshness policy.
- M4 transaction, receipt, replay and reconciliation contracts.

The current containment check uses room polygon unions and is not
a complete exterior building-envelope or setback compliance check.

The private validation route remains unregistered.

Isolated development readiness does not establish authoritative
runtime validation or integrated acceptance.

Production activation and deployment remain prohibited.
