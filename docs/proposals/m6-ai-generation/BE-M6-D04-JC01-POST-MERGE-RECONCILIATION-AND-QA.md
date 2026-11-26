# BE-M6-D04 JC-01 post-merge reconciliation and QA

25 November 2026. M6 continued development and isolated QA are authorized. Shared integration is on hold. Gate 2 and production remain NO-GO.

## PR #106 and repository baseline

[PR #106](https://github.com/Kogulanathan69/BuildMind-Platform/pull/106) is closed and merged into `develop`. Its implementation head was `9f5e987e3a2f6a7e38787e893fe1ae724c1c60da`, based on `c668ddda8bc1851907387523db8ab07737440b53`. GitHub records `c93743b556f4a7f6eb7f04bb6d4d7218950b944b` as the merge SHA. Git shows one parent, `7ba4724a5b4eeb36532c29aeb5643a22000b0418`, consistent with a squash merge. The squash is an ancestor of the observed remote `develop` tip, `07636e1045a0d143fff48e085b6611b3a28a9397`. The six-file content matches the implementation head. Experiment and probe sources have no diff between the squash and the observed tip. The old evidence file describes staging and publishing as future work because it predates delivery.

| Added file | Merged implementation |
| --- | --- |
| `docs/proposals/m6-ai-generation/BE-M6-D04-JC01-ISOLATED-EVIDENCE.md` | Original experiment and handoff |
| `python-services/experiments/jc01/jc01-vectors.json` | Four shared synthetic vectors |
| `python-services/experiments/jc01/jc01_support.py` | Translation, exact edge mapping, split checks, revision-bound synthetic setback evidence, and experimental digest |
| `python-services/experiments/jc01/test_jc01.py` | 12 opt-in experiments, independent CRS comparison, and C# subprocess comparison |
| `tests/BuildMind.Jc01.Isolated/BuildMind.Jc01.Isolated.csproj` | Standalone package-free `net9.0` executable |
| `tests/BuildMind.Jc01.Isolated/Program.cs` | Independent canonical byte and SHA-256 output |

The first-parent diff contains exactly those six additions. Shared DTOs, production router registrations, dependency injection, EF Core migrations, database schema, and M3 Mutation Fingerprint V1 each had zero changes in PR #106.

The root worktree was on `feature/m6-layout-diversity-validation` at `357a5707be5bca13c6a0ddb023a9a32400beb1ea` and showed only the nested `.jc01-worktree/` as untracked. The nested worktree was clean on `feature/m6-jc01-isolated-validation` at the original implementation head. Local `develop` and cached `origin/develop` were stale at `fdf7baa` and `3d72f37`, respectively. Other local and advertised origin M6 branches were `feature/m6-ai-generation`, `feature/m6-footprint-feasibility`, and `feature/m6-room-placement-adjacency`. Remote Git also advertised the two checked-out M6 branches. The fetch downloaded objects without updating branch refs.

## Run #228 and runtime gap

[Run #228](https://github.com/Kogulanathan69/BuildMind-Platform/actions/runs/45610474138) was PR-triggered. Its [dotnet-build job](https://github.com/Kogulanathan69/BuildMind-Platform/actions/runs/45610474138/job/139192355134) checked out PR test merge `0248e4cc0f90a05881b21599d21a8a0a62074504`. Setup reported SDK 10.0.404, and VSTest reported runtime 10.0.15. Restore and Release build succeeded. The following steps succeeded, including the distinct M3 executable:

```sh
dotnet restore BuildMind.sln
dotnet build BuildMind.sln --configuration Release --no-restore
dotnet test BuildMind.sln --configuration Release --no-build --verbosity normal --logger trx --results-directory TestResults/dotnet
dotnet run --project tests/BuildMind.Application.ContractTests/BuildMind.Application.ContractTests.csproj --configuration Release --no-build --no-restore | tee TestResults/dotnet/m3-contract-checks.txt
```

The workflow used `set -o pipefail` for the last command. The five solution test summaries total **2,436 discovered, 2,435 passed, one skipped, zero failed**. These counts exclude the separate M3 executable. The Python and database compatibility jobs also succeeded.

The solution omits the standalone JC-01 executable, and run #228 contains no step for it. Python CI uses `testpaths = tests`, so the opt-in experiment was outside default collection. Run #228 establishes .NET 10 solution and application-contract execution on the PR test merge. Standalone .NET 10 parity was verified separately below.

### Standalone verification on .NET 10

**PASS.** Ubuntu 24.04 WSL used SDK 10.0.115 to build the unchanged `net9.0` project from the exact `develop` export. The build reported zero warnings and errors. The generated runtime configuration still targets `net9.0`. Explicit major roll-forward for this isolated command selected `Microsoft.NETCore.App 10.0.15`, as confirmed by the host trace. All four rows matched the Python-verified Base64 canonical bytes and SHA-256 digests exactly. Both the original Windows-built DLL and the new SDK 10-built DLL produced the same four rows on the .NET 10 runtime. Default runtime selection and the committed framework configuration were preserved.

From the exported `source` directory, captured as `wsl-dotnet-info.log` and `wsl-dotnet10-build.log`:

```powershell
wsl -d Ubuntu-24.04 -- dotnet --info
wsl -d Ubuntu-24.04 -- dotnet build tests/BuildMind.Jc01.Isolated/BuildMind.Jc01.Isolated.csproj -c Release -o ../wsl-sdk10-build -p:BaseIntermediateOutputPath=obj-wsl-sdk10/ -p:DefaultItemExcludes=obj/** -p:NuGetAudit=false
```

From the parent evidence directory:

```powershell
wsl -d Ubuntu-24.04 -- env DOTNET_HOST_TRACE=1 DOTNET_HOST_TRACEFILE=wsl-dotnet10-host-trace.log dotnet --roll-forward Major source/tests/BuildMind.Jc01.Isolated/bin/Release/net9.0/BuildMind.Jc01.Isolated.dll source/python-services/experiments/jc01/jc01-vectors.json
wsl -d Ubuntu-24.04 -- env DOTNET_HOST_TRACE=1 DOTNET_HOST_TRACEFILE=wsl-sdk10-build-host-trace.log dotnet --roll-forward Major wsl-sdk10-build/BuildMind.Jc01.Isolated.dll source/python-services/experiments/jc01/jc01-vectors.json
```

The output files `wsl-dotnet10-canonical.txt` and `wsl-sdk10-build-canonical.txt` each contain four complete Base64-and-digest rows, compared in fixture order. The current Windows Python reference was independently rerun from the same export using `python -m pytest -q -s -p no:cacheprovider experiments/jc01/test_jc01.py::test_jc01_12 --junitxml="$out/parity-recheck.xml"` with the existing venv and Windows probe path. It passed and retains its full output in `parity-recheck.log`. SHA-256 was also independently recomputed for each decoded reference row.

### Native net10.0 verification

A fresh `git archive --format=tar` export of `07636e1045a0d143fff48e085b6611b3a28a9397` was used under `.jc01-worktree/obj/jc01-net10-native-20261125-192339/`. The temporary harness copied `Program.cs` byte-for-byte and changed only the target framework in the copied project to `net10.0`. Ubuntu 24.04 WSL reported SDK 10.0.115. The build succeeded with zero warnings and errors, the generated runtime configuration targets `net10.0`, and the host trace confirms that the process selected `Microsoft.NETCore.App 10.0.15`. This invocation used the default host selection.

From the new evidence directory:

```powershell
wsl -d Ubuntu-24.04 -- dotnet --info
wsl -d Ubuntu-24.04 -- dotnet build harness/BuildMind.Jc01.Isolated.csproj -c Release
wsl -d Ubuntu-24.04 -- env DOTNET_HOST_TRACE=1 DOTNET_HOST_TRACEFILE=native-host-trace.log dotnet harness/bin/Release/net10.0/BuildMind.Jc01.Isolated.dll source/python-services/experiments/jc01/jc01-vectors.json
```

From the exported `source/python-services` directory, `& $python "$out/python-reference.py"` ran the existing Python canonicalizer with the existing Windows Python 3.13.17 venv and the exported service directory in `PYTHONPATH`. The harness and Python each emitted four complete Base64-and-SHA-256 rows. Each full row matched in fixture order, and SHA-256 was independently recomputed from the decoded bytes. All four vectors passed, each with 382 canonical bytes and the digests listed below.

New evidence includes `sdk-info.log`, `harness-build.log`, `native-host-trace.log`, `python-reference.py`, `python-version.log`, `python-canonical.txt`, `csharp-canonical.txt`, and `parity-results.json`. SHA-256 checks confirmed that all 26 previous evidence files in the manifest retained their original contents.


### Application-contract regression on .NET 10

From the new exported `source` directory, `wsl -d Ubuntu-24.04 -- dotnet run --project tests/BuildMind.Application.ContractTests/BuildMind.Application.ContractTests.csproj --configuration Release` exited zero and reported **497 passed, 0 failed**. The existing executable ran in WSL with its committed `net10.0` target. Its console evidence is in `application-contracts.log`. No owner-contract incompatibility surfaced within these regressions or the four-vector parity comparison. The seven owner decisions remain open pending the approved joint contracts and fixtures.

## Isolated execution on current develop

The source was exported with `git archive` from `07636e1045a0d143fff48e085b6611b3a28a9397` into an ignored evidence directory. From the export, the commands below used the existing Python venv and pinned artifact dependencies. Set `PYTHONPATH` to the pre-existing `.jc01-worktree/obj/jc01-runtime` and `JC01_PARITY_DLL` to the absolute Release DLL path in the exported source. The probe was built under SDK 9.0.318 and run on .NET 9.0.20. Python 3.13.17 used pytest 9.2.0, Shapely 2.1.2 / GEOS 3.13.1, PyProj 3.8.0 / PROJ 9.8.1, and pypdf 7.1.1.

```powershell
# From the exported repository root
dotnet build tests/BuildMind.Jc01.Isolated/BuildMind.Jc01.Isolated.csproj -c Release
Set-Location python-services
dotnet $env:JC01_PARITY_DLL experiments/jc01/jc01-vectors.json
& $python -m pytest -q -s -p no:cacheprovider experiments/jc01/test_jc01.py --junitxml="$out/focused-approved.xml"
& $python -m pytest -q -p no:cacheprovider --junitxml="$out/regression-approved.xml"
```

In this reproduction `$out` was the absolute path to `.jc01-worktree/obj/jc01-post-merge-07636e1`. The restricted attempt had two CRS setup errors and three Python suite collection errors while importing existing pinned packages. The approved rerun imported the existing packages and produced the final results.

| Check | Final outcome | Evidence under `$out` |
| --- | --- | --- |
| Standalone .NET 9 probe build | PASS, zero warnings and errors | `dotnet-build.log`, `dotnet-info.log` |
| Isolated JC-01 | PASS, 12 passed, zero failed, errored or skipped | `focused-approved.log`, `focused-approved.xml` |
| Python regression | PASS, 944 passed, zero failed, errored or skipped, one Starlette warning | `regression-approved.log`, `regression-approved.xml` |
| Four-vector Python/C# parity | PASS, exact Base64 canonical bytes and SHA-256 matched in input order | `canonical-base64-and-sha256.txt`, `focused-approved.log` |
| Independent CRS | PASS over eight vertices, forward error `1.4901161193847656e-08 m`, inverse against the independent projection `1.3322676295501878e-13°`, round trip `1.4210854715202004e-14°` | `focused-approved.log` |

The isolated negative tests rejected missing child evidence, invalid splits, missing and duplicate edge assignments, stale or mismatched project/revision/frame/anchor/digest, absent or wrong confirmation, absent provenance, invalid parcel rings, and a collapsed quantized ring. Fixture distances and provenance are synthetic. The independent projection errors apply to the fixture extent. Independent owner review is pending.

| Vector | SHA-256 |
| --- | --- |
| Original | `3a3291539eb3bacc3fed61785e11883277a98de7cf9d0cb7c6f9a44b60c0a894` |
| Reversal, rotation, hole order and UUID case | `3a3291539eb3bacc3fed61785e11883277a98de7cf9d0cb7c6f9a44b60c0a894` |
| Changed anchor | `89bf04d249246155ef5fa102f7863ae84bb1c434752b62d913e6a724312dd017` |
| Changed frame UUID | `3d851d34d904cec8c2a0c3879f46344282a7c817c3cc1a449ae2e61aa303cba1` |

## Official joint QA register

**BLOCKED** on the authoritative 25-row register and its approved fixtures and owner decisions. Lookups covered both worktrees, tracked QA and proposals on current `develop`, the D04 dependency register and handoff, PR #106 and its comment timeline, and the repository issue search for joint QA. D04 summaries record 25 unexecuted joint cases and 47 deferred M3 cases. The M5 decision pack contains a different QA matrix. The available artifacts do not identify approved official rows, owners or reviewers for this register. No official row can be assigned PASS, FAIL, or a case-level BLOCKED status without its identity and prerequisites. No official case was executed in this reconciliation. The 47 deferred M3 cases remain outstanding as a separate group. The 12 JC-01 experimental test numbers are independent of the seven decision labels below.

Connected Google Drive searches for BuildMind, JC-01, and joint QA all returned a reauthentication requirement. Drive documents were therefore unavailable for verification.

The follow-up checked the available Git history, D04 handoffs and dependency register, the Second Brain task and evidence registers, and GitHub searches. PR #57 and PR #106 repeat the count and provide no canonical rows. No independently actionable official case or approved fixture was identified. The new native parity results are isolated technical evidence and contribute zero cases to the official register.

| Official register group | Authoritative rows available | Executed this session | Status | Evidence and dependency |
| --- | ---: | ---: | --- | --- |
| 25 JC-01 joint QA scenarios | 0 | 0 | BLOCKED at register level | D04 summaries establish the count. The approved case IDs, fixtures, expected outcomes and reviewer assignments are still required. |

For the official QA handoff, each canonical row needs its official ID, JC decision, responsible owner, approved contract versions, approved positive or negative fixture, expected result, mapped implementation coverage, exact test command, observed result, raw and machine-readable evidence, independent reviewer, and status. Apply PASS or FAIL only after execution against the approved expectation. Use BLOCKED when a known row cannot run because its named dependency is missing. Use NOT RUN for a known runnable row awaiting execution.

## Seven owner decisions

M6 proposals below are for joint review. No acceptance or shared contract finalization is recorded.

| Decision | Current experiment | M6 proposal | M2 input | M3 acceptance needed | M4 persistence implications | M7 regulatory dependency | Outstanding approval and evidence |
| --- | --- | --- | --- | --- | --- | --- | --- |
| JC01-01 Local origin and translation | Subtract projected anchor by axis, local origin zero, exact reconstruction on fixture | Carry explicit anchor and deterministic reversible translation | Anchor selection and source preservation | Edit and replay use the exact frame | Version anchor with immutable frame if persisted | Setback evidence must reference matching frame | M2/M3/M4 frame agreement, round-trip, far-origin and wrong-anchor evidence |
| JC01-02 CRS selection, axes and units | EPSG:4326 lon/lat to EPSG:32644 easting/northing metres on the fixture | Require declared CRS, axis order, units and supported extent | Approve CRS selection, extent, units and transform rules | Confirm supported edit envelope and rejection behavior | Define metadata version and representation | Confirm distance units and applicable rule geography | M2/M3/M4/M7 review, independent references at extent boundaries and wrong-axis/unit fixtures |
| JC01-03 Precision and comparison tolerances | Local bounds and parcel thresholds are tested, digest uses half-even millimetre grid | Keep geometry tolerance and digest quantization explicit and independently versioned | Projection accuracy and error budget | Accept boundary, rounding and equivalence behavior | Preserve source precision and identify profile version | Approve rule measurement tolerance | Joint tolerance approval, threshold neighbours, half ties, collapse and cross-runtime bytes |
| JC01-04 Stable edge identity and split lineage | Exact undirected endpoint lookup, UUIDs, derived traversal indexes, synthetic split inheritance | Stable edge IDs, explicit parent retirement, fresh child IDs and child evidence | Define survey-edge identity, matching and lineage | Accept edit, split and replay semantics | Model lineage and revision lifecycle if authorized | Rule authority decides child evidence and inheritance | M2/M3/M4/M7 approval, reversal, rotation, overlap, gap, duplicate and missing-child evidence |
| JC01-05 Project and land revision binding | Project, exact land revision and frame must match confirmation and evidence, followed by digest comparison | Reject stale and cross-project evidence before candidate creation | Authoritative confirmed land revision | Accept atomic edit and confirmation binding | Define version and concurrency checks | Bind reviewed evidence to exact revision and frame | Joint approval plus wrong-project, wrong-revision, stale and race evidence |
| JC01-06 Coordinate-frame metadata and provenance | Frame tracks UUID, CRS pair, anchor and provenance string | Define versioned transform provenance with verifiable source and authority | Specify transformation metadata and ownership | Accept frame identity and invalidation rules | Define immutable provenance and versioning if published | Identify authoritative rule and geometry provenance | M2/M3/M4/M7 approval, absent, changed and mismatched provenance cases |
| JC01-07 Parcel containment and candidate validation | Existing M6 parcel and footprint functions enforce geometry and synthetic setbacks | Fail closed for invalid containment or unverified required evidence | Approved parcel and hole geometry | Accept candidate validation boundary and edit behavior | Define source revision and outcome linkage if needed | Approve mandatory setbacks, applicability and verification | Joint approval, outside, hole, setback, stale and missing-evidence fixtures with an independent reviewer |

## Remaining development and delivery status

| Slot | Remaining verification or decision |
| --- | --- |
| D04 | Independent acceptance, authoritative parcel and regulatory evidence, M3 wall/opening and access semantics, M5 exact-slot requirements mapping, and M4 transport and provider failure mapping remain open. |
| D05 | Verify isolated job lifecycle, exact input revisions, persistence evidence, and three distinct feasible alternatives on success or truthful failure. The current worktree provides no new delivery evidence for this slot. |
| D06 | Verify comparison and selection against exact candidate geometry, plus stale and invalid edit rejection and approved M3 validator interfaces. |
| D07 | Verify the end-to-end generation-to-edit path with approved test contracts and real test-service evidence, including M7 QA and RAG dependencies. |

D05–D07 entries describe verification gaps in this handoff. No dedicated D05–D07 refs appeared in the inspected worktrees or M6 refs. Independent work outside those locations remains unverified and was left in place.

Final Git inventory from `git status --short -uall` and the index checks:

- Root, `feature/m6-layout-diversity-validation` at `357a570`, reports only `?? .jc01-worktree/`.
- Isolated worktree, `feature/m6-jc01-isolated-validation` at `9f5e987`, reports only `?? docs/proposals/m6-ai-generation/BE-M6-D04-JC01-POST-MERGE-RECONCILIATION-AND-QA.md`. There are zero staged or modified tracked files.
- Raw test and runtime evidence is under the ignored `obj/jc01-post-merge-07636e1/` directory. No branch switch, commit, push or merge was performed during verification.
- New native verification evidence is under the ignored `obj/jc01-net10-native-20261125-192339/` directory.
- The isolated worktree now contains two untracked reports, this one and the linked M2 compatibility review. The index and tracked working tree remain clean.

## M2 handoff verification follow-up

The [M6 compatibility review](BE-M6-JC01-M2-GEOMETRY-COMPATIBILITY-REVIEW.md) records the exact M2 fixture, independent projection errors, M6 acceptance, and the eight traversal variants. The first-vertex anchor failed invariance. The immutable-anchor test preserved physical-edge associations across all variants. The rerun passed 12 isolated JC-01 and 944 Python regression tests. All 26 original evidence hashes were verified. The follow-up adds zero official joint QA completions and does not resolve the owner decisions above.

## Isolated M2 handoff validator follow-up

The [isolated validator report](BE-M6-JC01-ISOLATED-HANDOFF-VALIDATOR.md) records 29 new passing tests, 12 original JC-01 passes, and 944 Python regression passes. The explicit fixed anchor preserved all eight traversal variants. Invalid binding, CRS, edge evidence, geometry, digest, and split lineage were rejected. The new logs and JUnit XML are under `obj/jc01-handoff-validator/`. The earlier M2 review remains unchanged. These tests add zero official joint QA completions.

**Gate 2 NO-GO.** Obtain the canonical register and approved fixture and contract versions from the Captain and joint owners, then map and execute the first independently actionable case in isolation. Shared integration remains on hold.
