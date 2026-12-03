"""WP03: RAG infrastructure and the regulation assistant. Synthetic documents and synthetic rules only.

STEP 8B / G06 stays ON HOLD: nothing here ingests, publishes or activates a real regulation.
"""
import json

import pytest

from app.regulations.v3.assistant import (
    ASSISTANT_SCHEMA,
    CorpusRetrieval,
    DeterministicEmbedding,
    EmbeddingProvider,
    RetrievalProvider,
    answer,
    build_context,
    enforce_deterministic_authority,
)
from tests.v3.fixtures import JURISDICTION, rule

DOCS = [
    {
        "documentId": "a" * 64, "title": "Synthetic Planning Regulation", "documentVersion": "2026.1",
        "jurisdictionId": JURISDICTION, "synthetic": True,
        "pages": [
            {"page": 1, "text": "This synthetic document is a test fixture. It is not a regulation."},
            {"page": 7, "text": "Front setback for a synthetic residential plot shall be three metres."},
        ],
    },
    {
        "documentId": "b" * 64, "title": "Synthetic Coverage Circular", "documentVersion": "2025.4",
        "jurisdictionId": "OTHER-AUTHORITY", "synthetic": True,
        "pages": [{"page": 2, "text": "Plot coverage in this synthetic circular is limited to sixty five percent."}],
    },
]


def context(**over):
    base = dict(
        project_id="11111111-1111-4111-8111-111111111111",
        land_revision_id="22222222-2222-4222-8222-222222222222",
        jurisdiction_id=JURISDICTION,
        plan_revision=2,
        geometry_hash="sha256:" + "c" * 64,
        approved_rules=[json.loads(rule("SETBACK_FRONT", 3.0).model_dump_json())],
        rule_checks=[{"category": "SETBACK_FRONT", "outcome": "PASS", "measured": 3.4}],
        documents=DOCS,
    )
    base.update(over)
    return build_context(**base)


def test_the_providers_are_interfaces_so_retrieval_and_embedding_can_be_replaced():
    assert isinstance(CorpusRetrieval(DOCS), RetrievalProvider)
    assert isinstance(DeterministicEmbedding(), EmbeddingProvider)
    embedding = DeterministicEmbedding(dimensions=32)
    vectors = embedding.embed(["front setback", "front setback"])
    assert vectors[0] == vectors[1] and len(vectors[0]) == 32
    assert embedding.semantic is False, "the hash embedding is never presented as a semantic model"


def test_retrieval_is_page_aware_jurisdiction_aware_and_version_filterable():
    found = CorpusRetrieval(DOCS).search("setback metres", k=5, jurisdiction=JURISDICTION,
                                         document_ids=None, document_versions=None)
    assert [p["page"] for p in found["passages"]] == [7]
    assert found["passages"][0]["documentId"] == "a" * 64
    other = CorpusRetrieval(DOCS).search("coverage", k=5, jurisdiction=JURISDICTION,
                                         document_ids=None, document_versions=None)
    assert other["passages"] == [], "a document of another jurisdiction is not quietly used"
    versioned = CorpusRetrieval(DOCS).search("setback", k=5, jurisdiction=None, document_ids=None,
                                             document_versions=("2025.4",))
    assert versioned["passages"] == [] and versioned["diagnostics"]["documentsFilteredOut"] == 1


def test_diagnostics_explain_a_retrieval_without_claiming_legal_confidence():
    found = CorpusRetrieval(DOCS).search("setback", k=2, jurisdiction=None, document_ids=None,
                                         document_versions=None)
    d = found["diagnostics"]
    assert d["provider"] == "corpus-lexical" and d["pagesConsidered"] == 3 and d["returned"] == 1
    assert d["relevanceIsNotLegalConfidence"] is True


def test_the_assistant_classifies_every_item_and_never_generates_an_answer():
    pack = answer("What is the front setback?", context(), CorpusRetrieval(DOCS))
    assert pack["schemaVersion"] == ASSISTANT_SCHEMA
    kinds = [i["kind"] for i in pack["items"]]
    assert "SYNTHETIC_RULE" in kinds and "RETRIEVED_EVIDENCE" in kinds
    assert pack["answerGenerated"] is False and pack["legalStatusVerified"] is False
    assert pack["authorityIsStructuredRules"] is True and pack["syntheticEvidence"] is True
    assert all(not i["authoritative"] for i in pack["items"]), "a synthetic rule is never authoritative"
    assert pack["planRevision"] == 2 and pack["geometryIntegrityHash"].startswith("sha256:")


