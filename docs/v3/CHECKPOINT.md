# V3 Development Checkpoint

**Updated:** 2026-12-03 (session 5 — Milestone E5 implementation checkpoint; integration gates still BLOCKED)

Not the final `BuildMind-Regulation-Driven-Architectural-V3` delivery: .NET Infrastructure/API compilation, official
xUnit, the EF migration, MySQL, Docker, the live V3 journey and Angular live integration have not been executed
(NuGet 403 re-confirmed once this session; no database or Docker daemon here).

## Repositories (local commits only; nothing pushed)
| Repo | Branch | E4 | Session 5 head |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `c26dacd` | `git log -1` |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `de56bf7` | `git log -1` |

## Session 5 commits (backend)
`151cc7f` multi-storey courtyard and U-shaped houses (WP04, WP05) · `67b6f68` one versioned generation response
contract on every path (WP08/BL-18) · `c010207` authoritative room-slot identity end to end (WP09/BL-19) ·
`88595d7` provider-independent GIS (WP01) · `3445710` regulatory document administration (WP02) · `6de7bdc` RAG
infrastructure and the regulation assistant (WP03) · `53bca94` envelope layers and alternative comparison
(WP06, WP07) · `082ffbd` the recorded generation outcome of every V3 run (WP08) · `0450e99` measured stage timings
and benchmarks (WP11) · `8520c01` deterministic AI provider, time bound, before/after preview (WP17) ·
`9cdf8f4` a package never ends on a nearly empty sheet (WP19) · `dac20b0` registers and verification report.
Frontend: `658af06` GIS in the client (WP01) · `251ca4e` envelope viewer, alternative comparison, responsive
evidence, structured rule form (WP06, WP07, WP10, WP12, WP13) · `cfa3185` UI fixes found in the screenshots.

## Executed this session
python-services 1651 passed + 2 OCR root-guard failures (11/11 as non-root) · rag-service 260 passed ·
Angular `npm run verify` 986/986 · .NET Domain+Application compile 0 errors · OfflineChecks 26/26 ·
benchmarks measured · 9 scenario sample packages (A, B, C, D, D2, F, F2, F3, F4) · 21 demo-build screenshots.
NOT executed: every stage of `tools/v3/wsl-verify.sh`.

## Next exact tasks (resume here)
1. WSL: `tools/v3/wsl-verify.sh` (doc 17). Fix compile errors in the doc-21 files first; never weaken a test.
2. Review the generated migration `AddV3PlanRevisionsArtifactsReviewsAndRules` — it must also create
   `generation_alternatives_v3` and `generation_outcomes_v3`, and alter no V2 table.
3. After stage 13: flip the `customer.v3.*`, `architect.v3.*` and `admin.v3.*` contracts to VERIFIED, one per
   endpoint-specific piece of evidence, never in bulk.
4. BL-23 (.NET performance metrics), WP16 Docker verification, architect review of the sample sheets.
5. Remaining entries in `docs/v3/22-work-package-register.md`.

---

# Earlier checkpoints

## Repositories (local commits only; nothing pushed)
| Repo | Branch | Session 4 start (E3) | Session 4 head |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `31a5c7a` | `git log -1` (docs commit after `e747e2b`) |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `d788d94` | `git log -1` |

## Session 4 commits (backend)
`7e264d5` A1 packing (free-rectangle, no rescale), per-rule evidence table, elevation articulation, roof outlets ·
`6dda455` two-storey L-shaped houses, driveways, independent site-access validation · `78ba179` AI refinement provider
abstraction + labelled rule fallback · `2d3ba3c` architect review bound to exact revision/package (no approval state) ·
`a8e49f9` per-rule evidence for every revision (generation + render + endpoint) · `c7ede1f` V3 rule review admin
(two-person publish, synthetic only) · `e747e2b` WSL verification runner + V3 live journey driver.
Frontend: studio Evidence + Architect review tabs, AI-fallback disclosure, architect plan-review page, admin V3
rule-versions page, demo screenshots spec (all V3 contracts MOCK).

