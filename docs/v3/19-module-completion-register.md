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
| M12 Regulation validation | PARTIALLY_VERIFIED | Per-rule validator, 5 outcomes, provenance, wired into V3 generation + `/internal/v3/regulations/validate` (`3dff23b`, 7 tests). Pending: .NET exposure to customers, edited-revision re-validation in the editor flow |
| M13 Site plan | PARTIALLY_VERIFIED | `9f40945` (frontend) |
| M14 Floor plans | PARTIALLY_VERIFIED | `9f40945` |
| M15 Multi-storey | PARTIAL (baseline) | stair UP/DN added; voids pending |
| M16 Elevations/sections | PARTIALLY_VERIFIED | frames, datums, mm chains, centred 1:100 (`0061d77`); pitched roofs/voids pending |
| M17 Schedules | PARTIALLY_VERIFIED | grouped type schedules + coverage/FAR calc (`9f40945`) |
| M22 DXF/SVG | PARTIALLY_VERIFIED | DXF marks + mm chains (`fd88761`, ezdxf 0 errors); SVG parity pending |
| M25 API | IMPLEMENTED_UNVERIFIED (.NET) | `RunGenerationV3Async`, V3 DTOs (`1207ad8`); V2/V3 routing in `GenerationService` behind `BuildMind:V3:GenerationEngine` (`8b6e9ad`) |
| M24 Database | IMPLEMENTED_UNVERIFIED | rule versions + publication audit entities/configuration/store (`8b6e9ad`); **migration must be generated on WSL** (doc 13) |
| M04/M05 .NET | IMPLEMENTED_UNVERIFIED | approved-rule store with 8B hold; V3 context provider from persisted frame + reviewed edge roles (`8b6e9ad`) |
| M18 Parking/access | PARTIALLY_VERIFIED | bays with road access + pedestrian path in V3 generation and contract (`6c7d244`), drawn on site plan (`9b5fbbc`) |
| M29 Security | PARTIALLY_VERIFIED | permanent group-based internal-token secret (`8c21999`, kernel permission test); .NET security suites unrun |
| M11, M19–M21, M23, M26–M28, M30–M32 | NOT_STARTED in V3 (baseline per doc 01) | — |
| M33 Benchmark | COMPLETE-VERIFIED | `02-reference-pdf-gap-analysis.md` |
| M34 3D freeze | ENFORCED | No 3D files modified |


## Session 3 update (2026-12-03) — statuses use the directive vocabulary

| Module / WP | Status | Evidence |
| --- | --- | --- |
| WP01 Advanced requirements (M09) | PARTIALLY_VERIFIED | `bm-requirements/3.0`, conflicts, engine steering, per-concept MET/PARTIAL/NOT_MET, mandatory filtering (python, tests/v3/test_architecture_v3.py); .NET service compiled + offline checks; EF store/API uncompiled; UI form (952/952) |
| WP02 Generation strategies + diversity + quality (M10) | PARTIALLY_VERIFIED | linear, L-shaped, courtyard, U-shaped, banded; footprint-diverse selection; 10-criterion quality V3; narrow/irregular/insufficient scenarios A–E |
| WP03 Staircases (M15) | PARTIALLY_VERIFIED | straight/U/L flights, risers, landings, openings, arrival, headroom; review-required; drawn in plans, sections, stair sections |
| WP04 Furniture + clearance | PARTIALLY_VERIFIED | furnish_v3 + validate_furniture (8 tests incl. injected failures) |
| WP05 Site planning/parking (M18) | PARTIALLY_VERIFIED (unchanged engine from session 2; now also in V3 requirements + drawings) | scenario A–D site plans |
| WP06 Drawing engine (M13, M14, M16, M17) | PARTIALLY_VERIFIED | app/drawings; visual inspection of A1/A3 sheets; 16 tests |
| WP07 A1/A3 PDF + fonts (M21) | PARTIALLY_VERIFIED | true page sizes, embedded subset fonts, Tamil/Sinhala shaping and extraction |
| WP08 Cross-format (M22) | PARTIALLY_VERIFIED | ezdxf 0 errors on all samples; exact SVG scale; DXF walls == document outer face |
| WP09 Editor (M19) | PARTIALLY_VERIFIED | python edit service (27 tests incl. refine); .NET service compiled + checks; UI studio editing with undo/redo (MOCK contract) |
| WP10 AI refinement (M20) | PARTIALLY_VERIFIED | deterministic interpreter (no LLM claimed); validated proposals; confirmation by hash in .NET (checks) |
| WP11 Artifacts (M23) | PARTIALLY_VERIFIED | .NET ArtifactJobService compiled + 9 offline checks (idempotency, retries, cancellation, limits, checksums, auth); storage/HTTP uncompiled |
| WP12 Database (M24) | BLOCKED | entities/configurations written; migration not generated (NuGet) |
| WP13 .NET integration (M25) | IMPLEMENTED_UNVERIFIED (Infrastructure/API) · COMPLETE for Domain+Application compile | doc 21 |
| WP14 Regulation/RAG (M04–M06, M12) | PARTIALLY_VERIFIED (session 2 scope unchanged; RAG 260 passed this session); STEP 8B/G06 ON HOLD | — |
| WP15 Angular | PARTIALLY_VERIFIED | studio + advanced requirements; contracts MOCK (BL-17); admin/architect V3 workflows: NOT_STARTED |
| WP16 Security | PARTIALLY_VERIFIED | owner scoping/authorisation logic checked offline; SVG sanitiser tests; no secrets added |
| WP17 Observability | IN_PROGRESS | job timing logs in worker; bounded attempts; no new metrics pipeline |
| WP18 .NET full verification | BLOCKED (partial: compile of Domain+Application) | BL-01 |
| WP19 Live journey | BLOCKED | BL-16 |
| WP20 Tests | PARTIALLY_VERIFIED | python 1570 + OCR 11 (non-root), RAG 260, Angular 952, .NET offline 18 |
| WP21 Scenarios A–M | PARTIALLY_VERIFIED | `samples/acceptance-scenarios.json` (K at application level only) |


