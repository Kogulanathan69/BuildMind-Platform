# Architectural V2 — remaining blockers

| Blocker | Kind | Effect | What unblocks it |
| --- | --- | --- | --- |
| .NET restore/build/test | Environment (cloud session: api.nuget.org returns 403, empty package cache) | No C# was changed, and none could be verified here | Run the .NET commands in `ARCHITECTURAL-V2-LOCAL-INTEGRATION.md` on WSL |
| Live customer journey (Group N) | Environment (user computer not connected to this session) | No live network/database evidence exists; all screenshots are mock or fixture | Run the demo guide against 127.0.0.1:5282 |
| Requirements catalogue fix (WSL, uncommitted) | User work on another machine | Not visible here; untouched by these branches | Commit it on its own branch before merging these branches |
| OCR sandbox tests (2) | Environment: the cloud container runs as **root** and `app/survey/ocr.py` deliberately refuses root | 2 failures here, expected to pass as the WSL `buildmind` user | Run pytest as a non-root user |
| Versioned contract `0.2-draft` (A01–A04) | Cross-member (.NET M4, Python M6, Angular) and unverifiable C# here | Furniture, swings, opening heights and metrics are **derived deterministically** from 0.1-draft on both sides (cross-tested), not persisted | Coordinated change after .NET can be built |
| Target area / per-slot adjacency / additional spaces (B02–B05) | Needs `.NET PlanningServices.BuildRoomProgram/BuildAdjacency` and the requirements contract | Engine supports sizing ranges; .NET still sends min dims, first-room-of-type adjacency, and skips unknown additional spaces | C# change + tests on WSL |
| Persisted PDF report (H via .NET) | .NET `PreliminaryPdfRenderer` unchanged | Drawing sheets are generated in the browser from the authorised plan revision and downloaded; the existing evidence report flow is unchanged | Port `drawing-export.ts` layout into the .NET renderer or call it server-side |
| Road edge / north / parking (E01–E04) | No reliable road-edge or orientation input in the generation contract | Site plan states that road edge and north are not established | Pass confirmed `land_edge_roles` into generation |
| 3D scope | Product decision | CLAUDE.md says '2D MVP only; no cost/3D'; 3D was added on the 2026-12-02 directive | Team Captain confirms the scope change |
| Regulatory compliance, STEP 8B / G06, RAG corpus | Approval + professional review | Compliance shown as NOT ESTABLISHED everywhere | Team Captain authorization, reviewed UDA/council rules |
| Professional architect / engineer approval | Professional | All outputs say "Preliminary concept — not for construction" | Qualified review |
| Google Maps | On hold | Mapbox unchanged | — |
| Production deployment | NO-GO | — | — |
