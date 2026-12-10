"""Regulation RAG integration infrastructure and the regulation assistant (WP03).

STEP 8B / G06 is ON HOLD: no real Sri Lankan regulation is ingested, published or activated here. This module is
the plumbing a future activation needs, exercised with synthetic documents and synthetic rules only.

The one rule that shapes everything below: **retrieval is never the authority for a number.** Approved,
structured rules and deterministic geometry measurements decide whether something passes; retrieved text can
only show a customer where a rule comes from. ``answer`` therefore never produces prose, never merges a
retrieved figure into a limit, and labels every item it returns with what kind of thing it is:

  APPROVED_RULE        a reviewed, published structured rule (authoritative for its limit)
  SYNTHETIC_RULE       a test rule; not a regulation, never authoritative for a real decision
  RETRIEVED_EVIDENCE   a passage from a source document, with its page (supporting, never deciding)
  UNREVIEWED_CANDIDATE an extracted rule candidate nobody has reviewed (informational only)
  DESIGN_ASSUMPTION    a concept-design default the engine used because no rule established the value
  MISSING_EVIDENCE     a question the corpus cannot answer: said plainly, never filled in
"""
from __future__ import annotations

import hashlib
from typing import Protocol, runtime_checkable

KINDS = ("APPROVED_RULE", "SYNTHETIC_RULE", "RETRIEVED_EVIDENCE", "UNREVIEWED_CANDIDATE",
         "DESIGN_ASSUMPTION", "MISSING_EVIDENCE")
ASSISTANT_SCHEMA = "bm-regulation-assistant/1"


@runtime_checkable
class EmbeddingProvider(Protocol):
    """Turns text into a vector. Swappable; nothing in the system assumes a particular model or dimension."""

    name: str
    dimensions: int

    def embed(self, texts: list[str]) -> list[list[float]]: ...


@runtime_checkable
class RetrievalProvider(Protocol):
    """Finds passages. Lexical today, vector or hybrid later, without changing a caller."""

    name: str

    def search(self, query: str, *, k: int, jurisdiction: str | None,
               document_ids: tuple[str, ...] | None, document_versions: tuple[str, ...] | None) -> dict: ...


class DeterministicEmbedding:
    """A hash embedding: stable, offline, free, and explicitly not a language model.

    It exists so the retrieval seam can be exercised end to end before a real embedding provider is authorised.
    It is not a semantic model and must never be presented as one.
    """

    name = "deterministic-hash"
    semantic = False

    def __init__(self, dimensions: int = 64) -> None:
        self.dimensions = dimensions

    def embed(self, texts: list[str]) -> list[list[float]]:
        out = []
        for text in texts:
            vector = [0.0] * self.dimensions
            for token in text.lower().split():
                digest = hashlib.sha256(token.encode()).digest()
                vector[digest[0] % self.dimensions] += 1.0
            norm = sum(v * v for v in vector) ** 0.5 or 1.0
            out.append([round(v / norm, 6) for v in vector])
        return out


class CorpusRetrieval:
    """Page-aware retrieval over a list of synthetic documents, with document and version filtering.

    Chunking is page-level, so every passage can cite its page. Ranking is term overlap — a relevance order,
    never a legal confidence — and the score is reported as such.
    """

    name = "corpus-lexical"

    def __init__(self, documents: list[dict]) -> None:
        self.documents = documents

    def search(self, query: str, *, k: int = 5, jurisdiction: str | None = None,
               document_ids: tuple[str, ...] | None = None,
               document_versions: tuple[str, ...] | None = None) -> dict:
        terms = {t for t in query.lower().split() if len(t) > 2}
        hits, considered, filtered = [], 0, 0
        for doc in self.documents:
            if document_ids and doc["documentId"] not in document_ids:
                filtered += 1
                continue
            if jurisdiction and doc.get("jurisdictionId") not in (None, jurisdiction):
                filtered += 1
                continue
            if document_versions and str(doc.get("documentVersion")) not in document_versions:
                filtered += 1
                continue
            for page in doc.get("pages", []):
                considered += 1
                words = page["text"].lower().split()
                overlap = sum(1 for t in terms if t in words)
                if not overlap:
                    continue
                hits.append({
                    "documentId": doc["documentId"],
                    "documentTitle": doc.get("title", ""),
                    "documentVersion": doc.get("documentVersion"),
                    "jurisdictionId": doc.get("jurisdictionId"),
                    "synthetic": bool(doc.get("synthetic")),
                    "page": page["page"],
                    "excerpt": page["text"][:400],
                    "relevance": round(overlap / max(len(terms), 1), 4),
                })
        hits.sort(key=lambda h: (-h["relevance"], h["documentId"], h["page"]))
        return {
            "passages": hits[:k],
            "diagnostics": {
                "provider": self.name,
                "queryTerms": sorted(terms),
                "pagesConsidered": considered,
                "documentsFilteredOut": filtered,
                "returned": min(len(hits), k),
                "matched": len(hits),
                "relevanceIsNotLegalConfidence": True,
            },
        }


