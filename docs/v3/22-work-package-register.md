# V3 work-package completion register (session 5)

One current-status entry per work package of the "COMPLETE ALL REMAINING DEVELOPMENT" directive. Status values:
NOT_STARTED · IN_PROGRESS · IMPLEMENTED_UNVERIFIED · PARTIALLY_VERIFIED · BLOCKED · ON_HOLD · COMPLETE.

"Live verification" is only ever PASS when `tools/v3/wsl-verify.sh` recorded it against a running stack. Nothing in
this session ran against a database, Docker or a compiled Infrastructure/API build (BL-01: NuGet 403, re-confirmed
once on 2026-12-03 and not re-investigated since).

| WP | Implementation | Integration | Tests | Live | Commit | Evidence | Remaining blocker | Exact next action |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| WP01 GIS provider abstraction | PARTIALLY_VERIFIED | python + Angular wired; .NET unchanged | python `tests/v3/test_gis_v3.py`; Angular provider specs | not run | `88595d7`, `658af06` | test logs | BL-01 for the .NET side | exercise a test provider end to end in stage 13 |
| WP02 Regulatory document management | PARTIALLY_VERIFIED | python + admin UI | `tests/v3/test_regulation_documents_v3.py` | not run | `3445710` | test logs | BL-01 | upload a synthetic PDF in stage 13 |
| WP03 Regulation RAG infrastructure | PARTIALLY_VERIFIED (real activation ON_HOLD) | assistant wired to synthetic fixtures | `tests/v3/test_regulation_assistant_v3.py` | not run | `6de7bdc` | test logs | STEP 8B/G06; BL-01 | keep real ingestion refused; verify citations in stage 13 |
| WP04 Multi-storey courtyard | PARTIALLY_VERIFIED | engine + drawings | `test_architecture_v3.py` multi-storey court tests; sample F3 | not run | `151cc7f` | `samples/F3-*` | — | visual review by an architect |
| WP05 Multi-storey U-shaped | PARTIALLY_VERIFIED | engine + drawings | same; samples D2, F4 | not run | `151cc7f` | `samples/D2-*`, `samples/F4-*` | — | visual review by an architect |
| WP06 Buildable-envelope visualization | PARTIALLY_VERIFIED (python, Angular MOCK) / IMPLEMENTED_UNVERIFIED (.NET) | endpoint + viewer | `test_envelope_v3.py` layer tests; `envelope-viewer.spec.ts` | not run | `53bca94`, `251ca4e` | screenshots 12, 12b | BL-01 | flip `customer.v3.envelope` after stage 13 |
| WP07 Alternative comparison | PARTIALLY_VERIFIED (Angular MOCK) / IMPLEMENTED_UNVERIFIED (.NET) | endpoints + cards + table | OfflineChecks 26/26; `v3-alternatives.spec.ts` | not run | `53bca94`, `251ca4e` | screenshot 13 | BL-01 | flip `customer.v3.alternatives` after stage 13 |
| WP08 Generation failure contract (BL-18) | PARTIALLY_VERIFIED | python contract + persisted outcome + UI | `test_generation_contract_v3.py` (incl. timings) | not run | `67b6f68`, `082ffbd` | test logs | BL-01 | assert each reason category in stage 13 |
| WP09 Room-slot mapping (BL-19) | PARTIALLY_VERIFIED | python slots through edit and refinement | `test_slots_v3.py` | not run | `c010207` | test logs | BL-01 | verify slot evidence in stage 13 |
| WP10 Customer generation UI (BL-20) | PARTIALLY_VERIFIED (MOCK) | envelope + outcome + alternatives on the generation page | `planning-prerequisite-states.spec.ts`, component specs | not run | `251ca4e` | screenshots 12-13 | BL-01 | stage 10 with the production build proxied to the API |
| WP11 Performance and observability | PARTIALLY_VERIFIED | stage timings in every V3 answer; benchmark script | `test_generation_contract_v3.py::…timings…` | benchmarks measured here | `0450e99` | `logs/v3-benchmarks.json` | .NET metrics still to add | add API-side latency logging once compilation unblocks |
| WP12 Responsive evidence UI | PARTIALLY_VERIFIED (MOCK) | evidence panel replaces the table | `evidence-panel.spec.ts`; Playwright at 360/390/768/1024/1440/1920 | demo build only | `251ca4e` | screenshots 14-* | BL-01 | re-run against live evidence in stage 13 |
| WP13 Structured admin rule form | PARTIALLY_VERIFIED (MOCK) | form + document binding + two-person publish | `rule-form.spec.ts`, `rules-v3-page.spec.ts` | not run | `251ca4e` | screenshot 15 | STEP 8B/G06 (synthetic only); BL-01 | register a synthetic rule through the UI in stage 13 |
| WP14 Full .NET compilation | BLOCKED | — | Domain+Application compile; OfflineChecks 26/26 | — | — | `logs/dotnet-*` | BL-01 (NuGet 403) | run stages 1-3 of `tools/v3/wsl-verify.sh` on WSL |
| WP15 Database migrations | BLOCKED | records + configurations written | — | — | `53bca94`, `082ffbd` | doc 13 | BL-01 | stage 4-6; review the generated migration (CREATE-only) |
| WP16 Docker integration | BLOCKED | compose files unchanged | — | — | — | doc 17 | no Docker daemon here | stage 7 |
| WP17 AI refinement | PARTIALLY_VERIFIED | deterministic provider, time bound, preview | OfflineChecks (3 AI checks + WP17 check) | real provider NOT configured | `8520c01` | `logs/dotnet-v3-offline-checks.txt` | paid provider unauthorised | stage 13 with `CaptainIntegration__AiEdit__Provider=deterministic-test` |
| WP18 Live customer journey | BLOCKED | driver written | — | — | `e747e2b`, this session | `tools/v3/v3_journey.py` | BL-01 | stage 13 |
| WP19 Drawing quality gate | PARTIALLY_VERIFIED | all eight named designs generated | `test_drawings_v3.py` (21) incl. the sparse-sheet test | — | `9cdf8f4` | `samples/`, `previews/`, `logs/pdf-info.txt`, `logs/dxf-ezdxf-audit.txt` | professional review outstanding | architect review of the sample sheets |
| WP20 Security verification | PARTIALLY_VERIFIED | ownership and role checks in the application services | OfflineChecks; python auth tests | not run | — | `logs/dotnet-v3-offline-checks.txt` | BL-01 | stage 14 |
| WP21 Automated testing | PARTIALLY_VERIFIED | suites kept separate and labelled | see doc 20 | — | — | `logs/` | BL-01 | stage 3 (official xUnit) |
| WP22-WP26 delivery | IN_PROGRESS | registers and package | — | — | — | this document | mandatory gates blocked | deliver Milestone E5, not the final package |
