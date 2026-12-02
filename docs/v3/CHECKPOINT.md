# V3 Development Checkpoint

**Updated:** 2026-12-02 · **Phase:** B (land/regulation foundation) mostly done · C1 contract done · D1 drawings done

## Repositories (local commits only, nothing pushed, remotes removed)
| Repo | Branch | Base | Head at this checkpoint |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | `a192409` | see `git log -1` (docs commit after `883d767`) |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `4b29f0c` | `9f40945` |

## Commits since base
Backend: `ead5497` Phase A docs · `c05b51c` rule model + resolver · `4d950ff` envelope V3 · `2ac1888` docs · `80ce7a6` V3 generation path ·
`1207ad8` .NET V3 contract/mapper/client (UNVERIFIED) · `031c950` geometry contract V3 · `883d767` upgrade route · (docs).
Frontend: `9f40945` professional drawing conventions.

## Module status
See `19-module-completion-register.md`. Complete-for-scope: M00, M33. Partially verified: M01, M04, M05, M07, M08, M10, M13, M14, M16, M17.
Implemented-unverified: M25 (.NET V3 client). Not started in V3: M02, M03, M06, M09, M11, M12 (in progress), M18–M24, M26–M32.

## Tests executed (latest)
python-services 1482 passed + 2 OCR root guard · tests/v3 53 · rag 260 (unchanged code) · Angular verify 936/936 + all gates · DXF ezdxf 0 errors.
.NET not runnable (BL-01).

## Required local verification (WSL)
`dotnet build BuildMind.sln && dotnet test BuildMind.sln` (re-establish .NET baseline and compile `1207ad8`), then
`dotnet test tests/BuildMind.Application.UnitTests --filter SiteContextV3MapperTests`.

## Next exact tasks (dependency order)
1. M12: deterministic per-rule plan validator (`app/regulations/v3/validation.py`) with outcomes PASS/FAIL/REVIEW_REQUIRED/INSUFFICIENT_EVIDENCE/NOT_APPLICABLE,
   measured value + limit + rule provenance (coverage, FAR, height, floors, room area/width, stair width, parking), wired into the V3 generation response diagnostics.
2. M24 + BL-12: .NET rule-version store (entity, configuration, migration, repository) + synthetic fixture seeding for local acceptance; then switch orchestration to V3 behind config.
3. M16 remainder: level datum symbols (mm), opening frames in elevations, slab bands/ground hatch in sections.
4. M21: embed font subset (G14), cover/index sheet, regulation evidence summary sheet, revision table.
5. M22: type marks and mm dimensions in DXF/SVG; re-validate with ezdxf.
6. M09 requirements V3 and pre-generation conflict detection; M23 server-side export storage.
