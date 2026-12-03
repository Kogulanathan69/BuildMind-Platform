# 18 — Blocker Register

| ID | Blocker | Kind | Effect | Unblocks when |
| --- | --- | --- | --- | --- |
| BL-01 | Session 3: .NET SDK 10.0.115 **present**, but `api.nuget.org` returns 403 through the cloud proxy | Environment | **Partially lifted**: Domain + Application compile offline (0 errors, 0 warnings) and `tests/BuildMind.V3.OfflineChecks` runs (18/18). Infrastructure, API and all xUnit projects need NuGet packages: not compiled | Run `17-local-integration-guide.md` §0–§2 on the WSL host |
| BL-02 | Live stack (MySQL 8.4, API, Python, RAG) not reachable from cloud session | Environment | No live journey, DB migration, Docker or live Playwright evidence | Run on WSL |
| BL-03 | Real regulatory evidence activation (STEP 8B / G06) | Approval | Only synthetic fixtures are used; Gate K blocked | Team Captain authorisation + human review |
| BL-04 | Real RAG corpus unavailable | Approval/data | RAG readiness degraded; evidence answers report "unavailable" | BL-03 |
| BL-05 | Professional architect/engineer review | Professional | Gate L blocked; every output stays "Preliminary concept — not for construction" | Qualified reviewer engaged |
| BL-06 | Google Maps integration | On hold | Mapbox only (provider abstraction prepared) | Product decision |
| BL-07 | Production deployment | NO-GO | — | Gates A–L |
| BL-08 | Internal-secret readability | **Resolved in code** (`8c21999`): 0440 + secrets group + group_add | — | Run doc 17 step 3 on WSL |
| BL-09 | OCR sandbox refuses root (cloud container runs as root) | Environment (by design) | 2 failures as root; 11/11 pass as non-root user | — (not a defect) |
| BL-10 | Legal values for setbacks, coverage, FAR, height, parking, room minima are unknown | Regulatory data | Envelope/validation return REVIEW_REQUIRED / INSUFFICIENT_EVIDENCE without approved rules; no defaults are invented | BL-03 |
| BL-11 | Floor heights, slab thickness, sill/head heights are design inputs, not legal values | Design data | Drawn as labelled concept defaults until the customer/architect supplies values | Requirements V3 (M09) inputs |
| BL-12 | .NET rule store + V3 plan/artifact/requirements persistence exist in code (`8b6e9ad`, `f881b8b`) but are **uncompiled** and the migration is not generated | Implementation (M24) | V3 stays opt-in (`BuildMind__V3__GenerationEngine=v3`); V2 remains default and rollback | BL-01 lifted; migration generated and applied on a disposable DB |
| BL-13 | Fonts not embedded in PDF | **Resolved server-side** (`3f3c152`): Noto Sans / Tamil / Sinhala subsets embedded (CIDFontType2 + ToUnicode), HarfBuzz shaping; the legacy browser `pdf-writer.ts` export is unchanged | — | — |
| BL-14 | Offset lines crossing parking bays | **Resolved** (frontend, BL-14 commit): crossing offsets are omitted | — | — |
| BL-15 | V3 .NET Infrastructure/API code (EF stores, configurations, compute client, endpoints, artifact worker) | Environment | IMPLEMENTED_UNVERIFIED; Roslyn syntax check passes for every changed file | BL-01 |
| BL-16 | Live V3 customer journey (WP19) | Environment | BLOCKED: no MySQL, Docker daemon, or compiled API in the session | WSL: doc 17 §3–§5 |
| BL-17 | Frontend V3 contracts are `MOCK` | Process | V3 studio / advanced requirements work in demo builds; production builds show the honest unavailable state | Flip to VERIFIED with evidence after BL-15/BL-16 |
| BL-18 | Early V3 failures (parcel invalid, envelope infeasible) use the legacy failure envelope | Implementation | `algorithmVersion` on those failures is the adapter string; the `v3` engine block is present on requirement/strategy failures only | Add the `v3` block to every V3 failure path |
| BL-19 | Requirements V3 room roles / adjacency need slot ids | Design | The UI uses slot-independent fields (style, privacy, light, budget, area, en-suite count, accessibility, parking); per-slot roles/adjacency are API-only | Expose generated slot ids to the requirements UI |

## Session 4 changes
| ID | Change |
| --- | --- |
| BL-01 | Unchanged environment. Application now also compiles the review, evidence and AI-refinement services (OfflineChecks 23/23) |
| BL-12 | Migration name fixed to `AddV3PlanRevisionsArtifactsReviewsAndRules`; tables: `plan_revisions_v3` (+`regulation_context_json`), `refinement_proposals_v3`, `artifact_jobs_v3`, `artifacts_v3`, `requirements_revisions_v3`, `architect_reviews_v3`, `regulation_rule_versions`, `regulation_rule_publication_events`. Generate with `dotnet ef` only (stage 4 of `tools/v3/wsl-verify.sh`) |
| BL-16 | Exact runner now exists: `tools/v3/wsl-verify.sh` + `tools/v3/v3_journey.py` (still not executed) |
| BL-20 | **New.** The customer generation page compares candidates using the V2 candidate view; the V3 block (strategy, footprint, per-concept requirement status, site-access and per-rule evidence per alternative) is produced by Python and stored with revision 1 but not yet surfaced in a .NET customer endpoint or the comparison UI. Buildable-envelope visualisation likewise has no customer endpoint (python `/internal/v3/envelope/evaluate` only) |
| BL-21 | **New.** AI refinement provider: implemented against the existing OpenAI-compatible `captain-llm` client; inactive unless `CaptainIntegration:AiEdit:BaseUrl` is configured to an authorised (local) endpoint. No paid provider was configured or called; all executed evidence is for the labelled rule fallback and a fake provider |
| BL-22 | **New.** Architect review is a comment workflow only. `NO_FURTHER_COMMENTS` is not an approval; professional approval (Gate L) stays BLOCKED (BL-05) |

## Session 5 changes (2026-12-03)
| ID | Change |
| --- | --- |
| BL-01 | Re-confirmed once: `dotnet restore BuildMind.sln` fails with NU1301 (proxy 403 for api.nuget.org). Not re-investigated again this session. Domain + Application still compile offline; OfflineChecks 26/26 |
| BL-12 | Two more V3 tables are now defined and must be in the same migration: `generation_alternatives_v3`, `generation_outcomes_v3`. Still CREATE-only; no V2 table is altered |
| BL-18 | **Resolved in code.** Every V3 path returns the versioned contract (`67b6f68`) and the outcome is now persisted and readable per job (`082ffbd`). Live confirmation waits on stage 13 |
| BL-19 | **Resolved in code** (`c010207`): slot identity is preserved through compilation, placement, editing and refinement, with deterministic slot checks |
| BL-20 | **Resolved in code** (`53bca94`, `251ca4e`): the customer generation page now shows the buildable envelope, the V3 engine outcome and the generated alternatives with their comparison. Contracts stay MOCK until stage 13 |
| BL-21 | Unchanged: no paid AI provider is configured. A deterministic, credential-free provider now exercises the AI path (`8520c01`) |
| BL-23 | **New.** .NET-side performance metrics (API latency, artifact job durations) are not implemented; python stage timings and the benchmark script cover the engine only. Blocked behind BL-01 for the API half |
