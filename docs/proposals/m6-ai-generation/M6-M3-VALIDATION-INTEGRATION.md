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
