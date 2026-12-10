# 04 — Structured Rule Schema (`bm-rule/3.0`)

Code: `python-services/app/regulations/v3/rules.py` · tests: `python-services/tests/v3/test_rules_and_applicability.py`.

## Lifecycle
Official PDF → text/OCR (`rag-service/regulation_extraction`) → `CandidateRule` (schema 1.0, always `active=False`) →
human review → **`ApprovedRule` version** → publication → `authoritative_rules()` → calculations.
AI extraction can only produce `CandidateRule`. An `ApprovedRule` requires a `ReviewRecord` with `status="APPROVED"`, a reviewer id,
a date and an evidence note, so an unreviewed rule cannot be constructed.

## Fields
| Field | Meaning |
| --- | --- |
| `ruleId`, `version` | Identity. Only the highest *published* version of a `ruleId` is used. Earlier versions are reported `SUPERSEDED_VERSION` |
| `category` | One of 13 categories (setbacks front/rear/side, road reservation, coverage, FAR, height, floor count, min plot, min room area/width, min stair width, min parking) |
| `operator`, `value`, `unit` | Category-fixed operator and unit (`CATEGORY_OPERATORS`, `CATEGORY_UNITS`). Wrong unit or operator is a validation error. There is no silent conversion |
| `applicability` | Jurisdiction ids (required), optional zones, building uses/types, road classes, room types, floor range, plot-area range |
| `exceptions` | Free-text exceptions. Any exception sets `requiresProfessionalReview` on resolution |
| `source` | Document id + version, issuing authority, PDF page, clause, original text |
| `effectiveFrom/To` | Half-open validity interval |
| `publication` | `PUBLISHED` / `UNPUBLISHED`; only published rules pass the gate |
| `synthetic` | `True` for test fixtures. **Non-synthetic rules are refused** unless `real_rule_activation_authorised=True` (STEP 8B / G06 hold; default is the hold) |

## Applicability resolution (`applicability.py`)
Per category: `APPLICABLE` (exactly one value) · `UNRESOLVED` (jurisdiction or another needed fact unknown; facts listed) ·
`CONFLICT` (applicable rules disagree; all listed) · `INSUFFICIENT_EVIDENCE` (no matching rule; never read as "unrestricted") ·
`NOT_APPLICABLE` (only from an explicit project fact passed by the caller). Room-scoped categories resolve per room type.

## Legacy contract
`ApplicableRegulatoryConstraints` (flat numbers, M6) is kept for compatibility. V3 consumers use resolutions so every threshold
cites `ruleId`/`version`/page. The legacy height check no longer assumes 3.0 m per storey (it is skipped and reported as review-required).

## Persistence (M24, pending)
Tables needed: `regulatory_documents`, `rule_versions` (JSON payload + hash), `rule_reviews`, `rule_publications` (audit). The schema here
is the payload contract. .NET entity + migration are a Phase F/M24 item and unverifiable in the cloud (BL-01).
