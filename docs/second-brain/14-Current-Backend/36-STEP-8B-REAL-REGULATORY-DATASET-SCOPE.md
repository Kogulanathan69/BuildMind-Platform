# STEP 8B: Real regulatory dataset (G06) — scope DRAFT

> **Status: DRAFT for lead (M4 + M7) approval. Nothing here is approved, and nothing here is a legal opinion.**
> Prepared 2026-11-30 against `develop` @ `7a55863`. Closes the "scope not defined in the repository" gap recorded for STEP 8B in `docs/captain-development/KNOWN-BLOCKERS.md`.

## 1. Why this step exists

The engineering path for regulations is complete and fails closed, but it only runs on synthetic data:

| Piece | State on `develop` |
|---|---|
| Corpus retrieval (`rag-service`, BM25, citations) | Works with 3 approved documents held outside the repo (`BUILDMIND_RAG_CORPUS_ROOT`) |
| Extraction pipeline (`rag-service/regulation_extraction`) | Implemented; produces `UNREVIEWED` constraints-0 rows with page and character citations |
| Admin review lifecycle (`/api/v1/admin/regulations/...`) | Implemented: extractions, review package, verify / reject / publish-proposal |
| Constraint table (`BUILDMIND_RAG_CONSTRAINTS`) | **Synthetic only** (`synthetic: true`); plans are labelled `SYNTHETIC_FIXTURE` |
| Reviewer registry (`BUILDMIND_RAG_REVIEWERS`) | **Synthetic only** (`synthetic:` reviewer namespace) |
| Legal currency of sources (G06) | **Unverified** |

STEP 8B = turn the three existing sources into a **real, human-reviewed, citation-backed constraint table and reviewer registry**, so generation and validation stop using synthetic setbacks for the supported jurisdictions.

**No new bulk data collection is needed.** New documents are only required where a source in §3 turns out to be superseded, or where the lead decides to support more jurisdictions (§8).

## 2. In scope / out of scope

**In scope**
- Currency check and licence note for the 3 existing sources.
- Real constraint values for the supported kinds (§4) for the jurisdictions those sources cover.
- A real reviewer registry with pseudonymous reviewer IDs.
- Sealed, SHA-pinned table and registry deployed through configuration, outside Git.
- Acceptance tests run locally against the real corpus (`rag-service/tests_local`).

**Out of scope**
- Parcel-level legal applicability (the system never decides this; unchanged).
- Any claim of legal compliance or approval by an authority (`legal_status_verified` stays `false`).
- New constraint kinds or contract changes (constraints-0 stays as is).
- Embeddings or semantic retrieval.
- Committing PDFs, extracted text, indexes, constraint values tied to real documents, or reviewer identities to this public repository.

## 3. Sources

| # | Source (current approved corpus) | Covers | 8B action |
|---|---|---|---|
| S1 | UDA Gazette Extraordinary 2235/54 (planning and building regulations) | National baseline | Check for later amending gazettes; record result |
| S2 | Colombo development plan | Colombo planning area | Check for a newer plan version or amendments; record result |
| S3 | Maharagama development plan | Maharagama planning area | Same; also resolve the naming ambiguity that makes its passages `AMBIGUOUS_EVIDENCE` (decide the exact jurisdiction label) |

For each source, record in the evidence register: official download location, publication/gazette date, SHA-256 of the PDF used, date checked for amendments, who checked, and the result ("current as of <date>" or "superseded by <reference>").

If a source is superseded: download the newer official PDF, rebuild the STEP 4 manifest and index with the existing PDF-Processor tooling, and record the new SHA-256. The old PDF stays out of the active manifest.

**Precedence (needs lead decision, listed in doc 29 §9):** where a council development plan and the national gazette both give a value for the same kind, which one wins? Proposed default: the stricter value applies, and both citations are kept.

## 4. Constraint kinds to fill

Kinds and units are fixed by `rag-service/app/constraints.py` (constraints-0):

| Kind | Comparator | Unit | Needed for MVP feasibility? |
|---|---|---|---|
| `FRONT_SETBACK_MIN` | `>=` | m | Yes |
| `REAR_SPACE_MIN` | `>=` | m | Yes |
| `SIDE_SPACE_MIN` | `>=` | m | Yes |
| `PLOT_COVERAGE_MAX` | `<=` | percent | Yes |
| `FLOOR_AREA_RATIO_MAX` | `<=` | ratio | Yes |
| `BUILDING_HEIGHT_MAX` | `<=` | m | Yes (up to 3 floors supported) |
| `PARKING_SPACES_MIN` | `>=` | count | Optional for MVP |

Values that depend on conditions (road width, plot size, zone, floor count) are entered as separate rows with `conditions`, not merged into one value. A kind with no clear source passage for a jurisdiction is **left out**: missing evidence keeps the result non-feasible rather than guessed.

