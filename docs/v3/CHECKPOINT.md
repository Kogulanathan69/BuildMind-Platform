# V3 Development Checkpoint

**Updated:** 2026-12-03 (session 3, interim — see the final section when present)

## Session 3 progress (backend `feature/regulation-driven-architectural-v3`)
| Commit | Scope |
| --- | --- |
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
