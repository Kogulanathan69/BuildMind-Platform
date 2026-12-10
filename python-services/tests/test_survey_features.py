"""Boundary features read from a survey plan: roads, lanes, gates, walls, fences, neighbours and street lines.

The layouts below are built the way Poppler reports a real plan: level words as words, turned lettering broken into
pieces that each sit in a line of their own. Nothing here is a real document.
"""
from math import cos, radians, sin

import pytest

from app.survey import features
from app.survey.drawing import Linework, Segment
from app.survey.layout import Line, PageLayout, Word

W, H = 600.0, 800.0
# A lot with four sides, as normalised outline points (the order and starting corner are arbitrary).
SQUARE = [(0.3, 0.3), (0.3, 0.5), (0.6, 0.5), (0.6, 0.3)]  # 180 x 160 pt


def outline(points=SQUARE):
    return {"status": "DRAFT_CLOSED", "points": [list(p) for p in points]}


def word(text, x, y, w=None, h=8.0):
    w = w if w is not None else 6.0 * len(text)
    return Word(text, x, y, x + w, y + h)


def layout(words_by_line):
    lines = [Line(tuple(ws)) for ws in words_by_line]
    return PageLayout(1, W, H, tuple(lines))


def linework(*segments):
    return Linework(W, H, tuple(segments), ())


def kinds(found):
    return [(f["kind"], f["text"], f["outline_edge"]) for f in found]


def side_index(points, a, b):
    """The side whose end points are the given corners, in either order."""
    pts = [(round(x * W), round(y * H)) for x, y in points]
    for i, p in enumerate(pts):
        q = pts[(i + 1) % len(pts)]
        if {p, q} == {a, b}:
            return i
    raise AssertionError("no such side")


# --------------------------------------------------------------------------- turned lettering

def test_turned_lettering_is_rebuilt_from_its_pieces_with_a_position():
    # "Road(RDA)" turned about 70 degrees: Poppler gives four touching pieces, each in a line of its own.
    pieces = [word("Roa", 324.1, 304.3, 10.9, 12.9), word("d", 328.8, 300.3, 7.7, 4.0),
              word("(RD", 330.0, 287.0, 10.0, 12.5), word("A)", 334.0, 278.0, 9.0, 8.5)]
    found = features.detect(layout([[p] for p in pieces]), linework(), None)
    assert [f["text"] for f in found] == ["Road(RDA)"]
    road = found[0]
    assert road["kind"] == "ROAD" and road["rotation_deg"] is not None and road["rotation_deg"] < -45
    x0, y0, x1, y1 = road["region"]
    tolerance = 1e-4
    assert x0 <= 324.1 / W + tolerance and x1 >= 343.0 / W - tolerance
    assert y0 <= 278.0 / H + tolerance and y1 >= 317.0 / H - tolerance
    assert "legal access" in " ".join(road["warnings"])


def test_level_words_are_never_merged_into_turned_lettering():
    lines = [[word("Street", 100, 100), word("Line", 140, 100)], [word("Firstname", 100, 109, 50)]]
    pieces = features.pieces_of(layout(lines))
    assert sorted(p.text for p in pieces) == ["Firstname", "Line", "Street"]
    assert not any(p.turned for p in pieces)


# --------------------------------------------------------------------------- the plan's own legend

def key_lines():
    return [
        [word("REFERENCE", 440, 330, 54)],
        [word("W", 430, 344, 6, 7), word(":", 456, 344, 2, 7), word("Masonry", 462, 344, 26, 7), word("Wall", 490, 344, 14, 7)],
        [word("U", 430, 355, 6, 7), word(":", 456, 355, 2, 7), word("Undefined", 462, 355, 31, 7)],
    ]


def test_a_mark_counts_as_a_wall_only_when_the_plans_legend_defines_it():
    mark = [word("W", 100, 235, 6, 6)]
    with_key = features.detect(layout([mark] + key_lines()), linework(), None)
    assert kinds(with_key) == [("WALL", "W", None)]
    assert with_key[0]["method"] == "LEGEND_SYMBOL"
    assert features.detect(layout([mark]), linework(), None) == []


def test_the_key_itself_is_not_reported_and_drawing_marks_on_its_row_do_not_spoil_it():
    # A "U" of the drawing at the same height as the key row, as on real plans.
    row = [word("U", 273, 344, 6, 7), word("W", 430, 344, 6, 7), word(":", 456, 344, 2, 7),
           word("Masonry", 462, 344, 26, 7), word("Wall", 490, 344, 14, 7)]
    entries, box = features.legend_of(layout([[word("REFERENCE", 440, 330, 54)], row]))
    assert [(e.symbol, e.kind) for e in entries] == [("W", "WALL")]
    assert box is not None and box[0] > 280


