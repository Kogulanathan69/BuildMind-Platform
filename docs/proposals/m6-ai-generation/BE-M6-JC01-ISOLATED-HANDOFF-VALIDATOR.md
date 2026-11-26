# M6 JC-01 isolated geometry handoff validator

26 November 2026. **Shared integration HOLD. Gate 2 NO-GO. Official joint QA 0/25.**

## Scope and executable checks

The worktree is `.jc01-worktree`, branch `feature/m6-jc01-isolated-validation`, HEAD `9f5e987e3a2f6a7e38787e893fe1ae724c1c60da`. The fixture comes from the [M2 handoff](https://github.com/Kogulanathan69/BuildMind-Platform/blob/0c859b78f26e583606da606fdf3a961269502d69/docs/second-brain/14-Current-Backend/M2-JC01-GEOMETRY-HANDOFF.md), blob `333057c835eb34333385f860f506d7a98a67b846`. M2 clarified that the first-vertex anchor was experimental and agreed in principle to a selected, immutable, versioned anchor and separate frame identity. Joint acceptance is pending.

`python-services/experiments/jc01/jc01_handoff.py` checks an exterior-only synthetic handoff against caller-supplied expected project, exact land revision, frame UUID, fixed projected anchor, and CRS operation evidence. It translates the projected ring and calls the existing M6 parcel validator. It checks source geometry and obtains normalized traversal through the M2 normalizer, then uses the same strict PyProj settings to verify the supplied projected coordinates in source order. Both traversals must match a single registry of exact undirected local endpoints and unique non-nil UUIDs. The expected digest uses the existing JC-01 experimental profile. The result contains the translated ring, source-ordered and normalized UUIDs, and the verified digest.

The fixture requires EPSG:4326 → EPSG:32644, exact coordinate equality and the pinned runtime's exact operation string. These rules make the fixture reproducible and may reject valid outputs from a different runtime. No cross-runtime tolerance or location-aware CRS policy was inferred. The fixture uses one fixed anchor even when the first vertex changes. The validator supports a single exterior, no supplied hole payloads, and no split lineage. UUID association is exact and experimental. The test compares the previous fixture digest `268f6b931336fcc720b59e39935ea6de32dbc1d090bb911a382d19c6ffd107c7`. D05 exact JSON hashing and M3 Mutation Fingerprint V1 remain separate.

## Expected and observed behavior

| Checks | Expected | Observed |
| --- | --- | --- |
| Published fixture and fixed anchor | Exact local coordinates, original UUID order 1–4, normalized order 4–1, known digest | PASS |
| Four rotations in each direction | Eight accepted traversals, expected UUID association by segment in each traversal and one digest | 8 PASS |
| Missing or changed anchor, mismatched frame, stale project or revision, nil identity | Reject with the matching anchor, frame or binding diagnostic | 6 PASS |
| Missing or incompatible provenance, wrong source or calculation CRS | Reject with `CRS_PROVENANCE_MISMATCH` or `CRS_UNSUPPORTED` | 4 PASS |
| Missing association, nil or duplicate UUID, ambiguous segment | Reject with `EDGE_EVIDENCE_INVALID` | 4 PASS |
| 129-edge ring, over-limit local ordinate, crossing ring | Reject with `PARCEL_COMPLEXITY_UNSUPPORTED`, `PARCEL_PRECISION_UNSUPPORTED`, or `POLYGON_INVALID` | 3 PASS |
| Altered projected coordinate and altered digest | Reject with `PROJECTED_COORDINATES_MISMATCH` or `GEOMETRY_DIGEST_MISMATCH` | 2 PASS |
| Proposed split lineage | Reject with `SPLIT_LINEAGE_UNSUPPORTED` | PASS |

The previously demonstrated first-vertex invariance defect still rules out recomputing an anchor from traversal order. The fixed-anchor validator avoids that defect for this fixture. The difference between M2 and M6 supported geometry limits remains an adapter boundary. No new C# compatibility behavior was introduced. The earlier native .NET 10 evidence remains applicable to its previously executed vectors.

## Reproduction

Windows x64, Python 3.13.17, pytest 9.2.0, PyProj 3.8.0 with PROJ 9.8.1, Shapely 2.1.2 with GEOS 3.13.1. The original JC-01 suite used the existing .NET 9 probe DLL. From `.jc01-worktree`:

```powershell
$base = (Get-Location).Path
$out = Join-Path $base 'obj/jc01-handoff-validator'
$python = (Resolve-Path '../python-services/.venv/Scripts/python.exe').Path
$env:PYTHONPATH = (Resolve-Path 'obj/jc01-runtime').Path
$env:PYTHONDONTWRITEBYTECODE = '1'
$env:JC01_PARITY_DLL = (Resolve-Path 'tests/BuildMind.Jc01.Isolated/bin/Release/net9.0/BuildMind.Jc01.Isolated.dll').Path
Set-Location python-services
& $python -m pytest -vv -p no:cacheprovider experiments/jc01/test_jc01_handoff.py --junitxml="$out/handoff.xml" | Tee-Object "$out/handoff.log"
& $python -m pytest -q -p no:cacheprovider experiments/jc01/test_jc01.py --junitxml="$out/jc01.xml" | Tee-Object "$out/jc01.log"
& $python -m pytest -q -p no:cacheprovider --junitxml="$out/python.xml" | Tee-Object "$out/python.log"
```

| Suite | Passed | Failed/errors/skipped | Evidence under `$out` |
| --- | ---: | --- | --- |
| New handoff validator | 29 | 0 / 0 / 0 | `handoff.log`, `handoff.xml` |
| Existing isolated JC-01 | 12 | 0 / 0 / 0 | `jc01.log`, `jc01.xml` |
| Normal Python regression | 944 | 0 / 0 / 0 | `python.log`, `python.xml`, one Starlette deprecation warning |

`environment.log` records dependency versions. Pytest's default discovery is still confined to `tests`, so these experimental modules run through explicit invocations. All 26 original evidence hashes were verified. Earlier raw evidence was retained, and this run wrote to a separate ignored directory.

## Outstanding decisions

- **M2** should document the authoritative anchor selection and frame provenance, publish explicit source-to-normalized correspondence when approved, and agree a supported projection extent and acceptable coordinate comparison rules with M6. The numeric fixture itself reproduced.
- **M3** needs to determine which edge UUIDs survive edits, reversal and reordering, how edits bind the exact land revision and frame, and when a split requires a new identity, evidence and confirmation.
- **M4** needs to decide frame ID and anchor persistence, immutable version boundaries, allowed revision references, provenance encoding, and eventual contract publication.
- **M7** owns setback applicability, split-edge inheritance, evidence requirements and ambiguity resolution. The experiment rejects split lineage without inheriting any setback.
- **Joint QA** remains blocked by the missing authoritative register and approved fixtures. No current test was mapped or credited as official.

The next M6 step is to obtain owner review of the fixed-anchor and edge-mapping interface, then map and execute the first approved official case in isolation.