## Executed this session
python-services 1581 passed + 2 OCR root-guard failures (OCR 11/11 as non-root, E3) · .NET Domain+Application compile
0 errors · OfflineChecks 23/23 · Angular `npm run verify` (see doc 20) · samples regenerated (scenarios A–M + F2).
NOT executed: everything in `tools/v3/wsl-verify.sh` stages 1–14.

## Next exact tasks (resume here)
1. WSL: `tools/v3/wsl-verify.sh` (doc 17 session 4). Fix compile errors in doc-21 files first; never weaken tests.
2. Review the generated migration `AddV3PlanRevisionsArtifactsReviewsAndRules` (CREATE-only), commit it.
3. After stage 13 passes: flip `customer.v3.*`, `architect.v3.*`, `admin.v3.*` contracts to VERIFIED with evidence.
4. BL-18 (v3 block on early failures), BL-19 (slot ids for per-room roles), BL-20 (V3 alternatives/envelope in the
   customer generation UI), multi-storey courtyard/U (refused honestly: geometry not supported).
5. WP17 metrics; remaining modules per `19-module-completion-register.md`.

---

**Updated:** 2026-12-03 (session 3 — final for this session; context-limited checkpoint, scope NOT complete)

## Repositories (local commits only; nothing pushed)
| Repo | Branch | Session 3 start | Session 3 head |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `281de7f` | `git log -1` (docs commit after `f881b8b`) |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `021543c` | `d788d94` |

## Session 3 commits
Backend: `7b7e903` wing strategies/requirements/stairs/quality · `4ba19c6` contract test version · `33a526b` furniture
validation · `3f3c152` drawing engine (A1/A3 PDF fonts, DXF, SVG) · `467f09e` edit + refine · `e762280` interim checkpoint ·
`0245734` V3 engine version + requirements check · `f881b8b` .NET V3 services/persistence/API · (en-suite count) · docs.
Frontend: `d788d94` V3 studio + advanced requirements.

## Executed this session
python 1570 passed + 2 OCR root-guard failures (OCR 11/11 non-root) · rag 260 · Angular 952/952 + all gates ·
.NET Domain+Application compile 0/0 · .NET offline checks 18/18 · ezdxf 0 errors on all sample DXFs.
NOT verified: .NET Infrastructure/API/xUnit, EF migration, MySQL, Docker, live journey (NuGet 403; no DB/Docker).

## Next exact tasks (resume here)
1. WSL: doc 17 session-3 §0–§2 (offline checks, full build/test, fix compile errors in doc-21 files, generate migration).
2. WSL: doc 17 §3–§5 live V3 journey; then flip `customer.v3.*` contracts to VERIFIED with evidence.
3. BL-18: add the `v3` engine block to every V3 failure path. BL-19: expose generated slot ids for per-room roles/adjacency.
4. Multi-storey L/courtyard (currently refused with STRATEGY_SINGLE_STOREY_ONLY); proportion balancing of stretched arm rooms.
5. WP15.3/15.4 admin regulation review UI and architect review workflow on V3 revisions (NOT_STARTED in V3).
6. WP17 metrics (correlation ids exist in the existing stack; add generation/export latency metrics).
7. Remaining Master Directive modules per `19-module-completion-register.md`.

--- | --- |
| `7b7e903`, `4ba19c6` | WP01/02/03: requirements bm-requirements/3.0, linear/L/courtyard/U strategies, stairs, quality V3, bm-geometry/3.1 |
| `33a526b` | WP04: furniture/fixtures + independent clearance validation |
| `3f3c152` | WP06/07/08: server-side drawing engine (A1/A3 PDF with embedded Noto fonts, DXF, SVG), `/internal/v3/drawings/render` |
| `467f09e` | WP09/10: `/internal/v3/plans/edit`, `/internal/v3/plans/refine` |

