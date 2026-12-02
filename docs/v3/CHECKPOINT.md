# V3 Development Checkpoint

**Updated:** 2026-12-02 (continuation 2)

## Repositories (local commits only; nothing pushed; remotes removed)
| Repo | Branch | Base | Head |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `a192409` | `git log -1` (docs commit after `ef662d5`) |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `4b29f0c` | `fd88761` |

## Commits since base
Backend: `ead5497` audit · `c05b51c` rules+resolver · `4d950ff` envelope · `2ac1888` docs · `80ce7a6` V3 generation · `1207ad8` .NET V3 client (UNVERIFIED) ·
`031c950` contract V3 · `883d767` upgrade route · `b627f38` docs · `3dff23b` per-rule validator · `8b6e9ad` .NET rule store + V3 routing (UNVERIFIED) · `ef662d5` migration docs · (docs).
Frontend: `9f40945` plan conventions/site/schedules · `0061d77` elevation frames/datums/sections · `fd88761` DXF marks + mm dims.

## Status
Module register: `19-module-completion-register.md`. Uncompiled C#: `21-uncompiled-dotnet-register.md`. Blockers: `18-blocker-register.md`.

## Tests (latest executed)
python-services 1489 passed (+2 OCR root guard) · tests/v3 59 · rag 260 (unchanged) · Angular verify 938/938 + all gates · DXF ezdxf 0 errors. .NET: not runnable.

## Required on WSL before integration gates
1. `dotnet build` + `dotnet test` (baseline + `1207ad8` + `8b6e9ad`).
2. Generate the EF migration per `13-database-migrations.md`; add registry entries; `dotnet ef database update` on a backed-up DB.
3. Register + publish the synthetic fixture rules (`python-services/tests/v3/fixtures.py` values, `synthetic: true`), set
   `BuildMind:V3:GenerationEngine=v3`, `BuildMind:V3:JurisdictionId=SYNTH-AUTHORITY-1`, run one generation job; rollback with `v2`.

## Next exact tasks
1. M21/G14: embed a font subset in `pdf-writer.ts` (TrueType FontFile2 + widths) so "²" renders everywhere; cover/index sheet; regulation evidence summary sheet from `captain-regulation-validation/3`; revision table.
2. M22: SVG parity (mm chains, type marks) with the PDF.
3. .NET public endpoints: envelope evaluation, regulation validation report and V3 geometry for a candidate (customer-scoped, ownership-checked); admin endpoints for rule register/publish (8B hold enforced).
4. Angular: regulation evidence panel (per-rule checks) and envelope on the site step; V3 geometry zod mirror.
5. M09 requirements V3 + conflict detection; M18 parking/driveway; M23 server-side artifact storage; M29 permanent internal-secret fix.