def test_a_wall_mark_lying_on_a_drawn_line_is_stronger_evidence_than_a_loose_letter():
    on = word("W", 100, 235, 6, 6)
    line = Segment((50.0, 238.0), (400.0, 238.0))
    near = features.detect(layout([[on]] + key_lines()), linework(line), None)
    far = features.detect(layout([[on]] + key_lines()), linework(Segment((50.0, 400.0), (400.0, 400.0))), None)
    assert near[0]["confidence"] == "HIGH" and far[0]["confidence"] == "MEDIUM"
    assert "legend" in near[0]["evidence"].lower()


# --------------------------------------------------------------------------- association with the real geometry

def test_features_attach_to_the_side_they_are_beside_and_never_to_a_fixed_numbering():
    # SQUARE: x 180..360, y 240..400. Top side runs y=240, right side x=360.
    labels = [[word("Lane", 250, 222)], [word("Gate", 300, 246)], [word("Road", 372, 310)]]
    straight = features.detect(layout(labels), linework(), outline())
    got = {f["kind"]: f["outline_edge"] for f in straight}
    top = side_index(SQUARE, (180, 240), (360, 240))
    right = side_index(SQUARE, (360, 240), (360, 400))
    assert got == {"LANE": top, "GATE": top, "ROAD": right}
    # The same plan with the corners listed from another start and in the other direction: the same sides are found.
    shuffled = [SQUARE[2], SQUARE[1], SQUARE[0], SQUARE[3]]
    again = features.detect(layout(labels), linework(), outline(shuffled))
    got2 = {f["kind"]: f["outline_edge"] for f in again}
    assert got2 == {"LANE": side_index(shuffled, (180, 240), (360, 240)),
                    "GATE": side_index(shuffled, (180, 240), (360, 240)),
                    "ROAD": side_index(shuffled, (360, 240), (360, 400))}


def test_a_turned_plan_is_handled_the_same_way():
    angle = radians(33)

    def turn(p):
        x, y = p[0] * W - 300, p[1] * H - 400
        return ((300 + x * cos(angle) - y * sin(angle)) / W, (400 + x * sin(angle) + y * cos(angle)) / H)

    pts = [turn(p) for p in SQUARE]
    top_mid = ((pts[0][0] + pts[3][0]) / 2 * W, (pts[0][1] + pts[3][1]) / 2 * H)
    # A lane label 14 points outside the middle of the side from corner 0 to corner 3.
    nx, ny = -sin(angle), -cos(angle)
    label = word("Lane", top_mid[0] + nx * 16 - 12, top_mid[1] + ny * 16 - 4)
    found = features.detect(layout([[label]]), linework(), outline(pts))
    assert [f["kind"] for f in found] == ["LANE"]
    assert found[0]["outline_edge"] == side_index(pts, (round(pts[0][0] * W), round(pts[0][1] * H)),
                                                  (round(pts[3][0] * W), round(pts[3][1] * H)))


def test_a_label_near_a_corner_or_far_from_the_lot_is_kept_but_attached_to_no_side():
    corner = word("Gate", 366, 232, 14, 7)      # about as close to the top side as to the right side
    far = word("Gate", 250, 330 + 150, 14, 7)   # 70 points below the lot
    found = features.detect(layout([[corner], [far]]), linework(), outline())
    # Both are kept where the plan shows them; neither is guessed onto a side.
    assert [(f["kind"], f["outline_edge"]) for f in found] == [("GATE", None), ("GATE", None)]


def test_text_far_from_the_lot_such_as_an_address_or_title_is_not_a_feature():
    sentence = [word("Bearing", 100, 700), word("Assessment", 150, 700), word("Kankesanthurai", 220, 700, 70),
                word("Road,", 295, 700)]
    assert features.detect(layout([sentence]), linework(), outline()) == []


def test_lettering_inside_the_lot_is_not_a_road_lane_or_neighbour():
    inside = [[word("Lane", 250, 300)], [word("Kumar", 200, 320), word("Perera", 240, 320)]]
    assert features.detect(layout(inside), linework(), outline()) == []


# --------------------------------------------------------------------------- neighbours

def test_owner_labels_beside_the_lot_are_neighbours_and_drawing_words_are_not():
    owner = [[word("Firstname", 120, 300, 50)], [word("Placeholder", 120, 309, 56)]]
    notes = [[word("Latrine", 120, 340, 22)], [word("Pit", 120, 349, 9)]]
    found = features.detect(layout(owner + notes), linework(), outline())
    assert [(f["kind"], f["text"]) for f in found] == [("NEIGHBOUR", "Firstname Placeholder")]
    left = side_index(SQUARE, (180, 240), (180, 400))
    assert found[0]["outline_edge"] == left
    assert found[0]["confidence"] == "LOW"
    assert "not verified" in " ".join(found[0]["warnings"]).lower()


# --------------------------------------------------------------------------- road and lane widths, street lines

