# 18 — Blocker Register

| ID | Blocker | Kind | Effect | Unblocks when |
| --- | --- | --- | --- | --- |
| BL-01 | .NET SDK absent; `api.nuget.org`, `dot.net`, `builds.dotnet.microsoft.com` return 403 through the cloud proxy | Environment | No C# build/test here (historical 5,220 tests unverified for V3); C# changes stay IMPLEMENTED BUT UNVERIFIED | Run `17-local-integration-guide.md` commands on the WSL host |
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
| BL-12 | No .NET store for approved `bm-rule/3.0` rules | Implementation (M24) | V3 generation is not switched on in the .NET orchestrator (it would return NEEDS_REVIEW for every project). The V2 path stays live | Rule-version tables + repository + a synthetic-fixture seeding path for local acceptance |
| BL-13 | Fonts not embedded in PDF | Implementation (M21/G14) | Viewers substituting Helvetica may not render "²" | Embed a font subset |
| BL-14 | Site plan: building-to-boundary offset lines may cross parking bays | Drawing polish | Minor visual overlap | Route offset annotations around site elements |
