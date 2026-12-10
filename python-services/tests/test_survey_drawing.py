"""Drawing analysis on SYNTHETIC vector plans: dimension lines, lettered-as-stroke values, scale, outline, north.

Nothing here is a real survey. The analysis only ever offers unverified, document-relative candidates.
"""
import shutil
from math import hypot
from uuid import UUID

import pytest

from app.survey import drawing
from app.survey.extraction_pipeline import extract_survey_document
from tests.survey_fixtures import PAGE_H, PAGE_W, Sheet

needs_tools = pytest.mark.skipif(
    not all(shutil.which(tool) for tool in ("pdftocairo", "pdftotext", "tesseract")),
    reason="Poppler and Tesseract are required")

LOT = [(150, 150), (380, 160), (390, 370), (140, 360)]


def plan(width_label="32.46", height_label="29.63", *, closed=True, north=False) -> Sheet:
    """230 pt and 210 pt dimension lines; the default labels are what a true 1:400 plot would carry."""
    sheet = Sheet().text(250, 700, "Scale : 1:400", 11).text(240, 260, "Lot 7", 12)
    sheet.polyline(LOT, close=closed)
    sheet.dimension((150, 420), (380, 420), width_label)
    sheet.dimension((100, 150), (100, 360), height_label)
    if north:
        sheet.line(500, 200, 500, 130).triangle((500, 112), (494, 132), (506, 132)).text(496, 106, "N", 12)
    return sheet


def analyse(sheet: Sheet) -> dict:
    return drawing.analyse_drawing(sheet.build(), page_number=1, stated_scale="1:400")


def near(point, x, y, tolerance=0.012) -> bool:
    return hypot(point[0] - x / PAGE_W, point[1] - y / PAGE_H) <= tolerance


@needs_tools
def test_dimension_lines_with_stroke_lettering_are_read_as_unverified_candidates():
    result = analyse(plan())
    assert result["analysed"]
    found = {d["value"]: d for d in result["dimensions"]}
    assert set(found) == {32.46, 29.63}, result["dimensions"]
    wide = found[32.46]
    assert wide["status"] == "CANDIDATE" and wide["method"] == "VECTOR_OCR"
    assert wide["unit"] is None and wide["unit_status"] == "NOT_STATED"
    ends = [wide["line"][:2], wide["line"][2:]]
    assert any(near(p, 150, 420) for p in ends) and any(near(p, 380, 420) for p in ends)
    assert all(0 <= v <= 1 for v in wide["region"])
    assert any("not a boundary length" in w.lower() for w in wide["warnings"])


@needs_tools
def test_arrowheads_that_are_both_filled_and_outlined_are_still_arrowheads():
    sheet = plan()
    sheet.dimension((150, 560), (380, 560), "12.75", outlined=True)
    assert 12.75 in {d["value"] for d in analyse(sheet)["dimensions"]}


@needs_tools
def test_values_that_fit_the_stated_scale_are_still_not_a_calibration():
    scale = analyse(plan())["scale"]
    assert scale["stated"] == "1:400" and scale["status"] == "NOT_CALIBRATED"
    assert scale["implied_if_metres"] == pytest.approx(400, abs=4)


@needs_tools
def test_values_that_contradict_the_stated_scale_are_reported():
    scale = analyse(plan("45.68", "41.71"))["scale"]
    assert scale["status"] == "INCONSISTENT"
    assert scale["implied_if_metres"] == pytest.approx(563, abs=6)
    assert "1:400" in scale["warning"] and "measure" in scale["warning"].lower()


@needs_tools
def test_a_closed_shape_around_the_lot_label_is_a_document_relative_draft():
    outline = analyse(plan())["outline"]
    assert outline["status"] == "DRAFT_CLOSED" and outline["reference"] == "DOCUMENT_RELATIVE"
    assert len(outline["points"]) == 4
    for x, y in LOT:
        assert any(near(p, x, y) for p in outline["points"])
    assert len(outline["edges"]) == 4
    assert not any(key in outline for key in ("coordinates", "latitude", "area_m2"))


@needs_tools
def test_an_open_shape_is_never_closed_for_the_customer():
    outline = analyse(plan(closed=False))["outline"]
    assert outline["status"] == "UNAVAILABLE" and outline["points"] == []
    assert "closed" in outline["reason"]
    assert len(outline["open_segments"]) >= 3


@needs_tools
def test_north_is_unavailable_unless_the_drawing_marks_it():
    assert analyse(plan())["north"]["status"] == "UNAVAILABLE"
    north = analyse(plan(north=True))["north"]
    assert north["status"] == "CANDIDATE" and north["reference"] == "DOCUMENT_RELATIVE"
    assert north["angle_deg"] == pytest.approx(0, abs=3)


