# M6 D04 / JC-01 geometry validation HTTP dependency handoff

26 November 2026. **Controlled local geometry verification PARTIAL. Shared integration and Gate 2 remain pending. Production deployment is prohibited.**

## Source audit and delivery reference

Isolated worktree `.jc01-worktree`, branch `feature/m6-jc01-isolated-validation`, HEAD `9f5e987e3a2f6a7e38787e893fe1ae724c1c60da`. The files below are local additions. A commit and PR for this HTTP work are pending diff review. [PR #106](https://github.com/Kogulanathan69/BuildMind-Platform/pull/106) covers the earlier experiment.

The checked remote `develop` (`7047edb0a0f34b32863aa977dc4c31ba8152269d`) still has a health-only Python entry point and C# client. The M2 D06 branch remains at `0c859b78f26e583606da606fdf3a961269502d69`. M3's edit-validation facade branch (`b2fbf2c9fc67c39e86bcba2c96dfe51e680130f3`) supplies a trusted actor to its application boundary and leaves HTTP registration open. Local C# candidate sourcing and revision verification still rely on `ICandidateValidationEvidenceSource` and `IPlanValidationEvidenceVerifier`.

## Locally implemented transport and evidence

- `POST /plans/validate` lives in `app/validation/isolated_http.py`. Compose it explicitly with `create_validation_app(internal_token, scoped_snapshot_resolver)`. Local discovery uses `GET /health`, `/openapi.json` and `/docs`. Shared `app.main`, C# DI/client wiring and persistence remain outside this drop.
- Request `m6-validation-request/0.1-isolated` requires `projectId`, `planId`, `candidateId`, independent `landRevisionId` and `requirementsRevisionId`, `frameId`, `sourceCrs`, `calculationCrs`, `geometryJson` and `geometryHash`. Identifiers are non-nil UUIDs. The exact geometry JSON is carried as a string and parsed using the existing M3 `PlanGeometry` draft `0.1-draft` type. Client validation flags, measurements, regulatory assertions and extra fields are rejected by the envelope.
- `app/validation/evidence_provider.py` recomputes lowercase SHA-256 over the original UTF-8 geometry string and checks byte equality against the snapshot resolved for the exact project, plan and candidate. It compares both revision IDs independently and checks the CRS pair, frame ID and local coordinate metadata against that snapshot. A repeated candidate whose bytes have changed is rejected even if the caller supplies the new matching hash. D05 exact-JSON hashing stays separate from the experimental JC-01 quantized digest. The existing C# exact UTF-8 code uses a `sha256:` prefix. This local HTTP response uses the existing Python bare hex shape. An owner-approved adapter must map the encoding without changing the bytes.
- The geometry check reuses M6 parcel validation and M3 structural reference checks. It verifies trusted exterior edge coverage and UUID uniqueness, then checks one ground-floor plan with rooms for valid room polygons, parcel coverage of polygons and wall centerlines, and absence of overlapping room interiors. `geometryValid` is true or false for that declared scope and null for unsupported geometry. Architectural access, wall thickness envelope, complete room-wall boundary correspondence, setbacks and regulatory compliance remain outside that positive flag.
- Response `m6-validation-result/0.1-isolated` extends the existing Python result DTO. It returns a server-generated `validationId`, validator and schema versions, candidate/project/plan/revision/frame bindings, exact hash, trusted CRS provenance, `geometryValid`, `requirementsMatch`, `regulatoryEvidenceStatus`, `hasBlockingIssues`, diagnostics, `validatedAtUtc`, and `expiresAtUtc`. Snapshot expiry is checked before validation and again before evidence issuance. The scoped resolver must provide a consistent current snapshot, and eventual authoritative consumers must recheck freshness and bindings at application or confirmation.
- Requirements are unchecked (`null`) and regulatory evidence is `MISSING`, both with critical diagnostics. Every emitted response is blocking. Matching a requirements revision is a binding check. The local validation ID has no persistence or trusted verification lookup.

Requests require `X-BuildMind-Internal-Token` with a configured ASCII alphanumeric token of at least 32 characters. The app rejects missing, duplicate or incorrect token headers before reading the body, requires JSON and caps the streamed request at 64 KiB. Bind the demo only to loopback. Service authentication and an owner-scoped resolver are separate requirements. A production integration would need M4-approved workload authentication and authorization, transport limits, resolver cancellation and safe observability.

| HTTP | Observed or supported outcomes |
| --- | --- |
| 200 | Evaluated geometry or unsupported geometry scope, with explicit blocking diagnostics |
| 400 | Malformed or duplicate envelope JSON, or incomplete request |
| 401 | Internal token missing or invalid |
| 404 | Candidate absent from the requested scope |
| 409 | Expired snapshot, stale revision, mismatched frame, exact hash or candidate bytes |
| 413 / 415 | Body size limit / unsupported content type |
| 422 | Missing fields, invalid UUID, unsupported geometry version or duplicate inner geometry fields |
| 503 | Snapshot provider unavailable, unusable trusted parcel or missing exterior association |

An observed failure response for a wrong hash:

```json
{"code":"GEOMETRY_HASH_MISMATCH","diagnostics":[]}
```

The actual successful request and response JSON, using synthetic data and excluding the request token, are in `obj/jc01-m6-validation-http/live-request.json` and `live-response.json`. The response recorded `geometryValid=true`, `requirementsMatch=null`, `regulatoryEvidenceStatus="MISSING"` and `hasBlockingIssues=true`.

## Dependency handoff

| Dependency and owner | Interface, version and registration | Positive/failure behavior and evidence | Readiness |
| --- | --- | --- | --- |
| M6 Python HTTP and evidence | `app.validation.isolated_http.create_validation_app`, `app.validation.evidence_provider.validate_snapshot`, local request/result 0.1 isolated. Compose an internal app with token and a scoped snapshot source. | Geometry success and failure, exact binding, stale/expiry, sanitized diagnostics and denied access covered by 28 HTTP cases and loopback. | READY for synthetic loopback review |
| M2 confirmed land and frame | Resolver provides existing `ConfirmedMetricParcel` (`metric-land/0.1-draft`), exact land revision, selected frame and CRS operation provenance, and exterior endpoint UUID associations. See the existing M2 compatibility review. | Fixed frame and edge association required. Stale land, missing edge evidence and frame mismatch fail closed. Earlier independent projection and traversal evidence governs the fixture. Location-aware CRS, anchor serialization and persistence, numeric tolerances, and stable edit lineage need owner agreement. | PARTIAL |
| M3 candidate and verification | Existing `PlanGeometry` `0.1-draft`, `ICandidateValidationEvidenceSource`, `IPlanValidationEvidenceVerifier`. No C# adapter registration. | Scope, exact bytes, independent requirements revision and expiry tested. The local API's IDs and raw hex need a trusted mapping and a stored, scoped verifier. Preview, application and confirmation must continue to reject blocking evidence. | BLOCKED for consumer activation |
| M4 internal transport, scope and storage | Existing `PythonServiceClient` and DI remain health-only. Approve token policy, adapter, scoped snapshot read, evidence TTL and atomic recheck/persistence. | 401/404/409/503 exercised with a synthetic resolver. No live owner-scoped persistence, M3 application transaction or production authorization was exercised. | BLOCKED |
| M5 requirements authority | Resolver binds independent requirements revision. A trusted requirement evaluator or approved evidence contract and candidate binding are pending. | Missing authority produces `requirementsMatch=null` and critical `REQUIREMENTS_UNCHECKED`. | BLOCKED |
| M7 regulatory authority | Approved rule provider, rule-set version, coordinate/edge binding, freshness and lineage rules pending. | Missing authority produces `MISSING` and critical `REGULATORY_EVIDENCE_MISSING`; no reviewed rule or setback inheritance assumed. | BLOCKED |

## Reproduction and actual results

From `.jc01-worktree`, use the existing Python 3.13.17 venv and isolated dependency directory:

```powershell
$out = Join-Path (Get-Location).Path 'obj/jc01-m6-validation-http'
$python = (Resolve-Path '../python-services/.venv/Scripts/python.exe').Path
$env:PYTHONPATH = (Resolve-Path 'obj/jc01-runtime').Path
$env:PYTHONDONTWRITEBYTECODE = '1'
$env:JC01_PARITY_DLL = (Resolve-Path 'tests/BuildMind.Jc01.Isolated/bin/Release/net9.0/BuildMind.Jc01.Isolated.dll').Path
Set-Location python-services
& $python -m pytest -vv -p no:cacheprovider tests/test_m6_validation_http.py --junitxml="$out/http-final.xml"
& $python -m pytest -q -p no:cacheprovider experiments/jc01/test_jc01_handoff.py --junitxml="$out/handoff.xml"
& $python -m pytest -q -p no:cacheprovider experiments/jc01/test_jc01.py --junitxml="$out/jc01.xml"
& $python -m pytest -q -p no:cacheprovider --junitxml="$out/python-final.xml"
```

The loopback harness set an ephemeral `BUILDMIND_M6_LOCAL_TOKEN` and launched `python -m uvicorn test_m6_validation_http:create_demo_app --factory --app-dir tests --host 127.0.0.1 --port 62374`. It stopped the subprocess on exit. To rerun all live assertions from `python-services`, append the working directory and `tests` to `PYTHONPATH` and run `& $python "$out/live_check.py"`. Health, OpenAPI and Swagger HTML returned 200. Authorized validation returned 200 with a blocking result. A bad hash returned 409, and missing authentication returned 401. The raw records are `live-final.log` and `uvicorn.log`.

| Suite | Passed | Failed / errors / skipped | Raw evidence |
| --- | ---: | --- | --- |
| HTTP focused | 28 | 0 / 0 / 0 | `http-final.log`, `http-final.xml` |
| Existing experimental handoff | 29 | 0 / 0 / 0 | `handoff.log`, `handoff.xml` |
| Existing isolated JC-01 | 12 | 0 / 0 / 0 | `jc01.log`, `jc01.xml` |
| Python default suite, including the 28 HTTP tests | 972 | 0 / 0 / 0 | `python-final.log`, `python-final.xml` |
| Existing .NET 10 application contracts | 497 | 0 failed, no skipped reported | `dotnet-sdk.log`, `dotnet-contracts.log` |

The HTTP and default Python runs reported one Starlette deprecation warning each. The .NET run used WSL SDK 10.0.115 and the existing exported `net10.0` application-contract binary with `wsl -d Ubuntu-24.04 -- dotnet tests/BuildMind.Application.ContractTests/bin/Release/net10.0/BuildMind.Application.ContractTests.dll`. This regression establishes existing C# behavior. End-to-end C# calls to the new endpoint require the adapter and were not exercised. Official joint QA remains 0/25.

**Next action:** Review the local diff with M2, M3 and M4. Agree the owner-scoped snapshot and freshness boundary and the C# hash/evidence mapping, then run one authorized end-to-end candidate validation with actual requirements and M7 evidence.
