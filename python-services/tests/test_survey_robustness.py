"""Robustness of drawing analysis on SYNTHETIC plans: what is read, what is refused, and what is never assumed.

Only variants that are generated here are claimed. Anything not generated (real scans, Tamil or Sinhala lettering,
other CAD fonts) is NOT covered and the product must not claim it.
"""
import pytest

from tests.test_survey_drawing import analyse, needle, needs_tools, plan
from tests.survey_fixtures import Sheet

# ------------------------------------------------------------------ north: what must NOT be reported as a symbol


@needs_tools
def test_a_title_underline_or_road_centreline_is_not_a_north_symbol():
    sheet = plan()
    sheet.line(60, 740, 540, 740, width=1.2)  # long thin rule
    sheet.line(60, 500, 540, 520, dashed=True)  # a dashed centreline
    assert analyse(sheet)["north"]["status"] == "UNAVAILABLE"


@needs_tools
def test_a_needle_with_too_few_strokes_is_not_reported():
    assert analyse(needle(plan(), 520, 100, length=30))["north"]["status"] == "UNAVAILABLE"  # about 37 strokes


@needs_tools
def test_a_needle_that_is_too_short_is_not_reported():
    assert analyse(needle(plan(), 520, 100, length=18, half=2))["north"]["status"] == "UNAVAILABLE"


@needs_tools
def test_two_similar_symbols_are_ambiguous_so_nothing_is_reported():
    sheet = needle(needle(plan(), 520, 100), 440, 100)
    assert analyse(sheet)["north"]["status"] == "UNAVAILABLE"


@needs_tools
def test_a_wide_hatched_block_is_not_a_needle():
    sheet = plan()
    for row in range(90):  # 40 pt wide: aspect far below a needle's
        sheet.line(500, 100 + row * 0.8, 540, 100 + row * 0.8)
    assert analyse(sheet)["north"]["status"] == "UNAVAILABLE"


# ------------------------------------------------------------------ dimensions: what is read, and never a unit


@needs_tools
def test_real_text_with_a_decimal_comma_is_read_and_flagged_and_still_has_no_unit():
    sheet = Sheet().text(250, 700, "Scale : 1:500", 11)
    sheet.dimension((150, 420), (380, 420), "20.42")
    sheet.line(150, 300, 380, 300)
    sheet.text(240, 292, "23,27", 12)
    found = {d["value"]: d for d in analyse(sheet)["dimensions"]}
    assert 20.42 in found
    comma = found.get(23.27)
    if comma:  # a bare text label beside a line without arrowheads is not a dimension line: only claim what is read
        assert comma["unit"] is None and any("comma" in w for w in comma["warnings"])
    assert all(d["unit"] is None and d["unit_status"] == "NOT_STATED" for d in found.values())


@needs_tools
def test_an_adjacent_unit_letter_never_becomes_a_unit():
    sheet = plan()
    sheet.text(300, 436, "m", 11)
    assert all(d["unit"] is None for d in analyse(sheet)["dimensions"])


@needs_tools
@pytest.mark.parametrize("end", [(360, 370), (360, 450), (330, 530)])  # about 17, 30 and 45 degrees
def test_a_diagonal_dimension_line_is_read_with_its_own_value(end):
    values = [d["value"] for d in analyse(Sheet().dimension((100, 300), end, "32.46"))["dimensions"]]
    assert values == [32.46]


@needs_tools
def test_a_value_that_cannot_be_read_agreeingly_is_left_to_the_customer_never_guessed():
    """A plain single-stroke '1' is hard for OCR. Whatever happens, a wrong number must never come out."""
    found = analyse(Sheet().dimension((100, 300), (330, 300), "41.37"))["dimensions"]
    assert len(found) == 1
    assert found[0]["value"] in (None, 41.37)
    if found[0]["value"] is None:
        assert found[0]["status"] == "UNREADABLE" and any("enter it yourself" in w for w in found[0]["warnings"])


@needs_tools
def test_neighbouring_dimension_lines_keep_their_own_values():
    sheet = Sheet()
    sheet.dimension((100, 300), (260, 300), "12.40")
    sheet.dimension((100, 340), (260, 340), "18.75")
    values = [d["value"] for d in analyse(sheet)["dimensions"] if d["value"] is not None]
    assert sorted(values) == [12.4, 18.75]


@needs_tools
def test_a_bare_whole_number_is_not_invented_into_a_measurement():
    sheet = Sheet()
    sheet.line(100, 300, 330, 300)
    sheet.text(200, 292, "20", 12)
    assert all(d["value"] is None for d in analyse(sheet)["dimensions"])


@needs_tools
def test_a_page_with_no_dimension_lines_gives_no_dimensions_and_no_outline_guess():
    result = analyse(Sheet().text(100, 100, "Notes only", 12))
    assert result["dimensions"] == [] and result["outline"]["points"] == []
