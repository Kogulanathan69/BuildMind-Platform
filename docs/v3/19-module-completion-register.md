# 19 — Module Completion Register

Statuses: COMPLETE-VERIFIED · IMPLEMENTED-UNVERIFIED · PARTIAL · NOT STARTED · BLOCKED. "Verified" = executed test evidence in this
programme (see `20-final-verification-report.md`). Baseline capability per module is described in `01-existing-system-audit.md`.

| Module | V3 status | Evidence / note |
| --- | --- | --- |
| M00 Audit | COMPLETE-VERIFIED | `01-existing-system-audit.md`; suites executed |
| M01 Land | PARTIALLY_VERIFIED | Site context + provenance + edge roles + north in V3 generation (python verified, `80ce7a6`); .NET mapper `1207ad8` IMPLEMENTED_UNVERIFIED; persistence of provenance pending (M24) |
| M02 GIS provider | NOT STARTED | — |
| M03 Documents | NOT STARTED | — |
| M04 Structured rules | PARTIAL: approved model + publication gate COMPLETE-VERIFIED (python) | `app/regulations/v3/rules.py`; 6 tests. Pending: persistence (M24), .NET entity, admin UI (M27) |
| M05 Applicability | PARTIAL: resolver COMPLETE-VERIFIED (python) | `app/regulations/v3/applicability.py`; 9 tests. Invented 3.0 m height default removed from legacy evaluators (+1 test). Pending: wiring into generation/validation (C2) |
| M06 RAG | NOT STARTED (baseline PARTIAL; corpus BLOCKED) | — |
| M07 Envelope | PARTIALLY_VERIFIED | Engine (`4d950ff`) **integrated into V3 generation** and exposed at `/internal/v3/envelope/evaluate` (`80ce7a6`). Pending: .NET orchestration switch (needs M24 rule store) |
| M08 Geometry contract V3 | PARTIALLY_VERIFIED | `bm-geometry/3.0` + upgrade route (`031c950`, `883d767`), 6 tests. Pending: .NET canonical-hash parity, persistence, Angular zod mirror |
| M10 Generation | PARTIALLY_VERIFIED | V3 path: envelope-bounded, road-facing, capacity-checked, honest diagnostics (`80ce7a6`, 17 tests). Pending: courtyard/L strategies, parking, requirements V3 |
| M12 Regulation validation | IN_PROGRESS | Invented height default removed; five-outcome per-rule validator pending |
| M13 Site plan | PARTIALLY_VERIFIED | `9f40945` (frontend) |
| M14 Floor plans | PARTIALLY_VERIFIED | `9f40945` |
| M15 Multi-storey | PARTIAL (baseline) | stair UP/DN added; voids pending |
| M16 Elevations/sections | PARTIALLY_VERIFIED | section cut clear of walls (`9f40945`); datums/opening frames pending |
| M17 Schedules | PARTIALLY_VERIFIED | grouped type schedules + coverage/FAR calc (`9f40945`) |
| M22 DXF/SVG | baseline verified (ezdxf 0 errors on V3 sample) | marks/mm dims in DXF pending |
| M25 API | IMPLEMENTED_UNVERIFIED (.NET) | `RunGenerationV3Async`, V3 DTOs (`1207ad8`) |
| M11, M18–M21, M23, M24, M26–M32 | NOT_STARTED (V3 scope) | baseline capability per doc 01 |
| M33 Benchmark | COMPLETE-VERIFIED | `02-reference-pdf-gap-analysis.md` |
| M34 3D freeze | ENFORCED | No 3D files modified |
