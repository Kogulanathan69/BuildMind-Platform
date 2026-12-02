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