def test_an_approved_real_rule_is_the_authoritative_item():
    real = json.loads(rule("SETBACK_FRONT", 3.0, rule_id="REAL-SETBACK", synthetic=False).model_dump_json())
    pack = answer("front setback", context(approved_rules=[real]), CorpusRetrieval(DOCS))
    authoritative = [i for i in pack["items"] if i["authoritative"]]
    assert [i["kind"] for i in authoritative] == ["APPROVED_RULE"]
    assert authoritative[0]["outcomeForThisPlan"] == "PASS" and authoritative[0]["measuredForThisPlan"] == 3.4


def test_unreviewed_candidates_and_design_assumptions_are_kept_apart_from_rules():
    pack = answer("setback", context(candidates=[{"ruleKey": "SETBACK_FRONT", "threshold": 2.0}],
                                     assumptions=["FLOOR_HEIGHT_CONCEPT_DEFAULT"]), CorpusRetrieval(DOCS))
    assert pack["counts"]["UNREVIEWED_CANDIDATE"] == 1 and pack["counts"]["DESIGN_ASSUMPTION"] == 1
    assert all(not i["authoritative"] for i in pack["items"] if i["kind"] != "APPROVED_RULE")


def test_missing_evidence_is_said_plainly_and_never_filled_in():
    pack = answer("what is the minimum lift lobby width", context(approved_rules=[], documents=[]),
                  CorpusRetrieval([]))
    assert [i["kind"] for i in pack["items"]] == ["MISSING_EVIDENCE"]
    assert "No approved rule" in pack["items"][0]["message"]
    assert pack["counts"]["RETRIEVED_EVIDENCE"] == 0


def test_retrieved_text_can_never_override_a_deterministic_outcome():
    checks = [{"category": "SETBACK_FRONT", "outcome": "REVIEW_REQUIRED", "measured": 2.9}]
    pack = enforce_deterministic_authority(
        answer("front setback three metres", context(rule_checks=checks), CorpusRetrieval(DOCS)), checks)
    passages = [i for i in pack["items"] if i["kind"] == "RETRIEVED_EVIDENCE"]
    assert passages and all(p["mayNotOverrideOutcome"] and p["decidedBy"] == "DETERMINISTIC_RULE_CHECK"
                            for p in passages)
    assert pack["outcomesComeFrom"] == "RULE_CHECKS"
    assert all("outcome" not in p for p in passages), "a passage never carries an outcome of its own"


def test_assistant_route_is_authenticated_and_keeps_the_invariants():
    from fastapi.testclient import TestClient

    from app.internal.auth import AUTH_HEADER, InternalAuth
    from app.main import create_app
    from tests.v3.test_generation_v3 import TOKEN

    client = TestClient(create_app(InternalAuth.from_tokens([TOKEN])), raise_server_exceptions=False)
    body = {"question": "front setback", "projectId": "p", "landRevisionId": "l",
            "jurisdictionId": JURISDICTION, "documents": DOCS, "planRevision": 2,
            "ruleChecks": [{"category": "SETBACK_FRONT", "outcome": "REVIEW_REQUIRED", "measured": 2.9}]}
    assert client.post("/internal/v3/regulations/assistant", json=body).status_code == 401
    res = client.post("/internal/v3/regulations/assistant", json=body, headers={AUTH_HEADER: TOKEN})
    assert res.status_code == 200
    pack = res.json()
    assert pack["answerGenerated"] is False and pack["outcomesComeFrom"] == "RULE_CHECKS"
    assert all(i.get("mayNotOverrideOutcome") for i in pack["items"] if i["kind"] == "RETRIEVED_EVIDENCE")
    assert client.post("/internal/v3/regulations/assistant", json={"question": "x"},
                       headers={AUTH_HEADER: TOKEN}).status_code == 422