## Session 4 update (2026-12-03)

| Module / WP | Status | Evidence |
| --- | --- | --- |
| WP02 Multi-storey L-shaped (M10/M15) | PARTIALLY_VERIFIED | `_l_multi`: stair stacked in the night-wing column, day rooms under bedrooms, every floor within the ground envelope (`test_two_storey_l_shape_stacks_the_stair_and_supports_the_upper_floor`; scenario F2). Courtyard/U multi-storey: refused honestly (`STRATEGY_SINGLE_STOREY_ONLY`) |
| WP03 Stair connectivity | PARTIALLY_VERIFIED | `STAIR_NOT_CONTINUOUS`, `STAIR_WITHOUT_UPPER_FLOOR`, `STAIR_REQUIRED_FOR_UPPER_FLOORS` raised by the L multi-storey strategy; headroom/landings unchanged (REVIEW_REQUIRED) |
| WP05 Parking, driveway, manoeuvring (M18) | PARTIALLY_VERIFIED | `DRIVEWAY` site element; `validate_site_access` (bm-site-access/1) per alternative; manoeuvring always REVIEW_REQUIRED (road width not surveyed) |
| WP06/07 Drawing quality | PARTIALLY_VERIFIED | free-rectangle A1 packing without rescaling (courtyard package on one A1 sheet), merged dimension points, elevation articulation (plinth, slab bands, coping, recess hatch), roof outlets labelled "assumed position" |
| WP07 Per-rule evidence in package | PARTIALLY_VERIFIED | render with `regulation` recomputes evidence for the exact hash; `.NET` passes the stored regulation context for every revision (Application compiled + checked; HTTP unverified) |
| WP10 AI refinement (M20) | PARTIALLY_VERIFIED (Application) / IMPLEMENTED_UNVERIFIED (provider) | bounded operations (≤3, ±2.0 m, allow-list), deterministic validation, confirmation required; labelled fallback with reason; 3 offline checks |
| WP15.3 Rule review admin (M27) | PARTIALLY_VERIFIED (python check route 4 tests; Angular page 3 specs MOCK) / IMPLEMENTED_UNVERIFIED (.NET) | two-person publish, synthetic only, declared reviewer shown as declared |
| WP15.4 Architect review (M28) | PARTIALLY_VERIFIED (Application 1 offline check; Angular 2+1 specs MOCK) / IMPLEMENTED_UNVERIFIED (EF/API) | exact revision + package hash binding, role-limited entries, no approval state |
| WP15 Angular evidence panel | PARTIALLY_VERIFIED (MOCK) | studio Evidence tab, hash-bound, synthetic label |
| WP15 Alternative comparison / envelope visualisation (V3) | NOT_STARTED in V3 | BL-20 |
| Priority 6 WSL commands | IMPLEMENTED (not executed) | `tools/v3/wsl-verify.sh`, `v3_journey.py`, `register_synthetic_rules.py` |
| WP12 Database | BLOCKED | migration not generated (BL-01) |
| WP18/WP19 | BLOCKED | BL-01, BL-16 |
