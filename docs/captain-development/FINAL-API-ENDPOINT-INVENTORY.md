# Final API endpoint inventory

**171 operations / 147 paths** (updated from the running Development API into `openapi.captain-dev.json`; prior baselines were 142 operations / 120 paths at `9adfb97` and 153 operations / 131 paths at `5a75cae`). The exact method + path list, with per-operation **live runtime evidence** (positive / negative / 401), is FINAL-API-ACCEPTANCE-MATRIX.md; the typed contract is `contracts/buildmind-api.d.ts`.

| Area | Operations |
|---|---|
| Admin (incl. regulation extraction, candidate review, & constraints) | 50 |
| Planning (land, feasibility, generation, D06 compare, plans, V3 completion) | 38 |
| Staff | 14 |
| Requirements | 9 |
| Reports and Architect Requests | 7 |
| Architect portal | 7 |
| Projects & lifecycle (incl. archive, restore, transfer-ownership) | 7 |
| Profile | 6 |
| Notifications | 6 |
| Account security | 5 |
| Authentication | 5 |
| Plan Editor | 5 |
| Plan Lifecycle | 3 |
| ProvisionalPasswordRecovery | 2 |
| Regulations (retrieval & assistant) | 2 |
| Survey | 2 |
| Architect directory | 1 |
| Dashboard | 1 |
| System | 1 |

## The 180+ target: requirement-level explanation

The order asks for 180+ operations "where justified" and forbids duplicates, aliases and inflation.

- This order added the operations the approved workflows lacked (+15).
- Admin list oversight already exists as `/admin/monitoring/{kind}`, so per-entity admin list routes would be duplicates.
- Liveness already exists as `/health`, so `/health/live` would be an alias.
- The remaining justified, not-yet-implemented operations are:

| Item | Operations |
|---|---|
| R-01 edge-role review | 2 |
| R-02 survey file download | 1 |
| R-04 architect request completion | 1 |

That gives about **146**. Excluded scope (cost, BOQ, 3D, payments) is not counted. **Reaching 180 would require duplicating existing operations; this is refused.**
