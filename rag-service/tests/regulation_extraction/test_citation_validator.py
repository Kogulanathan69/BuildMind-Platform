from regulation_extraction.citation_validator import validate_source_citation
from regulation_extraction.document_loader import load_synthetic_document
from regulation_extraction.schemas import CandidateRule


def _candidate(doc_id: str, page_text: str, start: int, end: int, excerpt: str, pdf_page: int = 1):
    return CandidateRule.model_validate({
        "ruleId": "CIT-001",
        "category": "REG-02",
        "ruleType": "REAR_SETBACK",
        "description": "Synthetic setback",
        "constraint": {"operator": ">=", "value": 3.0, "unit": "m"},
        "originalMeasurement": {"value": 3.0, "unit": "m"},
        "applicability": {"country": "LK", "jurisdictionId": "Synthetic Area", "jurisdictionStatus": "DOCUMENT_SUPPORTED"},
        "source": {
            "documentId": doc_id,
            "documentName": "synthetic.pdf",
            "documentSha256": doc_id,
            "pdfPage": pdf_page,
            "startChar": start,
            "endChar": end,
            "originalText": excerpt,
        },
        "synthetic": True,
    })


def test_citation_validator_accepts_exact_and_rejects_mismatched_page_or_quote():
    page_text = "1. Minimum rear space of 3 m shall be kept clear."
    doc = load_synthetic_document(document_id="a" * 64, document_name="synthetic.pdf", pages=[page_text])

    good = _candidate("a" * 64, page_text, 0, len(page_text), page_text)
    assert validate_source_citation(good, doc) == []

    bad_quote = _candidate("a" * 64, page_text, 0, 10, "fabricated quote")
    assert validate_source_citation(bad_quote, doc) == ["REGULATION_CITATION_INVALID"]

    bad_page = _candidate("a" * 64, page_text, 0, len(page_text), page_text, pdf_page=9)
    assert validate_source_citation(bad_page, doc) == ["REGULATION_CITATION_INVALID"]

    bad_doc = _candidate("b" * 64, page_text, 0, len(page_text), page_text)
    assert "REGULATION_SOURCE_UNVERIFIED" in validate_source_citation(bad_doc, doc)