## 5. Procedure

1. **Currency and licence (§3, §6).** Lead or M7 completes the source table and the licence note.
2. **Extract.** Start an extraction per document: `POST /api/v1/admin/regulations/extractions`. Fix and retry failed jobs with `.../extractions/{jobId}/retry`.
3. **Export the review package.** `GET /api/v1/admin/regulations/extractions/{jobId}/review-package`. Compatible candidates become `UNREVIEWED` constraints-0 rows; duplicates, conflicts and rows without page/character citations are excluded automatically.
4. **Human review, row by row.** For each candidate the reviewer opens the cited page and checks: the excerpt matches the PDF; kind, comparator, value and unit are correct; conditions are complete; jurisdiction label is exact. Then `.../rule-candidates/{id}/verify` or `.../reject` with a reason.
5. **Fill gaps by hand.** Where §4 needs a value the extractor missed, the reviewer adds the row manually with the same citation fields; it goes through the same verify step.
6. **Second check.** A second reviewer re-checks every `HUMAN_REVIEWED` row, or at minimum every setback, coverage and FAR row. Disagreements are resolved before publication.
7. **Publish proposal.** `.../rule-candidates/{id}/publish-proposal`. Assemble the sealed table (`synthetic: false`), compute its SHA-256, and store it outside Git.
8. **Reviewer registry.** Create the real registry (§7), seal it, store it outside Git.
9. **Deploy by configuration.** Set `BUILDMIND_RAG_CONSTRAINTS`, `BUILDMIND_RAG_CONSTRAINTS_SHA`, `BUILDMIND_RAG_CONSTRAINTS_VERSION`, `BUILDMIND_RAG_REVIEWERS`, `BUILDMIND_RAG_REVIEWERS_SHA`, and make sure `BUILDMIND_RAG_ALLOW_SYNTHETIC_CONSTRAINTS` is **not** enabled outside Development. The service refuses to start if any citation fails to reconstruct from the loaded corpus.
10. **Accept (§9).**

## 6. Licence note (to complete)

| Source | Publisher | Terms found | Use allowed for BuildMind? | Checked by / date |
|---|---|---|---|---|
| S1 | | | | |
| S2 | | | | |
| S3 | | | | |

Record the result under G06 in `15-OPEN-DECISIONS.md`. If terms are unclear, record "public government document; used for retrieval and citation only, not redistributed" and get lead acceptance. This is a factual record, not legal advice.

## 7. Reviewers

- **Who may review:** a qualified person, for example a chartered architect, a town planner, or a planning officer, named by the lead. A student team member alone is not enough for production use; for an academic demo the lead may accept a supervisor review and must record that limitation.
- **Registry entry per reviewer:** pseudonymous `reviewer_id` (never a name or contact detail in the table), `role`, `status: ACTIVE`, `authorized_from` / `authorized_until`, the exact `jurisdictions` labels and `kinds` they may sign.
- **Identity mapping** (pseudonymous ID ↔ real person) is kept privately by the lead, outside Git.
- **Revocation:** revoking a reviewer invalidates all of their sign-offs (conservative rule already proposed in doc 29 §11).

## 8. Expanding coverage (optional, later)

Only if the lead wants more areas: add one development plan per new planning area (official PDF), repeat §3–§9 for it. Locations outside the approved jurisdictions keep returning `INSUFFICIENT_JURISDICTION_EVIDENCE`.

## 9. Acceptance criteria

- [ ] Source table §3 complete; each source marked current or replaced, with SHA-256.
- [ ] Licence note §6 complete and accepted by the lead.
- [ ] Every row in the real table is `HUMAN_REVIEWED` by an authorized reviewer and second-checked; no `synthetic:` reviewer IDs or references.
- [ ] Table and registry are sealed, SHA-pinned, and stored outside Git; no real values or identities committed.
- [ ] `rag-service` starts with the real table and registry; all citations reconstruct.
- [ ] `python -B -m pytest -p no:cacheprovider tests_local` passes against the real corpus.
- [ ] A generated plan for a Colombo and a Maharagama sample parcel shows real constraint evidence (not `SYNTHETIC_FIXTURE`), with citations, and the existing CI stays green.
- [ ] Lead records STEP 8B and G06 as resolved in `15-OPEN-DECISIONS.md` and updates `KNOWN-BLOCKERS.md`.

## 10. Decisions the lead must take before starting

1. Reviewer(s) to authorize, and whether a supervisor review is acceptable for the academic release.
2. Gazette vs council precedence (§3).
3. Exact jurisdiction label for Maharagama.
4. Whether `PARKING_SPACES_MIN` is part of the MVP.
5. Where the sealed table, registry and identity mapping are stored, and who can change them.
