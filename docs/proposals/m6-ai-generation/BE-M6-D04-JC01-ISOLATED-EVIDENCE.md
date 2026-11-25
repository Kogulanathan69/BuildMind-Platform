# M6 JC-01 Isolated Implementation & Evidence Report

**25 November 2026 · BE-M6-D04 · Ready for isolated owner review. Gate 2 remains open.**

## Baseline and inventory

GitHub reported `develop` at `c668ddda8bc1851907387523db8ab07737440b53`. The isolated branch `feature/m6-jc01-isolated-validation` starts there. The original clean D04 checkout was at `357a5707be5bca13c6a0ddb023a9a32400beb1ea`. The branch tip is not an ancestor of the selected baseline, but the validator, footprint modules and M6 tests compared identically. The baseline includes the M2 land normalization and runtime tests. The named D05–D07 branch was absent from the checked local worktrees/refs and advertised origin M6 refs. Any copy outside those locations remains unverified.

| File | Purpose |
|---|---|
| `python-services/experiments/jc01/jc01_support.py` | Synthetic frame, edge registry, split policy, candidate evidence binding and canonicalization |
| `python-services/experiments/jc01/test_jc01.py` | Twelve opt-in cases and independent CRS reference |
| `python-services/experiments/jc01/jc01-vectors.json` | Four identical parity inputs for both runtimes |
| `tests/BuildMind.Jc01.Isolated/BuildMind.Jc01.Isolated.csproj` | Package-free standalone .NET 9 probe |
| `tests/BuildMind.Jc01.Isolated/Program.cs` | Independent C# canonicalizer and byte/digest output |
| `docs/proposals/m6-ai-generation/BE-M6-D04-JC01-ISOLATED-EVIDENCE.md` | Evidence, progress and review handover |

The decision package was unavailable in the examined repository and attachments. The supplied JC-01 designs are the experiment scope. Assumptions here require joint review before reuse.

## Twelve-case execution matrix

| Case | Result | Expected and observed |
|---|---|---|
| JC01-01 | PASS | Original EPSG:4326 lon/lat values retained. Real M2 forward and inverse transforms matched the independent reference within the thresholds below. |
| JC01-02 | PASS | Local-to-projected reconstruction was exact in this fixture. Local origin was zero, the hole survived, and the synthetic footprint was 983.7941079552844 m². |
| JC01-03 | PASS | A projected northing above 1,000,000 m was accepted as frame metadata. The local coordinate limit accepted 1,000,000 m and rejected 1,000,000.01 m. |
| JC01-04 | PASS | Reversing exterior and hole preserved edge associations and produced less than 1e-8 m² footprint difference. Each edge met its own distance. |
| JC01-05 | PASS | Cyclic rotation moved derived indices with the edges and preserved the digest. |
| JC01-06 | PASS | A direct, fully covered split with two fresh IDs retired the parent. Under explicit synthetic policy, both child distances were 1 m and the new revision yielded a footprint. |
| JC01-07 | PASS | Missing child evidence, an off-line child, a gap and overlap were rejected. |
| JC01-08 | PASS | Missing entries, duplicate UUIDs and multiple IDs for one segment were rejected. |
| JC01-09 | PASS | Mismatched project, revision, frame ID, anchor or digest prevented returning a candidate. |
| JC01-10 | PASS | Absent provenance, absent confirmation and confirmation of another revision were rejected. |
| JC01-11 | PASS | Self-intersection, an outside hole and a 0.9 µm edge failed. A 1 µm edge passed the parcel validator. The footprint excluded the hole and setback strip. The digest rejected a ring collapsed by quantization. |
| JC01-12 | PASS | Four vectors produced identical canonical bytes and hashes in Python and C#. Changing anchor or frame changed the digest. |

## CRS, edge identity and setbacks

The fixture uses EPSG:4326 longitude/latitude, EPSG:32644 calculation CRS, projected anchor `(500000, 1050000)` m, and local origin `{x:0,y:0}`. Local X and Y subtract projected easting and northing respectively. The synthetic lot has one exterior and one hole. The existing M2 normalizer supplies projected and inverse coordinates, and the existing M6 parcel and footprint functions validate the result and subtract setbacks.

