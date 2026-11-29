import pytest
from pydantic import ValidationError

from regulation_extraction.schemas import (
    CATEGORY_TO_RULE_TYPE,
    ApplicabilitySpec,
    CandidateRule,
    ConstraintSpec,
    Measurement,
    RuleSourceEvidence,
)


def _base_candidate(**overrides):
    data = {
        "schemaVersion": "1.0",
        "ruleId": "SYNTH-001",
        "category": "REG-02",
        "ruleType": "REAR_SETBACK",
        "description": "Synthetic test rear setback rule.",
        "constraint": {"operator": ">=", "value": 3.0, "unit": "m"},
        "originalMeasurement": {"value": 3.0, "unit": "metres"},
        "applicability": {"country": "LK", "jurisdictionId": "Synthetic North Council", "jurisdictionStatus": "DOCUMENT_SUPPORTED"},
        "exceptions": [],
        "source": {
            "documentId": "a" * 64,
            "documentName": "synthetic.pdf",
            "documentSha256": "a" * 64,
            "pdfPage": 1,
            "clause": "Clause 1",
            "startChar": 0,
            "endChar": 10,
            "originalText": "1234567890",
        },
        "extractionMethod": "DETERMINISTIC",
        "reviewStatus": "PENDING",
        "legalStatusVerified": False,
        "active": False,
        "synthetic": True,
    }
    data.update(overrides)
    return data


def test_all_18_categories_mapped_and_valid_candidate_accepted():
    assert len(CATEGORY_TO_RULE_TYPE) == 18
    rule = CandidateRule.model_validate(_base_candidate())
    assert rule.reviewStatus == "PENDING"
    assert rule.legalStatusVerified is False
    assert rule.active is False


def test_mismatched_category_and_rule_type_rejected():
    with pytest.raises(ValidationError):
        CandidateRule.model_validate(_base_candidate(category="REG-01", ruleType="REAR_SETBACK"))


def test_cannot_activate_or_verify_legal_status_in_candidate_schema():
    with pytest.raises(ValidationError):
        CandidateRule.model_validate(_base_candidate(legalStatusVerified=True))
    with pytest.raises(ValidationError):
        CandidateRule.model_validate(_base_candidate(active=True))
    with pytest.raises(ValidationError):
        CandidateRule.model_validate(_base_candidate(reviewStatus="HUMAN_REVIEWED"))


def test_inverted_offsets_and_dates_rejected():
    bad_src = _base_candidate()
    bad_src["source"]["startChar"] = 20
    bad_src["source"]["endChar"] = 10
    with pytest.raises(ValidationError):
        CandidateRule.model_validate(bad_src)

    with pytest.raises(ValidationError):
        CandidateRule.model_validate(_base_candidate(effectiveFrom="2026-05-01", effectiveTo="2026-01-01"))
