# M6 JC-01 M2 geometry compatibility review

26 November 2026. Isolated technical verification. **Shared integration HOLD. Gate 2 NO-GO.**

## Source and reproduction

The [M2 handoff](https://github.com/Kogulanathan69/BuildMind-Platform/blob/0c859b78f26e583606da606fdf3a961269502d69/docs/second-brain/14-Current-Backend/M2-JC01-GEOMETRY-HANDOFF.md) was read from `feature/m2-survey-land-d06`, pinned at `0c859b78f26e583606da606fdf3a961269502d69`, document blob `333057c835eb34333385f860f506d7a98a67b846`. The isolated worktree remained at M6 commit `9f5e987e3a2f6a7e38787e893fe1ae724c1c60da`. Its M2 CRS and validator source blobs match the branch versions inspected through GitHub (`558e10c4d4caab0a3fdf5c7f19531f2be8d8d271` and `c56a946762e9952b38b482f35ef155d686884325`).

Environment was Windows Python 3.13.17, pytest 9.2.0, PyProj 3.8.0 / PROJ 9.8.1, and Shapely 2.1.2 / GEOS 3.13.1. The preserved .NET 9 isolated DLL was used for the existing pytest parity case. From `.jc01-worktree`:

```powershell
$base = (Get-Location).Path
$python = (Resolve-Path '../python-services/.venv/Scripts/python.exe').Path
$out = Join-Path $base 'obj/jc01-m2-handoff-333057c'
$env:PYTHONDONTWRITEBYTECODE = '1'
$env:PYTHONPATH = "$base/python-services;$base/python-services/experiments/jc01;$base/obj/jc01-runtime"
& $python "$out/verify.py" | Set-Content "$out/results.json"
$env:PYTHONPATH = (Resolve-Path './obj/jc01-runtime').Path
$env:JC01_PARITY_DLL = (Resolve-Path './tests/BuildMind.Jc01.Isolated/bin/Release/net9.0/BuildMind.Jc01.Isolated.dll').Path
Set-Location python-services
& $python -m pytest -q -p no:cacheprovider experiments/jc01/test_jc01.py --junitxml="$out/focused.xml"
& $python -m pytest -q -p no:cacheprovider --junitxml="$out/regression.xml"
```

The ignored evidence directory contains `fixture.json`, `verify.py`, full `results.json`, `environment.log`, and both regression logs and JUnit files. The 26 original evidence files matched their existing SHA-256 manifest.

## Coordinates and measurements

EPSG:4326 input is longitude, latitude in degrees. EPSG:32644 output is easting, northing in metres. The closure repeats vertex 1 in each ring. PyProj ran with `always_xy=True`, `allow_ballpark=False`, `only_best=True`, `errcheck=True`. Its observed outputs equal the published values in every component. Its operation reported accuracy −1 (unknown).

The independent reference implemented the sixth-order Krüger series in Python standard-library math with WGS84, zone 44N's 81° central meridian, 0.9996 scale, 500,000 m false easting and zero false northing. It called no projection engine. Maximum absolute component error was `5.238689482212067e-10 m` and maximum Euclidean error was `7.009130540997893e-10 m`. The comparison passed the review-only `1e-5 m` component threshold. This evidence covers four synthetic vertices and binary64 arithmetic. It establishes neither a regional accuracy guarantee nor an approved tolerance. [Karney's Transverse Mercator reference](https://geographiclib.sourceforge.io/tm.html)

| Vertex | Source lon, lat | Published and observed E, N | Independent E, N | Signed independent minus published ΔE, ΔN (m) | Euclidean error (m) |
| --- | --- | --- | --- | --- | --- |
| 1 | 79.8, 9.6 | 368318.5817234892, 1061417.5993328472 | 368318.5817234891, 1061417.5993328474 | -1.1641532182693481e-10, 2.3283064365386963e-10 | 2.6031257322754127e-10 |
| 2 | 79.8, 9.61 | 368322.4467667083, 1062523.439434728 | 368322.4467667081, 1062523.439434728 | -1.7462298274040222e-10, 0 | 1.7462298274040222e-10 |
| 3 | 79.81, 9.61 | 369419.9103523682, 1062519.6176857483 | 369419.9103523687, 1062519.6176857483 | 5.238689482212067e-10, 0 | 5.238689482212067e-10 |
| 4 | 79.81, 9.6 | 369416.0775405904, 1061413.7814112825 | 369416.07754059095, 1061413.781411283 | 5.238689482212067e-10, 4.656612873077393e-10 | 7.009130540997893e-10 |

The experimental projected anchor is vertex 1 at `(368318.5817234892, 1061417.5993328472)`. Subtraction on each axis gave the five rows below, with zero binary64 difference from the handoff and zero reconstruction difference after adding back the anchor.

| Vertex | Local x (m) | Local y (m) | Δx, Δy (m) |
| --- | ---: | ---: | --- |
| 1 | 0 | 0 | 0, 0 |
| 2 | 3.8650432190624997 | 1105.8401018807199 | 0, 0 |
| 3 | 1101.3286288789823 | 1102.0183529010974 | 0, 0 |
| 4 | 1097.4958171012113 | -3.8179215646814555 | 0, 0 |
| 1 | 0 | 0 | 0, 0 |

Planar area uses the absolute translated shoelace sum and perimeter uses Euclidean edge-length summation. The independent measurement used 50-digit Decimal arithmetic seeded with the exact binary64 coordinates. Deltas subtract the published decimal measurements. The projection-series row applies the same measurement algorithm to independently projected vertices.

| Method | Area (m²) | Δ area (m²) | Perimeter (m) | Δ perimeter (m) |
| --- | ---: | ---: | ---: | ---: |
| M2 normalized Shapely/GEOS runtime | 1213649.6668006217 | 0 | 4406.662470793574 | 0 |
| Planar Decimal on published/runtime vertices | 1213649.6668006217518674651282542184538293383866403 | 5.18674651282542184538293383866403E-11 | 4406.6624707935749460498996957874421436043252942760 | 9.460498996957874421436043252942760E-13 |
| Planar Decimal on independent vertices | 1213649.6668009781371878361513373667524007259999052 | 3.564371878361513373667524007259999052E-7 | 4406.6624707942142130317274598351953876025195041583 | 6.402130317274598351953876025195041583E-10 |

## Traversal, frame and acceptance

The input is clockwise `1→2→3→4→1`. M2 returned counterclockwise `1→4→3→2→1`. The test registry matches exact undirected endpoints in the fixed local frame. UUID labels 1–4 mean `UUID(int=1)` through `UUID(int=4)`.

| Original segment | Test UUID label | Normalized segment | Normalized position (1-based) |
| --- | ---: | --- | ---: |
| 1→2 | 1 | 2→1 | 4 |
| 2→3 | 2 | 3→2 | 3 |
| 3→4 | 3 | 4→3 | 2 |
| 4→1 | 4 | 1→4 | 1 |

All eight source traversals were normalized and checked. Normalization kept each variant's starting vertex. Reversing the closed ring around the same start preserved the selected point. Reversing the open vertex list before closing it changed the start from 1 to 4, and cyclic rotations selected all four anchors. Re-deriving the anchor produced four M6 experimental digests even with the same UUID. A hypothetical test-only UUID derived from the anchor produced four identities. M2 has no persisted frame-identity behavior demonstrated here. With one explicit immutable anchor, a separate fixed frame UUID, and one exact endpoint registry, all eight variants retained their physical-edge associations, had zero polygon symmetric difference, and produced experimental SHA-256 `268f6b931336fcc720b59e39935ea6de32dbc1d090bb911a382d19c6ffd107c7`.

| Reversed open list | Rotation | First vertex before and after normalization | UUID labels in input order |
| --- | ---: | ---: | --- |
| No | 0 | 1 | 1, 2, 3, 4 |
| No | 1 | 2 | 2, 3, 4, 1 |
| No | 2 | 3 | 3, 4, 1, 2 |
| No | 3 | 4 | 4, 1, 2, 3 |
| Yes | 0 | 4 | 3, 2, 1, 4 |
| Yes | 1 | 3 | 2, 1, 4, 3 |
| Yes | 2 | 2 | 1, 4, 3, 2 |
| Yes | 3 | 1 | 4, 3, 2, 1 |

M6 accepted the exact translated polygon as valid with 4 exterior edges, 4 non-closure vertices, 0 holes, maximum absolute local ordinate `1105.8401018807199 m`, area `1213649.666800622 m²`, and both minimum edge length and minimum clearance `1097.4702399677137 m`. The area difference from the published M2 decimal is approximately `3e-10 m²`. Raw projected ordinates supplied as local coordinates were rejected with `PARCEL_PRECISION_UNSUPPORTED` because the northings exceed 1,000,000 m.

| Limit | M2 validator | M6 local parcel validator |
| --- | --- | --- |
| Ring size | 10,000 input points per ring, including closure | 128 exterior edges and 512 total non-closure vertices |
| Holes | 100 | 16 |
| Coordinates | Finite, projection and topology checks | Finite and local absolute ordinate/origin cap of 1,000,000 m |
| Topology | Exact closure, consecutive duplicate and invalid polygon rejection, orientation normalization | Exact closure, distinct vertices, valid polygon, strict hole containment and disjoint holes, caller traversal preserved |
| Edge or polygon floor | Positive finite area and perimeter | Edge length and polygon minimum clearance ≥ 1e-6 m, area ≥ 1e-12 m² |

## Digest policy and owner decisions

M2 proposes preserved binary64 coordinates, no snapping or rounding, original source geometry kept separately, and independently versioned transformation and digest metadata. D05 exact UTF-8 geometry JSON hashing binds the serialized bytes. The M6 experimental `jc01-geometry-experiment/1` uses half-even millimetre quantization, canonical orientation/start and hole order, outgoing exterior UUIDs, and versioned ASCII serialization with CRS, anchor and frame UUID. Those encodings have different inputs and equivalence boundaries. M3 Mutation Fingerprint V1 is a separate contract. Shared digest interoperability remains blocked on owner approval.

Requested M2 handoff amendments are to attach the independent forward evidence, retain the exact source-to-normalized edge correspondence as test evidence, explicitly mark first-vertex selection as experimental in the decision register, and document the local-coordinate and complexity adapter boundary. Published coordinates and metrics reproduced. M2's clarified preference for a selected immutable versioned anchor and separate frame identity is agreement in principle, pending joint approval.

| Decision | Remaining decision |
| --- | --- |
| JC01-01 | M2/M4/M6 to choose anchor selection, immutability and versioning. |
| JC01-02 | M2/M6 to approve location-aware CRS selection, axis order, units and valid extent. |
| JC01-03 | M2/M4/M6 to approve comparison tolerances and reconcile size and precision limits. M7 to approve regulatory measurement tolerances. |
| JC01-04 | M2/M3/M6 to approve physical-edge identity, matching, split/merge lineage and editing semantics. M7 owns setback inheritance policy. |
| JC01-05 | M2/M3/M4 to approve authoritative project and land revision binding, confirmation and persistence behavior. |
| JC01-06 | M2/M4/M6 to approve frame identity, operation provenance and digest version boundaries. |
| JC01-07 | M2/M3/M6/M7 to approve authoritative containment inputs, candidate validation and missing-evidence behavior. |

## Status

| Check | Outcome | Evidence |
| --- | --- | --- |
| 1 Forward transformation | PASS | Four exact published component pairs |
| 2 Independent projection | PASS | Four reference comparisons and signed errors above |
| 3 Translation | PASS | All five rows and reconstruction exact |
| 4 Area and perimeter | PASS | Runtime exact and separate Decimal differences above |
| 5 M6 acceptance | PASS | Local accepted, raw projected input rejected as expected |
| 6 Edge correspondence | PASS | All four normalized segments matched |
| 7 Traversal variants | PASS | Eight reorderings executed |
| 8 Stable test UUIDs and immutable anchor | PASS | All eight retain edge identity and one digest |
| 9 First-vertex anchor invariance | FAIL | Four anchors and four experimental digests |
| 10 Limits comparison | PASS | Source limits inspected and fixture boundary exercised |
| Shared contract and official joint QA acceptance | BLOCKED | Approved owner decisions, authoritative register and fixtures outstanding |

Fixture review totals are **9 PASS, 1 FAIL, 1 BLOCKED**. The failure is the tested invariance property of the experimental first-vertex rule. The verification script itself exited zero because the instability was the expected observation. Existing regressions recorded **12 isolated JC-01 passes** and **944 Python regression passes**, with one Starlette deprecation warning and zero failures, errors or skips. No official joint QA case was credited. The next M6 slice is an isolated handoff validator for explicit immutable anchor and edge correspondence, after M2/M3/M4 review of the boundary.
