# G19: Retrospective review of unreviewed merges — plan DRAFT

> **Status: DRAFT for lead approval.** Prepared 2026-11-30 from the GitHub REST API (read-only). No approval or waiver is assumed by this document.

## 1. Finding

| Fact | Value |
|---|---|
| Pull requests merged into `develop`, 2026-11-16 → 2026-11-30 | **124** |
| Of those with at least one `APPROVED` review | **0** |
| Ruleset `BuildMind-Develop-Protection` | Active. Requires 1 approving review, code-owner review, approval of the last push, resolved threads; squash only |
| Why merges still went through | Bypass actor: repository role **Admin** (`actor_id 5`), `bypass_mode: pull_request` |

Merged PRs by author:

| Author | Slot | Merged PRs |
|---|---|---|
| Kogulanathan69 | M4 + M7 (lead) | 75 |
| rthirushanthi | M3 | 20 |
| tharmithan1818 | M5 | 19 |
| ShankavyJanarthan | M2 | 4 |
| kagee12-sk | M1 | 3 |
| Nirupan27 | M6 | 3 |

Reviewing 124 historical PRs one by one is not practical, and many were later superseded. This plan reviews **the code as it is now on `develop`**, module by module, by someone other than its author.

## 2. Options for the lead

| Option | What it means | Strength as evidence |
|---|---|---|
| **A. Retrospective module review (recommended)** | Each module on `develop` is reviewed by a different member, findings recorded, fixes raised as normal PRs | Strong: independent eyes on the shipped code |
| B. Formal waiver | Lead records that, for the academic timeline, CI was the quality gate instead of human review | Weak: a reviewer or examiner may treat it as a gap |
| C. A + B together | Waiver for the history, module review for the current state | Strongest and most honest |

Proposed: **C**.

## 3. Review assignment (proposed; nobody reviews their own code)

| Module on `develop` | Main paths | Author | Proposed reviewer |
|---|---|---|---|
| M1 auth, sessions, profile, projects | `src/**/Features/Auth`, `Security/`, `Routing/Authentication*`, `Routing/Session*` | M1 | M5 |
| M2 survey, land, CRS | `src/**/Features/Survey`, `Features/Land`, `python-services/app/survey`, `app/geometry/land` | M2 | M6 |
| M3 plan editor, revisions, candidates | `src/**/Features/PlanEditor`, `Endpoints/PlanEditor`, `python-services/app/plan_editor` | M3 | M2 |
| M4 persistence, migrations, API conventions, CI | `src/BuildMind.Infrastructure/Persistence`, `.github/workflows`, `Composition/` | Lead | M1 |
| M5 requirements, reports, deliverables, entitlements | `src/**/Features/Requirements`, `Features/Reports`, `Endpoints/Planning/Deliverables*`, `Entitlement*` | M5 | M3 |
| M6 generation, validation, comparison | `python-services/app/plans`, `app/validation`, `app/internal/generation.py` | M6 | M4/M7 lead |
| M7 RAG, regulation extraction, admin review | `rag-service/`, `Endpoints/Regulations` | Lead | M6 |

The lead authored 61 % of the merged PRs, so the M4 and M7 areas need reviewers other than the lead.

## 4. What each reviewer checks (about 2–3 hours per module)

- [ ] Owner-scoped access: no endpoint returns another user's project, plan, report or survey.
- [ ] Input validation and error mapping follow the approved conventions (Problem Details, stable codes, no input echo).
- [ ] No secrets, tokens, personal data or real regulatory values committed.
- [ ] Database writes are atomic and version-checked where the docs require it.
- [ ] Tests exist for the main success and failure paths, and they test real behaviour rather than only mocks.
- [ ] No dead or unregistered code left by mistake (example: `FinalPlanConfirmationEndpointModule.cs`, `AiEditProposalEndpointModule.cs`).
- [ ] Docs for the module match the code.

## 5. How to record it

1. Reviewer opens one GitHub issue per module: title `G19 review: <module>`, with the checklist above and findings.
2. Each finding becomes its own small PR, reviewed and approved normally.
3. Reviewer closes the issue with "Reviewed at commit `<sha>`, findings: N, fixed: N, accepted risks: <list>".
4. Lead adds one line per module to §6 and moves G19 to resolved in `15-OPEN-DECISIONS.md`.

## 6. Review log (to fill)

| Module | Reviewer | Commit reviewed | Issue | Findings | Status |
|---|---|---|---|---|---|
| M1 | | | | | |
| M2 | | | | | |
| M3 | | | | | |
| M4 | | | | | |
| M5 | | | | | |
| M6 | | | | | |
| M7 | | | | | |

## 7. Prevent recurrence (lead action in GitHub settings)

- Remove the Admin bypass from `BuildMind-Develop-Protection`, or change it so bypass is only possible in an emergency and is recorded.
- Keep "require approval of the last push" so a PR cannot be changed after approval.
- Make sure `CODEOWNERS` lists the right owner per path so the code-owner rule assigns the reviewers from §3.
