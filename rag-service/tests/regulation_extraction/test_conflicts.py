from regulation_extraction.conflict_detector import flag_conflicts
from regulation_extraction.schemas import CandidateRule


def _cand(rule_id: str, value: float, conds=None, exceptions=None):
    return CandidateRule.model_validate({
        "ruleId": rule_id,
        "category": "REG-02",
        "ruleType": "REAR_SETBACK",
        "description": "Synthetic setback",
        "constraint": {"operator": ">=", "value": value, "unit": "m"},
        "originalMeasurement": {"value": value, "unit": "m"},
        "applicability": {
            "country": "LK",
            "jurisdictionId": "Synthetic North Council",
            "jurisdictionStatus": "DOCUMENT_SUPPORTED",
            "conditions": conds or [],
        },
        "exceptions": exceptions or [],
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


def test_conflict_detector_flags_overlapping_contradiction_without_auto_resolving():
    c1 = _cand("CONF-001", 3.0)
    c2 = _cand("CONF-002", 4.5)
    updated, conflicts = flag_conflicts([c1, c2])
    assert len(conflicts) == 1
    assert conflicts[0].conflictType == "VALUE_MISMATCH"
    assert conflicts[0].resolutionStatus == "UNRESOLVED_CONFLICT"
    assert conflicts[0].conflictId in updated[0].conflictIds
    assert conflicts[0].conflictId in updated[1].conflictIds


def test_non_overlapping_conditions_do_not_conflict():
    low = _cand("C-LOW", 2.5, conds=[{"field": "floors", "comparator": "<=", "value": 2, "unit": "count"}])
    high = _cand("C-HIGH", 4.0, conds=[{"field": "floors", "comparator": ">", "value": 2, "unit": "count"}])
    updated, conflicts = flag_conflicts([low, high])
    assert conflicts == []
    assert updated[0].conflictIds == []