The independent WGS84 reference computes a Transverse Mercator series in the Python standard library, near the 81° central meridian. At `(81, 9.6)` it gives `(500000.0, 1061187.6060055934)` m. Over the eight distinct fixture vertices the maximum component error was **1.4901161193847656e-08 m** forward (threshold 1e-5 m), **1.3322676295501878e-13°** when PyProj inverted the independent projected values, and **1.4210854715202004e-14°** on the M2 round trip (both thresholds 1e-10°). This series and the measured errors apply to the fixture. [Transverse Mercator formulas](https://gdal.org/en/stable/proj_list/transverse_mercator.html)

The test registry keys undirected, exact endpoint pairs by fixed physical-edge UUID. Ring traversal derives the current positional mapping for M6. The four synthetic distances are 1, 2, 3 and 4 m keyed by UUID. A split requires a complete ordered partition with fresh child IDs. Copying the parent distance requires the explicit `synthetic-copy-parent` flag and evidence bound to the new revision. Missing evidence prevents footprint construction. Exact matching and string provenance are fixture assumptions. Production evidence authority, cross-revision lineage and tolerances require owner decisions.

## Canonical bytes and parity

The experimental `jc01-geometry-experiment/1` profile uses ASCII lines ending in LF, lowercase UUIDs, decimal half-even millimetre quantization and integer zero. It uses a counterclockwise exterior, clockwise holes, lexicographically minimum vertex starts, outgoing edge IDs and ordinal ordering of serialized holes. CRS IDs, projected anchor and frame UUID enter the digest. Project, exact land revision, frame and provenance are checked by the separate evidence/confirmation binding. Quantization intentionally coalesces subgrid state. The experiment is scoped to the supplied finite decimal and UUID vectors, without general interoperability or post-quantization topology certification.

| Vector | Shared SHA-256 |
|---|---|
| Original | `3a3291539eb3bacc3fed61785e11883277a98de7cf9d0cb7c6f9a44b60c0a894` |
| Reversal, rotation, hole order and UUID case | `3a3291539eb3bacc3fed61785e11883277a98de7cf9d0cb7c6f9a44b60c0a894` |
| Changed anchor | `89bf04d249246155ef5fa102f7863ae84bb1c434752b62d913e6a724312dd017` |
| Changed frame UUID | `3d851d34d904cec8c2a0c3879f46344282a7c817c3cc1a449ae2e61aa303cba1` |

`obj/jc01-focused.log` contains the complete canonical bytes as Base64 followed by the digest for each vector. The Python assertion compared the full C# output and reported zero mismatches.

## Reproduction and regression evidence

Windows x64, Python 3.13.17, pytest 9.2.0, Shapely 2.1.2 with GEOS 3.13.1, PyProj 3.8.0 with PROJ 9.8.1, pypdf 7.1.1, Pydantic 2.14.3, FastAPI 0.163.2, uvicorn 0.54.0 and httpx 0.28.1. C# used .NET SDK 9.0.318 and runtime 9.0.20. The two missing pinned packages were installed into the isolated artifact directory through sandbox approval. The first restricted run yielded ten passes and two setup errors because the sandbox could not read the installed PyProj files. The approved rerun accessed those files with Windows application security still in force. The first full Python collection reported three missing-pypdf errors, resolved by the pinned isolated install.

From the original checkout in PowerShell:

```powershell
$root = (Resolve-Path .jc01-worktree).Path
$python = (Resolve-Path python-services/.venv/Scripts/python.exe).Path
$env:PYTHONPATH = Join-Path $root 'obj/jc01-runtime'
$env:JC01_PARITY_DLL = Join-Path $root 'tests/BuildMind.Jc01.Isolated/bin/Release/net9.0/BuildMind.Jc01.Isolated.dll'
dotnet build .jc01-worktree/tests/BuildMind.Jc01.Isolated/BuildMind.Jc01.Isolated.csproj -c Release -p:NuGetAudit=false
Set-Location (Join-Path $root 'python-services')
& $python -m pytest -q -s -p no:cacheprovider experiments/jc01/test_jc01.py --junitxml=../obj/jc01-focused.xml | Tee-Object ../obj/jc01-focused.log
& $python -m pytest -q -p no:cacheprovider --junitxml=../obj/jc01-python-regression.xml | Tee-Object ../obj/jc01-python-regression.log
```

| Check | Passed | Failed/errors | Skipped | Evidence |
|---|---:|---:|---:|---|
| Explicit JC-01 | 12 | 0 | 0 | `obj/jc01-focused.xml`, `obj/jc01-focused.log` |
| Existing Python suite | 944 | 0 | 0 | `obj/jc01-python-regression.xml`, `obj/jc01-python-regression.log`; one Starlette deprecation warning |
| Isolated .NET build | — | 0 | — | Build succeeded with zero warnings; runtime exercised by JC01-12 |
| Existing .NET contract executable | 0 executed | Build blocked | — | `obj/jc01-dotnet-regression.log`; NETSDK1045, .NET 10 SDK required |

Existing C# command from the original checkout was `dotnet run --project .jc01-worktree/tests/BuildMind.Application.ContractTests/BuildMind.Application.ContractTests.csproj -c Release -p:NuGetAudit=false`.

## Owner decisions and handover

- **M2** to approve CRS selection and projection extent, source preservation, anchor/axis metadata, frame identity, physical-edge mapping and confirmation provenance.
- **M3** to approve candidate and confirmation binding and decide how edge identity participates in edit operations. M3 Mutation Fingerprint V1 is outside this experiment.
- **M4** to approve shared DTO publication, versioning, lifecycle, transport and any future persistence. This branch contains only test support, fixtures and evidence.
- **M7** to approve authoritative rule provenance and action on missing, ambiguous, or split-edge regulatory evidence, and coordinate joint QA. The synthetic copy policy carries no regulatory authority.

**Verdict** · The evidence supports isolated technical review. Shared integration and Gate 2 remain blocked pending joint decisions and acceptance. The twelve results contribute zero completions to the existing 25 joint QA cases. No shared production code, schema, dependency manifest, protected ref or M3 fingerprint was changed. The branch contains untracked review files and no commits. Proposed Git sequence after review and separate authorization is to stage the six-file inventory, review the staged diff, commit on the isolated branch, and seek approval for any push or PR.

Final review ran git diff --check and git diff --stat with an empty tracked diff. Per-file no-index checks covered all six additions and reported no whitespace errors. The original checkout only reports the nested worktree directory as untracked.