def test_a_width_is_reported_only_where_the_plan_states_it():
    stated = features.detect(layout([[word("Lane", 250, 222), word("(12", 280, 222, 14), word("feet", 296, 222, 20),
                                      word("wide)", 318, 222, 26)]]), linework(), outline())
    assert stated[0]["width"] == {"value": 12.0, "unit": "ft", "text": "12 feet"}
    plain = features.detect(layout([[word("Lane", 250, 222)]]), linework(), outline())
    assert plain[0]["width"] is None


def test_a_line_in_the_colour_the_legend_gives_the_street_line_is_a_street_line_beside_the_side_it_runs_along():
    red = "rgb(100%, 0%, 0%)"
    key = key_lines() + [[word(":", 456, 380, 2, 7), word("Street", 462, 380, 24, 7), word("Line", 488, 380, 14, 7),
                          word("(50", 504, 380, 12, 7), word("feet)", 518, 380, 18, 7)]]
    sample = [Segment((417.0, 383.0), (422.0, 383.0), False, red), Segment((427.0, 383.0), (432.0, 383.0), False, red)]
    # Pieces of a line that runs parallel to the right side (x = 360), 40 points inside the lot.
    pieces = [Segment((320.0, 250.0 + 6 * i), (320.0, 254.0 + 6 * i), False, red) for i in range(20)]
    black = [Segment((100.0, 100.0), (500.0, 100.0), False, "rgb(0%, 0%, 0%)")]
    found = [f for f in features.detect(layout(key), linework(*sample, *pieces, *black), outline())
             if f["kind"] == "STREET_LINE"]
    assert len(found) == 1
    assert found[0]["width"] == {"value": 50.0, "unit": "ft", "text": "50 feet"}
    assert found[0]["outline_edge"] == side_index(SQUARE, (360, 240), (360, 400))
    assert "does not establish a setback" in " ".join(found[0]["warnings"])


def test_no_street_line_is_reported_when_the_legend_shows_no_coloured_sample():
    key = key_lines() + [[word(":", 456, 380, 2, 7), word("Street", 462, 380, 24, 7), word("Line", 488, 380, 14, 7)]]
    red = "rgb(100%, 0%, 0%)"
    pieces = [Segment((320.0, 250.0 + 6 * i), (320.0, 254.0 + 6 * i), False, red) for i in range(20)]
    assert [f for f in features.detect(layout(key), linework(*pieces), outline()) if f["kind"] == "STREET_LINE"] == []


# --------------------------------------------------------------------------- never invented

def test_an_empty_or_unpositioned_page_yields_nothing():
    assert features.detect(PageLayout(1, 0, 0, ()), None, None) == []
    assert features.detect(layout([[word("Hello", 10, 10)]]), None, None) == []


def test_every_feature_keeps_its_source_page_text_position_and_evidence():
    found = features.detect(layout([[word("Lane", 250, 222)]]), linework(), outline())
    f = found[0]
    assert f["page_number"] == 1 and f["text"] == "Lane" and len(f["region"]) == 4
    assert f["evidence"] and f["confidence"] in ("HIGH", "MEDIUM", "LOW") and f["classification"] == "NEEDS_REVIEW"
    assert f["id"] == "f1"


# --------------------------------------------------------------------------- paths, widths and boundary marks

def _beside(side_word, x, y):
    return features.detect(layout([[word(side_word, x, y)]]), linework(), outline())


@pytest.mark.parametrize("text", ["Path", "Footpath", "Path(6ft"])
def test_a_path_beside_a_side_is_read_as_a_path_and_never_as_a_road(text):
    found = _beside(text, 250, 225)  # just above the top side of the square lot
    assert [f["kind"] for f in found] == ["PATH"]
    assert found[0]["outline_edge"] == side_index(SQUARE, (180, 240), (360, 240))
    assert "legal access" in found[0]["warnings"][0]


def test_a_width_written_inside_the_label_is_kept_as_written():
    path = _beside("Path(6ft", 250, 225)[0]
    assert path["width"] == {"value": 6.0, "unit": "ft", "text": "6ft"}
    assert path["text"] == "Path (6ft)"
    road = _beside("Road(10m", 250, 225)[0]
    assert road["kind"] == "ROAD" and road["width"]["unit"] == "m"


def test_a_path_without_a_figure_has_no_width():
    assert _beside("Path", 250, 225)[0]["width"] is None


def test_a_path_lettered_inside_the_lot_is_not_beside_a_boundary():
    assert _beside("Path", 250, 310) == []


def test_a_path_far_from_every_side_is_attached_to_none():
    found = _beside("Path", 250, 140)
    assert [f["outline_edge"] for f in found] == [None]


def test_boundary_stones_are_reported_as_marks():
    found = features.detect(layout([[word("Boundary stone", 250, 228, 70)]]), linework(), outline())
    assert [f["kind"] for f in found] == ["BOUNDARY_MARK"]

