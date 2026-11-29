from regulation_extraction.document_loader import load_synthetic_document
from regulation_extraction.table_extractor import extract_tables


def test_table_extractor_preserves_row_column_and_footnotes():
    text = (
        "Table 2: Synthetic Residential Setbacks\n"
        "| Building Category | Front Setback | Rear Setback | Side Setback |\n"
        "| --- | --- | --- | --- |\n"
        "| Low-rise Residential (<= 2 floors) | 3 m | 3 m | 1 m |\n"
        "| Three-storey Residential | 4.5 m | 4 m | 1.5 m |\n"
        "Note: Measurements are synthetic test values only.\n"
    )
    doc = load_synthetic_document(
        document_id="a" * 64,
        document_name="synthetic_tables.pdf",
        pages=[text],
        jurisdiction="Synthetic Metro Council",
    )
    tables = extract_tables(doc)
    assert len(tables) == 1
    t = tables[0]
    assert t.title == "Table 2: Synthetic Residential Setbacks"
    assert len(t.cells) == 6
    assert t.footnotes == ("Note: Measurements are synthetic test values only.",)
    first = t.cells[0]
    assert first.row_header == "Low-rise Residential (<= 2 floors)"
    assert first.column_header == "Front Setback"
    assert first.value_text == "3 m"
    assert text[first.start_char:first.end_char] == "| Low-rise Residential (<= 2 floors) | 3 m | 3 m | 1 m |"
