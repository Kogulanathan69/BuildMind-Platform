# 19 — Module Completion Register

Statuses: COMPLETE-VERIFIED · IMPLEMENTED-UNVERIFIED · PARTIAL · NOT STARTED · BLOCKED. "Verified" = executed test evidence in this
programme (see `20-final-verification-report.md`). Baseline capability per module is described in `01-existing-system-audit.md`.

| Module | V3 status | Evidence / note |
| --- | --- | --- |
| M00 Audit | COMPLETE-VERIFIED | `01-existing-system-audit.md`; suites executed |
| M01 Land | NOT STARTED (baseline PARTIAL) | — |
| M02 GIS provider | NOT STARTED | — |
| M03 Documents | NOT STARTED | — |
| M04 Structured rules | PARTIAL: approved model + publication gate COMPLETE-VERIFIED (python) | `app/regulations/v3/rules.py`; 6 tests. Pending: persistence (M24), .NET entity, admin UI (M27) |
| M05 Applicability | PARTIAL: resolver COMPLETE-VERIFIED (python) | `app/regulations/v3/applicability.py`; 9 tests. Invented 3.0 m height default removed from legacy evaluators (+1 test). Pending: wiring into generation/validation (C2) |
| M06 RAG | NOT STARTED (baseline PARTIAL; corpus BLOCKED) | — |
| M07 Envelope | PARTIAL: engine COMPLETE-VERIFIED (python) | `app/geometry/envelope_v3.py`; 13 tests (scenarios A, B, E, G, H at envelope level). Pending: generation integration, edge roles from .NET, API exposure |
| M08 Geometry contract V3 | NOT STARTED | — |
| M09–M32 | NOT STARTED | — |
| M33 Benchmark | COMPLETE-VERIFIED | `02-reference-pdf-gap-analysis.md` |
| M34 3D freeze | ENFORCED | No 3D files modified |