def build_context(*, project_id: str, land_revision_id: str, jurisdiction_id: str | None,
                  plan_revision: int | None, geometry_hash: str | None, approved_rules=(),
                  rule_checks=(), documents=(), candidates=(), assumptions=()) -> dict:
    """Bind the assistant to exactly what this customer's plan was generated against."""
    return {
        "schemaVersion": ASSISTANT_SCHEMA,
        "projectId": project_id,
        "landRevisionId": land_revision_id,
        "jurisdictionId": jurisdiction_id,
        "planRevision": plan_revision,
        "geometryIntegrityHash": geometry_hash,
        "approvedRules": list(approved_rules),
        "ruleChecks": list(rule_checks),
        "documents": [{"documentId": d["documentId"], "title": d.get("title", ""),
                       "documentVersion": d.get("documentVersion"), "synthetic": bool(d.get("synthetic"))}
                      for d in documents],
        "unreviewedCandidates": list(candidates),
        "designAssumptions": list(assumptions),
    }


def _rule_items(context: dict, query: str) -> list[dict]:
    terms = {t for t in query.lower().split() if len(t) > 2}
    items = []
    for rule in context.get("approvedRules", []):
        category = str(rule.get("category", ""))
        words = category.lower().replace("_", " ").split()
        if terms and not (terms & set(words)):
            continue
        synthetic = bool(rule.get("synthetic"))
        check = next((c for c in context.get("ruleChecks", []) if c.get("category") == category), None)
        items.append({
            "kind": "SYNTHETIC_RULE" if synthetic else "APPROVED_RULE",
            "authoritative": not synthetic,
            "category": category,
            "ruleId": rule.get("ruleId"),
            "ruleVersion": rule.get("version"),
            "operator": rule.get("operator"),
            "value": rule.get("value"),
            "unit": rule.get("unit"),
            "source": rule.get("source"),
            "outcomeForThisPlan": check.get("outcome") if check else None,
            "measuredForThisPlan": check.get("measured") if check else None,
        })
    return items


def answer(question: str, context: dict, retrieval: RetrievalProvider, *, k: int = 5) -> dict:
    """Assemble a classified evidence pack for one question. No prose, no generated numbers.

    Structured rules come first because they are what decides; passages follow as the place a customer can read
    the rule for themselves. When nothing answers the question, that is reported as MISSING_EVIDENCE rather than
    filled in from the closest-looking text.
    """
    rules = _rule_items(context, question)
    found = retrieval.search(
        question, k=k, jurisdiction=context.get("jurisdictionId"),
        document_ids=tuple(d["documentId"] for d in context.get("documents", [])) or None,
        document_versions=None,
    )
    passages = [{**p, "kind": "RETRIEVED_EVIDENCE", "authoritative": False} for p in found["passages"]]
    candidates = [{**c, "kind": "UNREVIEWED_CANDIDATE", "authoritative": False}
                  for c in context.get("unreviewedCandidates", [])]
    assumptions = [{"kind": "DESIGN_ASSUMPTION", "authoritative": False, "code": a}
                   for a in context.get("designAssumptions", [])]
    items = rules + passages + candidates + assumptions
    if not items:
        items = [{"kind": "MISSING_EVIDENCE", "authoritative": False,
                  "message": "No approved rule and no source passage answers this question for this jurisdiction."}]
    return {
        "schemaVersion": ASSISTANT_SCHEMA,
        "question": question[:500],
        "planRevision": context.get("planRevision"),
        "geometryIntegrityHash": context.get("geometryIntegrityHash"),
        "items": items,
        "counts": {kind: sum(1 for i in items if i["kind"] == kind) for kind in KINDS},
        "diagnostics": found["diagnostics"],
        # Invariants a caller may rely on, and that the tests assert.
        "answerGenerated": False,
        "legalStatusVerified": False,
        "authorityIsStructuredRules": True,
        "syntheticEvidence": any(i.get("kind") == "SYNTHETIC_RULE" for i in items)
        or any(p.get("synthetic") for p in passages),
    }


def enforce_deterministic_authority(pack: dict, rule_checks) -> dict:
    """Last guard before an answer leaves: retrieved text may not contradict a rule check.

    Any passage that states a number for a category the deterministic validator already measured is kept as
    reading material but marked, so no interface can present it as the limit or the outcome.
    """
    measured = {c.get("category") for c in rule_checks}
    for item in pack["items"]:
        if item["kind"] == "RETRIEVED_EVIDENCE" and measured:
            item["mayNotOverrideOutcome"] = True
            item["decidedBy"] = "DETERMINISTIC_RULE_CHECK"
    pack["outcomesComeFrom"] = "RULE_CHECKS"
    return pack