Tests (executed this session): python-services 1567 passed, 2 failed (OCR sandbox root guard, run as root).
.NET: SDK 10.0.115 present; NuGet blocked (403). Domain + Application compile offline via an out-of-tree harness
(FrameworkReference Microsoft.AspNetCore.App): 0 errors, 0 warnings. Infrastructure/API/tests: BLOCKED (NuGet).

Next: .NET artifact storage + V3 endpoints (edit/refine/drawings), Angular integration, docs, delivery package.

---


**Updated:** 2026-12-02 (continuation 2)

## Repositories (local commits only; nothing pushed; remotes removed)
| Repo | Branch | Base | Head |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `a192409` | `git log -1` (docs commit after `ef662d5`) |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `4b29f0c` | `9b5fbbc` |

## Commits since base
Backend: `ead5497` audit · `c05b51c` rules+resolver · `4d950ff` envelope · `2ac1888` docs · `80ce7a6` V3 generation · `1207ad8` .NET V3 client (UNVERIFIED) ·
`031c950` contract V3 · `883d767` upgrade route · `b627f38` docs · `3dff23b` per-rule validator · `8b6e9ad` .NET rule store + V3 routing (UNVERIFIED) · `ef662d5` migration docs · `5f791a6` docs · `8c21999` secret fix · `6c7d244` site access · (docs).
Frontend: `9f40945` plan conventions/site/schedules · `0061d77` elevation frames/datums/sections · `fd88761` DXF marks + mm dims · `9b5fbbc` site parking drawing + wrapped schedules · BL-14 fix (see `git log -1`).

## Status
Module register: `19-module-completion-register.md`. Uncompiled C#: `21-uncompiled-dotnet-register.md`. Blockers: `18-blocker-register.md`.

## Tests (latest executed)
python-services 1495 passed (+2 OCR root guard) · tests/v3 59 · rag 260 (unchanged) · Angular verify 938/938 + all gates · DXF ezdxf 0 errors. .NET: not runnable.

## Required on WSL before integration gates
1. `dotnet build` + `dotnet test` (baseline + `1207ad8` + `8b6e9ad`).
2. Generate the EF migration per `13-database-migrations.md`; add registry entries; `dotnet ef database update` on a backed-up DB.
3. Register + publish the synthetic fixture rules (`python-services/tests/v3/fixtures.py` values, `synthetic: true`), set
   `BuildMind:V3:GenerationEngine=v3`, `BuildMind:V3:JurisdictionId=SYNTH-AUTHORITY-1`, run one generation job; rollback with `v2`.

## Next exact tasks
0. (Corrected 2026-12-02: design-time variable `BUILDMIND_MIGRATIONS_CONNECTION`, generate-before-apply, readiness wait, pipefail.) Exact WSL commands: `17-local-integration-guide.md` (compile, disposable DB, migration generation, live synthetic V3).
1. M21/G14: embed a font subset in `pdf-writer.ts` (TrueType FontFile2 + widths) so "²" renders everywhere; cover/index sheet; regulation evidence summary sheet from `captain-regulation-validation/3`; revision table.
2. M22: SVG parity (mm chains, type marks) with the PDF.
3. .NET public endpoints: envelope evaluation, regulation validation report and V3 geometry for a candidate (customer-scoped, ownership-checked); admin endpoints for rule register/publish (8B hold enforced).
4. Angular: regulation evidence panel (per-rule checks) and envelope on the site step; V3 geometry zod mirror.
5. Generation quality (feedback): stair landings/stair openings (voids) in the engine, L-shaped and courtyard strategies, furniture clearance validation in the gate, articulated elevations (merge wall joints, roof forms), A1 consolidated sheet, embedded fonts.
6. M09 requirements V3 + conflict detection; M23 server-side artifact storage; M19/M20 editor + AI refinement on V3 geometry; M26–M28 Angular, admin and architect workflows.
