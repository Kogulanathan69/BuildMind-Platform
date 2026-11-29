from regulation_extraction.duplicate_detector import detect_duplicates
from regulation_extraction.schemas import CandidateRule


def _rule(rule_id: str):
    return CandidateRule.model_validate({
        "ruleId": rule_id,
        "category": "REG-06",
        "ruleType": "MAX_BUILDING_HEIGHT",
        "description": "Synthetic height limit",
        "constraint": {"operator": "<=", "value": 15.0, "unit": "m"},
        "originalMeasurement": {"value": 15.0, "unit": "m"},
        "applicability": {"country": "LK", "jurisdictionId": "Synthetic North", "jurisdictionStatus": "DOCUMENT_SUPPORTED"},
        "source": {
            "documentId": "a" * 64,
            "documentName": "synthetic.pdf",
            "documentSha256": "a" * 64,
            "pdfPage": 1,
            "startChar": 0,
            "endChar": 10,
            "originalText": "1234567890",
        },
        "synthetic": True,
    })


def test_duplicate_detector_marks_repeated_rules():
    updated, count = detect_duplicates([_rule("DUP-001"), _rule("DUP-002")])
    assert count == 1
    assert updated[0].duplicateOf is None
    assert updated[1].duplicateOf == "DUP-001"