@needs_tools
def test_unreadable_lettering_gives_no_value():
    sheet = plan()
    sheet.dimension((150, 560), (380, 560), "")
    for start in (232, 246, 262, 280):
        sheet.polyline([(start, 552), (start + 9, 540), (start + 3, 553), (start + 11, 547), (start, 541)])
    result = analyse(sheet)
    scribble = [d for d in result["dimensions"] if abs(d["line"][1] - 560 / PAGE_H) < 0.01]
    assert len(scribble) == 1
    assert scribble[0]["status"] == "UNREADABLE" and scribble[0]["value"] is None


@pytest.mark.parametrize("readings, expected", [
    # Tesseract can report no confidence for a line it read correctly: agreement between drawings carries it.
    ([("23,27", 0.0), ("23,27", 91.0), ("23,27", 0.0)], "23,27"),
    ([("23,27", 92.0), ("23.27", 88.0), ("", 0.0)], "23,27"),
    ([("23,27", 92.0), ("23,87", 90.0), ("23,27", 91.0)], None),  # any disagreement: no value
    ([("23,27", 95.0), ("2e", 10.0), ("", 0.0)], None),            # one reading alone is not enough
    ([("23,27", 30.0), ("23,27", 41.0), ("23,27", 0.0)], None),    # agreement without any confident reading
])
def test_a_stroke_value_needs_agreeing_readings(monkeypatch, tmp_path, readings, expected):
    queue = list(readings) + [("", 0.0)] * 3
    monkeypatch.setattr(drawing, "_tesseract", lambda image, work: queue.pop(0))
    strokes = [((20.0, -15.0), (24.0, -6.0)), ((30.0, -15.0), (30.0, -6.0))]
    found = drawing._read_strokes(strokes, str(tmp_path), float("inf"))
    assert (found[0] if found else None) == expected


@needs_tools
def test_extraction_carries_the_drawing_apart_from_measurements():
    file_id = UUID("00000000-0000-4000-8000-0000000000f5")
    result = extract_survey_document(file_id, file_id, plan(north=True).build())
    assert result.measurements == []
    assert {d["value"] for d in result.drawing["dimensions"]} == {32.46, 29.63}
    assert "boundary_lengths" in result.not_detected  # candidates are not boundary lengths
    assert "north" not in result.not_detected


@needs_tools
def test_a_page_without_linework_is_reported_as_not_analysed():
    result = analyse(Sheet().text(60, 60, "Letter without a drawing", 10))
    assert result["dimensions"] == [] and result["outline"]["status"] == "UNAVAILABLE"
    assert result["north"]["status"] == "UNAVAILABLE"


def test_missing_tools_or_a_broken_file_do_not_raise():
    result = drawing.analyse_drawing(b"%PDF-1.4 broken", page_number=1, stated_scale=None)
    assert result["analysed"] is False and result["dimensions"] == [] and result["notes"]


def needle(sheet: Sheet, x: float, y: float, length: float = 90, half: float = 6, *, symmetric: bool = True) -> Sheet:
    """A filled needle drawn as many short strokes (as CAD plans do), pointing up the page, with no 'N' label."""
    rows = int(length / 0.8)
    for row in range(rows):
        s = row / (rows - 1)
        reach = half * (1 - abs(2 * s - 1)) ** 0.8  # tapers to a point at both ends
        left = -reach if symmetric else 0.0
        sheet.line(x + left, y + row * 0.8, x + reach, y + row * 0.8)
    return sheet


@needs_tools
def test_an_unlabelled_needle_symbol_is_reported_as_a_symbol_not_as_north():
    north = analyse(needle(plan(), 520, 100))["north"]
    assert north["status"] == "SYMBOL", north
    assert north["angle_deg"] is None  # without an "N" nothing says which end is north
    assert north["axis_deg"] == pytest.approx(0, abs=5) or north["axis_deg"] == pytest.approx(180, abs=5)
    assert north["reference"] == "DOCUMENT_RELATIVE" and len(north["region"]) == 4
    assert "not labelled" in north["warning"].lower() and "not geographic north" in north["warning"].lower()


@needs_tools
def test_a_one_sided_stroke_block_is_not_mistaken_for_a_north_symbol():
    assert analyse(needle(plan(), 520, 100, symmetric=False))["north"]["status"] == "UNAVAILABLE"


@needs_tools
def test_a_labelled_arrow_is_preferred_over_an_unlabelled_symbol():
    north = analyse(needle(plan(north=True), 540, 300))["north"]
    assert north["status"] == "CANDIDATE" and north["angle_deg"] == pytest.approx(0, abs=3)


@needs_tools
def test_dimension_lines_and_outline_alone_never_produce_a_north_symbol():
    assert analyse(plan())["north"]["status"] == "UNAVAILABLE"
