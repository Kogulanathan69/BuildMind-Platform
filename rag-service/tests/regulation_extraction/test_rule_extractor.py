from regulation_extraction.config import ExtractionConfig
from regulation_extraction.document_loader import load_synthetic_document
from regulation_extraction.rule_extractor import extract_candidate_rules
from regulation_extraction.section_detector import detect_sections
from regulation_extraction.table_extractor import extract_tables


def test_rule_extractor_covers_prose_and_table_rules_with_source_offsets():
    page = (
        "SYNTHETIC TEST DOCUMENT - NOT A REAL REGULATION\n\n"
        "1. Front setback shall be not less than 3 metres where road width is at least 6 m.\n"
        "2. Maximum plot coverage shall not exceed sixty five percent.\n"
        "3. Floor area ratio shall not exceed 2.5.\n\n"
        "Table 1: Synthetic Room & Parking Requirements\n"
        "| Building Category | Side Setback | Parking |\n"
        "| --- | --- | --- |\n"
        "| Residential | 1.5 m | 1 space |\n"
        "Note: Synthetic test values only.\n"
    )
    doc = load_synthetic_document(
        document_id="a" * 64,
        document_name="synthetic_extract.pdf",
        pages=[page],
        jurisdiction="Synthetic Test Council",
    )
    sections = detect_sections(doc)
    tables = extract_tables(doc)
    candidates, warnings = extract_candidate_rules(doc, sections, tables, config=ExtractionConfig(synthetic_mode=True))
    assert warnings == []
    by_type = {c.ruleType: c for c in candidates}
    assert by_type["FRONT_SETBACK"].constraint.value == 3.0
    assert by_type["MAX_PLOT_COVERAGE"].constraint.value == 65.0
    assert by_type["FLOOR_AREA_RATIO"].constraint.value == 2.5
    assert by_type["SIDE_SETBACK"].extractionMethod == "TABLE"
    assert by_type["PARKING"].extractionMethod == "TABLE"
    assert all(c.reviewStatus == "PENDING" and not c.active and not c.legalStatusVerified for c in candidates)
