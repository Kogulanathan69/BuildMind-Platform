# 12 — API Integration (V3 additions)

## Python internal routes (all require the internal token; `/health` is the only open route)
| Route | Request schema | Response | Status |
| --- | --- | --- | --- |
| `POST /internal/v1/generation/run` | `captain-generation-run/1`, `/2` (unchanged), **`/3`** (V3: input + site + regulation + design) | `m6` GenerationResult (unchanged contract) | `/3` verified (python) |
| `POST /internal/v3/envelope/evaluate` | `captain-envelope-evaluate/3` | `captain-envelope-result/3`: status, envelope parts, capacities, per-constraint evidence, diagnostics, site provenance | verified |
| `POST /internal/v3/geometry/upgrade` | `captain-geometry-upgrade/3` | `bm-geometry/3.0` document | verified |

`regulation.realRuleActivationAuthorised` accepts only `false` (422 otherwise): the STEP 8B / G06 hold is enforced at the contract.

## .NET (unverified, BL-01)
`IPlanningComputeClient.RunGenerationV3Async(input, SiteContextV3Dto, RegulationContextV3Dto, DesignInputsV3Dto)` in
`PlanningComputeClient` (shares the v2 input projection). The default interface implementation throws `NotSupportedException`, so existing fakes compile.
Orchestration (`PlanningServices` generation job) still calls the v2 path. Switching requires BL-12 (rule store).
Public customer endpoints for envelope evaluation and V3 geometry are not added yet.
