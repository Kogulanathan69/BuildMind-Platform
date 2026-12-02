# V3 Development Checkpoint

**Updated:** 2026-12-02 · **Phase:** A complete · B in progress (B1, B2 done)

## Repositories
| Repo | Branch | Head | Base checkpoint |
| --- | --- | --- | --- |
| backend | `feature/regulation-driven-architectural-v3` | see `git log -1` (after 4d950ff + docs commit) | `a192409` |
| frontend | `feature/regulation-driven-architectural-v3-ui` | `4b29f0c` (no V3 commits yet) | `4b29f0c` |

Remotes removed; nothing pushed. Commits authored `Kogulanathan <kogul0702@gmail.com>`, no co-author trailers.

## Completed
- Phase A: M00 audit, M33 benchmark, plan/dependency graph, blocker + module registers.
- B1: `app/regulations/v3/` approved rule model, 8B publication gate, applicability resolver. Removed invented 3.0 m height default.
- B2: `app/geometry/envelope_v3.py` regulation-driven envelope with evidence.

## Modified / added files (backend)
`docs/v3/*` · `python-services/app/regulations/v3/{__init__,rules,applicability}.py` ·
`python-services/app/geometry/envelope_v3.py` · `python-services/app/regulations/{applicability_evaluator,compliance_evaluator,constraint_resolver}.py` ·
`python-services/tests/v3/{__init__,fixtures,test_rules_and_applicability,test_envelope_v3}.py`

## Tests executed
python-services 1459 passed + 2 OCR root-guard (11/11 non-root) · rag 260 · Angular 927 + all gates (baseline). .NET not runnable.

## Remaining blockers
BL-01 .NET/NuGet · BL-02 live stack · BL-03 8B/G06 · BL-05 professional review (see `18-blocker-register.md`).

## Next exact task
B3: land V3 metadata in Python land contracts: `northBearingDeg`, `boundaryProvenance`
(USER_ESTIMATED / SURVEY_EXTRACTED / PROFESSIONALLY_VERIFIED) and edge roles in `GenerationInput`, with tests. Then C1 geometry contract
`bm-geometry/3.0` (python `app/geometry/contract_v3.py` + up-converter from 0.1-draft/V2 + Angular zod mirror), then C2 to wire
`compute_envelope` into `architecture.engine.fit_envelope`.
