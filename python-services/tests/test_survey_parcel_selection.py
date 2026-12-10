"""Choosing the parcel when the drawing does not letter its lot inside it. SYNTHETIC plans only: every name, number
and shape is made up."""
import shutil
import uuid

import pytest
from shapely.geometry import Polygon

from app.survey import drawing
from app.survey.extraction_pipeline import extract_survey_document
from tests.survey_fixtures import PAGE_H, PAGE_W, Sheet

needs_tools = pytest.mark.skipif(
    not all(shutil.which(tool) for tool in ("pdftocairo", "pdftotext", "tesseract")),
    reason="Poppler and Tesseract are required")

SQUARE = [(150, 150), (380, 175), (355, 390), (125, 365)]
IRREGULAR = [(200, 140), (340, 190), (420, 300), (330, 420), (190, 390), (130, 260)]
BUILDING = [(200, 220), (320, 233), (312, 330), (192, 317)]


def metres(points, scale: int) -> float:
    return Polygon(points).area * (0.0254 / 72 * scale) ** 2


def plan(parcel=SQUARE, *, building=True, scale=400, lot_above=True) -> Sheet:
    """A parcel with a building in it, whose only lot lettering belongs to the road lot above it."""
    sheet = Sheet().text(250, 700, f"Scale : 1:{scale}", 11)
    if lot_above:
        sheet.text(220, 100, "Lot 7", 11)
    sheet.polyline(parcel, close=True)
    if building:
        sheet.polyline(BUILDING, close=True)
    return sheet


def outline(sheet: Sheet, extent=None, scale=400) -> dict:
    return drawing.analyse_drawing(sheet.build(), 1, f"1:{scale}", extent_m2=extent)["outline"]


def covers(points, corners) -> bool:
    return len(points) == len(corners) and all(
        any(abs(p[0] - x / PAGE_W) <= 0.012 and abs(p[1] - y / PAGE_H) <= 0.012 for p in points) for x, y in corners)


@needs_tools
@pytest.mark.parametrize("parcel,scale", [(SQUARE, 400), (IRREGULAR, 200), (SQUARE, 1000)])
def test_the_shape_that_agrees_with_the_reported_extent_is_chosen_without_a_lot_label_inside_it(parcel, scale):
    result = outline(plan(parcel, scale=scale), metres(parcel, scale), scale)
    assert result["status"] == "DRAFT_CLOSED"
    assert covers(result["points"], parcel)
    assert any("cross-check" in w for w in result["warnings"])


@needs_tools
def test_a_corner_that_stops_just_short_of_the_next_side_still_closes():
    (a, b, c, d) = SQUARE
    sheet = Sheet().text(250, 700, "Scale : 1:400", 11)
    sheet.line(a[0], a[1], b[0] - 1.5, b[1] - 0.2)  # the top stops short of the right side
    sheet.line(b[0] + 2, b[1] - 17, c[0], c[1])     # the right side runs past the corner
    sheet.line(*c, *d).line(*d, *a)
    result = outline(sheet, metres(SQUARE, 400))
    assert result["status"] == "DRAFT_CLOSED" and covers(result["points"], SQUARE)


@needs_tools
def test_without_a_reported_extent_the_outer_shapes_are_offered_and_none_is_chosen():
    result = outline(plan())
    assert result["status"] == "UNAVAILABLE" and result["points"] == []
    assert len(result["candidates"]) == 1  # the building inside is not a second choice
    assert covers(result["candidates"][0]["points"], SQUARE)
    assert result["candidates"][0]["matches_extent"] is False


@needs_tools
def test_an_extent_that_matches_nothing_chooses_nothing():
    result = outline(plan(), metres(SQUARE, 400) * 3)
    assert result["status"] == "UNAVAILABLE" and result["candidates"]
    assert not any(c["matches_extent"] for c in result["candidates"])


@needs_tools
def test_two_lots_of_the_same_size_are_both_offered():
    left = [(90, 200), (240, 200), (240, 380), (90, 380)]
    right = [(320, 200), (470, 200), (470, 380), (320, 380)]
    sheet = Sheet().text(250, 700, "Scale : 1:400", 11).polyline(left, close=True).polyline(right, close=True)
    result = outline(sheet, metres(left, 400))
    assert result["status"] == "UNAVAILABLE"
    assert [c["matches_extent"] for c in result["candidates"]] == [True, True]


@needs_tools
def test_a_schedule_with_remarks_beside_the_last_figure_still_gives_the_area_and_the_parcel():
    hectares = f"{metres(SQUARE, 400) / 10_000:.4f}"
    sheet = plan(lot_above=False)
    perches = f"{metres(SQUARE, 400) / 25.29285264:.2f}"
    for x, word in ((40, "Lot No"), (110, "Perches"), (170, "Hectare"), (320, "Remarks")):
        sheet.text(x, 560, word)
    sheet.text(46, 580, "3").text(112, 580, perches).text(172, 580, hectares).text(210, 580, "Part of the old holding")
    result = extract_survey_document(uuid.uuid4(), uuid.uuid4(), sheet.build())
    fields = {f.key: f.value for f in result.fields}
    assert fields["lot_number"] == "3" and fields["area_hectares"] == hectares
    assert float(fields["area_m2"]) == pytest.approx(float(hectares) * 10_000, rel=0.002)
    found = result.drawing if isinstance(result.drawing, dict) else result.drawing.model_dump()
    assert covers(found["outline"]["points"], SQUARE)


@needs_tools
def test_one_document_never_carries_into_the_next():
    def read(lot: str, parcel):
        sheet = plan(parcel, building=False, lot_above=False).text(40, 560, f"Lot {lot}")
        sheet.text(40, 600, f"Extent : {metres(parcel, 400):.1f} square metres")
        result = extract_survey_document(uuid.uuid4(), uuid.uuid4(), sheet.build())
        found = result.drawing if isinstance(result.drawing, dict) else result.drawing.model_dump()
        return {f.key: f.value for f in result.fields}, found["outline"]["points"]

    first, second, again = read("4", SQUARE), read("9", IRREGULAR), read("4", SQUARE)
    assert first[0] != second[0] and first[1] != second[1]
    assert first == again
