"""Outline reconstruction across same-line gaps, on SYNTHETIC vector plans.

Nothing here is a real survey. A gap is bridged only where the same straight line continues across it; a missing
side, a wider gap or a lot without a label never produces a shape.
"""
import shutil

import pytest

from app.survey import drawing
from tests.survey_fixtures import PAGE_H, PAGE_W, Sheet

needs_tools = pytest.mark.skipif(
    not all(shutil.which(tool) for tool in ("pdftocairo", "pdftotext", "tesseract")),
    reason="Poppler and Tesseract are required")

TL, TR, BR, BL = (150, 150), (380, 160), (390, 370), (140, 360)


def lot(gap: float = 8.0, *, label: bool = True, side_gap_at: float = 0.5, building: bool = False) -> Sheet:
    """A lot whose right side is drawn in two long pieces with ``gap`` points between them (a dotted stretch)."""
    sheet = Sheet().text(250, 700, "Scale : 1:400", 11)
    if label:
        sheet.text(240, 260, "Lot 7", 12)
    sheet.line(*TL, *TR).line(*BL, *TL).line(*BL, *BR)
    # right side: TR -> BR with a gap in it
    (x1, y1), (x2, y2) = TR, BR
    length = ((x2 - x1) ** 2 + (y2 - y1) ** 2) ** 0.5
    ux, uy = (x2 - x1) / length, (y2 - y1) / length
    cut = length * side_gap_at
    sheet.line(x1, y1, x1 + ux * (cut - gap / 2), y1 + uy * (cut - gap / 2))
    if gap > 2:  # a dot in the middle of the gap, as dotted lines have
        sheet.line(x1 + ux * cut, y1 + uy * cut, x1 + ux * cut + ux * 0.4, y1 + uy * cut + uy * 0.4)
    sheet.line(x1 + ux * (cut + gap / 2), y1 + uy * (cut + gap / 2), x2, y2)
    if building:
        sheet.polyline([(300, 280), (360, 285), (362, 366), (298, 362)], close=True)
    return sheet


def outline(sheet: Sheet) -> dict:
    return drawing.analyse_drawing(sheet.build(), page_number=1, stated_scale="1:400")["outline"]


def near(point, x, y, tolerance=0.02) -> bool:
    return abs(point[0] - x / PAGE_W) <= tolerance and abs(point[1] - y / PAGE_H) <= tolerance


@needs_tools
def test_a_side_broken_by_a_small_gap_is_joined_when_the_same_line_continues():
    result = outline(lot(gap=8.0))
    assert result["status"] == "DRAFT_CLOSED" and result["reference"] == "DOCUMENT_RELATIVE"
    assert len(result["points"]) == 4
    for x, y in (TL, TR, BR, BL):
        assert any(near(p, x, y) for p in result["points"])
    assert any("gaps" in w for w in result["warnings"])  # the customer is told gaps were bridged


@needs_tools
def test_a_gap_wider_than_the_bridging_tolerance_is_not_joined():
    result = outline(lot(gap=40.0))
    assert result["status"] == "UNAVAILABLE" and result["points"] == []
    assert "closed" in result["reason"]


@needs_tools
def test_a_gap_between_lines_that_are_not_the_same_line_is_not_joined():
    sheet = Sheet().text(250, 700, "Scale : 1:400", 11).text(240, 260, "Lot 7", 12)
    sheet.line(*TL, *TR).line(*BL, *TL).line(*BL, *BR)
    sheet.line(380, 160, 384, 250)   # the right side stops short ...
    sheet.line(396, 290, 390, 370)   # ... and resumes off the line, so nothing continues it
    assert outline(sheet)["status"] == "UNAVAILABLE"


@needs_tools
def test_a_building_drawn_inside_the_lot_is_part_of_the_lot_not_its_edge():
    result = outline(lot(gap=8.0, building=True))
    assert result["status"] == "DRAFT_CLOSED"
    assert len(result["points"]) == 4


@needs_tools
def test_no_lot_label_still_means_no_shape():
    assert outline(lot(gap=8.0, label=False))["status"] == "UNAVAILABLE"


@needs_tools
def test_a_complete_drawing_closes_exactly_without_bridging_anything():
    result = outline(lot(gap=0.0))
    assert result["status"] == "DRAFT_CLOSED"
    assert not any("gaps" in w for w in result["warnings"])
