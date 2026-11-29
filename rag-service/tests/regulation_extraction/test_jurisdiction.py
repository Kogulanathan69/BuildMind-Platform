from regulation_extraction.document_loader import load_synthetic_document
from regulation_extraction.jurisdiction_resolver import resolve_jurisdiction


def test_jurisdiction_never_substitutes_city_or_trusts_prose_alone():
    doc_unresolved = load_synthetic_document(
        document_id="a" * 64,
        document_name="national_notes.pdf",
        pages=["1. In Kandy, front setback shall be at least 3 m."],
        jurisdiction=None,
    )
    spec_unres = resolve_jurisdiction(doc_unresolved, doc_unresolved.pages[0].text)
    assert spec_unres.jurisdictionStatus == "UNRESOLVED"

    doc_colombo = load_synthetic_document(
        document_id="b" * 64,
        document_name="synthetic_colombo.pdf",
        pages=["1. Front setback in Jaffna zone shall be at least 3 m."],
        jurisdiction="Synthetic Colombo Area",
    )
    spec_cross = resolve_jurisdiction(doc_colombo, doc_colombo.pages[0].text)
    assert spec_cross.jurisdictionStatus == "AMBIGUOUS"

    doc_ok = load_synthetic_document(
        document_id="c" * 64,
        document_name="synthetic_north.pdf",
        pages=["1. In Synthetic North Area primary residential zone, minimum rear setback shall be 3 m."],
        jurisdiction="Synthetic North Area",
    )
    spec_ok = resolve_jurisdiction(doc_ok, doc_ok.pages[0].text)
    assert spec_ok.jurisdictionStatus == "DOCUMENT_SUPPORTED"
    assert spec_ok.zone == "primary residential"
